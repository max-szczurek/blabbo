using System.Text.Json.Nodes;
using Blabbo.Core.Runtime;

namespace Blabbo.Core.Knowledge;

public sealed partial class KnowledgeResponseService
{
    // A citation belongs to its text block, never to adjacent prose. Only show a
    // contiguous prefix of closed, cited blocks. Once a gap occurs, wait for final
    // validation rather than showing later instructions without their context.
    private sealed class CitedSections(IReadOnlyList<KnowledgeHit> passages)
    {
        private const int MaxChecks = 12;
        private int nextIndex, checks, sent;
        private bool open, buffered, pendingCitedText, thinking;

        public (string Text, int SourceCount)? Next(JsonObject chunk, StreamingContentAccumulator acc)
        {
            if (buffered || checks >= MaxChecks) return null;
            var index = chunk["index"]?.GetValue<int>();
            switch (chunk["type"]?.GetValue<string>())
            {
                case "message_start" when nextIndex == 0 && !open:
                case "ping":
                    return null;
                // Claude can precede the first text with a private thinking
                // block. Consume its framing only. Format selects text only.
                case "content_block_start" when !open && index == 0 && nextIndex == 0 &&
                    (acc.BlockAt(0)?["type"]?.ToString() is "thinking" or "redacted_thinking"):
                    open = thinking = true;
                    return null;
                case "content_block_delta" when thinking && index == 0 &&
                    (chunk["delta"]?["type"]?.ToString() is "thinking_delta" or "signature_delta"):
                    return null;
                case "content_block_stop" when thinking && index == 0:
                    open = thinking = false;
                    nextIndex++;
                    return null;
                case "content_block_start" when !open && index == nextIndex &&
                    acc.BlockAt(nextIndex) is { } started && started["type"]?.ToString() == "text":
                    open = true;
                    return null;
                case "content_block_delta" when open && !thinking && index == nextIndex &&
                    chunk["delta"] is JsonObject delta && (delta["type"]?.ToString() == "text_delta" ||
                        delta["type"]?.ToString() == "citations_delta" && delta["citation"] is JsonObject):
                    return null;
                case "content_block_stop" when open && index == nextIndex:
                    open = false;
                    break;
                default:
                    buffered = true;
                    return null;
            }

            var block = acc.BlockAt(nextIndex++)!;
            var raw = block["text"]?.GetValue<string>() ?? "";
            var text = raw.Trim();
            if (text.Length == 0) return null;
            const string endings = ".!?。！？";
            // The provider can split list markers and terminal punctuation
            // into separate uncited blocks. Never release a marker on its own.
            if (block["citations"] is null or JsonArray { Count: 0 })
            {
                if (!pendingCitedText && char.IsWhiteSpace(raw[^1]) &&
                    (sent == 0 || raw.Contains('\n')) && IsListMarker(text)) return null;
                if (!pendingCitedText || text.Length != 1 || !endings.Contains(text[0]))
                {
                    buffered = true;
                    return null;
                }
            }
            else if (block["citations"] is not JsonArray citations ||
                citations.Any(c => c is not JsonObject obj || !TryResolveCitation(obj, passages, out _)) ||
                text.Contains('⟦') || text.Contains('⟧'))
            {
                buffered = true;
                return null;
            }

            // Don't publish a fragment in the middle of a sentence. A subsequent
            // cited block can complete it. No timer or extra model request.
            pendingCitedText = !endings.Contains(text[^1]);
            if (pendingCitedText) return null;
            var (_, display, sources, _) = Format(acc.Blocks, passages);
            var section = display[sent..];
            sent = display.Length;
            checks++;
            return (section, sources.Count);
        }

        private static bool IsListMarker(string text) =>
            text is "-" or "*" or "•" ||
            text.Length is >= 2 and <= 4 && text[^1] is '.' or ')' && text[..^1].All(char.IsAsciiDigit);
    }
}
