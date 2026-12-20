using DlssSwapper.Linux.Cli.Core;
using DLSS_Swapper.Data.ManuallyAdded;
using Xunit;

namespace DlssSwapper.Linux.Tests;

public sealed class LinuxManualLaunchTests
{
    [Fact]
    public void LaunchRequests_PreserveArgumentsAndValidateRunners()
    {
        var root = Directory.CreateTempSubdirectory("lle-linux-launch-");
        try
        {
            var executable = Path.Combine(root.FullName, "Citron.EXE");
            File.WriteAllText(executable, "never executed");
            File.WriteAllText(Path.Combine(root.FullName, "citron-cmd.exe"), "never executed");
            Assert.Equal(executable, ManualLaunchManifest.FindCandidates(root.FullName, "Citron")[0].Path);
            var deep = root.FullName;
            for (var i = 0; i < 8; i++) deep = Directory.CreateDirectory(Path.Combine(deep, "deep")).FullName;
            var learnedExecutable = Path.Combine(deep, "LearnedGame.exe");
            File.WriteAllText(learnedExecutable, "never executed");
            File.WriteAllText(Path.Combine(deep, "nvngx_dlss.dll"), "fixture");
            var pattern = Path.GetRelativePath(root.FullName, deep).Replace('\\', '/');
            Assert.Equal(learnedExecutable, LaunchSuggestions.Find(root.FullName, "Learned Game", [pattern])[0].Path);
            if (OperatingSystem.IsWindows())
            {
                var native = Path.Combine(root.FullName, "NativeGame");
                File.WriteAllBytes(native, [0x7f, (byte)'E', (byte)'L', (byte)'F']);
                Assert.Equal(native, LaunchSuggestions.Find(root.FullName, "Native Game", [])[0].Path);
                var wine = Path.Combine(root.FullName, "wine");
                File.WriteAllText(wine, "#!/bin/sh\n");
                Assert.Equal(wine, LaunchSuggestions.FindWine(root.FullName));
                Assert.Null(LaunchSuggestions.FindWine("relative"));
            }

            var launch = new ManualGameLaunch(executable, "", ["two words", "$(not-a-shell)", "--literal=\"quotes\""], ManualLaunchKind.Wine,
                Environment.ProcessPath, root.FullName);
            var request = launch.CreateStartInfo();
            Assert.False(request.UseShellExecute);
            Assert.Equal(4, request.ArgumentList.Count);
            Assert.Equal("two words", request.ArgumentList[1]);
            Assert.Equal("$(not-a-shell)", request.ArgumentList[2]);
            Assert.Equal(root.FullName, request.Environment["WINEPREFIX"]);
            Reject(launch with { Runner = null });
            Reject(launch with { Kind = ManualLaunchKind.Native });
            Reject(launch with { Kind = (ManualLaunchKind)42 });
            Reject(launch with { WorkingDirectory = "relative" });
            var store = new LibraryStateStore(Path.Combine(root.FullName, "state"));
            var library = new PersistentLibrary(store);
            library.AddManualGames([root.FullName]);
            ManualLaunchSetupWorkflow.Save(library, root.FullName, launch);
            ManualLaunchSetupWorkflow.RememberOffer(library, false);
            var reopened = new PersistentLibrary(new LibraryStateStore(store.StateDirectory));
            Assert.True(reopened.State.DontShowManualLaunchPrompt);
            Assert.False(reopened.State.SetupManualLaunchOnImport);
            Assert.Equal("$(not-a-shell)", reopened.State.ManualGames[0].Launch?.Arguments[1]);
            var before = File.ReadAllBytes(store.StatePath);
            Assert.Throws<IOException>(() => ManualLaunchSetupWorkflow.Save(reopened, root.FullName, launch with { Runner = null }));
            Assert.Equal(before, File.ReadAllBytes(store.StatePath));
            ManualLaunchSetupWorkflow.RememberOffer(reopened, true);
            Assert.True(new PersistentLibrary(new LibraryStateStore(store.StateDirectory)).State.SetupManualLaunchOnImport);
            foreach (var name in new[] { "SampleGame.exe", "SampleUtility.exe" })
            {
                var path = Path.Combine(root.FullName, name);
                File.WriteAllText(path, "never executed");
                (launch with { Executable = path }).Validate();
            }

            var artbook = Directory.CreateDirectory(Path.Combine(root.FullName, "Artbook")).FullName;
            var artbookExecutable = Path.Combine(artbook, "SampleGame.exe");
            File.WriteAllText(artbookExecutable, "never executed");
            Reject(launch with { Executable = artbookExecutable });
            var serialized = System.Text.Json.JsonSerializer.Serialize(new LinuxLibraryState
            {
                DontShowManualLaunchPrompt = true,
                SetupManualLaunchOnImport = true,
                ManualGames = [new ManualGameState { Name = "Citron", RootPath = root.FullName, Launch = launch }],
            });
            var state = LibraryStateStore.Normalize(System.Text.Json.JsonSerializer.Deserialize<LinuxLibraryState>(serialized)!);
            Assert.True(state.DontShowManualLaunchPrompt);
            Assert.True(state.SetupManualLaunchOnImport);
            Assert.Equal("two words", state.ManualGames[0].Launch?.Arguments[0]);
            File.Delete(executable);
            Assert.NotNull(LibraryStateStore.Normalize(state).ManualGames[0].Launch);
            Reject(launch);
        }
        finally
        {
            root.Delete(true);
        }
    }

    [Fact]
    public void ManualGameLaunch_ArgumentsSequenceEqualityAndPathTrimming()
    {
        using var temporary = new TemporaryDirectory("lle-launch-eq-");
        var exe = Path.Combine(temporary.Path, "game.exe");
        var runner = Path.Combine(temporary.Path, "wine");
        var workDir = Directory.CreateDirectory(Path.Combine(temporary.Path, "work")).FullName;
        var prefix = Directory.CreateDirectory(Path.Combine(temporary.Path, "prefix")).FullName;
        File.WriteAllText(exe, "fixture");
        File.WriteAllText(runner, "#!/bin/sh\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(runner, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        }

        var first = new ManualGameLaunch(exe, workDir, ["--a", "--b"], ManualLaunchKind.Wine, runner, prefix);
        var second = new ManualGameLaunch(exe, workDir, ["--a", "--b"], ManualLaunchKind.Wine, runner, prefix);
        var reordered = new ManualGameLaunch(exe, workDir, ["--b", "--a"], ManualLaunchKind.Wine, runner, prefix);
        var shorter = new ManualGameLaunch(exe, workDir, ["--a"], ManualLaunchKind.Wine, runner, prefix);

        Assert.Equal(first, second);
        Assert.Equal(first.GetHashCode(), second.GetHashCode());
        Assert.NotEqual(first, reordered);
        Assert.NotEqual(first, shorter);

        var padded = new ManualGameLaunch($"  {exe}  ", $"  {workDir}  ", ["--a"], ManualLaunchKind.Wine, $"  {runner}  ", $"  {prefix}  ");
        var validated = padded.Validate();
        Assert.Equal(Path.GetFullPath(exe), validated.Executable);
        Assert.Equal(Path.GetFullPath(workDir), validated.WorkingDirectory);
        Assert.Equal(Path.GetFullPath(runner), validated.Runner);
        Assert.Equal(Path.GetFullPath(prefix), validated.WinePrefix);
    }

    [Fact]
    public void LaunchSuggestions_PreservesPreferredDirectoryBonusWithNativeExecutables()
    {
        using var temporary = new TemporaryDirectory("lle-launch-pref-");
        var preferredDir = Directory.CreateDirectory(Path.Combine(temporary.Path, "a-preferred")).FullName;
        var otherDir = Directory.CreateDirectory(Path.Combine(temporary.Path, "z-other")).FullName;
        File.WriteAllText(Path.Combine(preferredDir, "nvngx_dlss.dll"), "fixture");
        var preferredExe = Path.Combine(preferredDir, "app.exe");
        var otherExe = Path.Combine(otherDir, "app.exe");
        File.WriteAllText(preferredExe, "fixture");
        File.WriteAllText(otherExe, "fixture");
        var nativeBinary = Path.Combine(otherDir, "game-native");
        WriteNativeElf(nativeBinary);

        var candidates = LaunchSuggestions.Find(temporary.Path, "UnrelatedTitle", ["a-preferred"]);
        Assert.Contains(candidates, item => item.Path == nativeBinary);
        Assert.Equal(preferredExe, candidates[0].Path);
    }

    [Fact]
    public void LaunchSuggestions_FindsNativeExecutableBeyond1000NonExecutableFiles()
    {
        using var temporary = new TemporaryDirectory("lle-launch-many-assets-");
        var assets = Directory.CreateDirectory(Path.Combine(temporary.Path, "assets")).FullName;
        for (var i = 0; i < 1050; i++)
        {
            File.WriteAllBytes(Path.Combine(assets, $"asset_{i:D4}.pak"), []);
        }

        var nativeBinary = Path.Combine(temporary.Path, "GameBinary");
        WriteNativeElf(nativeBinary);

        var candidates = LaunchSuggestions.Find(temporary.Path, "GameBinary", []);
        Assert.Contains(candidates, item => item.Path == nativeBinary);
    }

    private static void WriteNativeElf(string path)
    {
        File.WriteAllBytes(path, [0x7f, (byte)'E', (byte)'L', (byte)'F']);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private static void Reject(ManualGameLaunch launch)
    {
        Assert.Throws<IOException>(() => launch.Validate());
    }
}
