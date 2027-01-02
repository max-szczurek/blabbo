using System.Data;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Blabbo.Core.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Web.Help;

// Display-only. There is deliberately no conversion from saved messages to model context or reviews.
internal sealed class HelpArchive(BlabboDbContext db, HttpContext context, Guid owner, string user,
    HelpSessions.Entry entry, TimeProvider clock)
{
    internal sealed record Cursor(Guid Consent, Guid Agent, Guid Thread, Guid Version);
    internal sealed record Message(string Question, string Answer, Guid? Test = null);
    internal sealed record Capture(Guid Consent, Guid Agent, Cursor? Position);
    private DateTime Now => clock.GetUtcNow().UtcDateTime;
    private bool Enabled(string feature) => context.RequestServices.GetRequiredService<IConfiguration>()
        .GetValue("Blabbo:Help:History:" + feature, true);
    private IQueryable<HelpHistoryConsent> Preference => db.HelpHistoryConsents.AsNoTracking()
        .Where(h => h.AccountId == owner && h.UserId == user);
    private IQueryable<HelpThread> Visible(Guid consent, DateTime now) => db.HelpThreads.AsNoTracking()
        .Where(t => t.ConsentId == consent && t.ExpiresUtc > now &&
            db.Agents.Any(a => a.Id == t.AgentId && a.AccountId == owner && a.DraftOfId == null && a.DeletedUtc == null));
    private IDataProtector Protector(HelpThread row) => context.RequestServices.GetRequiredService<IDataProtectionProvider>()
        .CreateProtector("Blabbo.HelpHistory.v1", $"{owner}/{user}/{row.ConsentId}/{row.AgentId}/{row.Id}");
    private Message[]? Read(HelpThread row)
    {
        try { return JsonSerializer.Deserialize<Message[]>(Protector(row).Unprotect(row.ProtectedTurns)); }
        catch (Exception ex) when (ex is CryptographicException or FormatException or JsonException) { return null; }
    }

    // Derive the preview on demand so existing encrypted chats work without a plaintext index.
    private static string Preview(string text)
    {
        var line = text.Trim().Split(['\r', '\n'], 2)[0];
        line = Regex.Replace(line, @"[*`#<>]", "").Trim();
        if (Sensitive.IsMatch(line)) return "";
        return line.Length <= 100 ? line : line[..(char.IsHighSurrogate(line[99]) ? 99 : 100)].TrimEnd() + "…";
    }

    private object Summary(HelpThread row)
    {
        var turns = Read(row);
        var present = turns is { Length: > 0 };
        return new
        {
            row.Id, row.AgentId,
            updatedUtc = DateTime.SpecifyKind(row.UpdatedUtc, DateTimeKind.Utc),
            expiresUtc = DateTime.SpecifyKind(row.ExpiresUtc, DateTimeKind.Utc),
            title = present ? Preview(turns![0].Question) : "",
            excerpt = present ? Preview(turns![^1].Answer) : "",
            exchanges = turns?.Length ?? 0
        };
    }

    internal async Task<IResult> ManageAsync(AccountHelp.HistoryRequest request, CancellationToken ct)
    {
        var now = Now;
        var read = Enabled("Read");
        var write = Enabled("Write");
        var consent = await Preference.SingleOrDefaultAsync(ct);
        if (request.Action == "list")
        {
            var recent = consent == null || !read ? [] : await Visible(consent.Id, now)
                .OrderByDescending(t => t.UpdatedUtc).Take(30)
                .ToArrayAsync(ct);
            return Results.Ok(new { enabled = consent != null, read, write, recent = recent.Select(Summary).ToArray() });
        }
        if (request.Action == "enable")
        {
            if (!write || !read) return Results.Conflict();
            if (consent == null)
            {
                db.Add(new HelpHistoryConsent { AccountId = owner, UserId = user });
                try { await db.SaveChangesAsync(ct); }
                catch (DbUpdateException) { return Results.Conflict(); }
            }
            return Results.Ok();
        }
        if (consent == null) return Results.NotFound();
        if (request.Action is "clear" or "disable")
        {
            // Retire the generation so an in-flight response cannot repopulate cleared history.
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await db.HelpThreads.Where(t => t.ConsentId == consent.Id).ExecuteDeleteAsync(ct);
            if (await Preference.Where(h => h.Id == consent.Id).ExecuteDeleteAsync(ct) != 1) return Results.Conflict();
            if (request.Action == "clear")
            {
                db.Add(new HelpHistoryConsent { AccountId = owner, UserId = user });
                await db.SaveChangesAsync(ct);
            }
            await tx.CommitAsync(ct);
            entry.Archive = null;
            entry.PrivateChat = null;
            return Results.Ok();
        }
        if (request.Thread == null) return Results.BadRequest();
        var match = db.HelpThreads.Where(t => t.Id == request.Thread && t.ConsentId == consent.Id);
        if (request.Action == "delete")
        {
            if (await match.ExecuteDeleteAsync(ct) != 1) return Results.NotFound();
            if (entry.Archive?.Thread == request.Thread)
            {
                entry.Archive = null;
                entry.PrivateChat = null;
            }
            return Results.Ok();
        }
        if (request.Action != "open" || !read) return Results.BadRequest();
        var row = await Visible(consent.Id, now).SingleOrDefaultAsync(t => t.Id == request.Thread, ct);
        if (row == null || Read(row) is not { } messages) return Results.NotFound();
        var ids = messages.Where(m => m.Test.HasValue).Select(m => m.Test!.Value).ToArray();
        var tests = ids.Length == 0 ? [] : await db.RegressionCases.Where(t => t.AccountId == owner &&
            t.AgentId == row.AgentId && ids.Contains(t.Id)).Select(t => t.Id).ToArrayAsync(ct);
        // Only keep an ID for a link. The saved test page independently checks evidence access.
        entry.PrivateChat = null;
        Interlocked.Exchange(ref entry.Pending, null);
        Interlocked.Exchange(ref entry.Revision, null);
        Interlocked.Exchange(ref entry.Finding, null);
        Interlocked.Exchange(ref entry.Test, null);
        entry.Archive = new(consent.Id, row.AgentId, row.Id, row.Version);
        return Results.Ok(new { row.AgentId, expiresUtc = DateTime.SpecifyKind(row.ExpiresUtc, DateTimeKind.Utc), turns = messages.Select(m =>
            m.Test is Guid id && !tests.Contains(id) ? new Message(m.Question, "Saved test unavailable.") : m) });
    }

    internal async Task<Capture?> BeginAsync(Guid agent, CancellationToken ct)
    {
        if (!Enabled("Write")) return null;
        var consent = await Preference.SingleOrDefaultAsync(ct);
        if (consent == null) return null;
        var current = entry.Archive;
        if (current?.Agent != agent || current.Consent != consent.Id ||
            !await Visible(consent.Id, Now).AnyAsync(t => t.Id == current.Thread, ct)) current = null;
        return new(consent.Id, agent, current);
    }

    private static readonly Regex Sensitive = new(
        @"password|passphrase|credential|secret|private[ _-]?key|api[ _-]?key|authorization|bearer|\btoken\b|ad_host_|blb_mgmt_|sk-|https?://|[a-z0-9_+/=-]{30,}",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    internal async Task AppendAsync(Capture? capture, Message message, CancellationToken ct)
    {
        if (capture == null || !Enabled("Write")) return;
        if (message.Question.Length > 1000 || message.Answer.Length > 4000 ||
            Sensitive.IsMatch(message.Question) || Sensitive.IsMatch(message.Answer)) return;
        try
        {
            var now = Now;
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            if (!await Preference.AnyAsync(h => h.Id == capture.Consent, ct) ||
                !await db.Agents.AnyAsync(a => a.AccountId == owner && a.Id == capture.Agent &&
                    a.DeletedUtc == null && a.DraftOfId == null, ct)) return;
            HelpThread? row = null;
            Message[] prior = [];
            if (capture.Position is { } position)
            {
                var existing = await db.HelpThreads.SingleOrDefaultAsync(t => t.Id == position.Thread &&
                    t.AgentId == capture.Agent && t.ConsentId == capture.Consent && t.ExpiresUtc > now, ct);
                if (existing == null) return;
                // A second tab continued this chat. Branch with only the new exchange.
                if (existing.Version == position.Version)
                {
                    if (Read(existing) is not { } saved) return;
                    row = existing;
                    prior = saved;
                }
            }
            if (row == null)
            {
                row = new() { ConsentId = capture.Consent, AgentId = capture.Agent, ExpiresUtc = now.AddDays(30) };
                db.Add(row);
            }
            var messages = prior.Append(message).TakeLast(20).ToArray();
            row.ProtectedTurns = Protector(row).Protect(JsonSerializer.Serialize(messages));
            row.UpdatedUtc = now;
            row.Version = Guid.NewGuid();
            await db.SaveChangesAsync(ct);
            var excess = await db.HelpThreads.Where(t => t.ConsentId == capture.Consent)
                .OrderByDescending(t => t.UpdatedUtc).ThenByDescending(t => t.Id).Skip(30).Select(t => t.Id).ToArrayAsync(ct);
            if (excess.Length > 0)
                await db.HelpThreads.Where(t => t.ConsentId == capture.Consent && excess.Contains(t.Id)).ExecuteDeleteAsync(ct);
            await tx.CommitAsync(ct);
            entry.Archive = new(capture.Consent, capture.Agent, row.Id, row.Version);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // A completed answer or paid comparison must never be retried for an archive failure.
            context.RequestServices.GetRequiredService<ILogger<HelpArchive>>()
                .LogWarning("Could not save Help history ({ErrorType})", ex.GetType().Name);
        }
    }
}
