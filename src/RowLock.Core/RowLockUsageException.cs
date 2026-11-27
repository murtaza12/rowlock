namespace RowLock.Core;

/// <summary>
/// A problem the user can fix (bad flag, missing folder, ambiguous context).
/// The message says what to do next. The CLI maps it to exit code 2.
/// </summary>
public sealed class RowLockUsageException(string message) : Exception(message);
