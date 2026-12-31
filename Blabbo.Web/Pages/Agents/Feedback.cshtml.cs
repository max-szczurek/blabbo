using Blabbo.Core.Data;
using Blabbo.Web.Services;
using Blabbo.Web.Widget;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Web.Pages.Agents;

[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class FeedbackModel(BlabboDbContext db, ICurrentAccountAccessor accounts, VisitorFeedback feedback) : PageModel
{
    public sealed record Totals(int Responses, int Ratings, int Positive);
    public sealed record Comment(Guid Id, DateTime CreatedUtc, string Surface, short Rating, string ProtectedText);
    public Guid Id { get; private set; }
    public string Name { get; private set; } = "";
    public bool Enabled { get; private set; }
    public bool Collect => feedback.Collect;
    public bool Render => feedback.Render;
    public Totals Counts { get; private set; } = new(0,0,0);
    public List<Comment> Comments { get; private set; } = [];
    public string Text(Comment row) => feedback.ReadComment(row.Id, row.ProtectedText);
    public static string Rate(int n, int total) => total == 0 ? "—" : $"{100.0 * n / total:0.#}%";

    private async Task<Guid?> OwnerAsync(Guid id, CancellationToken ct)
    {
        var account = await accounts.GetAsync(ct);
        if (account == null || !feedback.Pilot(id)) return null;
        var name = await db.Agents.Where(a => a.AccountId == account.Id && a.Id == id &&
            a.DraftOfId == null && a.DeletedUtc == null).Select(a => a.Name).SingleOrDefaultAsync(ct);
        if (name == null) return null;
        Name = name;
        Id = id;
        return account.Id;
    }

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken ct)
    {
        if (await OwnerAsync(id, ct) is not Guid owner) return NotFound();
        Enabled = await db.Database.SqlQuery<bool>($"""
            SELECT Enabled AS Value FROM dbo.FeedbackSetting WHERE AccountId={owner} AND AgentId={id}
            """).SingleOrDefaultAsync(ct);
        var cutoff = feedback.Cutoff;
        Counts = await db.Database.SqlQuery<Totals>($"""
            SELECT COUNT(*) Responses, COUNT(Rating) Ratings, COUNT(CASE WHEN Rating=1 THEN 1 END) Positive
            FROM dbo.FeedbackResponse r WHERE AccountId={owner} AND AgentId={id} AND CreatedUtc>{cutoff}
              AND (ConversationId IS NULL OR EXISTS (SELECT 1 FROM dbo.Conversation c
                WHERE c.Id=r.ConversationId AND c.AccountId=r.AccountId AND c.AgentId=r.AgentId AND c.DeletedUtc IS NULL))
            """).SingleAsync(ct);
        Comments = await db.Database.SqlQuery<Comment>($"""
            SELECT TOP(50) r.Id,r.CreatedUtc,r.Surface,r.Rating,m.ProtectedText
            FROM dbo.FeedbackResponse r JOIN dbo.FeedbackComment m ON r.Id=m.ResponseId
            WHERE r.AccountId={owner} AND r.AgentId={id} AND r.CreatedUtc>{cutoff} AND r.Rating IS NOT NULL
              AND (r.ConversationId IS NULL OR EXISTS (SELECT 1 FROM dbo.Conversation c
                WHERE c.Id=r.ConversationId AND c.AccountId=r.AccountId AND c.AgentId=r.AgentId AND c.DeletedUtc IS NULL))
            ORDER BY r.CreatedUtc DESC,r.Id
            """).ToListAsync(ct);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(Guid id, string operation, CancellationToken ct)
    {
        if (await OwnerAsync(id, ct) is not Guid owner) return NotFound();
        if (operation is not ("enable" or "disable") || operation == "enable" && !Collect) return BadRequest();
        var enabled = operation == "enable";
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            IF EXISTS (SELECT 1 FROM dbo.Agent WITH (UPDLOCK) WHERE Id={id} AND AccountId={owner} AND DeletedUtc IS NULL)
            BEGIN
                UPDATE dbo.FeedbackSetting SET Enabled={enabled} WHERE AccountId={owner} AND AgentId={id};
                IF @@ROWCOUNT=0 INSERT dbo.FeedbackSetting(AccountId,AgentId,Enabled) VALUES({owner},{id},{enabled});
            END
            """, ct);
        await tx.CommitAsync(ct);
        return RedirectToPage(new { id });
    }
}
