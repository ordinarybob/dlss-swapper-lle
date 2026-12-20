using DlssSwapper.Linux.Cli.Core;
using Xunit;

namespace DlssSwapper.Linux.Tests;

public sealed class DllRestoreWorkflowTests
{
    [Fact]
    public void RestorePreview_RejectsStaleFilesAndPreservesBackupSemantics()
    {
        var root = Directory.CreateTempSubdirectory("lle-restore-preview-");
        try
        {
            var target = Path.Combine(root.FullName, "libxess.dll");
            Assert.Equal(root.FullName, FileLocation.ContainingFolder(target));
            Assert.Throws<DirectoryNotFoundException>(() => FileLocation.ContainingFolder(Path.Combine(root.FullName, "missing", "file.dll")));
            File.WriteAllText(target, "current");
            File.WriteAllText(target + ".dlsss", "original");
            var streamline = Path.Combine(root.FullName, "sl.common.dll.dlsss");
            File.WriteAllText(streamline, "keep");
            var game = new SelectedGame("Fixture", root.FullName, null);
            var report = OperationReport.Describe([
                new(game, "DLSS", "one", true, "Changed."),
                new(game, "DLSS", "two", true, "No change.", OperationOutcome.AlreadyCurrent),
                new(game, "DLSS", "three", false, "Incompatible.", OperationOutcome.Skipped),
                new(game, "DLSS", "four", false, "Stopped.", OperationOutcome.Cancelled),
                new(game, "DLSS", "five", false, "Access denied."),
            ]);
            foreach (var outcome in Enum.GetValues<OperationOutcome>())
            {
                Assert.Contains($"{outcome}: 1", report, StringComparison.Ordinal);
            }

            Assert.Contains("Access denied.", report, StringComparison.Ordinal);
            Assert.Contains(root.FullName, report, StringComparison.Ordinal);
            Assert.Equal("No operation results.", OperationReport.Describe([]));
            var missing = DllRestoreWorkflow.Inspect(game with { RootPath = Path.Combine(root.FullName, "missing") });
            Assert.Empty(missing.Files);
            Assert.NotEmpty(missing.Warnings);
            var preview = DllRestoreWorkflow.Preview(game);
            Assert.Single(preview);
            File.WriteAllText(target, "external");
            Assert.False(Assert.Single(DllRestoreWorkflow.Apply(preview, default)).Success);
            Assert.Equal("external", File.ReadAllText(target));
            preview = DllRestoreWorkflow.Preview(game);
            File.WriteAllText(target + ".dlsss", "changed original");
            Assert.False(Assert.Single(DllRestoreWorkflow.Apply(preview, default)).Success);
            preview = DllRestoreWorkflow.Preview(game);
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            Assert.False(Assert.Single(DllRestoreWorkflow.Apply(preview, cancelled.Token)).Success);
            Assert.True(Assert.Single(DllRestoreWorkflow.Apply(preview, default)).Success);
            Assert.False(File.Exists(target + ".dlsss"));
            Assert.Equal("changed original", File.ReadAllText(target));
            Assert.Equal("keep", File.ReadAllText(streamline));
            File.WriteAllText(target + ".dlsss", "replacement");
            File.Delete(target);
            preview = DllRestoreWorkflow.Preview(game);
            Assert.Equal("Missing", Assert.Single(preview).InstalledVersion);
            Assert.True(Assert.Single(DllRestoreWorkflow.Apply(preview, default)).Success);
            var language = new Translations("en-US");
            var text = (Dictionary<string, string>)language.Values;
            text["Linux_Streamline_Missing"] = "ABSENT";
            text["Linux_OperationRestored"] = "RESTORED";
            text["Linux_RestoreCancelled"] = "RESTORE CANCELLED";
            File.WriteAllText(target + ".dlsss", "localized original");
            File.Delete(target);
            var localized = DllRestoreWorkflow.Inspect(game, language).Files;
            Assert.Equal("ABSENT", Assert.Single(localized).InstalledVersion);
            Assert.Equal("RESTORE CANCELLED", Assert.Single(DllRestoreWorkflow.Apply(localized, cancelled.Token, language)).Message);
            Assert.Equal("RESTORED", Assert.Single(DllRestoreWorkflow.Apply(localized, default, language)).Message);
            Assert.Equal("localized original", File.ReadAllText(target));
        }
        finally
        {
            root.Delete(true);
        }
    }
}
