namespace Blabbo.Core.Runtime;

public interface IAgentSignals
{
    void Report(Guid agent, string resource, long value, long capacity, int warning);
}
