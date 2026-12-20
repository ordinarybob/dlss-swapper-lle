using System.Diagnostics;
using System.IO.Compression;
using DLSS_Swapper.Data.Streamline;
using DlssSwapper.Linux.Cli.Core;
using Xunit;

namespace DlssSwapper.Linux.Tests;

public sealed class StateProcessTests
{
    [Fact]
    public async Task SeparateProcesses_RejectStaleWritesAndLockContention()
    {
        var directory = Path.Combine(Path.GetTempPath(), "lle-state-process-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var children = new List<Process>();
        try
        {
            var first = Start(children, "--state-worker", directory, "write");
            var stale = Start(children, "--state-worker", directory, "write");
            await Ready(first);
            await Ready(stale);
            await Finish(first, 0);
            var committed = File.ReadAllBytes(Path.Combine(directory, "state.json"));
            await Finish(stale, 20);
            Assert.Equal(committed, File.ReadAllBytes(Path.Combine(directory, "state.json")));

            var holder = Start(children, "--state-worker", directory, "hold");
            await Ready(holder);
            var contender = Start(children, "--state-worker", directory, "write");
            await Ready(contender);
            await Finish(contender, 20);
            await Finish(holder, 0);
            var retry = Start(children, "--state-worker", directory, "write");
            await Ready(retry);
            await Finish(retry, 0);

            var resetDirectory = Path.Combine(directory, "Linux");
            Directory.CreateDirectory(resetDirectory);
            var resetStore = new LibraryStateStore(resetDirectory);
            var resetLibrary = new PersistentLibrary(resetStore);
            resetLibrary.UpdateState(value => value.CardSize = 7);
            var resetStale = Start(children, "--state-worker", resetDirectory, "write");
            await Ready(resetStale);
            new PersistentLibrary(new LibraryStateStore(resetDirectory)).ResetLocalData(resetDirectory);
            await Finish(resetStale, 20);
            Assert.False(File.Exists(resetStore.StatePath));
        }
        finally
        {
            await CleanupChildren(children);
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task CrossProcessPrepareLock_ContentionHonorsCancellationAndSucceedsAfterRelease()
    {
        using var temporary = new TemporaryDirectory("lle-prepare-lock-");
        var cacheRoot = Path.Combine(temporary.Path, "cache");
        var tempRoot = Path.Combine(temporary.Path, "temp");
        Directory.CreateDirectory(cacheRoot);
        var lockPath = Path.Combine(cacheRoot, ".prepare.lock");
        var archiveBytes = BuildMinimalStreamlineZip();
        var release = new StreamlineSdkRelease(
            "v2.14.1",
            "https://github.com/NVIDIA-RTX/Streamline/releases/download/v2.14.1/streamline-sdk-v2.14.1.zip");

        var children = new List<Process>();
        try
        {
            var holder = Start(children, "--hold-file", lockPath);
            await Ready(holder);

            using (var cancelSource = new CancellationTokenSource(TimeSpan.FromMilliseconds(350)))
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                    StreamlineSdkAcquisition.PrepareAsync(
                        release,
                        cacheRoot,
                        tempRoot,
                        (_, output, token) => output.WriteAsync(archiveBytes, token).AsTask(),
                        cancelSource.Token));
            }

            Assert.False(StreamlineSdkAcquisition.HasCompletePackage(Path.Combine(cacheRoot, release.Tag)));

            // Release the lock asynchronously while PrepareAsync is waiting.
            var releaseTask = Task.Run(async () =>
            {
                await Task.Delay(250);
                await Finish(holder, 0);
            });

            var prepared = await StreamlineSdkAcquisition.PrepareAsync(
                release,
                cacheRoot,
                tempRoot,
                (_, output, token) => output.WriteAsync(archiveBytes, token).AsTask(),
                CancellationToken.None);
            await releaseTask;

            Assert.True(prepared.WasDownloaded);
            Assert.True(StreamlineSdkAcquisition.HasCompletePackage(prepared.DirectoryPath));
        }
        finally
        {
            await CleanupChildren(children);
        }
    }

    private static byte[] BuildMinimalStreamlineZip()
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var name in new[] { "sl.common.dll", "sl.interposer.dll" })
            {
                using var stream = zip.CreateEntry("bin/x64/" + name).Open();
                stream.Write(StreamlineSafetyTests.DllBytes(name));
            }
        }

        return buffer.ToArray();
    }

    private static Process Start(List<Process> children, params string[] arguments)
    {
        var start = TestSupport.CreateWorkerStartInfo(null, arguments);
        var child = Process.Start(start) ?? throw new InvalidOperationException("Could not start state fixture worker.");
        children.Add(child);
        return child;
    }

    private static async Task Ready(Process child)
    {
        var line = await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15));
        if (line != "ready")
        {
            throw new InvalidOperationException($"State fixture worker failed to load (got '{line ?? "<null>"}').");
        }
    }

    private static async Task Finish(Process child, int expected)
    {
        await child.StandardInput.WriteLineAsync("go");
        await child.StandardInput.FlushAsync();
        await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
        if (child.ExitCode != expected)
        {
            throw new InvalidOperationException($"State worker returned {child.ExitCode}; expected {expected}.");
        }
    }

    private static async Task CleanupChildren(List<Process> children)
    {
        foreach (var child in children)
        {
            if (!child.HasExited)
            {
                child.Kill(entireProcessTree: true);
            }

            await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            child.Dispose();
        }
    }
}
