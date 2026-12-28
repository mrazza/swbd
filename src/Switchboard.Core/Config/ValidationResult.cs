namespace Switchboard.Core.Config;

/// <summary>
/// Outcome of validating a <see cref="SwitchboardConfig"/> instance.
/// </summary>
public sealed record ValidationResult(
    bool IsValid,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Warnings);
