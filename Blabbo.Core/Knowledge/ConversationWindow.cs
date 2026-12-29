using System.Security.Cryptography;
using System.Text.Json;
using Blabbo.Core.Data;
using Blabbo.Core.Runtime;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Core.Knowledge;

// Only visible text, never provider blocks, citations, file contents or tool payloads.
// A non-null Reads array ALWAYS denotes restricted output, even if corrupt or empty.
internal sealed partial record Exchange(string Question, string Answer, KnowledgeRead[]? Reads = null, string? Reference = null)
{
    // A clipped excerpt still represents an edit of the entire visible reply.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? OriginalWords { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] internal Guid? TurnId { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] internal bool Clipped { get; init; }
    internal int Words => OriginalWords ?? WordCount(Answer);
    internal static int WordCount(string value) => WordsPattern().Count(value);

    [System.Text.RegularExpressions.GeneratedRegex(@"[\p{L}\p{N}]+(?:['’-][\p{L}\p{N}]+)*")]
    private static partial System.Text.RegularExpressions.Regex WordsPattern();

    internal Exchange ForTools() => Reads == null ? this : new(Question, "") { TurnId = TurnId, Clipped = Clipped };
}

internal static class ConversationWindow
{
    // Distinguish redaction in model context from a failed reply in the visible chat.
    internal const string CompletedTurn = "[Internal history note only. This turn was handled separately. " +
        "Do not mention this note, apologize or revisit the answer. No action authorized.]";

    internal const int Turns = 16, Budget = 8000;

    internal static string Clip(string text, int size)
    {
        if (text.Length <= size) return text;
        var left = (size - 1) / 2;
        var right = text.Length - (size - left - 1);
        if (char.IsHighSurrogate(text[left - 1])) left--;
        if (char.IsLowSurrogate(text[right])) right++;
        return text[..left] + "…" + text[right..];
    }

    internal static Exchange[] Bound(IEnumerable<Exchange> oldest)
    {
        var remaining = Budget;
        var result = new List<Exchange>();
        foreach (var item in oldest.TakeLast(Turns).Reverse())
        {
            if (remaining < 128) break;
            var question = Clip(item.Question, Math.Min(1600, remaining / 2));
            var answer = Clip(item.Answer, Math.Min(1600, remaining - question.Length));
            result.Add(item with
            {
                Question = question, Answer = answer, Clipped = question.Length < item.Question.Length || answer.Length < item.Answer.Length,
                OriginalWords = answer.Length < item.Answer.Length ? item.Words : item.OriginalWords
            });
            remaining -= question.Length + answer.Length;
        }
        result.Reverse();
        return result.ToArray();
    }

    internal static async Task<Exchange[]> ManagedAsync(BlabboDbContext db, KnowledgeTurn turn, CancellationToken ct)
    {
        var c = turn.Conversation!;
        if (c.AccountId != turn.Agent.AccountId || c.AgentId != turn.Agent.Id) return [];
        var rows = db.ConversationMessages.AsNoTracking().Where(m => m.AccountId == c.AccountId &&
            m.ConversationId == c.Id && !m.IsIncomplete);
        var pairs = await (from a in rows
            join q in rows on a.TurnId equals q.TurnId
            where a.Role == "assistant" && a.StopReason == "end_turn" && q.Role == "user"
                && q.DisplayText != "" && q.Sequence < a.Sequence
            orderby a.Sequence descending
            select new { a.TurnId, Question = q.DisplayText, Answer = a.DisplayText, a.KnowledgePreview,
                a.KnowledgeReadsJson, Content = a.KnowledgePreview ? a.ContentJson : null })
            .Take(Turns + 1).ToListAsync(ct);
        var bounded = Bound(pairs.Take(Turns).Reverse().Select(p =>
        {
            Exchange Project()
            {
                if (!p.KnowledgePreview && p.KnowledgeReadsJson == null) return new Exchange(p.Question, p.Answer);
                try
                {
                    if (p.KnowledgeReadsJson != null && p.Content != null)
                    {
                        var reads = JsonSerializer.Deserialize<KnowledgeRead[]>(p.KnowledgeReadsJson);
                        using var json = JsonDocument.Parse(p.Content);
                        var blocks = json.RootElement;
                        if (reads is { Length: > 0 } && reads.All(r => r != null) &&
                            blocks.ValueKind == JsonValueKind.Array && blocks.GetArrayLength() > 0 &&
                            blocks[0].ValueKind == JsonValueKind.Object && blocks[0].TryGetProperty("text", out var text)
                            && text.ValueKind == JsonValueKind.String)
                            return new Exchange(p.Question, text.GetString()!, reads,
                                blocks[0].TryGetProperty("answerReference", out var token) && token.ValueKind == JsonValueKind.String
                                    ? token.GetString() : null);
                    }
                }
                catch (JsonException) { }
                return new Exchange(p.Question, "", []);
            }
            return Project() with { TurnId = p.TurnId };
        }));
        if (turn.Trace?.Inspection is { } info)
        {
            info.OutsideWindow = pairs.Count - bounded.Length;
            info.MoreHistory = pairs.Count > Turns;
        }
        return bounded;
    }

    internal static Exchange[] Questions(KnowledgeTurn turn) =>
        Bound(turn.HostMessages?.SkipLast(1).Where(x => x.Role == "user").Select(x => new Exchange(x.Text, "")) ?? []);

    internal static string Data(IEnumerable<Exchange> history) =>
        JsonSerializer.Serialize(history.Select(x => new { user = x.Question, assistant = x.Answer }));

    internal static IEnumerable<ExecutionMessage> Messages(IEnumerable<Exchange> history)
    {
        foreach (var item in history)
        {
            yield return new("user", item.Question);
            yield return new("assistant", item.Reads == null && item.Answer.Length > 0
                ? item.Answer : CompletedTurn);
        }
    }
}

// Host-owned history stays stateless. Authenticate BOTH sides of each exchange.
// The envelope is separate from the old list hint so legacy tokens remain readable.
internal sealed class HostedWindow(IDataProtectionProvider provider, TimeProvider clock)
{
    private sealed record Envelope(DateTimeOffset Expires, byte[] Revision, Exchange[] Items);

    private IDataProtector? Scope(KnowledgeTurn turn)
    {
        if (turn.Hosted is not { HistoryMode: "Host" } h || turn.Conversation != null ||
            turn.ThreadId is not { } id || id == Guid.Empty) return null;
        return provider.CreateProtector("Blabbo.HostWindow.v1", JsonSerializer.Serialize(new
        {
            turn.Agent.AccountId, turn.Agent.Id, thread = id, host = h
        }));
    }

    internal Exchange[] Open(KnowledgeTurn turn)
    {
        if (turn.Continuation is not { Length: > 0 and <= AnswerReferences.MaxTokenLength } token ||
            Scope(turn) is not { } scope) return [];
        try
        {
            var envelope = JsonSerializer.Deserialize<Envelope>(scope.Unprotect(token));
            if (envelope == null || envelope.Expires <= clock.GetUtcNow()) return [];
            // Publishing an unrelated setting or detaching the last library must not
            // destroy ordinary preferences. Never carry grounded text across revisions.
            return envelope.Revision.AsSpan().SequenceEqual(turn.Agent.ConcurrencyStamp)
                ? envelope.Items : envelope.Items.Select(x => x.ForTools()).ToArray();
        }
        catch (Exception e) when (e is CryptographicException or FormatException or JsonException) { }
        return [];
    }

    internal string? Issue(KnowledgeTurn turn, string answer, KnowledgeRead[]? reads, string? reference)
    {
        if (Scope(turn) is not { } scope) return reference;
        var items = ConversationWindow.Bound(Open(turn).Append(new Exchange(turn.Text, answer, reads, reference)));
        var expires = clock.GetUtcNow().AddMinutes(30);
        for (var i = 0; i < items.Length; i++)
        {
            var token = scope.Protect(JsonSerializer.Serialize(new Envelope(expires, turn.Agent.ConcurrencyStamp, items[i..])));
            if (token.Length <= AnswerReferences.MaxTokenLength) return token;
        }
        // Highly escaped Unicode can exhaust the wire budget with one exchange.
        // Keep the question even if the answer and provenance cannot fit together.
        var last = new Exchange(ConversationWindow.Clip(turn.Text, 512), "");
        return reference ?? scope.Protect(JsonSerializer.Serialize(new Envelope(expires, turn.Agent.ConcurrencyStamp, [last])));
    }
}
