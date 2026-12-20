using System.Collections.Concurrent;
using DLSS_Swapper.Data.ManuallyAdded;
using DLSS_Swapper.UserControls;
using Xunit;

namespace DllRegistry.Tests;

public sealed class BulkLaunchSetupTests
{
    [Fact]
    public async Task BulkSetup_HandlesDraftsPartialSuccessRetryAndBoundedParallelPreScan()
    {
        var root = Directory.CreateTempSubdirectory("lle-launch-defaults-").FullName;
        try
        {
            string Exe(string relative)
            {
                var path = Path.GetFullPath(Path.Combine(root, relative));
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path, []);
                return path;
            }

            var alan = Exe("Alan Wake 2/AlanWake2.exe");
            Exe("Alan Wake 2/launcher.exe");
            Exe("Alan Wake 2/GameHelper.exe");
            Exe("Alan Wake 2/setup.exe");
            Exe("Alan Wake 2/updater.exe");
            Exe("Alan Wake 2/Artbook/AlanWake2.exe");
            var citron = Exe("citron/citron.exe");
            Exe("citron/citron-cmd.exe");
            var savedPath = Exe("kept/custom.exe");
            var empty = Directory.CreateDirectory(Path.Combine(root, "empty")).FullName;

            var game = new ManuallyAddedGame { Title = "Alan Wake 2", InstallPath = Path.GetDirectoryName(alan)! };
            var kept = new ManuallyAddedGame
            {
                Title = "kept",
                InstallPath = root,
                LaunchExecutable = savedPath,
                LaunchArguments = "--custom",
                LaunchWorkingDirectory = root,
            };
            var failed = new ManuallyAddedGame { Title = "failed", InstallPath = game.InstallPath, SaveResult = false };
            var missing = new ManuallyAddedGame { Title = "empty", InstallPath = empty };
            var next = new ManuallyAddedGame { Title = "citron", InstallPath = Path.GetDirectoryName(citron)! };

            Task<List<ManualLaunchManifest.Candidate>> Scan(ManuallyAddedGame item) =>
                Task.FromResult(ManualLaunchManifest.FindCandidates(item.InstallPath, item.Title));

            var drafts = new[] { game, kept, failed, missing, next }
                .Select(item => new ManualLaunchSetup.LaunchDraft(
                    new(item, ManualLaunchManifest.FindCandidates(item.InstallPath, item.Title))))
                .ToArray();

            Assert.Equal(alan, drafts[0].Executable);
            Assert.Equal(savedPath, drafts[1].Executable);
            Assert.Null(game.LaunchExecutable);

            var failures = await ManualLaunchSetup.SaveDraftsAsync(drafts);
            Assert.Equal(2, failures);
            Assert.Equal(alan, game.LaunchExecutable);
            Assert.Equal(citron, next.LaunchExecutable);

            Assert.Equal(0, kept.SaveCalls);
            Assert.Equal("--custom", kept.LaunchArguments);
            Assert.Equal(root, kept.LaunchWorkingDirectory);

            Assert.Null(failed.LaunchExecutable);
            Assert.Null(failed.LaunchArguments);
            Assert.Null(failed.LaunchWorkingDirectory);

            Assert.Equal(0, missing.SaveCalls);
            Assert.NotEmpty(drafts[2].Error);
            Assert.NotEmpty(drafts[3].Error);

            failures = await ManualLaunchSetup.SaveDraftsAsync(drafts, skipUnselected: true);
            Assert.Equal(1, failures);
            Assert.NotEmpty(drafts[2].Error);
            Assert.Empty(drafts[3].Error);

            failed.SaveResult = true;
            failures = await ManualLaunchSetup.SaveDraftsAsync(drafts, skipUnselected: true);
            Assert.Equal(0, failures);
            Assert.Equal(0, missing.SaveCalls);
            Assert.Null(missing.LaunchExecutable);

            drafts[3].Executable = savedPath;
            failures = await ManualLaunchSetup.SaveDraftsAsync(drafts);
            Assert.Equal(0, failures);
            Assert.All(drafts, item => Assert.Empty(item.Error));
            Assert.Equal(1, game.SaveCalls);

            drafts[0].Executable = savedPath;
            Assert.Equal(alan, game.LaunchExecutable);
            drafts[0].Arguments = "--changed";
            failures = await ManualLaunchSetup.SaveDraftsAsync(drafts);
            Assert.Equal(0, failures);
            Assert.Equal(savedPath, game.LaunchExecutable);
            Assert.Equal("--changed", game.LaunchArguments);

            var choices = await Scan(game);
            Assert.All(choices, c => Assert.False(ManualLaunchManifest.IsExcluded(c.Path, game.InstallPath)));

            var batch = Enumerable.Range(0, 8)
                .Select(i => new ManuallyAddedGame { Title = $"Batch {i}", InstallPath = root })
                .ToArray();
            var scanCalls = new ConcurrentDictionary<ManuallyAddedGame, int>();
            var firstWave = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseScans = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var active = 0;
            var peak = 0;
            var preparation = ManualLaunchSetup.ScanAllDefaultsAsync(batch, async item =>
            {
                scanCalls.AddOrUpdate(item, 1, (_, count) => count + 1);
                lock (scanCalls)
                {
                    active++;
                    peak = Math.Max(peak, active);
                    if (active == 4) firstWave.TrySetResult();
                }

                try
                {
                    await releaseScans.Task;
                    if (item == batch[2]) throw new IOException("Unreadable folder");
                    return [new ManualLaunchManifest.Candidate(alan, "AlanWake2.exe")];
                }
                finally
                {
                    lock (scanCalls) active--;
                }
            });

            try
            {
                await firstWave.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.False(preparation.IsCompleted);
                Assert.All(batch, item => Assert.Equal(0, item.SaveCalls));
            }
            finally
            {
                releaseScans.TrySetResult();
            }

            var prepared = await preparation;
            Assert.Equal(4, peak);
            Assert.Equal(batch.Length, prepared.Count);
            Assert.Equal(batch, prepared.Select(item => item.Game));
            Assert.Equal(batch.Length, scanCalls.Count);
            Assert.All(scanCalls.Values, count => Assert.Equal(1, count));
            Assert.Equal("Unreadable folder", prepared[2].Error);

            using var stopScan = new CancellationTokenSource();
            stopScan.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => ManualLaunchSetup.ScanAllDefaultsAsync(batch, Scan, token: stopScan.Token));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
