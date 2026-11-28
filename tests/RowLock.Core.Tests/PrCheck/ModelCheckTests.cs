using RowLock.Core.PrCheck;

namespace RowLock.Core.Tests.PrCheck;

/// <summary>Outputs below were captured from dotnet-ef 10.0.15 against a real EF Core 10 project.</summary>
public class ModelCheckTests
{
    private const string Clean = "Build started...\nBuild succeeded.\nNo changes have been made to the model since the last migration.\n";
    private const string Pending = "Build started...\nBuild succeeded.\nChanges have been made to the model since the last migration. Add a new migration.\n";
    private const string BuildFailed = "Build started...\nBuild failed. Use dotnet build to see the errors.\n";
    private const string NoTool = "Could not execute because the specified command or file was not found.\nPossible reasons for this include:\n  * You misspelled a built-in dotnet command.\n";

    [Fact]
    public void Clean_model()
    {
        Assert.Equal(ModelCheckStatus.NoPendingChanges, ModelCheckResult.FromDotnetEf(0, Clean).Status);
    }

    [Fact]
    public void Pending_changes()
    {
        Assert.Equal(ModelCheckStatus.PendingChanges, ModelCheckResult.FromDotnetEf(1, Pending).Status);
    }

    [Fact]
    public void Build_failure_exits_1_too_but_is_not_a_finding()
    {
        var r = ModelCheckResult.FromDotnetEf(1, BuildFailed);

        Assert.Equal(ModelCheckStatus.Skipped, r.Status);
        Assert.Contains("didn't build", r.Note);
    }

    [Fact]
    public void Missing_dotnet_ef_is_skipped_with_install_hint()
    {
        var r = ModelCheckResult.FromDotnetEf(1, NoTool);

        Assert.Equal(ModelCheckStatus.Skipped, r.Status);
        Assert.Contains("dotnet tool install --global dotnet-ef", r.Note);
    }

    [Fact]
    public void Unrestored_manifest_is_skipped_with_restore_hint()
    {
        var r = ModelCheckResult.FromDotnetEf(1, "Run \"dotnet tool restore\" to make the \"dotnet-ef\" command available.");

        Assert.Contains("Run dotnet tool restore", r.Note);
    }

    [Fact]
    public void Old_ef_without_the_command_is_skipped()
    {
        var r = ModelCheckResult.FromDotnetEf(1, "Unrecognized command or argument 'has-pending-model-changes'");

        Assert.Contains("EF Core 8", r.Note);
    }

    [Theory]
    [InlineData(0, "something unexpected")]
    [InlineData(2, Pending)] // the pending sentence with an unexpected exit code is not trusted
    [InlineData(1, "Changes were detected")] // reworded message in some future version
    public void Anything_unrecognised_is_skipped_never_a_finding(int exitCode, string output)
    {
        var r = ModelCheckResult.FromDotnetEf(exitCode, output);

        Assert.Equal(ModelCheckStatus.Skipped, r.Status);
        Assert.Contains($"exit code {exitCode}", r.Note);
    }

    private static PrCheckReport EmptyReport() => new("origin/main", "b", "h", "m", "AppDbContext", [], [], []);

    [Fact]
    public void Pending_changes_become_a_finding_skips_become_a_note()
    {
        var pending = EmptyReport().WithModelCheck(new ModelCheckResult(ModelCheckStatus.PendingChanges), "src/Orders.Api");
        var f = Assert.Single(pending.Findings);
        Assert.Equal(PrCheckKind.PendingModelChanges, f.Kind);
        Assert.Equal("The AppDbContext model has changes that no migration covers", f.Title);
        Assert.Equal("src/Orders.Api", f.File);
        Assert.Empty(pending.Notes);

        var skipped = EmptyReport().WithModelCheck(ModelCheckResult.FromDotnetEf(1, BuildFailed), "src/Orders.Api");
        Assert.Empty(skipped.Findings);
        Assert.StartsWith("Model check skipped:", Assert.Single(skipped.Notes));
        Assert.Equal("No migration conflicts found", skipped.Summary);

        var clean = EmptyReport().WithModelCheck(new ModelCheckResult(ModelCheckStatus.NoPendingChanges), "src/Orders.Api");
        Assert.Empty(clean.Findings);
        Assert.Empty(clean.Notes);
    }
}
