namespace AgentService.Application;

public sealed class AgentHostOptions
{
    public const string SectionName = "Agent";

    public int MaxIterations { get; init; } = 4;

    public float Temperature { get; init; } = 0f;
}

public static class AgentHttpClients
{
    public const string Hr = "AgentHr";
    public const string Leave = "AgentLeave";
}
