namespace AgentService.Application;

public sealed class AgentHostOptions
{
    public const string SectionName = "Agent";

    public const int DefaultMaxIterations = 8;
    public const int DefaultMaxToolCalls = 8;
    public const int MaximumOrchestrationLimit = 8;

    public int MaxIterations { get; init; } = DefaultMaxIterations;

    public int MaxToolCalls { get; init; } = DefaultMaxToolCalls;

    public int EffectiveMaxIterations => Math.Clamp(MaxIterations, 1, MaximumOrchestrationLimit);

    public int EffectiveMaxToolCalls => Math.Clamp(MaxToolCalls, 1, MaximumOrchestrationLimit);

    public float Temperature { get; init; } = 0f;
}

public static class AgentHttpClients
{
    public const string Hr = "AgentHr";
    public const string Leave = "AgentLeave";
}
