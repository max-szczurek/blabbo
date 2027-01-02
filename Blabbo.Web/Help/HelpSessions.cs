using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Caching.Memory;

namespace Blabbo.Web.Help;

// The tab reference alone never authenticates a visitor. A restart simply starts new chats.
public sealed class HelpSessions(IConfiguration config) : IDisposable
{
    const string Cookie = "__Host-Blabbo.Help";
    readonly MemoryCache records = new(new MemoryCacheOptions { SizeLimit = 8192 });
    static CookieOptions Options => new() { HttpOnly = true, Secure = true, SameSite = SameSiteMode.Lax, Path = "/" };

    public sealed class Entry(Guid agent, string viewer, string token)
    {
        public Guid Agent { get; } = agent;
        public string Viewer { get; } = viewer;
        public string Token { get; } = token;
        public string? ConversationId { get; set; }
        public volatile AccountHelp.History? PrivateChat;
        internal volatile HelpArchive.Cursor? Archive;
        internal DraftProposal? Pending;
        internal HelpPlans.Revision? Revision;
        internal HelpPlans.Finding? Finding;
        internal HelpPlans.TestReview? Test;
    }

    public static Task Rotate(HttpContext context)
    {
        context.Response.Cookies.Delete(Cookie, Options);
        return Task.CompletedTask;
    }

    public static string? Viewer(HttpContext context, bool issue = false)
    {
        var id = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (context.User.Identity?.IsAuthenticated == true && string.IsNullOrEmpty(id)) return null;
        var nonce = context.Request.Cookies[Cookie];
        if (nonce?.Length != 64)
        {
            if (!issue) return null;
            nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            context.Response.Cookies.Append(Cookie, nonce, Options);
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(nonce + ":" + id)));
    }

    public bool Allowed(HttpContext context, Guid agent, string viewer) =>
        config.GetValue<bool>("Blabbo:Help:Enabled") &&
        Guid.TryParse(config["Blabbo:Help:AgentId"], out var configured) && configured == agent &&
        context.Request.Headers["Sec-Fetch-Site"] == "same-origin" && Viewer(context) == viewer;

    public string Add(Entry entry)
    {
        var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        records.Set(key, entry, new MemoryCacheEntryOptions { Size = 1, SlidingExpiration = TimeSpan.FromMinutes(30) });
        return key;
    }

    public Entry? Resolve(HttpContext context, string? key) =>
        key?.Length == 64 && records.TryGetValue<Entry>(key, out var entry) && entry != null &&
        Allowed(context, entry.Agent, entry.Viewer) ? entry : null;

    public void Dispose() => records.Dispose();
}
