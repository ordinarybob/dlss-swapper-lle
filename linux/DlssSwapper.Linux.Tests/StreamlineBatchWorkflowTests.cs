using DLSS_Swapper;
using DLSS_Swapper.Data;
using DLSS_Swapper.Data.Streamline;
using Xunit;

namespace DlssSwapper.Linux.Tests
{
    [Collection("ProcessState")]
    public sealed class StreamlineBatchWorkflowTests
    {
        [Fact]
        public async Task BatchOrchestration_UpdatesSkipsAndEnforcesGuardsAsync()
        {
            var root = Directory.CreateTempSubdirectory("lle-batch-");
            try
            {
                var package = Directory.CreateDirectory(Path.Combine(root.FullName, "sdk")).FullName;
                var names = StreamlineComponentSet.FileNames.Take(2).ToArray();
                foreach (var name in names) StreamlineSafetyTests.WriteDll(Path.Combine(package, name), "new");
                var games = Enumerable.Range(0, 3).Select(index => new Game
                {
                    ID = index.ToString(),
                    Title = $"Game {index}",
                    InstallPath = Directory.CreateDirectory(Path.Combine(root.FullName, $"game{index}")).FullName,
                }).ToArray();
                foreach (var game in games.Take(2))
                    foreach (var name in names) StreamlineSafetyTests.WriteDll(Path.Combine(game.InstallPath, name), "old");
                StreamlineReleaseManager.Package = new("v2.12.0", package);
                StreamlineReleaseManager.Calls = 0;
                StreamlineHistory.Changed = 0;
                var discovered = await StreamlineBatchUpdateWorkflow.DiscoverAsync(games);
                Assert.Empty(await StreamlineBatchUpdateWorkflow.ApplyAsync(discovered, [], false));
                Assert.Equal(0, StreamlineReleaseManager.Calls);
                await StreamlineBatchUpdateWorkflow.ApplyAsync(discovered.Skip(2).ToArray(), names, false);
                Assert.Equal(0, StreamlineReleaseManager.Calls);
                Assert.True(StreamlineBatchUpdateWorkflow.HasPartialSets(discovered, [names[0]]));
                Assert.False(StreamlineBatchUpdateWorkflow.HasPartialSets(discovered, names));
                WinTrust.Calls = 0;
                var results = await StreamlineBatchUpdateWorkflow.ApplyAsync(discovered, names, false);
                Assert.Equal(names.Length, WinTrust.Calls);
                Assert.Equal(1, StreamlineReleaseManager.Calls);
                Assert.Equal(2, results.Count(result => result.Status == BatchSwapStatus.Swapped));
                Assert.Equal(BatchSwapStatus.Skipped, results[2].Status);
                Assert.Contains("No selected", results[2].DisplayText, StringComparison.Ordinal);
                Assert.Equal(4, StreamlineHistory.Changed);
                results = await StreamlineBatchUpdateWorkflow.ApplyAsync(discovered, names, false);
                Assert.All(results.Take(2), result => Assert.Equal(BatchSwapStatus.AlreadyCurrent, result.Status));
                Assert.Equal(4, StreamlineHistory.Changed);
                foreach (var game in games.Take(2))
                    foreach (var name in names) Assert.Equal("old", StreamlineSafetyTests.ReadLabel(Path.Combine(game.InstallPath, name) + ".dlsss"));

                var first = Path.Combine(games[0].InstallPath, names[0]);
                StreamlineSafetyTests.WriteDll(first, "old");
                results = await StreamlineBatchUpdateWorkflow.ApplyAsync(discovered.Take(1).ToArray(), [names[0]], false);
                Assert.Equal(BatchSwapStatus.Error, Assert.Single(results).Status);
                Assert.Equal("old", StreamlineSafetyTests.ReadLabel(first));
                results = await StreamlineBatchUpdateWorkflow.ApplyAsync(discovered.Take(1).ToArray(), [names[0]], true);
                Assert.Equal(BatchSwapStatus.Swapped, Assert.Single(results).Status);
                Assert.Equal("new", StreamlineSafetyTests.ReadLabel(first));

                Settings.Instance.OnlyShowDownloadedDlls = true;
                var calls = StreamlineReleaseManager.Calls;
                await StreamlineBatchUpdateWorkflow.ApplyAsync(discovered, names, false);
                Assert.Equal(calls, StreamlineReleaseManager.Calls);
                results = await StreamlineBatchUpdateWorkflow.ApplyAsync(
                    discovered, names, false, new("v2.7.32", "https://github.com/NVIDIA-RTX/Streamline/releases/download/v2.7.32/old.zip"));
                Assert.All(results.Take(2), result => Assert.Equal(BatchSwapStatus.Error, result.Status));
                Assert.Equal(calls, StreamlineReleaseManager.Calls);
                Settings.Instance.OnlyShowDownloadedDlls = false;
                await StreamlineBatchUpdateWorkflow.ApplyAsync(
                    discovered, names, false, new("v2.12.0", "https://github.com/NVIDIA-RTX/Streamline/releases/download/v2.12.0/sdk.zip"));
                Assert.Equal("v2.12.0", StreamlineReleaseManager.RequestedTag);
                StreamlineReleaseManager.Fail = true;
                results = await StreamlineBatchUpdateWorkflow.ApplyAsync(discovered, names, false);
                Assert.All(results.Take(2), result => Assert.Equal(BatchSwapStatus.Error, result.Status));
                StreamlineReleaseManager.Fail = false;
                WinTrust.Valid = false;
                results = await StreamlineBatchUpdateWorkflow.ApplyAsync(discovered, names, false);
                Assert.All(results.Take(2), result => Assert.Equal(BatchSwapStatus.Error, result.Status));
                // A failed batch must release package handles and retry validation.
                StreamlineSafetyTests.WriteDll(Path.Combine(package, names[0]), "retry");
                WinTrust.Valid = true;
                results = await StreamlineBatchUpdateWorkflow.ApplyAsync(discovered.Take(1).ToArray(), names, false);
                Assert.Equal(BatchSwapStatus.Swapped, Assert.Single(results).Status);
                var extra = StreamlineComponentSet.FileNames.Skip(2).First();
                StreamlineSafetyTests.WriteDll(Path.Combine(package, extra), "new");
                WinTrust.OnVerify = () =>
                {
                    WinTrust.OnVerify = null;
                    StreamlineSafetyTests.WriteDll(Path.Combine(games[0].InstallPath, extra), "outside edit");
                };
                results = await StreamlineBatchUpdateWorkflow.ApplyAsync(discovered.Take(1).ToArray(), names.Append(extra).ToArray(), false);
                Assert.Equal(BatchSwapStatus.Error, Assert.Single(results).Status);
                Assert.Equal("outside edit", StreamlineSafetyTests.ReadLabel(Path.Combine(games[0].InstallPath, extra)));
            }
            finally
            {
                WinTrust.Valid = true;
                WinTrust.OnVerify = null;
                Settings.Instance.OnlyShowDownloadedDlls = false;
                StreamlineReleaseManager.Fail = false;
                root.Delete(true);
            }
        }

        [Fact]
        public async Task BatchConcurrency_WorkerBoundsAndOverlapOrderingAsync()
        {
            foreach (var (limit, overlap, nested) in new[] { (1, false, false), (2, false, false), (2, true, false), (2, true, true) })
            {
                var root = Directory.CreateTempSubdirectory("lle-sdk-workers-");
                var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                Task<List<BatchSwapResult>>? operation = null;
                try
                {
                    var package = Directory.CreateDirectory(Path.Combine(root.FullName, "sdk")).FullName;
                    const string name = "sl.common.dll";
                    StreamlineSafetyTests.WriteDll(Path.Combine(package, name), "new");
                    var games = Enumerable.Range(0, 3).Select(index => new Game
                    {
                        ID = index.ToString(),
                        Title = $"Game {index}",
                        InstallPath = Directory.CreateDirectory(Path.Combine(root.FullName, overlap
                            ? Path.Combine(Enumerable.Repeat("same", nested ? index + 1 : 1).ToArray())
                            : "game" + new string('2', index))).FullName,
                    }).ToArray();
                    foreach (var game in games) StreamlineSafetyTests.WriteDll(Path.Combine(game.InstallPath, name), "old");
                    StreamlineReleaseManager.Package = new("v2.14.1", package);
                    StreamlineReleaseManager.Fail = false;
                    Settings.Instance.BatchSwapConcurrency = limit;
                    var active = 0;
                    var peak = 0;
                    var entered = 0;
                    var expected = overlap ? 1 : limit;
                    StreamlineHistory.BeforeRecordAsync = async () =>
                    {
                        var count = Interlocked.Increment(ref active);
                        lock (release) peak = Math.Max(peak, count);
                        if (Interlocked.Increment(ref entered) == expected) started.TrySetResult();
                        try { await release.Task; }
                        finally { Interlocked.Decrement(ref active); }
                    };
                    var discovered = await StreamlineBatchUpdateWorkflow.DiscoverAsync(games);
                    operation = StreamlineBatchUpdateWorkflow.ApplyAsync(discovered, [name], false);
                    await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
                    Assert.Equal(expected, entered);
                    Assert.Equal(expected, peak);
                    release.SetResult();
                    var results = await operation.WaitAsync(TimeSpan.FromSeconds(10));
                    Assert.Equal(new[] { "0", "1", "2" }, results.Select(result => result.GameIdentity));
                    Assert.All(results, result => Assert.True(result.Status is BatchSwapStatus.Swapped or BatchSwapStatus.AlreadyCurrent));
                    Assert.Equal(overlap ? 1 : 3, results.Count(result => result.Status == BatchSwapStatus.Swapped));
                    foreach (var game in games)
                        Assert.Equal("old", StreamlineSafetyTests.ReadLabel(Path.Combine(game.InstallPath, name) + ".dlsss"));
                    var invalid = new Game { ID = "invalid", InstallPath = "\0" };
                    var empty = new Game { ID = "empty", InstallPath = "" };
                    var rejected = await StreamlineBatchUpdateWorkflow.ApplyAsync(
                        [new(invalid, [], "Discovery failed"), new(empty, [])], [name], false);
                    Assert.Equal(BatchSwapStatus.Error, rejected[0].Status);
                    Assert.Equal(BatchSwapStatus.Skipped, rejected[1].Status);
                }
                finally
                {
                    release.TrySetResult();
                    if (operation is not null) await operation.WaitAsync(TimeSpan.FromSeconds(20));
                    StreamlineHistory.BeforeRecordAsync = null;
                    Settings.Instance.BatchSwapConcurrency = 2;
                    root.Delete(true);
                }
            }
        }
    }
}

// Windows-only boundaries are substituted; the production batch orchestration and file engine are compiled unchanged.
namespace DLSS_Swapper
{
    internal sealed class Settings
    {
        internal static Settings Instance { get; } = new();
        internal bool OnlyShowDownloadedDlls { get; set; }
        internal bool AllowUntrusted { get; set; }
        internal int BatchSwapConcurrency { get; set; } = 2;
    }

    internal static class WinTrust
    {
        internal static bool Valid = true;
        internal static int Calls;
        internal static Action? OnVerify;
        internal static bool VerifyEmbeddedSignature(string _) { Calls++; OnVerify?.Invoke(); return Valid; }
    }
}

namespace DLSS_Swapper.Data
{
    internal sealed class Game
    {
        internal string ID { get; init; } = "";
        internal string Title { get; init; } = "";
        internal string InstallPath { get; init; } = "";
        internal void RefreshStreamlineFlags(IReadOnlyList<string>? installedStreamlineFiles = null) { }
    }
}

namespace DLSS_Swapper.Helpers
{
    internal static class ResourceHelper { internal static string GetString(string key) => key; }
}

namespace DLSS_Swapper.Data.Streamline
{
    internal sealed record StreamlinePackage(string Tag, string DirectoryPath);
    internal sealed record StreamlineRelease(string Tag, string DownloadUrl);

    internal static class StreamlineReleaseManager
    {
        internal static StreamlinePackage? Package;
        internal static int Calls;
        internal static bool Fail;
        internal static StreamlinePackage? FindNewestCached() => Package;
        internal static StreamlinePackage? FindCached(string tag) => Package?.Tag == tag ? Package : null;
        internal static string? RequestedTag;

        internal static Task<StreamlinePackage> PrepareAsync(StreamlineRelease release, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RequestedTag = release.Tag;
            return PrepareLatestAsync(cancellationToken);
        }

        internal static Task<StreamlinePackage> PrepareLatestAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls++;
            return Fail ? Task.FromException<StreamlinePackage>(new IOException("Download failed")) : Task.FromResult(Package!);
        }
    }

    internal static class StreamlineHistory
    {
        internal static int Changed;
        internal static Func<Task>? BeforeRecordAsync;

        internal static async Task<string?> TryRecordAsync(Game _, StreamlineComponentOperationResult result, bool restoring)
        {
            if (BeforeRecordAsync is not null) await BeforeRecordAsync();
            if (result.Success) Interlocked.Add(ref Changed, result.ChangedPaths?.Count ?? 0);
            return null;
        }
    }
}
