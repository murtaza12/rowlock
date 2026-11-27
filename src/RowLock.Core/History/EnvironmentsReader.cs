using RowLock.Core.Status;

namespace RowLock.Core.History;

/// <summary>
/// Reads every environment in parallel, each with its own timeout.
/// One slow or failing environment never stops the others.
/// </summary>
public sealed class EnvironmentsReader(IEnumerable<IHistoryReader> readers, TimeSpan? timeout = null)
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(15);

    private readonly Dictionary<DatabaseProvider, IHistoryReader> _readers = readers.ToDictionary(r => r.Provider);
    private readonly TimeSpan _timeout = timeout ?? DefaultTimeout;

    /// <returns>Histories in the same order as <paramref name="targets"/>.</returns>
    public async Task<IReadOnlyList<EnvironmentHistory>> ReadAllAsync(IReadOnlyList<EnvironmentTarget> targets, CancellationToken cancellationToken = default)
    {
        var results = await Task.WhenAll(targets.Select(t => ReadOneAsync(t, cancellationToken))).ConfigureAwait(false);
        return results;
    }

    private async Task<EnvironmentHistory> ReadOneAsync(EnvironmentTarget target, CancellationToken outer)
    {
        if (!_readers.TryGetValue(target.Provider, out var reader))
        {
            return EnvironmentHistory.Unreachable(target.Name, $"No reader for provider {target.Provider}.");
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(outer);
        cts.CancelAfter(_timeout);

        try
        {
            // WaitAsync is the hard stop in case a driver ignores the token during login.
            return await reader.ReadAsync(target, cts.Token).WaitAsync(cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!outer.IsCancellationRequested)
        {
            return EnvironmentHistory.Unreachable(target.Name, TimeoutReason(_timeout));
        }
#pragma warning disable CA1031 // A reader bug must not take down the other environments.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            // Type name only: exception messages from unknown code could echo the connection string.
            return EnvironmentHistory.Unreachable(target.Name, $"Unexpected error ({ex.GetType().Name}). Run again; if it persists, report it.");
        }
    }

    public static string TimeoutReason(TimeSpan timeout) => $"Timed out after {timeout.TotalSeconds:0} s.";
}
