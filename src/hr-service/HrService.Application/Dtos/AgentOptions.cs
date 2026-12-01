namespace HrService.Application.Dtos;

public sealed class AgentOptions
{
    public const string SectionName = "Agent";

    public int TokenMinutes { get; init; } = 15;
    public int PendingActionMinutes { get; init; } = 5;
    public int MaxIterations { get; init; } = 8;

    public IReadOnlyList<string> Validate()
    {
        var failures = new List<string>();
        if (TokenMinutes is < 1 or > 60)
            failures.Add("Agent:TokenMinutes must be between 1 and 60.");
        if (PendingActionMinutes is < 1 or > 60)
            failures.Add("Agent:PendingActionMinutes must be between 1 and 60.");
        if (MaxIterations is < 1 or > 20)
            failures.Add("Agent:MaxIterations must be between 1 and 20.");
        return failures;
    }
}
