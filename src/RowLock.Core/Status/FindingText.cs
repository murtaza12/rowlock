namespace RowLock.Core.Status;

/// <summary>
/// Every user-facing sentence of the status comparison, in one place.
/// Must stay word-for-word identical to the website's Environment Compare.
/// </summary>
public static class FindingText
{
    public static string NotInCodeTitle(string env, string id) => $"{env} has {id}";

    public static string NotInCodeBody(string env, string id) =>
        $"{id} is applied to {env} but is not in your code. It came from another branch, a local experiment or a manual hotfix. " +
        "Commit it or remove it before the next deploy.";

    public static string GapTitle(string env, string id) => $"{env} is missing {id}";

    public static string GapBody(string env, string id) =>
        $"{env} has newer migrations applied but not {id}. " +
        "The next update will apply it on top of a schema it wasn't written for.";

    public static string BehindTitle(string env, int count) =>
        $"{env} is {count} {(count == 1 ? "migration" : "migrations")} behind";

    public static string BehindBody(IReadOnlyList<string> pendingIds) =>
        $"Not applied yet: {string.Join(", ", pendingIds)}.";

    public static string InSyncTitle(string env) => $"{env} matches your code";

    public static string UnreachableTitle(string env) => $"{env} is unreachable";

    public static string UnreachableBody(string maskedReason) => maskedReason;

    public static string Summary(int outOfSync, int compared) =>
        outOfSync == 0
            ? $"All {compared} environments match your code"
            : $"{outOfSync} of {compared} environments are out of sync with your code";
}
