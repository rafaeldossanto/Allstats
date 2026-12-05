using Allstats.Core.Collection;
using Allstats.Core.Config;

namespace Allstats.Sources.Ai;

/// <summary>What <see cref="AiDataImporter.EnsureImportedAsync"/> did.</summary>
public enum AiImportOutcome
{
    /// <summary>The import was done before (the marker exists).</summary>
    AlreadyDone,

    /// <summary>Allstats already has its own ledger, so there is nothing to import; the import is now marked as done.</summary>
    OwnLedgerPresent,

    /// <summary>There is no MiniInfos folder (yet). Nothing was marked, so a later run looks again.</summary>
    NothingToImport,

    /// <summary>The files were copied and the import is marked as done.</summary>
    Imported,
}

/// <summary>
/// The one-time import of an installed MiniInfos' token ledgers and subscriptions into Allstats's own AI data folder, so the
/// history is not lost. It <b>copies bytes</b>: it never opens the files as JSON and never writes anything into the
/// MiniInfos folder (the source is opened read-only and shared).
/// </summary>
public sealed class AiDataImporter
{
    /// <summary>The token ledgers the MiniInfos providers keep, by file name.</summary>
    public static IReadOnlyList<string> LedgerFileNames { get; } =
        ["ledger.json", "codex-ledger.json", "gemini-ledger.json", "kimi-ledger.json", "antigravity-ledger.json"];

    /// <summary>The declared subscriptions.</summary>
    public const string SubscriptionsFileName = "subscriptions.json";

    /// <summary>The file that records that the import is done.</summary>
    public const string MarkerFileName = "import.done";

    private const string StagingSuffix = ".importing";

    private readonly AllstatsPaths _paths;
    private readonly int _attempts;
    private readonly TimeSpan _retryDelay;

    /// <summary>Creates the importer with the default retry (5 attempts, 250 ms apart).</summary>
    public AiDataImporter(AllstatsPaths paths)
        : this(paths, 5, TimeSpan.FromMilliseconds(250))
    {
    }

    /// <summary>Creates the importer with an explicit retry policy (tests use no delay).</summary>
    /// <param name="paths">Where the files are.</param>
    /// <param name="attempts">How many times a file that is in use is tried.</param>
    /// <param name="retryDelay">The wait between attempts.</param>
    public AiDataImporter(AllstatsPaths paths, int attempts, TimeSpan retryDelay)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentOutOfRangeException.ThrowIfLessThan(attempts, 1);
        _paths = paths;
        _attempts = attempts;
        _retryDelay = retryDelay;
    }

    /// <summary>Imports once. Safe to call on every collection.</summary>
    /// <exception cref="CollectorException">A file stayed in use or unreadable; nothing was imported and the next run tries again.</exception>
    public async Task<AiImportOutcome> EnsureImportedAsync(CancellationToken cancellationToken)
    {
        string target = _paths.AiDataDir;
        string marker = Path.Combine(target, MarkerFileName);
        if (File.Exists(marker))
        {
            return AiImportOutcome.AlreadyDone;
        }

        if (LedgerFileNames.Any(name => File.Exists(Path.Combine(target, name))))
        {
            MarkDone(target, marker);
            return AiImportOutcome.OwnLedgerPresent;
        }

        string source = _paths.MiniInfosSourceDirectory;
        if (!Directory.Exists(source))
        {
            return AiImportOutcome.NothingToImport;
        }

        if (SamePath(source, target))
        {
            MarkDone(target, marker);
            return AiImportOutcome.OwnLedgerPresent;
        }

        Directory.CreateDirectory(target);
        var staged = new List<(string Temporary, string Final)>();
        try
        {
            foreach (string name in LedgerFileNames.Append(SubscriptionsFileName))
            {
                string finalPath = Path.Combine(target, name);
                if (File.Exists(finalPath))
                {
                    continue; // never overwrite what Allstats already has
                }

                string temporary = finalPath + StagingSuffix;
                if (await CopyWithRetryAsync(Path.Combine(source, name), temporary, cancellationToken).ConfigureAwait(false))
                {
                    staged.Add((temporary, finalPath));
                }
            }

            foreach ((string temporary, string finalPath) in staged)
            {
                File.Move(temporary, finalPath, overwrite: false);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The message is fixed on purpose: an exception message from the file system carries a folder path.
            throw new CollectorException(CollectorErrorKind.ProviderError, "Não foi possível importar o histórico do MiniInfos; tento de novo na próxima coleta.");
        }
        finally
        {
            foreach ((string temporary, _) in staged)
            {
                TryDelete(temporary);
            }
        }

        MarkDone(target, marker);
        return AiImportOutcome.Imported;
    }

    /// <summary>Copies one file; returns <c>false</c> when the source does not exist. Retries while it is in use.</summary>
    private async Task<bool> CopyWithRetryAsync(string source, string temporary, CancellationToken cancellationToken)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                if (!File.Exists(source))
                {
                    return false;
                }

                // Shared read, so a MiniInfos that is running (and holds its ledger) does not block us, and no write access at all.
                await using var from = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                await using var to = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None);
                await from.CopyToAsync(to, cancellationToken).ConfigureAwait(false);
                return true;
            }
            catch (FileNotFoundException)
            {
                TryDelete(temporary);
                return false;
            }
            catch (IOException) when (attempt < _attempts)
            {
                TryDelete(temporary);
                await Task.Delay(_retryDelay, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static void MarkDone(string directory, string marker)
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(marker, "The MiniInfos history import is done; delete this file to import again.\n");
    }

    private static bool SamePath(string left, string right) =>
        string.Equals(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)),
            StringComparison.OrdinalIgnoreCase);

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A leftover staging file is overwritten by the next try.
        }
    }
}
