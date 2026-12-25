using System.ComponentModel;

namespace AgenticLab.Cli.Contracts;

public enum RiskLevel
{
    Low,
    Medium,
    High
}

public sealed record PlanStep(
    [property: Description("Step order starting from 1")] int Order,
    [property: Description("Exact technical action to perform")] string Action,
    [property: Description("Exact relative file path from <repository_ast_outline>")] string TargetFile,
    [property: Description("Engineering reason for this change")] string Reason
);

public sealed record ExecutionPlan(
    string Summary,
    RiskLevel Risk,
    List<PlanStep> Steps
);
