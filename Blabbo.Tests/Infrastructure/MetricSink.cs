using Blabbo.Core.Runtime;

namespace Blabbo.Tests.Infrastructure;

internal sealed class MetricSink : ITurnMetrics
{
    public readonly System.Collections.Concurrent.ConcurrentQueue<TurnMeasurement> Rows = new();
    public bool Collect(Guid rootId) => true;
    public void Submit(TurnMeasurement measurement) => Rows.Enqueue(measurement);
}
