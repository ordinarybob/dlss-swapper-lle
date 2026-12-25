using Xunit;

namespace DllRegistry.Tests;

public sealed class SourceCallSiteTests
{
    static string FindRepositoryRoot()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "App.xaml.cs")))
        {
            root = root.Parent;
        }

        Assert.NotNull(root);
        return root.FullName;
    }

    static string ReadNormalized(string root, string relativePath) =>
        File.ReadAllText(Path.Combine(root, relativePath)).Replace("\r\n", "\n");

    [Fact]
    public void ReleaseWiring_RetainsStreamlineAndExcludesRemovedExperimentalFeatures()
    {
        var root = FindRepositoryRoot();
        var gameControl = ReadNormalized(root, "src/UserControls/GameControl.xaml");
        var gameControlModel = ReadNormalized(root, "src/UserControls/GameControlModel.cs");
        var grid = ReadNormalized(root, "src/Pages/GameGridPageModel.cs");
        var gameManager = ReadNormalized(root, "src/Data/GameManager.cs");
        var game = ReadNormalized(root, "src/Data/Game.cs");
        var gridXaml = ReadNormalized(root, "src/Pages/GameGridPage.xaml");
        var csproj = ReadNormalized(root, "src/DLSS Swapper.csproj");

        Assert.Contains("ManageStreamlineComponentsCommand", gameControl);
        Assert.Contains("new StreamlineComponentsControl(Game, dialog)", gameControlModel);
        Assert.Contains("IsVisibleForSwappableFilter", gameManager);

        foreach (var path in new[]
        {
            "src/Data/NeuralRendering",
            "src/Assets/NeuralRendering",
            "src/UserControls/NeuralRenderingControl.cs",
        })
        {
            var fullPath = Path.Combine(root, path);
            Assert.False(File.Exists(fullPath));
            Assert.False(Directory.Exists(fullPath) && Directory.EnumerateFileSystemEntries(fullPath).Any());
        }

        foreach (var source in new[] { gameControl, gameControlModel, grid, gameManager, game, gridXaml, csproj })
        {
            foreach (var removedSymbol in new[]
            {
                "NeuralRendering",
                "DLSS 5",
                "SharpCompress",
                "NonNative",
                "_nonNative",
                "DlssClassification",
                "DlssTabIndex",
                "UpscalingClassification",
            })
            {
                Assert.DoesNotContain(removedSymbol, source);
            }
        }
    }

    [Fact]
    public void CriticalCallSites_RemainWired()
    {
        var root = FindRepositoryRoot();

        var batch = ReadNormalized(root, "src/Data/DllUpdateWorkflow.cs");
        Assert.Contains("verifiedSources[update.Record]", batch);
        Assert.Contains("source.Dispose()", batch);

        var game = ReadNormalized(root, "src/Data/Game.cs");
        var updateStart = game.IndexOf("UpdateDllAsync", StringComparison.Ordinal);
        Assert.True(updateStart >= 0);
        Assert.Contains("RunInTransactionAsync", game[updateStart..]);

        var presets = ReadNormalized(root, "src/Data/BatchPresetUpdateWorkflow.cs");
        Assert.Contains("profileChecked", presets);

        var library = ReadNormalized(root, "src/Pages/LibraryPageModel.cs");
        Assert.Contains("EndsWith(\".dll\", StringComparison.OrdinalIgnoreCase)", library);

        var manager = ReadNormalized(root, "src/Data/DLLManager.cs");
        Assert.Contains("IsDevFile = versionInfo.IsDebug", manager);
        Assert.Contains("staged.Commit()", manager);

        var grid = ReadNormalized(root, "src/Pages/GameGridPageModel.cs");
        Assert.Contains("_activeSearch", grid);
        Assert.Equal(3, grid.Split("if (!await game.SaveToDatabaseAsync(bypassBatch: true))").Length - 1);
        Assert.Contains("game.IsHidden = previous", grid);

        var startup = ReadNormalized(root, "src/App.xaml.cs");
        var launchStart = startup.IndexOf("lastLaunchVersion", StringComparison.Ordinal);
        var dbInit = startup.IndexOf("Database.Instance.Init()", StringComparison.Ordinal);
        Assert.True(launchStart >= 0 && dbInit > launchStart);
        var firstLaunch = startup[launchStart..dbInit];
        Assert.DoesNotContain("File.Create(", firstLaunch);
        Assert.DoesNotContain("GetManifestPath()", firstLaunch);

        var toolbox = ReadNormalized(root, "src/TranslationToolboxWindowModel.cs");
        Assert.Contains("Choose a JSON or CSV filename.", toolbox);
        Assert.Equal(2, toolbox.Split("new StagedOutputFile(outputPath)").Length - 1);
        Assert.Equal(2, toolbox.Split("staged.Commit()").Length - 1);
        Assert.Contains("new ZipArchive(staged.Stream, ZipArchiveMode.Create, true)", toolbox);
        Assert.DoesNotContain("File.Create(outputPath)", toolbox);

        var gameManager = ReadNormalized(root, "src/Data/GameManager.cs");
        var loadGamesStart = gameManager.IndexOf("public async Task LoadGamesAsync(", StringComparison.Ordinal);
        Assert.True(loadGamesStart >= 0);
        var loadGames = gameManager[loadGamesStart..];
        var gatePos = loadGames.IndexOf("_loadGate.WaitAsync()", StringComparison.Ordinal);
        var tryPos = loadGames.IndexOf("try", gatePos, StringComparison.Ordinal);
        var batchPos = loadGames.IndexOf("GameAssetPathIndex.BeginBatch", StringComparison.Ordinal);
        Assert.True(gatePos >= 0 && tryPos > gatePos && batchPos > tryPos);

        var steam = ReadNormalized(root, "src/Data/Steam/SteamLibrary.cs");
        Assert.Contains("DiscoveryMetadata.CanRemoveSteamCache(", steam);
        Assert.Contains("cachedGame.DeleteAsync()", steam);

        var winTrust = ReadNormalized(root, "src/WinTrust.cs");
        Assert.Contains("WinVerifyTrust(IntPtr.Zero, policyGuid, ref winTrustData)", winTrust);
        Assert.Contains("WinTrustDataStateAction.Close", winTrust);

        var nvapi = ReadNormalized(root, "src/Helpers/NVAPIHelper.cs");
        Assert.Contains("Path.Combine(AppContext.BaseDirectory, \"Assets\", \"dlss_presets.json\")", nvapi);
        Assert.Contains("Path.Combine(AppContext.BaseDirectory, \"Assets\", \"dlss_d_presets.json\")", nvapi);
        Assert.Contains("Path.Combine(AppContext.BaseDirectory, \"Assets\", \"dlss_g_presets.json\")", nvapi);
        Assert.DoesNotContain("AsParallel().ToDictionary(", nvapi);
        Assert.Contains("AttributesToSkip = FileAttributes.ReparsePoint", nvapi);
        var supportedPos = nvapi.IndexOf("IsSupported = true;", StringComparison.Ordinal);
        var initializedPos = nvapi.IndexOf("_isInitialized = true;", StringComparison.Ordinal);
        Assert.True(supportedPos >= 0 && initializedPos > supportedPos);

        var triage = ReadNormalized(root, "src/Data/Game.TagsAndTriage.cs");
        Assert.Contains("IsFsr31AssetType(", triage);
        Assert.Contains("latest.MD5Hash", triage);
        Assert.Contains("latest.DisplayVersion", triage);

        var nsis = ReadNormalized(root, "package/NSIS/Installer.nsi");
        Assert.Contains("SetRegView 64", nsis);
        Assert.Contains("SetShellVarContext all", nsis);
        Assert.DoesNotContain("RMDir /r \"$INSTDIR\"", nsis);
        Assert.Contains("StoredData", nsis);
        Assert.Contains("SetErrorLevel 3", nsis);
        Assert.Contains("MUI_PAGE_CUSTOMFUNCTION_LEAVE OnDirectoryPageLeave", nsis);
        Assert.DoesNotContain("Section -openlogfile", nsis);
    }
}
