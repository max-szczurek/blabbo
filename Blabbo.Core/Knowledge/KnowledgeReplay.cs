using Blabbo.Core.Runtime;

namespace Blabbo.Core.Knowledge;

// Created for a single owner request. No provider blocks or original answers are replayed.
public sealed class KnowledgeReplay(Guid conversationId)
{
    public string? ReviewedModel { get; init; }
    internal Guid ConversationId { get; } = conversationId;
    internal List<Exchange> History { get; } = [];
    public KnowledgeRead[] Reads => History.SelectMany(x => x.Reads ?? []).Distinct().ToArray();
    public TraceReport? Report { get; internal set; }
    public KnowledgeReply? Answer { get; private set; }

    internal void Append(string question, KnowledgeReply answer)
    {
        Answer = answer;
        History.Add(new(question, answer.Sources.Count > 0 ? answer.Text : "",
            answer.Reads?.ToArray() ?? [], answer.Continuation));
    }
}
