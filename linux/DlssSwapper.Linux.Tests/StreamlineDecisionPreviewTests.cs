using DLSS_Swapper.Data.Streamline;
using Xunit;

namespace DlssSwapper.Linux.Tests;

public sealed class StreamlineDecisionPreviewTests
{
    [Fact]
    public void DecisionPreview_ComparesNumericallyAndRejectsStaleConfirmations()
    {
        static StreamlineFileSnapshot Snapshot(string? version, string hash = "AA") =>
            new("test.dll", version ?? "Unknown", version is null ? null : Version.Parse(version), hash, StreamlineFileState.Available);

        var original = Snapshot("2.9.0.0");
        var upgrade = StreamlineDecisionPreview.Compare(original, Snapshot("2.12.0.0", "BB"));
        Assert.Equal(StreamlineChangeKind.Upgrade, upgrade.Kind);
        Assert.True(upgrade.CanApply);
        Assert.True(upgrade.Changes);
        Assert.True(StreamlineDecisionPreview.Compare(original, Snapshot("2.8", "BB")).IsDowngrade);
        Assert.Equal(StreamlineChangeKind.SameVersionDifferentBytes, StreamlineDecisionPreview.Compare(original, Snapshot("2.9", "BB")).Kind);
        Assert.False(StreamlineDecisionPreview.Compare(original, Snapshot(null)).Changes);
        Assert.True(StreamlineDecisionPreview.Compare(original, Snapshot(null, "BB")).UnknownOrdering);
        foreach (var state in new[] { StreamlineFileState.NotSelected, StreamlineFileState.Missing, StreamlineFileState.Unreadable })
        {
            var unavailable = StreamlineDecisionPreview.Compare(original, new("missing", "Unavailable", null, null, state));
            Assert.False(unavailable.CanApply);
            Assert.False(unavailable.Changes);
        }

        var directory = Path.Combine(Path.GetTempPath(), "streamline-preview-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var game = Path.Combine(directory, "game");
            var package = Path.Combine(directory, "package");
            Directory.CreateDirectory(game);
            Directory.CreateDirectory(package);
            var target = Path.Combine(game, "sl.common.dll");
            var source = Path.Combine(package, "sl.common.dll");
            File.WriteAllText(target, "installed");
            File.WriteAllText(source, "replacement");
            var before = Directory.GetFiles(directory, "*", SearchOption.AllDirectories).Order().ToArray();
            var preview = StreamlineDecisionPreview.Create(game, [target], package);
            Assert.Equal("Unknown", Assert.Single(preview.Components).InstalledVersion);
            Assert.True(preview.CanUpdate);
            Assert.False(preview.CanRestore);
            Assert.True(preview.IsEquivalentTo(StreamlineDecisionPreview.Create(game, [target], package), false));
            Assert.Equal(before, Directory.GetFiles(directory, "*", SearchOption.AllDirectories).Order().ToArray());
            Assert.Equal("installed", File.ReadAllText(target));
            Assert.Equal("replacement", File.ReadAllText(source));
            File.WriteAllText(source, "changed package");
            Assert.False(preview.IsEquivalentTo(StreamlineDecisionPreview.Create(game, [target], package), false));
            File.WriteAllText(target + StreamlineComponentSet.BackupSuffix, "original");
            var restore = StreamlineDecisionPreview.Create(game, [target], package);
            Assert.True(restore.CanRestore);
            File.WriteAllText(target + StreamlineComponentSet.BackupSuffix, "changed original");
            Assert.False(restore.IsEquivalentTo(StreamlineDecisionPreview.Create(game, [target], package), true));
            File.WriteAllText(target, "changed installed");
            Assert.False(preview.IsEquivalentTo(StreamlineDecisionPreview.Create(game, [target], package), false));
            var missing = StreamlineDecisionPreview.Create(game, [target], Path.Combine(directory, "missing-package"));
            Assert.False(missing.CanUpdate);
            Assert.Equal(StreamlineFileState.Missing, Assert.Single(missing.Components).Package.State);
            var noPackage = StreamlineDecisionPreview.Create(game, [target], null);
            Assert.False(noPackage.CanUpdate);
            Assert.Equal(StreamlineFileState.NotSelected, Assert.Single(noPackage.Components).Package.State);
            var upperTarget = Path.Combine(game, "SL.REFLEX.DLL");
            File.WriteAllText(upperTarget, "installed uppercase filename");
            File.WriteAllText(Path.Combine(package, "sl.reflex.dll"), "replacement lowercase filename");
            Assert.True(StreamlineDecisionPreview.Create(game, [upperTarget], package).CanUpdate);

            var guardedGame = Path.Combine(directory, "guarded-game");
            var guardedPackage = Path.Combine(directory, "guarded-package");
            Directory.CreateDirectory(guardedGame);
            Directory.CreateDirectory(guardedPackage);
            var guardedTarget = Path.Combine(guardedGame, "sl.common.dll");
            var guardedSource = Path.Combine(guardedPackage, "sl.common.dll");
            StreamlineSafetyTests.WriteDll(guardedTarget, "old");
            StreamlineSafetyTests.WriteDll(guardedSource, "new");
            var confirmed = StreamlineDecisionPreview.Create(guardedGame, [guardedTarget], guardedPackage);
            var sourceSnapshots = new Dictionary<string, StreamlineFileSnapshot>(StringComparer.OrdinalIgnoreCase)
            {
                ["sl.common.dll"] = StreamlineDecisionPreview.ReadFile(guardedSource),
            };
            var cachedPreview = StreamlineDecisionPreview.Create(guardedGame, [guardedTarget], guardedPackage, sourceSnapshots);
            Assert.True(confirmed.IsEquivalentTo(cachedPreview, false));
            StreamlineSafetyTests.WriteDll(guardedTarget, "outside edit");
            Assert.False(StreamlineComponentSet.UpdateExisting(guardedPackage, [guardedTarget], expectedPreview: confirmed).Success);
            Assert.Equal("outside edit", StreamlineSafetyTests.ReadLabel(guardedTarget));
            StreamlineSafetyTests.WriteDll(guardedTarget, "old");
            StreamlineSafetyTests.WriteDll(guardedSource, "changed package");
            Assert.False(StreamlineComponentSet.UpdateExisting(guardedPackage, [guardedTarget], expectedPreview: cachedPreview).Success);
            Assert.False(StreamlineComponentSet.UpdateExisting(guardedPackage, [guardedTarget], expectedPreview: confirmed).Success);
            Assert.False(File.Exists(guardedTarget + StreamlineComponentSet.BackupSuffix));
            StreamlineSafetyTests.WriteDll(guardedSource, "new");
            Assert.True(StreamlineComponentSet.UpdateExisting(guardedPackage, [guardedTarget], expectedPreview: confirmed).Success);
            var confirmedRestore = StreamlineDecisionPreview.Create(guardedGame, [guardedTarget], guardedPackage);
            StreamlineSafetyTests.WriteDll(guardedTarget + StreamlineComponentSet.BackupSuffix, "changed backup");
            Assert.False(StreamlineComponentSet.RestoreOriginals([guardedTarget], expectedPreview: confirmedRestore).Success);
            Assert.Equal("new", StreamlineSafetyTests.ReadLabel(guardedTarget));
            File.Delete(guardedTarget + StreamlineComponentSet.BackupSuffix);
            Assert.False(StreamlineComponentSet.RestoreOriginals([guardedTarget], expectedPreview: confirmedRestore).Success);
            StreamlineSafetyTests.WriteDll(guardedTarget + StreamlineComponentSet.BackupSuffix, "old");
            Assert.True(StreamlineComponentSet.RestoreOriginals([guardedTarget], expectedPreview: confirmedRestore).Success);
            Assert.Equal("old", StreamlineSafetyTests.ReadLabel(guardedTarget));
            var confirmedNoOp = StreamlineDecisionPreview.Create(guardedGame, [guardedTarget], guardedPackage);
            StreamlineSafetyTests.WriteDll(guardedTarget, "new");
            Assert.False(StreamlineComponentSet.UpdateExisting(guardedPackage, [guardedTarget], expectedPreview: confirmedNoOp).Success);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }
}
