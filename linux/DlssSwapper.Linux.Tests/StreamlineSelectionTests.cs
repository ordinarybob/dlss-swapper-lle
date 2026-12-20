using DLSS_Swapper.Data.Streamline;
using Xunit;

namespace DlssSwapper.Linux.Tests;

public sealed class StreamlineSelectionTests
{
    [Fact]
    public void Selection_TargetsFullPathsAndPreservesUnselectedComponents()
    {
        var fixture = Directory.CreateTempSubdirectory("lle-streamline-selection-");
        try
        {
            var game = Directory.CreateDirectory(Path.Combine(fixture.FullName, "game")).FullName;
            var package = Directory.CreateDirectory(Path.Combine(fixture.FullName, "package")).FullName;
            var targets = StreamlineComponentSet.FileNames.Take(3).Select(name => Path.Combine(game, name)).ToArray();
            foreach (var target in targets)
            {
                StreamlineSafetyTests.WriteDll(target, "original");
                StreamlineSafetyTests.WriteDll(Path.Combine(package, Path.GetFileName(target)), "updated");
            }

            var preview = StreamlineDecisionPreview.Create(game, targets, package);
            Assert.False(preview.SelectTargets([]).CanUpdate);
            var selected = preview.SelectTargets([targets[0], targets[0]]);
            Assert.Single(selected.Components);
            Assert.True(selected.CanUpdate);
            Assert.Throws<InvalidOperationException>(() => preview.SelectTargets([Path.Combine(game, "not-in-preview.dll")]));

            StreamlineSafetyTests.WriteDll(targets[2], "changed outside selection");
            var result = StreamlineComponentSet.UpdateExisting(package,
                selected.Components.Select(item => item.TargetPath).ToArray(), expectedPreview: selected);
            Assert.True(result.Success, result.Message);
            Assert.Equal(1, result.ComponentCount);
            Assert.Equal(targets[0], Assert.Single(result.ChangedPaths!));
            Assert.Equal("updated", StreamlineSafetyTests.ReadLabel(targets[0]));
            Assert.Equal("original", StreamlineSafetyTests.ReadLabel(targets[1]));
            Assert.Equal("changed outside selection", StreamlineSafetyTests.ReadLabel(targets[2]));
            Assert.False(File.Exists(targets[1] + StreamlineComponentSet.BackupSuffix));
            Assert.False(File.Exists(targets[2] + StreamlineComponentSet.BackupSuffix));

            var all = StreamlineDecisionPreview.Create(game, targets, package);
            var allResult = StreamlineComponentSet.UpdateExisting(package, targets, expectedPreview: all);
            Assert.True(allResult.Success);
            Assert.Equal(2, allResult.ComponentCount);
            Assert.All(targets, path => Assert.Equal("updated", StreamlineSafetyTests.ReadLabel(path)));
            Assert.False(StreamlineDecisionPreview.Create(game, targets, package).CanUpdate);

            var subfolder = Directory.CreateDirectory(Path.Combine(game, "other")).FullName;
            var duplicateName = Path.Combine(subfolder, Path.GetFileName(targets[0]));
            StreamlineSafetyTests.WriteDll(duplicateName, "nested original");
            var duplicatePreview = StreamlineDecisionPreview.Create(game, targets.Append(duplicateName), package).SelectTargets([duplicateName]);
            Assert.Equal(duplicateName, Assert.Single(duplicatePreview.Components).TargetPath);
            var nestedResult = StreamlineComponentSet.UpdateExisting(package, [duplicateName], expectedPreview: duplicatePreview);
            Assert.True(nestedResult.Success, nestedResult.Message);
            Assert.Equal(1, nestedResult.ComponentCount);
            var restorePreview = StreamlineDecisionPreview.Create(game, targets.Append(duplicateName), package).SelectTargets([duplicateName]);
            var restored = StreamlineComponentSet.RestoreOriginals([duplicateName], expectedPreview: restorePreview);
            Assert.True(restored.Success, restored.Message);
            Assert.Equal(1, restored.ComponentCount);
            Assert.Equal("nested original", StreamlineSafetyTests.ReadLabel(duplicateName));
            Assert.All(targets, path => Assert.Equal("updated", StreamlineSafetyTests.ReadLabel(path)));
            Assert.Equal("original", StreamlineSafetyTests.ReadLabel(targets[0] + StreamlineComponentSet.BackupSuffix));
        }
        finally
        {
            fixture.Delete(recursive: true);
        }
    }
}
