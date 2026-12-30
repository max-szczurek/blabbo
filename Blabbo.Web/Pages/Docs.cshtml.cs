using Blabbo.Web.Services;
using Markdig;
using Markdig.Extensions.AutoIdentifiers;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Blabbo.Web.Pages;

public sealed class DocsModel : PageModel
{
    public sealed record Guide(string Slug, string File, string Title, string Description)
    {
        public string Path => Slug == "" ? "/docs" : "/docs/" + Slug;
        // Cache only static documentation. Help session and navigation remain per request.
        public Lazy<string> Html { get; } = new(() => Render(File));
    }

    public static readonly IReadOnlyList<Guide> Guides =
    [
        new("", "user-manual.md", "User manual", "Set up your account, build a draft and publish your first Blabbo agent."),
        new("hosted", "hosted-integrations.md", "Hosted integrations", "Stream replies through your backend, set history ownership and share page context."),
        new("api", "management.md", "Management API", "Manage agents, knowledge and integrations through the Blabbo REST API."),
        new("mcp", "management-mcp.md", "Management MCP", "Connect a trusted MCP client to manage your Blabbo workspace."),
        new("self-hosting", "operations.md", "Self-hosting", "Run Blabbo locally and configure SQL, Key Vault, identity and deployment.")
    ];

    public Guide Current { get; private set; } = Guides[0];

    public IActionResult OnGet(string? guide)
    {
        var match = Guides.FirstOrDefault(g => g.Slug == (guide ?? ""));
        if (match == null) return NotFound();
        Current = match;
        return Page();
    }

    private static string Render(string file)
    {
        // Only process these embedded repository documents, never workspace uploads.
        using var stream = file == "user-manual.md" ? HelpManualWorker.OpenManual()
            : typeof(DocsModel).Assembly.GetManifestResourceStream("Blabbo.Guides." + file)!;
        using var reader = new StreamReader(stream);
        var pipeline = new MarkdownPipelineBuilder().UsePipeTables()
            .UseAutoIdentifiers(AutoIdentifierOptions.GitHub).DisableHtml().Build();
        var document = Markdown.Parse(reader.ReadToEnd(), pipeline);
        foreach (var link in document.Descendants<LinkInline>())
        {
            if (link.Url is not { } url || url.StartsWith('#')) continue;
            const string repo = "https://github.com/max-szczurek/blabbo/blob/main/";
            if (url.StartsWith(repo + "docs/", StringComparison.Ordinal)) url = url[(repo.Length + 5)..];
            if (Uri.TryCreate(url, UriKind.Absolute, out var absolute))
            {
                if (absolute.Scheme != "https") link.Url = null;
                continue;
            }
            var path = url.Split('#')[0];
            var target = Guides.FirstOrDefault(g => g.File == path);
            link.Url = target != null ? target.Path + url[path.Length..] :
                url == "../README.md" ? "/welcome" : new Uri(new Uri(repo + "docs/"), url).AbsoluteUri;
        }
        return document.ToHtml(pipeline);
    }
}
