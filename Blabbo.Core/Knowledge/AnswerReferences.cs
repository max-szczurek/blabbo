using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.DataProtection;

namespace Blabbo.Core.Knowledge;

// Opaque, short-lived navigation hints only. Neither the token nor its labels grant access.
internal sealed partial class AnswerReferences(IDataProtectionProvider provider, TimeProvider clock)
{
    internal const int MaxTokenLength = 16384;
    internal sealed record State(string[] Labels, KnowledgeRead[] Reads, DateTimeOffset Expires);

    [GeneratedRegex(@"(?i)\b(?:(first|second|third|fourth|fifth|sixth|seventh|eighth|ninth|tenth|last|[0-9]{1,2}(?:st|nd|rd|th))\s+(?:one|item|option|choice|step|point|method|way|alternative|approach)s?\b|(?:option|item|step|point|choice)\s*(?:number\s*)?#?([0-9]{1,2})\b)", RegexOptions.CultureInvariant)]
    private static partial Regex Ordinal();

    internal static int? Position(string question)
    {
        var matches = Ordinal().Matches(question);
        if (matches.Count == 0) return null;
        // A standalone question about the first step of a named task needs no list memory.
        if (Regex.IsMatch(question, @"\bfirst step (?:in|for|to|of)\b", RegexOptions.IgnoreCase)) return null;
        if (matches.Count != 1) return 0;
        var match = matches[0];
        var value = (match.Groups[1].Success ? match.Groups[1] : match.Groups[2]).Value.ToLowerInvariant();
        if (int.TryParse(value.TrimEnd('s','t','n','d','r','h'), out var n)) return n;
        return value switch
        {
            "first" => 1, "second" => 2, "third" => 3, "fourth" => 4, "fifth" => 5,
            "sixth" => 6, "seventh" => 7, "eighth" => 8, "ninth" => 9, "tenth" => 10,
            "last" => -1, _ => 0
        };
    }

    [GeneratedRegex(@"^\s{0,3}(?:([0-9]{1,2})[.)]|([-*•]))\s+(.+)$")]
    private static partial Regex ListItem();

    internal static string[] Labels(string answer)
    {
        var labels = new List<string>();
        bool? numbered = null;
        foreach (var line in answer.Split('\n'))
        {
            var item = ListItem().Match(line.TrimEnd());
            if (!item.Success) continue;
            var number = item.Groups[1];
            numbered ??= number.Success;
            if (labels.Count == 10 || numbered != number.Success ||
                number.Success && int.Parse(number.Value) != labels.Count + 1) return [];
            var text = item.Groups[3].Value.Trim();
            var end = text.StartsWith("**") ? text.IndexOf("**", 2, StringComparison.Ordinal) : -1;
            var label = (end > 2 ? text[2..end] : text.Split([": ", " — ", " – ", ". "], 2, StringSplitOptions.None)[0])
                .Trim('*', ' ', '`', '.', ':');
            if (label.Length is 0 or > 120 || label.Any(char.IsControl) || label.Contains("://") ||
                labels.Contains(label, StringComparer.OrdinalIgnoreCase)) return [];
            labels.Add(label);
        }
        return labels.Count >= 2 ? labels.ToArray() : [];
    }

    private IDataProtector? Scope(KnowledgeTurn turn)
    {
        var thread = turn.Conversation?.Id ?? turn.ThreadId;
        if (thread is null || thread == Guid.Empty || !turn.UseHistory) return null;
        var agent = turn.Agent;
        var host = turn.Hosted;
        return provider.CreateProtector("Blabbo.Knowledge.List.v1", JsonSerializer.Serialize(new
        {
            agent.AccountId, agent.Id, agent.ConcurrencyStamp, thread, managed = turn.Conversation != null,
            mode = host?.HistoryMode, integration = host?.IntegrationId, user = host?.User, workspace = host?.Workspace, updated = host?.UpdatedUtc
        }));
    }

    internal string? Issue(KnowledgeTurn turn, string answer, IReadOnlyList<KnowledgeRead> reads)
    {
        if (reads.Count is 0 or > 30 || Scope(turn) is not { } scope) return null;
        var labels = Labels(answer);
        if (labels.Length == 0) return null;
        var state = new State(labels, reads.ToArray(), clock.GetUtcNow().AddMinutes(30));
        var token = scope.Protect(JsonSerializer.Serialize(state));
        return token.Length <= MaxTokenLength ? token : null;
    }

    internal State? Open(KnowledgeTurn turn, string? token)
    {
        if (token is not { Length: > 0 and <= MaxTokenLength } || Scope(turn) is not { } scope) return null;
        try
        {
            var state = JsonSerializer.Deserialize<State>(scope.Unprotect(token));
            return state is { Labels.Length: >= 2 and <= 10, Reads.Length: > 0 and <= 30 } &&
                state.Expires > clock.GetUtcNow() ? state : null;
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException) { return null; }
    }
}
