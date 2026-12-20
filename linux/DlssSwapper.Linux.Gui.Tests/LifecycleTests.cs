using System.Reflection;
using Avalonia.Controls;
using Avalonia.Threading;
using DlssSwapper.Linux.Cli.Core;
using DlssSwapper.Linux.Gui;
using Xunit;

namespace DlssSwapper.Linux.Gui.Tests;

[Collection("Avalonia")]
public sealed class LifecycleTests(AvaloniaHeadlessFixture fixture)
{
    [Fact]
    public void SingleInstanceAndWindowPlacement_ActivateReleaseAndRestoreGeometry() => fixture.RunWithOwner((owner, root) =>
    {
        var identity = "fixture-" + Guid.NewGuid().ToString("N");
        using (var primary = new SingleInstance(identity))
        {
            if (!primary.IsPrimary) throw new Exception("First instance did not acquire ownership.");
            var activations = 0;
            primary.Listen(() => Interlocked.Increment(ref activations));
            for (var index = 0; index < 2; index++)
            {
                Exception? failure = null;
                var secondaryThread = new Thread(() =>
                {
                    try
                    {
                        using var secondary = new SingleInstance(identity);
                        if (secondary.IsPrimary) throw new Exception("Duplicate instance acquired ownership.");
                        secondary.ActivateExisting();
                    }
                    catch (Exception error) { failure = error; }
                });
                secondaryThread.Start();
                if (!secondaryThread.Join(TimeSpan.FromSeconds(8))) throw new Exception("Activation did not finish.");
                if (failure is not null) throw new Exception("Secondary activation failed.", failure);
            }
            if (activations != 2) throw new Exception("Repeated activation was lost.");
        }
        using (var reopened = new SingleInstance(identity))
            if (!reopened.IsPrimary) throw new Exception("Closed instance retained ownership.");

        var library = new PersistentLibrary(new LibraryStateStore(Path.Combine(root, "window-placement")));
        var errors = new List<string>();
        var window = new Window { Width = 780, Height = 660, MinWidth = 600, MinHeight = 400 };
        WindowPlacement.Attach(window, library, errors.Add);
        window.Show(owner); Dispatcher.UIThread.RunJobs();
        window.Width = 810; window.Height = 680; Dispatcher.UIThread.RunJobs();
        window.WindowState = WindowState.Maximized; Dispatcher.UIThread.RunJobs();
        window.WindowState = WindowState.Minimized; Dispatcher.UIThread.RunJobs();
        window.Close(); Dispatcher.UIThread.RunJobs();
        var saved = new PersistentLibrary(new LibraryStateStore(library.StateDirectory)).State.WindowPlacement;
        if (saved is not { Width: 810, Height: 680, Maximized: true } || errors.Count != 0)
            throw new Exception("Normal geometry/maximized state did not survive closing minimized: " + saved);
        var restored = new Window { MinWidth = 600, MinHeight = 400 };
        WindowPlacement.Attach(restored, library, errors.Add);
        if (restored.Width != 810 || restored.Height != 680 || restored.WindowState != WindowState.Maximized)
            throw new Exception("Saved geometry was not restored.");
        restored.Close();
        Console.WriteLine("PASS exclusive activation/release and saved normal/maximized geometry (not native Linux acceptance)");
    });

    [Fact]
    public void SingleInstance_Linux_UsesPrivateXdgRuntimeDirAndNeverTmp() => fixture.Run(() =>
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var originalXdg = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        var runtimeDir = Path.Combine(Path.GetTempPath(), "lle-rt-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(runtimeDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Environment.SetEnvironmentVariable("XDG_RUNTIME_DIR", runtimeDir);
        try
        {
            var identity = "fixture-xdg-" + Guid.NewGuid().ToString("N");
            var primary = new SingleInstance(identity);
            try
            {
                Assert.True(primary.IsPrimary, "First instance did not acquire ownership.");
                var socketPath = GetUnixSocketPath(primary);
                Assert.True(socketPath is not null
                    && string.Equals(Path.GetDirectoryName(socketPath), Path.TrimEndingDirectorySeparator(runtimeDir), StringComparison.Ordinal)
                    && !string.Equals(Path.GetDirectoryName(socketPath), "/tmp", StringComparison.Ordinal),
                    "SingleInstance did not bind under the private XDG_RUNTIME_DIR: " + socketPath);

                var activations = 0;
                primary.Listen(() => Interlocked.Increment(ref activations));
                var timer = System.Diagnostics.Stopwatch.StartNew();
                while (!File.Exists(socketPath!) && timer.Elapsed < TimeSpan.FromSeconds(5))
                {
                    Thread.Sleep(5);
                }
                Assert.True(File.Exists(socketPath!), "SingleInstance did not create its Unix socket.");
                Assert.True(File.GetUnixFileMode(socketPath!) == (UnixFileMode.UserRead | UnixFileMode.UserWrite),
                    "SingleInstance Unix socket permissions are not 0600.");

                Exception? failure = null;
                var secondaryThread = new Thread(() =>
                {
                    try
                    {
                        using var secondary = new SingleInstance(identity);
                        if (secondary.IsPrimary) throw new Exception("Duplicate instance acquired ownership.");
                        secondary.ActivateExisting();
                    }
                    catch (Exception error) { failure = error; }
                });
                secondaryThread.Start();
                Assert.True(secondaryThread.Join(TimeSpan.FromSeconds(8)), "Secondary activation did not finish.");
                if (failure is not null) throw new Exception("Secondary activation failed.", failure);
                Assert.True(activations == 1, "Secondary activation over XDG_RUNTIME_DIR socket was lost.");
            }
            finally
            {
                primary.Dispose();
                primary.Dispose(); // Must be idempotent.
            }

            Assert.True(Directory.GetFiles(runtimeDir, "*.sock").Length == 0, "Dispose did not clean up the Unix socket.");
        }
        finally
        {
            Environment.SetEnvironmentVariable("XDG_RUNTIME_DIR", originalXdg);
            if (Directory.Exists(runtimeDir))
            {
                Directory.Delete(runtimeDir, true);
            }
        }
    });

    [Fact]
    public void SingleInstance_Linux_FallsBackToUserCacheRunWhenXdgRuntimeDirIsInsecure() => fixture.Run(() =>
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var originalXdg = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        var insecureDir = Path.Combine(Path.GetTempPath(), "lle-pub-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(insecureDir,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
            | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
            | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        Environment.SetEnvironmentVariable("XDG_RUNTIME_DIR", insecureDir);
        try
        {
            var identity = "fixture-fallback-" + Guid.NewGuid().ToString("N");
            var instance = new SingleInstance(identity);
            try
            {
                var socketPath = GetUnixSocketPath(instance);
                var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (string.IsNullOrWhiteSpace(home))
                {
                    home = Environment.GetEnvironmentVariable("HOME") ?? string.Empty;
                }
                var expectedDir = Path.Combine(Path.TrimEndingDirectorySeparator(home), ".cache", "dlss-swapper-lle", "run");
                Assert.True(socketPath is null
                    || (string.Equals(Path.GetDirectoryName(socketPath), expectedDir, StringComparison.Ordinal)
                        && !string.Equals(Path.GetDirectoryName(socketPath), "/tmp", StringComparison.Ordinal)),
                    "Insecure XDG_RUNTIME_DIR did not fall back to ~/.cache/dlss-swapper-lle/run/: " + socketPath);

                instance.Listen(() => { });
                Thread.Sleep(50);
                Assert.True(Directory.GetFiles(insecureDir, "*.sock").Length == 0,
                    "SingleInstance created a socket inside an insecure XDG_RUNTIME_DIR.");
            }
            finally
            {
                instance.Dispose();
                instance.Dispose();
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("XDG_RUNTIME_DIR", originalXdg);
            if (Directory.Exists(insecureDir))
            {
                Directory.Delete(insecureDir, true);
            }
        }
    });

    [Fact]
    public void SingleInstance_Dispose_IsIdempotentAndDoesNotThrowOnBindError() => fixture.Run(() =>
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var originalXdg = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        var runtimeDir = Path.Combine(Path.GetTempPath(), "lle-err-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(runtimeDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Environment.SetEnvironmentVariable("XDG_RUNTIME_DIR", runtimeDir);
        try
        {
            var identity = "fixture-binderr-" + Guid.NewGuid().ToString("N");
            var instance = new SingleInstance(identity);
            var socketPath = GetUnixSocketPath(instance);
            Assert.True(socketPath is not null, "Expected private runtime socket path.");
            // Place a non-empty directory at the socket path so listener bind fails with IOException/UnauthorizedAccessException.
            Directory.CreateDirectory(socketPath!);
            File.WriteAllText(Path.Combine(socketPath!, "blocker"), "x");

            instance.Listen(() => { });
            Thread.Sleep(50);
            instance.Dispose();
            instance.Dispose();
        }
        finally
        {
            Environment.SetEnvironmentVariable("XDG_RUNTIME_DIR", originalXdg);
            if (Directory.Exists(runtimeDir))
            {
                Directory.Delete(runtimeDir, true);
            }
        }
    });

    private static string? GetUnixSocketPath(SingleInstance instance) =>
        typeof(SingleInstance).GetField("_unixSocketPath", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(instance) as string;
}
