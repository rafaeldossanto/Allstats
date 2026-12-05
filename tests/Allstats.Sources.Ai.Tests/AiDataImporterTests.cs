using Allstats.Core.Collection;
using Allstats.Sources.Ai.Tests.Support;

namespace Allstats.Sources.Ai.Tests;

public sealed class AiDataImporterTests : IDisposable
{
    private readonly TempFolders _folders = new();

    public void Dispose() => _folders.Dispose();

    private AiDataImporter Importer(int attempts = 3) => new(_folders.Paths, attempts, TimeSpan.Zero);

    /// <summary>Not JSON on purpose: the importer must copy bytes, never interpret them.</summary>
    private static byte[] Bytes(string text) => System.Text.Encoding.UTF8.GetBytes("<<fictitious " + text + ">>");

    private void Source(string name, string content)
    {
        Directory.CreateDirectory(_folders.MiniInfos);
        File.WriteAllBytes(Path.Combine(_folders.MiniInfos, name), Bytes(content));
    }

    private string Target(string name) => Path.Combine(_folders.Paths.AiDataDir, name);

    private static string[] Snapshot(string directory) => Directory.GetFileSystemEntries(directory, "*", SearchOption.AllDirectories)
        .Order(StringComparer.Ordinal)
        .Select(p => p + "|" + (File.Exists(p) ? new FileInfo(p).Length + "|" + File.GetLastWriteTimeUtc(p).Ticks : "dir"))
        .ToArray();

    [Fact]
    public async Task It_copies_the_ledgers_and_the_subscriptions_byte_for_byte()
    {
        foreach (string name in AiDataImporter.LedgerFileNames)
        {
            Source(name, name);
        }

        Source("subscriptions.json", "subs");
        Source("settings.json", "not imported");

        AiImportOutcome outcome = await Importer().EnsureImportedAsync(TestContext.Current.CancellationToken);

        Assert.Equal(AiImportOutcome.Imported, outcome);
        foreach (string name in AiDataImporter.LedgerFileNames.Append("subscriptions.json"))
        {
            Assert.Equal(Bytes(name == "subscriptions.json" ? "subs" : name), await File.ReadAllBytesAsync(Target(name), TestContext.Current.CancellationToken));
        }

        Assert.False(File.Exists(Target("settings.json")));
        Assert.True(File.Exists(Target(AiDataImporter.MarkerFileName)));
        Assert.Empty(Directory.GetFiles(_folders.Paths.AiDataDir, "*.importing"));
    }

    [Fact]
    public async Task It_never_writes_into_the_miniinfos_folder()
    {
        Source("ledger.json", "a");
        Source("codex-ledger.json", "b");
        Source("subscriptions.json", "c");
        string[] before = Snapshot(_folders.MiniInfos);

        await Importer().EnsureImportedAsync(TestContext.Current.CancellationToken);

        Assert.Equal(before, Snapshot(_folders.MiniInfos));
    }

    [Fact]
    public async Task It_does_not_import_twice()
    {
        Source("ledger.json", "first");
        Assert.Equal(AiImportOutcome.Imported, await Importer().EnsureImportedAsync(TestContext.Current.CancellationToken));

        Source("ledger.json", "changed later in miniinfos");
        Source("kimi-ledger.json", "new later in miniinfos");
        AiImportOutcome second = await Importer().EnsureImportedAsync(TestContext.Current.CancellationToken);

        Assert.Equal(AiImportOutcome.AlreadyDone, second);
        Assert.Equal(Bytes("first"), await File.ReadAllBytesAsync(Target("ledger.json"), TestContext.Current.CancellationToken));
        Assert.False(File.Exists(Target("kimi-ledger.json")));
    }

    [Fact]
    public async Task It_does_nothing_when_allstats_already_has_a_ledger_and_marks_it_done()
    {
        Directory.CreateDirectory(_folders.Paths.AiDataDir);
        await File.WriteAllBytesAsync(Target("codex-ledger.json"), Bytes("own"), TestContext.Current.CancellationToken);
        Source("ledger.json", "from miniinfos");
        Source("codex-ledger.json", "from miniinfos");

        AiImportOutcome outcome = await Importer().EnsureImportedAsync(TestContext.Current.CancellationToken);

        Assert.Equal(AiImportOutcome.OwnLedgerPresent, outcome);
        Assert.Equal(Bytes("own"), await File.ReadAllBytesAsync(Target("codex-ledger.json"), TestContext.Current.CancellationToken));
        Assert.False(File.Exists(Target("ledger.json")));
        Assert.True(File.Exists(Target(AiDataImporter.MarkerFileName)));
    }

    [Fact]
    public async Task Without_a_miniinfos_folder_it_does_nothing_and_does_not_mark()
    {
        AiImportOutcome outcome = await Importer().EnsureImportedAsync(TestContext.Current.CancellationToken);

        Assert.Equal(AiImportOutcome.NothingToImport, outcome);
        Assert.False(File.Exists(Target(AiDataImporter.MarkerFileName)));
        Assert.False(Directory.Exists(_folders.Paths.AiDataDir));
    }

    [Fact]
    public async Task An_empty_miniinfos_folder_imports_nothing_and_marks_it_done()
    {
        Directory.CreateDirectory(_folders.MiniInfos);

        AiImportOutcome outcome = await Importer().EnsureImportedAsync(TestContext.Current.CancellationToken);

        Assert.Equal(AiImportOutcome.Imported, outcome);
        Assert.True(File.Exists(Target(AiDataImporter.MarkerFileName)));
        Assert.Empty(Directory.GetFiles(_folders.Paths.AiDataDir, "*.json"));
    }

    [Fact]
    public async Task It_does_not_overwrite_subscriptions_allstats_already_has()
    {
        Directory.CreateDirectory(_folders.Paths.AiDataDir);
        await File.WriteAllBytesAsync(Target("subscriptions.json"), Bytes("own subs"), TestContext.Current.CancellationToken);
        Source("ledger.json", "a");
        Source("subscriptions.json", "theirs");

        await Importer().EnsureImportedAsync(TestContext.Current.CancellationToken);

        Assert.Equal(Bytes("own subs"), await File.ReadAllBytesAsync(Target("subscriptions.json"), TestContext.Current.CancellationToken));
        Assert.Equal(Bytes("a"), await File.ReadAllBytesAsync(Target("ledger.json"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_file_in_use_fails_safely_and_the_next_run_tries_again()
    {
        Source("ledger.json", "a");
        Source("codex-ledger.json", "b");
        string locked = Path.Combine(_folders.MiniInfos, "codex-ledger.json");

        CollectorException exception;
        await using (new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            exception = await Assert.ThrowsAsync<CollectorException>(() => Importer().EnsureImportedAsync(TestContext.Current.CancellationToken));
        }

        Assert.Equal(CollectorErrorKind.ProviderError, exception.Kind);
        Assert.DoesNotContain(_folders.Root, exception.Message);
        Assert.False(File.Exists(Target(AiDataImporter.MarkerFileName)));
        Assert.False(File.Exists(Target("ledger.json"))); // all or nothing
        Assert.Empty(Directory.GetFiles(_folders.Paths.AiDataDir, "*.importing"));

        AiImportOutcome retry = await Importer().EnsureImportedAsync(TestContext.Current.CancellationToken);

        Assert.Equal(AiImportOutcome.Imported, retry);
        Assert.Equal(Bytes("b"), await File.ReadAllBytesAsync(Target("codex-ledger.json"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_file_that_another_program_has_open_for_writing_can_still_be_copied()
    {
        Source("ledger.json", "being written");
        string path = Path.Combine(_folders.MiniInfos, "ledger.json");

        // MiniInfos itself keeps no handle open, but a program writing the file shares read access like this.
        await using var writer = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
        AiImportOutcome outcome = await Importer().EnsureImportedAsync(TestContext.Current.CancellationToken);

        Assert.Equal(AiImportOutcome.Imported, outcome);
        Assert.Equal(Bytes("being written"), await File.ReadAllBytesAsync(Target("ledger.json"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task The_same_source_and_target_folder_never_copies_a_file_onto_itself()
    {
        var paths = new Allstats.Core.Config.AllstatsPaths(
            Path.Combine(_folders.Root, "settings"), _folders.Root, Path.Combine(_folders.Root, "ai"));
        Directory.CreateDirectory(paths.AiDataDir);
        await File.WriteAllBytesAsync(Path.Combine(paths.AiDataDir, "subscriptions.json"), Bytes("x"), TestContext.Current.CancellationToken);

        AiImportOutcome outcome = await new AiDataImporter(paths, 1, TimeSpan.Zero).EnsureImportedAsync(TestContext.Current.CancellationToken);

        Assert.Equal(AiImportOutcome.OwnLedgerPresent, outcome);
        Assert.Equal(Bytes("x"), await File.ReadAllBytesAsync(Path.Combine(paths.AiDataDir, "subscriptions.json"), TestContext.Current.CancellationToken));
    }
}
