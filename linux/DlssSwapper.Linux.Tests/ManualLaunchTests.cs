using DLSS_Swapper.Data.ManuallyAdded;
using Xunit;

namespace DlssSwapper.Linux.Tests;

public sealed class ManualLaunchTests
{
    [Fact]
    public void ManifestValidationAndSuggestions_MatchExpectedRanking()
    {
        var root = Directory.CreateTempSubdirectory("lle-launch-fixture-");
        try
        {
            var executable = Path.Combine(root.FullName, "My game.exe");
            File.WriteAllText(executable, "fixture, never executed");
            File.WriteAllText(Path.Combine(root.FullName, "setup.exe"), "fixture");
            var nested = Directory.CreateDirectory(Path.Combine(root.FullName, "Binaries"));
            File.WriteAllText(Path.Combine(nested.FullName, "Game.exe"), "fixture");
            var manifest = ManualLaunchManifest.Validate(executable, "--profile \"A B\"", "");
            Assert.Equal(executable, manifest.Executable);
            Assert.Equal(root.FullName, manifest.WorkingDirectory);
            Assert.Equal("--profile \"A B\"", manifest.Arguments);
            Assert.Equal(nested.FullName, ManualLaunchManifest.Validate(executable, "", nested.FullName).WorkingDirectory);
            var candidates = ManualLaunchManifest.FindCandidates(root.FullName);
            Assert.Equal(2, candidates.Count);
            Assert.Equal(executable, candidates[0].Path);
            var matching = Path.Combine(nested.FullName, "AlanWake2.exe");
            File.WriteAllText(matching, "fixture");
            File.WriteAllText(Path.Combine(root.FullName, "AlanWake2Helper.exe"), "fixture");
            Assert.Equal(matching, ManualLaunchManifest.FindCandidates(root.FullName, "Alan Wake 2")[0].Path);
            var deep = root.FullName;
            for (var i = 0; i < 8; i++) deep = Directory.CreateDirectory(Path.Combine(deep, "nested")).FullName;
            var learned = Path.Combine(deep, "Learned.exe");
            File.WriteAllText(learned, "fixture");
            Assert.Equal(learned, ManualLaunchManifest.FindCandidates(root.FullName, "Learned", [deep])[0].Path);
            var normalizerUsed = false;
            ManualLaunchManifest.FindCandidates(root.FullName, "Game", normalizeTitle: value => { normalizerUsed = true; return value.ToLowerInvariant(); });
            Assert.True(normalizerUsed);
            var partialRoot = Directory.CreateDirectory(Path.Combine(root.FullName, "partial")).FullName;
            var citronRoot = Directory.CreateDirectory(Path.Combine(root.FullName, "citron-test")).FullName;
            var citron = Path.Combine(citronRoot, "citron.exe");
            File.WriteAllText(citron, "fixture");
            File.WriteAllText(Path.Combine(citronRoot, "citron-cmd.exe"), "fixture");
            Assert.Equal(citron, ManualLaunchManifest.FindCandidates(citronRoot, "Unrelated game")[0].Path);
            var partialFolder = Directory.CreateDirectory(Path.Combine(partialRoot, "nested")).FullName;
            var partial = Path.Combine(partialFolder, "Wake-Win64-Shipping.exe");
            File.WriteAllText(partial, "fixture");
            File.WriteAllText(Path.Combine(partialRoot, "Launcher.exe"), "fixture");
            Assert.Equal(partial, ManualLaunchManifest.FindCandidates(partialRoot, "Alan Wake 2")[0].Path);
            var artbook = Directory.CreateDirectory(Path.Combine(partialRoot, "Digital ARTBOOK bonus")).FullName;
            var excluded = new[] { Path.Combine(artbook, "AlanWake2.exe") };
            foreach (var path in excluded) File.WriteAllText(path, "fixture");
            Assert.DoesNotContain(
                ManualLaunchManifest.FindCandidates(partialRoot, "Alan Wake 2", [artbook]),
                item => excluded.Contains(item.Path));
            foreach (var path in excluded)
            {
                Assert.Throws<IOException>(() => ManualLaunchManifest.Validate(path, "", ""));
            }

            foreach (var name in new[] { "SampleGame.exe", "SampleGame-Alternate.exe", "SampleUtility.exe" })
            {
                var path = Path.Combine(partialRoot, name);
                File.WriteAllText(path, "fixture");
                Assert.False(ManualLaunchManifest.IsExcluded(path));
                Assert.Equal(path, ManualLaunchManifest.Validate(path, "", "").Executable);
                Assert.Contains(ManualLaunchManifest.FindCandidates(partialRoot), item => item.Path == path);
            }

            foreach (var invalid in new[] { "relative.exe", Path.Combine(root.FullName, "missing.exe"), Path.Combine(root.FullName, "file.dll") })
            {
                Assert.Throws<IOException>(() => ManualLaunchManifest.Validate(invalid, "", ""));
            }

            Assert.Throws<IOException>(() => ManualLaunchManifest.Validate(executable, "", Path.Combine(root.FullName, "missing")));
            Assert.Equal("fixture, never executed", File.ReadAllText(executable));
        }
        finally
        {
            root.Delete(true);
        }
    }
}
