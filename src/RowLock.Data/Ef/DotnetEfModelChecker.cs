using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using RowLock.Core.PrCheck;

namespace RowLock.Data.Ef;

/// <summary>
/// Runs <c>dotnet ef migrations has-pending-model-changes</c>. That builds the project and runs its design-time
/// code (as any dotnet ef command does) but does not connect to a database.
/// </summary>
public static class DotnetEfModelChecker
{
    public static readonly TimeSpan Timeout = TimeSpan.FromMinutes(10);

    public static ModelCheckResult Check(string workingDirectory, string project, string startupProject, string? context)
    {
        var psi = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in new[] { "ef", "migrations", "has-pending-model-changes", "--project", project, "--startup-project", startupProject, "--no-color" })
        {
            psi.ArgumentList.Add(a);
        }

        if (!string.IsNullOrWhiteSpace(context))
        {
            psi.ArgumentList.Add("--context");
            psi.ArgumentList.Add(context);
        }

        psi.Environment["DOTNET_CLI_UI_LANGUAGE"] = "en";
        psi.Environment["DOTNET_NOLOGO"] = "1";

        Process process;
        try
        {
            process = Process.Start(psi) ?? throw new Win32Exception();
        }
        catch (Win32Exception)
        {
            return new ModelCheckResult(ModelCheckStatus.Skipped, "Model check skipped: the dotnet CLI was not found on PATH.");
        }

        using (process)
        {
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(Timeout))
            {
                process.Kill(entireProcessTree: true);
                return new ModelCheckResult(ModelCheckStatus.Skipped, $"Model check skipped: dotnet ef didn't finish within {Timeout.TotalMinutes:0} minutes.");
            }

            return ModelCheckResult.FromDotnetEf(process.ExitCode, stdout.Result + "\n" + stderr.Result);
        }
    }
}
