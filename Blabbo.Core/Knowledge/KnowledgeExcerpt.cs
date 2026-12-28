using System.Text.RegularExpressions;

namespace Blabbo.Core.Knowledge;

internal static partial class KnowledgeExcerpt
{
    private const int MaxLength = 1600;

    private static readonly HashSet<string> CommonTerms = new(StringComparer.OrdinalIgnoreCase)
    {
        "about", "after", "agent", "also", "and", "are", "blabbo", "can", "could", "does", "for", "from",
        "have", "how", "into", "know", "manual", "need", "only", "should", "tell", "that", "the", "their",
        "them", "then", "this", "through", "want", "what", "when", "where", "which", "who", "why", "will",
        "with", "without", "would", "you", "your"
    };

    // Managed retrieval may return fewer passages than requested. Overfetch before
    // filtering and deduplication without increasing the answer's evidence budget.
    internal const int FetchCount = 20;
    private const int CandidateCount = 10;
    internal const int EvidenceBudget = 18_000;

    // Keep the strongest semantic hits. Use two slots to recover specific instructions
    // outside the cutoff, including abbreviated labels such as "Create PR".
    private static IEnumerable<KnowledgeHit> RankTail(List<KnowledgeHit> hits, string question)
    {
        const int keep = CandidateCount - 2;
        if (hits.Count <= CandidateCount) return hits;
        return hits.Take(keep).Concat(RankByMatch(hits.Skip(keep), question).Take(CandidateCount - keep));
    }

    internal static IEnumerable<KnowledgeHit> RankByMatch(IEnumerable<KnowledgeHit> hits, string question)
    {
        var words = Tokens().Matches(question).Select(m => m.Value)
            .Where(word => !CommonTerms.Contains(word)).ToArray();
        var terms = words.Select(Normalize).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var labels = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i + 2 < words.Length; i++)
            labels.Add(words[i].ToLowerInvariant() + " " + char.ToUpperInvariant(words[i + 1][0]) + char.ToUpperInvariant(words[i + 2][0]));

        int Score(KnowledgeHit hit)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var label = false;
            string? previous = null;
            foreach (Match token in EvidenceWords().Matches(hit.Text))
            {
                var word = token.Value;
                if (word.Length == 2 && previous != null && labels.Contains(previous + " " + word)) label = true;
                previous = word.ToLowerInvariant();
                var term = Normalize(word);
                if (terms.Contains(term)) seen.Add(term);
            }
            // A matching action plus an uppercase initialism is stronger than
            // scattered mentions. Repetition gives no bonus. Ties retain rank.
            return seen.Count + (label ? terms.Count : 0);
        }

        return hits.OrderByDescending(Score);
    }

    [GeneratedRegex(@"[\p{L}\p{N}]+", RegexOptions.CultureInvariant)]
    private static partial Regex EvidenceWords();

    // Rotate through libraries. Never combine two source identities.
    internal static List<KnowledgeHit> SelectEvidence(List<IReadOnlyList<KnowledgeHit>> libraries, string query)
    {
        var candidates = new List<KnowledgeHit>();
        for (var rank = 0; rank < FetchCount; rank++)
        {
            foreach (var library in libraries)
            {
                if (rank >= library.Count) continue;
                var hit = library[rank];
                if (string.IsNullOrWhiteSpace(hit.Text)) continue;
                if (candidates.Any(x => x.SourceId == hit.SourceId && x.SourceUrl == hit.SourceUrl &&
                    x.DocumentId == hit.DocumentId && x.Read == hit.Read &&
                    x.Text.Contains(hit.Text, StringComparison.Ordinal))) continue;
                candidates.Add(hit);
            }
        }
        candidates = RankTail(candidates, query).ToList();

        // Redistribute unused space from short hits before trimming. Never chop the last
        // passage down to the handful of characters left by a greedy prefix selection.
        var remaining = EvidenceBudget;
        var lengths = new int[candidates.Count];
        var count = candidates.Count;
        foreach (var i in Enumerable.Range(0, count).OrderBy(i => candidates[i].Text.Length))
        {
            lengths[i] = Math.Min(candidates[i].Text.Length, remaining / count);
            remaining -= lengths[i];
            count--;
        }
        var selected = new List<KnowledgeHit>();
        for (var i = 0; i < candidates.Count; i++)
        {
            var hit = candidates[i];
            var text = ForQuery(hit.Text, query, lengths[i]);
            if (text.Length > 0) selected.Add(hit with { Text = text });
        }
        return selected;
    }

    // Keep Bedrock's result order and provenance. Select a bounded excerpt within each result.
    public static string ForQuery(string passage, string question, int limit = MaxLength)
    {
        var step = Math.Max(1, limit / 4);
        if (passage.Length <= limit) return passage;

        var terms = Tokens().Matches(question).Select(match => match.Value)
            .Where(word => !CommonTerms.Contains(word)).Select(Normalize)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (terms.Count == 0) return Slice(passage, 0, limit);
        var matches = Tokens().Matches(passage).Select(match => (match.Index, Term: Normalize(match.Value)))
            .Where(match => terms.Contains(match.Term)).ToArray();
        if (matches.Length == 0) return Slice(passage, 0, limit);

        var bestStart = 0;
        var bestScore = 0;
        var left = 0;
        var right = 0;
        var near = 0;
        var lastStart = passage.Length - limit;
        for (var start = 0; ; start = Math.Min(start + step, lastStart))
        {
            while (left < matches.Length && matches[left].Index < start) left++;
            while (right < matches.Length && matches[right].Index < start + limit) right++;
            while (near < matches.Length && matches[near].Index < start + step) near++;
            var termsInWindow = matches[left..right].Select(m => m.Term).Distinct().Count();
            var termsNearStart = matches[left..near].Select(m => m.Term).Distinct().Count();
            var score = termsInWindow * (terms.Count + 1) + termsNearStart;
            if (score > bestScore) (bestStart, bestScore) = (start, score);
            if (start == lastStart) break;
        }

        return Slice(passage, bestStart, limit);
    }

    private static string Normalize(string term) =>
        term.Length > 3 && term.EndsWith('s') ? term[..^1].ToLowerInvariant() : term.ToLowerInvariant();

    private static string Slice(string text, int start, int limit)
    {
        // Avoid starting or ending halfway through a word when there is a nearby boundary.
        var originalStart = start;
        while (start > 0 && start < Math.Min(originalStart + 80, text.Length) && !char.IsWhiteSpace(text[start - 1]) && !char.IsWhiteSpace(text[start]))
            start++;
        if (start == originalStart + 80 || start == text.Length) start = originalStart;
        if (char.IsLowSurrogate(text[start])) start++;
        var end = Math.Min(start + limit, text.Length);
        var originalEnd = end;
        while (end > Math.Max(start, originalEnd - 80) && end < text.Length && !char.IsWhiteSpace(text[end - 1]) && !char.IsWhiteSpace(text[end]))
            end--;
        if (end == originalEnd - 80 || end == start) end = originalEnd;
        if (end > start && char.IsHighSurrogate(text[end - 1])) end--;
        return text[start..end].Trim();
    }

    [GeneratedRegex(@"[\p{L}\p{N}]{3,}", RegexOptions.CultureInvariant)]
    private static partial Regex Tokens();
}
