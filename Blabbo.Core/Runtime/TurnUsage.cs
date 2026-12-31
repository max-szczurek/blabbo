namespace Blabbo.Core.Runtime;

// One provider request per receipt. Stream usage deltas are cumulative within a request.
public sealed record ModelUsageReceipt(int Round, string? Model, int Input, int Output, int Read,
    int Write5m, int Write1h, bool Complete, bool Retried)
{
    // Internal only. Keep the hosted usage event contract unchanged.
    internal bool Busy { get; init; }
    internal string? Stop { get; init; }
}

// Single source for both aggregate accounting and opt-in per-attempt events.
// Providers report cumulative values, so record once when each stream closes.
internal sealed class TurnUsage(Action<ModelUsageReceipt>? report)
{
    private int round;
    internal long Input { get; private set; }
    internal long Output { get; private set; }

    internal void Record(ModelUsageReceipt receipt)
    {
        Input += receipt.Input;
        Output += receipt.Output;
        report?.Invoke(receipt with { Round = ++round });
    }
}
