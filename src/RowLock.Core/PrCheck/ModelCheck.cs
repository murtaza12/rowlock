namespace RowLock.Core.PrCheck;

public enum ModelCheckStatus
{
    NoPendingChanges,
    PendingChanges,
    Skipped,
}

/// <param name="Note">Why the check was skipped (Skipped only).</param>
public sealed record ModelCheckResult(ModelCheckStatus Status, string? Note = null)
{
    // Exact sentences printed by `dotnet ef migrations has-pending-model-changes` (EF Core 8–10).
    private const string PendingSentence = "Changes have been made to the model since the last migration";
    private const string CleanSentence = "No changes have been made to the model since the last migration";

    /// <summary>
    /// Interprets the tool's result. Exit code 1 means pending changes OR a failure (e.g. build failed), so a
    /// finding is reported only when the output also contains the pending-changes sentence. Anything
    /// unrecognised is Skipped: a missed finding is better than a wrong one.
    /// </summary>
    public static ModelCheckResult FromDotnetEf(int exitCode, string output)
    {
        if (exitCode == 0 && output.Contains(CleanSentence, StringComparison.Ordinal))
        {
            return new(ModelCheckStatus.NoPendingChanges);
        }

        if (exitCode == 1 && output.Contains(PendingSentence, StringComparison.Ordinal))
        {
            return new(ModelCheckStatus.PendingChanges);
        }

        if (output.Contains("Could not execute because the specified command or file was not found", StringComparison.Ordinal))
        {
            return Skip("dotnet-ef isn't installed. Install it with dotnet tool install --global dotnet-ef (or add it to your tool manifest), or drop --check-model.");
        }

        if (output.Contains("dotnet tool restore", StringComparison.Ordinal))
        {
            return Skip("dotnet-ef is in the tool manifest but not restored. Run dotnet tool restore first.");
        }

        if (output.Contains("has-pending-model-changes", StringComparison.Ordinal) && output.Contains("Unrecognized", StringComparison.OrdinalIgnoreCase))
        {
            return Skip("has-pending-model-changes needs EF Core 8 or later (both the package and dotnet-ef).");
        }

        if (output.Contains("Build failed", StringComparison.Ordinal))
        {
            return Skip("The project didn't build, so the model couldn't be compared. Run dotnet build to see the errors.");
        }

        var last = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();
        return Skip($"dotnet ef migrations has-pending-model-changes didn't give a clear answer (exit code {exitCode}{(last is null ? string.Empty : $": {last}")}).");
    }

    private static ModelCheckResult Skip(string note) => new(ModelCheckStatus.Skipped, "Model check skipped: " + note);
}
