using Microsoft.AspNetCore.Routing;
using Agents = Blabbo.Web.Pages.Agents;

namespace Blabbo.Web.Help;

// Built in the console layout, after the page handler has authorized the resource.
// Never use a caller-supplied ID, the raw request URL or a model-generated URL.
public sealed record HelpDestination(string Key, string Label, string? Href, string Terms);

public static class BlabboSitemap
{
    public static Guid? CurrentAgent(object? model) => model switch
    {
        Agents.EditModel page => page.AgentId,
        Agents.ToolsModel page => page.AgentId,
        Agents.EmbedModel page => page.AgentId,
        Agents.TranscriptsModel page => page.AgentId,
        Agents.PreviewModel page => page.AgentId,
        _ => null
    };

    public static List<HelpDestination> Build(LinkGenerator links, bool signedIn, bool security,
        bool knowledge, bool documents, Guid? currentAgent, bool canPublish)
    {
        var routes = new List<HelpDestination>();
        string Path(string page, object? values = null) =>
            links.GetPathByPage(page, values: values) ?? throw new InvalidOperationException($"Missing Help page {page}");

        void Add(string key, string label, string terms, string path, bool requiresLogin = true)
        {
            if (requiresLogin && !signedIn)
            {
                label = "Sign in · " + label;
                path = Path("/Account/Login", new { returnUrl = path });
            }
            routes.Add(new(key, label, path, terms));
        }

        var id = signedIn ? currentAgent : null;
        var dashboard = Path("/Index");
        void Agent(string key, string label, string terms, string? page = null)
        {
            var target = id == null ? dashboard + "#choose-" + key
                : page == null ? Path("/Agents/Edit", new { id }) + "#" + key : Path(page, new { id });
            Add("agent." + key, id == null ? "Choose agent · " + label : label, terms, target);
        }

        Agent("model", "Model", "model|models|haiku|sonnet|opus|tokens|model picker|model selection|temperature|token limit|default family|change models");
        Agent("instructions", "Instructions", "system prompt|instructions|prompt|personality");
        Agent("appearance", "Appearance", "appearance|color|colors|colour|branding|launcher|chat bubble|theme|icon|welcome message|position|title");
        Agent("embed-security", "Embed and limits", "allowed origins|allowed origin|origin|origins|rate limit|rate limits|limits|per hour|requests per day|allowed sites|domains|allowed domain");
        Agent("session-ids", "Session IDs", "session id|session ids|visitor identity");
        Agent("web-search", "Web search", "web search|search the web|internet search");
        Agent("attachments", "Attachments", "attachments|attachment|chat uploads|visitor uploads");
        Agent("skills", "Agent skills", "assign skills|assign a skill|agent skills|assign skill");
        Agent("tools", "Agent tools", "tools|assign a tool|tool approval", "/Agents/Tools");
        Agent("general", "General", "rename|agent name|general|description");
        Agent("embed", "Embed code", "embed|snippet|install widget|embed code", "/Agents/Embed");
        Agent("preview", "Preview", "preview|test my agent|test an agent", "/Agents/Preview");
        Agent("transcripts", "Conversations", "diagnostics|trace|transcript|transcripts|conversations|chat history", "/Agents/Transcripts");
        if (id != null && canPublish)
            Agent("publish-box", "Review and publish", "publish|republish|discard|publish draft");
        Add("agents", "Agents", "dashboard|agents|enable|disable|duplicate|delete agent", dashboard);
        if (id == null || !canPublish)
            Add("draft", id == null ? "Choose an agent to review" : "Agent editor", "publish|republish|draft",
                id == null ? dashboard : Path("/Agents/Edit", new { id }));
        Add("new", "New agent", "create an agent|new agent|create agent|build an agent", Path("/Agents/Edit"));

        if (!signedIn || knowledge)
        {
            Agent("knowledge", "Agent knowledge", "knowledge|assign a library|attach a library|visitor approval|approve|approval|approve for visitors|require sources|visitor access|draft approval|add knowledge|allow visitors to use");
            var library = Path("/Knowledge/Index");
            Add("libraries", "Knowledge libraries", "libraries|library|knowledge base|knowledge sources|add a source|new source|knowledge source|add a knowledge source|sources|indexing|sync|retry|replace", library);
            string AddSource(string type) => id == null ? library + "#help-" + type
                : Path("/Agents/Edit", new { id }) + "#add-knowledge";
            Add("website", "Website source", "crawl|website source|add a website|public website|website url|website documentation", AddSource("website"));
            Add("visibility", "Withdraw visitor access everywhere", "withdraw visitor access everywhere|withdraw across agents", library + "#help-visibility");
            if (!signedIn || documents)
            {
                Add("upload", "Upload a document", "upload|upload a document|upload a file|upload documents|add a document|pdf|word document", AddSource("upload"));
                Add("link", "Document link", "document link|azure blob|public document|document url", AddSource("link"));
                Add("paste", "Paste text", "paste|pasted text|paste text", AddSource("paste"));
            }
            else routes.Add(new("documents", "Document imports are unavailable", null, "upload|document link|paste|pdf"));
        }
        else routes.Add(new("knowledge", "Knowledge is unavailable for this account", null, "knowledge|libraries|upload|sources|library"));

        Add("skills.edit", "Choose a skill", "edit a skill|edit skill|update a skill", Path("/Skills/Index") + "#edit-skills");
        Add("connections.edit", "Choose a connection", "edit a connection|edit connection|update a connection", Path("/Connections/Index") + "#edit-connections");
        Add("http.edit", "Choose an HTTP tool", "edit an http tool|edit http tool", Path("/HttpTools/Index") + "#edit-http");
        Add("hosted.edit", "Choose an integration", "edit an integration|edit a hosted integration|rotate integration key", Path("/HostedIntegrations/Index") + "#edit-hosted");
        Add("personal-keys", "Personal API keys", "personal api key|management key|blabbo api key|revoke a key", Path("/Settings/ApiKeys"));
        Add("settings", "Settings · Anthropic API key", "api key|anthropic key|account settings|credentials|anthropic api|settings", Path("/Settings/Index"));
        Add("skills", "Skills", "skills|skill|upload a skill", Path("/Skills/Index"));
        Add("connections", "Connections", "connection|connections|mcp|mcp server", Path("/Connections/Index"));
        Add("connection.new", "New connection", "new connection|add a connection|connect an mcp server", Path("/Connections/Edit"));
        Add("http", "HTTP tools", "http tools|http tool|rest endpoint", Path("/HttpTools/Index"));
        Add("http.new", "New HTTP tool", "create an http tool|new http tool", Path("/HttpTools/Edit"));
        Add("hosted", "Hosted integrations", "hosted|hosted integration|integration key|hosted api", Path("/HostedIntegrations/Index"));
        Add("hosted.new", "New hosted integration", "new hosted integration|create a hosted integration", Path("/HostedIntegrations/Edit"));
        if (signedIn && security)
            Add("security", "Account security", "password|security|sign in|google|login", Path("/Account/Security"));
        if (!signedIn)
        {
            Add("login", "Sign in", "sign in|log in|login|google", Path("/Account/Login"), false);
            Add("register", "Create account", "sign up|register|create an account", Path("/Account/Email"), false);
            Add("recover", "Reset password", "password|forgot password", Path("/Account/Email", new { mode = "reset" }), false);
        }
        Add("welcome", "Welcome", "welcome|home page", Path("/Welcome"), false);
        Add("privacy", "Privacy", "privacy|retention", Path("/Privacy"), false);
        Add("terms", "Terms", "terms|terms of service", Path("/Terms"), false);
        Add("manual", "User manual", "manual|user guide", "/help/user-manual.md", false);
        return routes;
    }
}
