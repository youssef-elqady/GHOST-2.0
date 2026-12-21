namespace GHOST.SqlServer.Tests;

/// <summary>
/// Skipped unless GHOST_SCRATCH_TEST_CONNECTION_STRING is set, like <see cref="ScratchFactAttribute"/>, but one case per
/// data row: every row gets its own scratch setup, which matters because the schema allows one open shift at a time.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class ScratchTheoryAttribute : TheoryAttribute
{
    public ScratchTheoryAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ScratchDb.EnvironmentVariableName)))
            Skip = $"Set {ScratchDb.EnvironmentVariableName} (GHOST_SCRATCH_* database) to run.";
    }
}
