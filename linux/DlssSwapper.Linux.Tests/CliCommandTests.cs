using DlssSwapper.Linux.Cli;
using DlssSwapper.Linux.Cli.Core;
using DlssSwapper.Linux.Cli.Platform;
using Xunit;

namespace DlssSwapper.Linux.Tests;

[Collection("ProcessState")]
public sealed class CliCommandTests
{
    [Fact]
    public async Task CliDryRunBoundary_NeverReachesCacheOrWrites()
    {
        using var temporary = new TemporaryDirectory();
        var gameRoot = Directory.CreateDirectory(Path.Combine(temporary.Path, "game")).FullName;
        var targetPath = Path.Combine(gameRoot, "nvngx_dlssg.dll");
        var original = "dry-run-original"u8.ToArray();
        var replacement = "dry-run-replacement"u8.ToArray();
        File.WriteAllBytes(targetPath, original);
        var manifest = TestSupport.WriteManifest(temporary.Path, replacement);
        var cacheFactoryCalled = false;

        var exitCode = await DlssSwapper.Linux.Cli.Program.RunAsync(
            [
                "update",
                "--path",
                gameRoot,
                "--manifest",
                manifest,
                "--dry-run",
            ],
            includeDefaultSteamRoots: false,
            () =>
            {
                cacheFactoryCalled = true;
                throw new InvalidOperationException("Dry-run reached the download/cache boundary.");
            });

        Assert.Equal(0, exitCode);
        Assert.False(cacheFactoryCalled);
        Assert.Equal(original, File.ReadAllBytes(targetPath));
        Assert.False(File.Exists(targetPath + ".dlsss"));
    }

    [Fact]
    public void ValidatedCliHelp_ReflectsValidatedLinuxRelease()
    {
        var original = Console.Out;
        using var output = new StringWriter();
        try
        {
            Console.SetOut(output);
            CliHelp.Write();
        }
        finally
        {
            Console.SetOut(original);
        }

        var help = output.ToString();
        Assert.Contains("DLSS Swapper LLE Linux CLI", help, StringComparison.Ordinal);
        Assert.DoesNotContain("UNTESTED ON LINUX", help, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task CliPersistentState_ControlsAndValidation()
    {
        using var temporary = new TemporaryDirectory();
        var game = Directory.CreateDirectory(Path.Combine(temporary.Path, "Fixture Game"));
        var stateDirectory = Path.Combine(temporary.Path, "config", "dlss-swapper-lle");
        Func<LibraryStateStore> createStore = () => new LibraryStateStore(stateDirectory);

        var addGameExit = await DlssSwapper.Linux.Cli.Program.RunAsync(
            ["state", "add-game", game.FullName],
            includeDefaultSteamRoots: false,
            static () => throw new InvalidOperationException("State commands must not create a download cache."),
            createStore);
        var addPatternExit = await DlssSwapper.Linux.Cli.Program.RunAsync(
            ["state", "add-pattern", "Engine/Plugins/*/Binaries/Win64"],
            includeDefaultSteamRoots: false,
            static () => throw new InvalidOperationException("State commands must not create a download cache."),
            createStore);
        var coveredPatternExit = await DlssSwapper.Linux.Cli.Program.RunAsync(
            ["state", "add-pattern", "Engine/Binaries/Win64"],
            includeDefaultSteamRoots: false,
            static () => throw new InvalidOperationException("State commands must not create a download cache."),
            createStore);

        var state = createStore().Load();
        Assert.Equal(0, addGameExit);
        Assert.Equal(0, addPatternExit);
        Assert.Equal(0, coveredPatternExit);
        Assert.Single(state.ManualGames);
        Assert.Single(state.CustomScanPatterns);

        async Task<int> RunStateFixture(params string[] operands) => await DlssSwapper.Linux.Cli.Program.RunAsync(
            new[] { "state" }.Concat(operands).ToArray(),
            false,
            static () => throw new InvalidOperationException("State commands must not acquire files."),
            createStore);

        var disconnected = Path.Combine(temporary.Path, "disconnected");
        foreach (var command in new[] { "add-provider-prefix", "add-legendary-config", "set-heroic-executable" })
        {
            Assert.Equal(0, await RunStateFixture(command, disconnected));
        }

        state = createStore().Load();
        Assert.Equal(new[] { disconnected }, state.ProviderWinePrefixes);
        Assert.Equal(new[] { disconnected }, state.LegendaryConfigDirectories);
        Assert.Equal(disconnected, state.HeroicExecutable);
        Assert.Equal(2, await RunStateFixture("add-provider-prefix", "relative"));
        foreach (var command in new[] { "remove-provider-prefix", "remove-legendary-config" })
        {
            Assert.Equal(0, await RunStateFixture(command, disconnected));
        }

        Assert.Equal(0, await RunStateFixture("clear-heroic-executable"));
        var seeded = new PersistentLibrary(createStore());
        seeded.UpdateState(saved => { saved.ExcludedSteamAppIds = ["42"]; saved.ExcludedProviderGames = [new(GameProvider.Epic, "42")]; });
        Assert.Equal(0, await RunStateFixture("restore-providers"));
        state = createStore().Load();
        Assert.Equal(new[] { "42" }, state.ExcludedSteamAppIds);
        Assert.Empty(state.ExcludedProviderGames);
        Assert.Empty(state.ProviderWinePrefixes);
        Assert.Empty(state.LegendaryConfigDirectories);
        Assert.Null(state.HeroicExecutable);

        Assert.Throws<UsageException>(() => CliParser.Parse(["reset"]));
    }

    [Fact]
    public void ResponsiveGridLayout_MatchesGeometryAndPixelAuthority()
    {
        var standard = ResponsiveGridLayout.Calculate(viewportWidth: 736, cardSize: 5, rasterizationScale: 1);
        Assert.Equal(6, standard.ColumnCount);
        Assert.True(Math.Abs((standard.CardHeight / standard.CardWidth) - 1.5) < 0.000001, "grid card ratio is not 2:3");
        Assert.True(standard.CellWidth * standard.ColumnCount <= 735.000001, "standard grid did not retain one physical pixel");

        var wide = ResponsiveGridLayout.Calculate(viewportWidth: 1600, cardSize: 5, rasterizationScale: 1);
        Assert.True(wide.ColumnCount > standard.ColumnCount, "responsive grid did not add columns for a wider viewport");

        var smallest = ResponsiveGridLayout.Calculate(736, cardSize: 1, rasterizationScale: 1);
        var largest = ResponsiveGridLayout.Calculate(736, cardSize: 10, rasterizationScale: 1);
        Assert.Equal(10, smallest.ColumnCount);
        Assert.Equal(1, largest.ColumnCount);

        const double fractionalWidth = 743.5;
        const double fractionalScale = 1.5;
        var fractional = ResponsiveGridLayout.Calculate(fractionalWidth, cardSize: 5, rasterizationScale: fractionalScale);
        var usedPhysicalPixels = fractional.CellWidth * fractional.ColumnCount * fractionalScale;
        var maximumPhysicalPixels = Math.Floor(fractionalWidth * fractionalScale) - 1;
        Assert.True(usedPhysicalPixels <= maximumPhysicalPixels + 0.000001, "fractional grid exceeded its physical-pixel authority");
        Assert.True(fractional.CardWidth >= ResponsiveGridLayout.MinimumCardWidth, "grid card fell below the 44-DIP floor");
    }
}
