using System.ComponentModel;
using System.Security;

namespace BingLan.Core.TopBar;

/// <summary>
/// Result of probing whether a fully-qualified local search candidate still exists on disk.
/// </summary>
public enum LocalPathExistence
{
    Exists,
    Missing,
    Unknown
}

/// <summary>
/// Existence filtering rules for supplemental local search candidates (Windows Search index and
/// Everything) so stale entries for deleted local files do not surface in search results.
/// </summary>
public static class SupplementalSearchRules
{
    /// <summary>
    /// Probes a fully-qualified local path with a single metadata lookup that covers both files
    /// and directories. Only definitive not-found errors return <see cref="LocalPathExistence.Missing"/>;
    /// permission, I/O, aborted-operation, or path-format errors return <see cref="LocalPathExistence.Unknown"/>
    /// so unreadable candidates are not mistakenly dropped.
    /// </summary>
    public static LocalPathExistence ProbeLocalPath(string path)
    {
        try
        {
            _ = File.GetAttributes(path);
            return LocalPathExistence.Exists;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return LocalPathExistence.Missing;
        }
        catch (Exception ex) when (IsRecoverableProbeException(ex))
        {
            return LocalPathExistence.Unknown;
        }
    }

    /// <summary>
    /// Filters out fully-qualified local paths confirmed missing on disk while preserving
    /// input order. Blank paths, non-fully-qualified identifiers (such as shell app IDs),
    /// remote paths, and paths whose existence cannot be determined are kept.
    /// </summary>
    public static List<T> KeepExisting<T>(
        IReadOnlyList<T> items,
        Func<T, string?> pathOf,
        Func<string, bool> isRemote,
        Func<string, LocalPathExistence> probe,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(pathOf);
        ArgumentNullException.ThrowIfNull(isRemote);
        ArgumentNullException.ThrowIfNull(probe);

        cancellationToken.ThrowIfCancellationRequested();
        var kept = new List<T>(items.Count);
        foreach (var item in items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = pathOf(item);
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            {
                kept.Add(item);
                continue;
            }

            if (TryCheckRemote(path, isRemote, cancellationToken))
            {
                kept.Add(item);
                continue;
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (TryProbe(path, probe, cancellationToken) != LocalPathExistence.Missing)
            {
                kept.Add(item);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        return kept;
    }

    /// <summary>
    /// Runs <see cref="KeepExisting{T}"/> off the caller's thread and propagates
    /// <see cref="OperationCanceledException"/> immediately when <paramref name="cancellationToken"/>
    /// is canceled so superseded searches do not stall newer results.
    /// </summary>
    public static async Task<IReadOnlyList<T>> KeepExistingAsync<T>(
        IReadOnlyList<T> items,
        Func<T, string?> pathOf,
        Func<string, bool> isRemote,
        Func<string, LocalPathExistence> probe,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(pathOf);
        ArgumentNullException.ThrowIfNull(isRemote);
        ArgumentNullException.ThrowIfNull(probe);

        cancellationToken.ThrowIfCancellationRequested();
        if (items.Count == 0)
        {
            return items;
        }

        var work = Task.Run(() => KeepExisting(items, pathOf, isRemote, probe, cancellationToken), cancellationToken);
        _ = work.ContinueWith(
            static completed => _ = completed.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        return await work.WaitAsync(cancellationToken);
    }

    private static bool TryCheckRemote(
        string path,
        Func<string, bool> isRemote,
        CancellationToken cancellationToken)
    {
        try
        {
            return isRemote(path);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (IsRecoverableProbeException(ex))
        {
            return true;
        }
    }

    private static LocalPathExistence TryProbe(
        string path,
        Func<string, LocalPathExistence> probe,
        CancellationToken cancellationToken)
    {
        try
        {
            return probe(path);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (IsRecoverableProbeException(ex))
        {
            return LocalPathExistence.Unknown;
        }
    }

    // .NET surfaces Windows ERROR_OPERATION_ABORTED from file metadata lookups as
    // OperationCanceledException; callers with a search CancellationToken must rethrow when
    // cancellationToken.IsCancellationRequested before falling back to this check.
    private static bool IsRecoverableProbeException(Exception ex) =>
        ex is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or NotSupportedException
            or SecurityException
            or Win32Exception
            or OperationCanceledException;
}
