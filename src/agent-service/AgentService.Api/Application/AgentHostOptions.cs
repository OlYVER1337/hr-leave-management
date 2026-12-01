namespace AgentService.Application;

public sealed class AgentHostOptions
{
    public const string SectionName = "Agent";

    public int MaxIterations { get; init; } = 8;
}

public static class AgentHttpClients
{
    public const string Hr = "AgentHr";
    public const string Leave = "AgentLeave";
}
