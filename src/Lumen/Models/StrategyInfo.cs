namespace Lumen.Models;

public sealed class StrategyInfo
{
    public required string Id { get; init; }
    public required string DisplayName { get; init; }
    public required string Description { get; init; }
    public required string FilePath { get; init; }
}
