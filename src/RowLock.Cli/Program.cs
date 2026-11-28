using RowLock.Cli.Status;
using RowLock.Core;
using Spectre.Console.Cli;

namespace RowLock.Cli;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        var app = new CommandApp();
        app.Configure(c =>
        {
            c.SetApplicationName("rowlock");
            c.PropagateExceptions();
            c.UseStrictParsing(); // A mistyped flag must fail, not be ignored.
            c.AddCommand<StatusCommand>("status")
                .WithExample("status")
                .WithExample("status", "--env", "dev=sqlserver:ROWLOCK_DEV", "--env", "prod=postgres:ROWLOCK_PROD")
                .WithExample("status", "--format", "json")
                .WithExample("status", "--fail-on", "not-in-code,gap");
            c.AddCommand<PrCheck.PrCheckCommand>("pr-check")
                .WithExample("pr-check", "--base", "origin/main")
                .WithExample("pr-check", "--base", "origin/main", "--format", "markdown", "--fail-on", "outdated,snapshot");
        });

        try
        {
            return await app.RunAsync(args).ConfigureAwait(false);
        }
        catch (RowLockUsageException ex)
        {
            await Console.Error.WriteLineAsync($"rowlock: {ex.Message}").ConfigureAwait(false);
            return ExitCodes.UsageError;
        }
        catch (CommandAppException ex)
        {
            await Console.Error.WriteLineAsync($"rowlock: {ex.Message} Run 'rowlock status --help' for usage.").ConfigureAwait(false);
            return ExitCodes.UsageError;
        }
    }
}
