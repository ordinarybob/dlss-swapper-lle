using DLSS_Swapper.Data.Streamline;
using DlssSwapper.Linux.Cli.Core;
using Xunit;

namespace DlssSwapper.Linux.Tests;

public sealed class StreamlineWorkflowTests
{
    [Fact]
    public async Task ExplicitPathWorkflow_AndDryRunAndCliValidation()
    {
        using var temporary = new TemporaryDirectory("lle-streamline-workflow-");
        var game = Directory.CreateDirectory(Path.Combine(temporary.Path, "game")).FullName;
        var package = Directory.CreateDirectory(Path.Combine(temporary.Path, "production")).FullName;
        foreach (var name in StreamlineComponentSet.FileNames)
        {
            StreamlineSafetyTests.WriteDll(Path.Combine(package, name), "new");
        }

        var target = Path.Combine(game, "sl.dlss.dll");
        StreamlineSafetyTests.WriteDll(target, "old");
        File.WriteAllText(Path.Combine(game, "unrelated.txt"), "keep");
        var originalFiles = Directory.GetFiles(temporary.Path, "*", SearchOption.AllDirectories);
        Array.Sort(originalFiles, StringComparer.Ordinal);
        var timestamp = File.GetLastWriteTimeUtc(target);

        foreach (var action in new[] { "update", "restore", "recover" })
        {
            var arguments = new List<string> { "streamline", action, "--path", game, "--dry-run" };
            if (action == "update") arguments.AddRange(["--package", Path.Combine(temporary.Path, "absent-package")]);
            var result = await DlssSwapper.Linux.Cli.Program.RunAsync(arguments.ToArray(), false,
                () => throw new InvalidOperationException("Dry-run reached download cache."),
                () => throw new InvalidOperationException("Dry-run reached persistent library state."));
            Assert.Equal(0, result);
        }

        var afterDryRunFiles = Directory.GetFiles(temporary.Path, "*", SearchOption.AllDirectories);
        Array.Sort(afterDryRunFiles, StringComparer.Ordinal);
        Assert.Equal(originalFiles, afterDryRunFiles);
        Assert.Equal(timestamp, File.GetLastWriteTimeUtc(target));
        Assert.Equal("old", StreamlineSafetyTests.ReadLabel(target));
        Assert.Equal(1, StreamlineWorkflow.Execute(game, "inspect").ComponentCount);
        var update = StreamlineWorkflow.Execute(game, "update", package);
        Assert.True(update.Success, update.Message);
        Assert.Equal(1, update.ComponentCount);
        Assert.Equal("new", StreamlineSafetyTests.ReadLabel(target));
        Assert.False(File.Exists(Path.Combine(game, "sl.common.dll")));
        Assert.Equal("keep", File.ReadAllText(Path.Combine(game, "unrelated.txt")));
        var restore = StreamlineWorkflow.Execute(game, "restore");
        Assert.True(restore.Success, restore.Message);
        Assert.Equal("old", StreamlineSafetyTests.ReadLabel(target));
        Assert.True(StreamlineWorkflow.Execute(game, "recover").Success);
        var language = new Translations("en-US");
        ((Dictionary<string, string>)language.Values)["Linux_StreamlineNoRecovery"] = "NOTHING TO RECOVER";
        var recovery = StreamlineWorkflow.Execute(game, "recover", translations: language);
        Assert.True(recovery.Success);
        Assert.Equal(0, recovery.ComponentCount);
        Assert.Equal("NOTHING TO RECOVER", recovery.Message);
        Assert.Equal("No interrupted Streamline operation was found.", StreamlineWorkflow.Execute(game, "recover").Message);
        foreach (var args in new[]
                 {
                     new[] { "streamline", "update", "--path", game, "--package", package },
                     new[] { "streamline", "restore", "--all", "--yes" },
                     new[] { "streamline", "inspect", "--path", game, "--yes" },
                     new[] { "scan", "--path", game, "--package", package },
                 })
        {
            Assert.Throws<DlssSwapper.Linux.Cli.UsageException>(() => DlssSwapper.Linux.Cli.CliParser.Parse(args));
        }
    }
}
