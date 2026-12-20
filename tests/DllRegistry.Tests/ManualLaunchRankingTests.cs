using DLSS_Swapper.Data.ManuallyAdded;
using DlssSwapper.Shared;
using Xunit;

namespace DllRegistry.Tests;

public sealed class ManualLaunchRankingTests
{
    static readonly ManualLaunchManifest.ExecutableMetadata EmptyMetadata = new("", "", "");

    [Fact]
    public void RankCandidates_AppliesPreferredDirectoriesAndNormalizeTitle()
    {
        using var temp = new TestHelpers.DisposableTempDirectory("lle-rank-options-");
        var regularDir = Path.Combine(temp.Path, "a");
        var preferredDir = Path.Combine(temp.Path, "b");
        var prefixSiblingDir = Path.Combine(temp.Path, "b2");
        var regularExe = Path.Combine(regularDir, "Game.exe");
        var preferredExe = Path.Combine(preferredDir, "Game.exe");
        var siblingExe = Path.Combine(prefixSiblingDir, "Game.exe");

        ManualLaunchManifest.Candidate[] candidates =
        [
            new(regularExe, Path.GetRelativePath(temp.Path, regularExe)),
            new(preferredExe, Path.GetRelativePath(temp.Path, preferredExe)),
            new(siblingExe, Path.GetRelativePath(temp.Path, siblingExe)),
        ];

        var baseline = ManualLaunchManifest.RankCandidates(
            candidates,
            "Game",
            readMetadata: static _ => EmptyMetadata,
            root: temp.Path);
        Assert.Equal(regularExe, baseline[0].Path);

        var withPreferred = ManualLaunchManifest.RankCandidates(
            candidates,
            "Game",
            readMetadata: static _ => EmptyMetadata,
            preferredDirectories: [preferredDir + Path.DirectorySeparatorChar],
            root: temp.Path);
        Assert.Equal(preferredExe, withPreferred[0].Path);

        var siblingOnly = ManualLaunchManifest.RankCandidates(
            [candidates[0], candidates[2]],
            "Game",
            readMetadata: static _ => EmptyMetadata,
            preferredDirectories: [preferredDir],
            root: temp.Path);
        Assert.Equal(regularExe, siblingOnly[0].Path);

        ManualLaunchManifest.Candidate[] titleCandidates =
        [
            new("a/other.exe", "a/other.exe"),
            new("b/cafe.exe", "b/cafe.exe"),
        ];

        var defaultNormalized = ManualLaunchManifest.RankCandidates(
            titleCandidates,
            "Café",
            readMetadata: static _ => EmptyMetadata);
        Assert.Equal("a/other.exe", defaultNormalized[0].Path);

        var customNormalized = ManualLaunchManifest.RankCandidates(
            titleCandidates,
            "Café",
            readMetadata: static _ => EmptyMetadata,
            normalizeTitle: static value => TitleNormalizer.Normalize(value));
        Assert.Equal("b/cafe.exe", customNormalized[0].Path);
    }
}
