namespace Blabbo.Core.Runtime;

public interface IAgentSignals
{
    void ReportExpanded(Guid agent, string resource, long value, long capacity, int warning) =>
        Report(agent, resource, value, capacity, warning);

    void Report(Guid agent, string resource, long value, long capacity, int warning);
}
