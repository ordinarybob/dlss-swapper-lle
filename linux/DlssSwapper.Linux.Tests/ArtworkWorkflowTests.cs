using System.Buffers.Binary;
using System.Text;
using DlssSwapper.Linux.Cli.Core;
using DlssSwapper.Linux.Cli.Platform;
using DlssSwapper.Shared;
using SkiaSharp;
using Xunit;

namespace DlssSwapper.Linux.Tests;

[Collection("ProcessState")]
public sealed class ArtworkWorkflowTests
{
    [Fact]
    public async Task ArtworkResolution_CacheCdnAndStrictFallback()
    {
        using var temporary = new TemporaryDirectory();
        var cacheRoot = Directory.CreateDirectory(Path.Combine(temporary.Path, "cache")).FullName;
        var libraryRoot = Directory.CreateDirectory(Path.Combine(temporary.Path, "SteamLibrary")).FullName;
        var steamGamePath = Directory.CreateDirectory(Path.Combine(libraryRoot, "steamapps", "common", "Steam Fixture")).FullName;
        var steamCache = Directory.CreateDirectory(Path.Combine(libraryRoot, "appcache", "librarycache")).FullName;
        var localCover = Path.Combine(steamCache, "42_library_600x900.jpg");
        File.WriteAllBytes(localCover, "local-cover"u8.ToArray());
        var knownSteamGame = new SteamGame(
            "42", "Steam Fixture", steamGamePath, libraryRoot, Path.Combine(libraryRoot, "steamapps", "appmanifest_42.acf"));
        var processor = new RecordingArtworkProcessor();
        var handler = new StubHttpMessageHandler(_ => throw new InvalidOperationException("Local Steam artwork reached the network."));
        using var http = new HttpClient(handler);
        using var service = new ArtworkService(http, processor, cacheRoot, TimeSpan.Zero);
        var local = await service.ResolveAsync(
            new SelectedGame("Steam Fixture", steamGamePath, "42"),
            new LinuxLibraryState(),
            [knownSteamGame]);
        Assert.Equal(ArtworkOrigin.SteamLocal, local.Origin);
        Assert.Equal(localCover, local.Path);
        Assert.Equal(0, handler.RequestCount);

        var originalXdgDataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        try
        {
            var xdgDataHome = Directory.CreateDirectory(Path.Combine(temporary.Path, "xdg-data")).FullName;
            Environment.SetEnvironmentVariable("XDG_DATA_HOME", xdgDataHome);
            var primarySteamCache = Directory.CreateDirectory(Path.Combine(xdgDataHome, "Steam", "appcache", "librarycache")).FullName;
            var primaryCover = Path.Combine(primarySteamCache, "43_library_600x900.jpg");
            File.WriteAllBytes(primaryCover, "primary-cover"u8.ToArray());
            var primary = await service.ResolveAsync(
                new SelectedGame("Secondary Library Fixture", steamGamePath, "43"),
                new LinuxLibraryState(),
                []);
            Assert.Equal(ArtworkOrigin.SteamLocal, primary.Origin);
            Assert.Equal(primaryCover, primary.Path);
            Assert.Equal(0, handler.RequestCount);
        }
        finally
        {
            Environment.SetEnvironmentVariable("XDG_DATA_HOME", originalXdgDataHome);
        }

        File.Delete(localCover);
        var directBytes = "direct-jpeg"u8.ToArray();
        var directHandler = new StubHttpMessageHandler(request =>
        {
            Assert.Equal("steamcdn-a.akamaihd.net", request.RequestUri?.Host);
            return TestSupport.ImageResponse(directBytes, "image/jpeg");
        });
        using var directHttp = new HttpClient(directHandler);
        using var directService = new ArtworkService(directHttp, processor, cacheRoot, TimeSpan.Zero);
        var direct = await directService.ResolveAsync(
            new SelectedGame("Steam Fixture", steamGamePath, "42"),
            new LinuxLibraryState(),
            [knownSteamGame]);
        Assert.Equal(ArtworkOrigin.SteamCdn, direct.Origin);
        Assert.Equal(directBytes, File.ReadAllBytes(direct.Path!));
        var reused = await directService.ResolveAsync(
            new SelectedGame("Steam Fixture", steamGamePath, "42"),
            new LinuxLibraryState(),
            [knownSteamGame]);
        Assert.Equal(ArtworkOrigin.SteamCache, reused.Origin);
        Assert.Equal(1, directHandler.RequestCount);

        var manualRoot = Directory.CreateDirectory(Path.Combine(temporary.Path, "Alan Wake 2")).FullName;
        var fallbackBytes = "fallback-image"u8.ToArray();
        var fallbackHandler = new StubHttpMessageHandler(request =>
        {
            var uri = request.RequestUri ?? throw new InvalidOperationException("Artwork request has no URI.");
            if (uri.Host == "store.steampowered.com")
            {
                return TestSupport.JsonResponse("{\"items\":[]}");
            }

            if (uri.Host == "en.wikipedia.org" && uri.Query.Contains("generator=search", StringComparison.Ordinal))
            {
                return TestSupport.JsonResponse(
                    "{\"query\":{\"pages\":[{\"title\":\"Alan Wake 2\",\"images\":[{\"title\":\"File:Alan Wake 2 box art.jpg\"}]}]}}");
            }

            if (uri.Host == "en.wikipedia.org" && uri.Query.Contains("imageinfo", StringComparison.Ordinal))
            {
                return TestSupport.JsonResponse(
                    "{\"query\":{\"pages\":[{\"title\":\"File:Alan Wake 2 box art.jpg\",\"imageinfo\":[{\"url\":\"https://upload.wikimedia.org/alan-wake-2.jpg\",\"mime\":\"image/jpeg\",\"width\":800,\"height\":1200,\"size\":4096}]}]}}");
            }

            if (uri.Host == "upload.wikimedia.org")
            {
                return TestSupport.ImageResponse(fallbackBytes, "image/jpeg");
            }

            throw new InvalidOperationException($"Unexpected fallback request: {uri}");
        });
        using var fallbackHttp = new HttpClient(fallbackHandler);
        var fallbackProcessor = new RecordingArtworkProcessor();
        using var fallbackService = new ArtworkService(fallbackHttp, fallbackProcessor, cacheRoot, TimeSpan.Zero);
        var fallback = await fallbackService.ResolveAsync(
            new SelectedGame("Alan Wake 2", manualRoot, null),
            new LinuxLibraryState(),
            []);
        Assert.Equal(ArtworkOrigin.MediaWiki, fallback.Origin);
        Assert.True(File.Exists(fallback.Path));
        Assert.Equal(1, fallbackProcessor.SaveCount);
        Assert.Equal(400, fallbackProcessor.MaximumWidth);
        Assert.Equal(600, fallbackProcessor.MaximumHeight);
        Assert.Equal(fallbackBytes, fallbackProcessor.Source);
        var fallbackRequestCount = fallbackHandler.RequestCount;
        var fallbackReused = await fallbackService.ResolveAsync(
            new SelectedGame("Alan Wake 2", manualRoot, null),
            new LinuxLibraryState(),
            []);
        Assert.Equal(ArtworkOrigin.MediaWikiCache, fallbackReused.Origin);
        Assert.Equal(fallbackRequestCount, fallbackHandler.RequestCount);
    }

    [Fact]
    public async Task BattleNetArtwork_SourceOrderAndCaching()
    {
        using var temporary = new TemporaryDirectory();
        var game = new SelectedGame("Diablo IV", temporary.Path, null)
        {
            ProviderIdentity = new(GameProvider.BattleNet, "fenris"),
            BattleNet = new("fenris", "Fen", null, true, "https://example.invalid/cover.png"),
        };
        var handler = new StubHttpMessageHandler(request =>
        {
            Assert.Equal("example.invalid", request.RequestUri!.Host);
            return TestSupport.ImageResponse("image-fixture"u8.ToArray(), "image/png");
        });
        using var http = new HttpClient(handler);
        using var service = new ArtworkService(http, new RecordingArtworkProcessor(), Path.Combine(temporary.Path, "cache"));
        var first = await service.ResolveAsync(game, new LinuxLibraryState(), []);
        var second = await service.ResolveAsync(game, new LinuxLibraryState(), []);
        Assert.Equal(ArtworkOrigin.Provider, first.Origin);
        Assert.Equal(ArtworkOrigin.ProviderCache, second.Origin);
        Assert.Equal(1, handler.RequestCount);
        Assert.True(File.Exists(first.Path));

        var fallbackHandler = new StubHttpMessageHandler(request => request.RequestUri!.Host == "example.invalid"
            ? new HttpResponseMessage(System.Net.HttpStatusCode.NotFound)
            : request.RequestUri.AbsoluteUri == "https://dlss-swapper-downloads.beeradmoore.com/images/covers/battlenet/fenris.webp"
                ? TestSupport.ImageResponse("fallback-fixture"u8.ToArray(), "image/webp")
                : throw new InvalidOperationException("Unexpected artwork source"));
        using var fallbackHttp = new HttpClient(fallbackHandler);
        using var fallback = new ArtworkService(fallbackHttp, new RecordingArtworkProcessor(), Path.Combine(temporary.Path, "fallback"));
        first = await fallback.ResolveAsync(game, new LinuxLibraryState(), []);
        second = await fallback.ResolveAsync(game, new LinuxLibraryState(), []);
        Assert.Equal(ArtworkOrigin.Provider, first.Origin);
        Assert.Equal(ArtworkOrigin.ProviderCache, second.Origin);
        Assert.Equal(2, fallbackHandler.RequestCount);
    }

    [Fact]
    public async Task UbisoftArtwork_ThumbnailResolutionAndCaching()
    {
        const string expected = "https://ubistatic3-a.akamaihd.net/orbit/uplay_launcher_3_0/assets/cover.PNG";
        Assert.Equal(expected, UbisoftPrefixDiscovery.ResolveCover("cover.PNG", null));
        Assert.Equal(
            expected,
            UbisoftPrefixDiscovery.ResolveCover("cover_key", new Dictionary<string, Dictionary<string, string>>
                { ["default"] = new() { ["cover_key"] = "cover.PNG" } }));
        Assert.Null(UbisoftPrefixDiscovery.ResolveCover(null, null));
        Assert.Null(UbisoftPrefixDiscovery.ResolveCover("missing", new Dictionary<string, Dictionary<string, string>>()));
        using var temporary = new TemporaryDirectory();
        var game = new SelectedGame("Ubisoft fixture", temporary.Path, null)
            { ProviderIdentity = new(GameProvider.Ubisoft, "42"), CoverUrl = expected };
        var handler = new StubHttpMessageHandler(request => request.RequestUri!.AbsoluteUri == expected
            ? TestSupport.ImageResponse("ubisoft-fixture"u8.ToArray(), "image/png")
            : throw new InvalidOperationException("Unexpected Ubisoft artwork source"));
        using var http = new HttpClient(handler);
        using var service = new ArtworkService(http, new RecordingArtworkProcessor(), Path.Combine(temporary.Path, "cache"));
        var first = await service.ResolveAsync(game, new LinuxLibraryState(), []);
        var second = await service.ResolveAsync(game, new LinuxLibraryState(), []);
        Assert.Equal(ArtworkOrigin.Provider, first.Origin);
        Assert.Equal(ArtworkOrigin.ProviderCache, second.Origin);
        Assert.Equal(1, handler.RequestCount);
        Assert.True(File.Exists(first.Path));
    }

    [Fact]
    public async Task EaArtwork_CatalogMatchingAndCache()
    {
        using var temporary = new TemporaryDirectory();
        using var input = new MemoryStream(Encoding.UTF8.GetBytes("""
            [{"title":"Fixture One","packArtImage":{"path":"https://example.invalid/pack.png"},"keyArtImage":{"path":"https://example.invalid/key.png"},"logoImage":{"path":"https://example.invalid/logo.png"}},
             {"title":"Fixture Two","keyArtImage":{"path":"https://example.invalid/key.png"},"logoImage":{"path":"https://example.invalid/logo.png"}},
             {"title":"Fixture Three","logoImage":{"path":"https://example.invalid/logo.png"}}]
            """));
        var catalog = EaArtworkCatalog.Read(input);
        Assert.Equal("https://example.invalid/pack.png", catalog.FindCover("Fixture One"));
        Assert.Equal("https://example.invalid/key.png", catalog.FindCover("Fixture Two"));
        Assert.Equal("https://example.invalid/logo.png", catalog.FindCover("Fixture Three"));
        Assert.Null(catalog.FindCover("zzzzzzzzzzzz"));
        Assert.Null(catalog.FindCover(""));
        Assert.Null(EaArtworkCatalog.LoadDefault().Warning);
        var handler = new StubHttpMessageHandler(request =>
        {
            Assert.Equal("https://example.invalid/pack.png", request.RequestUri!.AbsoluteUri);
            return TestSupport.ImageResponse("fixture"u8.ToArray(), "image/png");
        });
        using var http = new HttpClient(handler);
        using var service = new ArtworkService(http, new RecordingArtworkProcessor(), temporary.Path, eaCatalog: catalog);
        var game = new SelectedGame("Fixture One", temporary.Path, null) { ProviderIdentity = new(GameProvider.Ea, "offer-id") };
        var first = await service.ResolveAsync(game, new LinuxLibraryState(), []);
        var second = await service.ResolveAsync(game, new LinuxLibraryState(), []);
        Assert.Equal(ArtworkOrigin.Provider, first.Origin);
        Assert.Equal(ArtworkOrigin.ProviderCache, second.Origin);
        Assert.Equal(1, handler.RequestCount);
    }

    [Fact]
    public async Task EaLocalArtwork_FallbackAndContentCache()
    {
        using var temporary = new TemporaryDirectory();
        var icon = Path.Combine(temporary.Path, "cover.PNG");
        File.WriteAllText(icon, "first fixture");
        using var input = new MemoryStream("[]"u8.ToArray());
        using var http = new HttpClient(new StubHttpMessageHandler(_ => throw new InvalidOperationException("Local EA cover reached the network")));
        using var service = new ArtworkService(http, new RecordingArtworkProcessor(), Path.Combine(temporary.Path, "cache"),
            eaCatalog: EaArtworkCatalog.Read(input));
        var game = new SelectedGame("EA fixture", temporary.Path, null)
            { ProviderIdentity = new(GameProvider.Ea, "offer"), LocalIconPath = icon };
        var first = await service.ResolveAsync(game, new LinuxLibraryState(), []);
        var second = await service.ResolveAsync(game, new LinuxLibraryState(), []);
        Assert.Equal(ArtworkOrigin.ProviderLocal, first.Origin);
        Assert.Equal(ArtworkOrigin.ProviderCache, second.Origin);
        Assert.Equal(first.Path, second.Path);
        File.WriteAllText(icon, "changed fixture");
        var changed = await service.ResolveAsync(game, new LinuxLibraryState(), []);
        Assert.NotEqual(first.Path, changed.Path);
        Assert.Equal("changed fixture", File.ReadAllText(icon));
        var executable = Path.Combine(temporary.Path, "fixture.exe");
        File.WriteAllBytes(executable, TestSupport.CreateIconPeFixture());
        var extracted = await service.ResolveAsync(game with { LocalIconPath = executable, LocalIconIndex = -10 }, new LinuxLibraryState(), []);
        Assert.Equal(ArtworkOrigin.ProviderLocal, extracted.Origin);
        Assert.Equal(1, File.ReadAllBytes(extracted.Path!)[2]);
        var library = new PersistentLibrary(new LibraryStateStore(Path.Combine(temporary.Path, "state")));
        var merged = library.Merge(new SteamDiscoveryResult([], []),
            [new ProviderGame(new(GameProvider.Ea, "offer"), "EA fixture", temporary.Path, "metadata") { LocalIconPath = icon }]);
        Assert.Equal(icon, Assert.Single(merged).LocalIconPath);
    }

    [Fact]
    public void IconReference_ParsingAndValidation()
    {
        var quoted = WindowsIconReference.Parse("\"C:\\Games\\A, B\\game.exe\", -42");
        Assert.Equal(@"C:\Games\A, B\game.exe", quoted.Path);
        Assert.Equal(-42, quoted.Index);
        Assert.Equal(new WindowsIconReference(@"C:\Games\game.exe", 0), WindowsIconReference.Parse(@"C:\Games\game.exe,0"));
        Assert.Equal(@"C:\Games\cover,art.png", WindowsIconReference.Parse(@"C:\Games\cover,art.png").Path);
        Assert.Equal(0, WindowsIconReference.Parse("\"C:\\Games\\cover.png\"").Index);
        foreach (var invalid in new[] { "", "\"unclosed", "\"path.exe\",bad", "path\0.exe", "\"path.exe\" trailing" })
        {
            Assert.Throws<FormatException>(() => WindowsIconReference.Parse(invalid));
        }
    }

    [Fact]
    public void PeIcons_ExtractionAndBounds()
    {
        var pe = TestSupport.CreateIconPeFixture();
        using var input = new MemoryStream(pe, writable: false);
        var ico = PeIconReader.Extract(input);
        Assert.Equal(1, ico[2]);
        Assert.Equal(1, ico[4]);
        Assert.Equal(22u, BitConverter.ToUInt32(ico, 18));
        Assert.Equal(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, ico.AsSpan(22, 8).ToArray());
        input.Position = 0;
        Assert.Equal(ico, PeIconReader.Extract(input, -10));
        foreach (var index in new[] { 1, -11, int.MinValue })
        {
            input.Position = 0;
            Assert.Throws<InvalidDataException>(() => PeIconReader.Extract(input, index));
        }

        var broken = pe.ToArray();
        broken[0x320 + 18] = 2;
        Assert.Throws<InvalidDataException>(() => PeIconReader.Extract(new MemoryStream(broken)));
        broken = pe.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(broken.AsSpan(512 + 20), 0x8fffffff);
        Assert.Throws<InvalidDataException>(() => PeIconReader.Extract(new MemoryStream(broken)));
        Assert.Equal(TestSupport.CreateIconPeFixture(), pe);
    }

    [Fact]
    public void IconDecoding_Pe32Pe32PlusNamedPngAndDib()
    {
        foreach (var pe64 in new[] { false, true })
        foreach (var dib in new[] { false, true })
        foreach (var named in new[] { false, true })
        {
            using var stream = new MemoryStream(TestSupport.CreateIconPeFixture(pe64, dib, named));
            var ico = PeIconReader.Extract(stream);
            using var bitmap = SKBitmap.Decode(ico);
            Assert.NotNull(bitmap);
            Assert.Equal(1, bitmap.Width);
            Assert.Equal(1, bitmap.Height);
            if (dib)
            {
                Assert.Equal(255, bitmap.GetPixel(0, 0).Red);
                Assert.Equal(255, bitmap.GetPixel(0, 0).Alpha);
            }
        }

        var multi = TestSupport.CreateIconPeFixture();
        Array.Resize(ref multi, 2048);
        void W16(int offset, ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(multi.AsSpan(offset), value);
        void W32(int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(multi.AsSpan(offset), value);
        W32(0x98 + 116, 1536);
        W32(0x178 + 8, 1536);
        W32(0x178 + 16, 1536);
        multi.AsSpan(512 + 56, 24).CopyTo(multi.AsSpan(512 + 700));
        W16(512 + 32 + 14, 2);
        W32(512 + 52, 0x80000000u + 700);
        W32(512 + 56, 2);
        W32(512 + 60, 0x80000000u + 512);
        W16(512 + 512 + 14, 1);
        W32(512 + 528, 1033);
        W32(512 + 532, 544);
        W32(512 + 544, 0x1000 + 600);
        W32(512 + 548, 48);
        TestSupport.CreateIconPeFixture(dib: true).AsSpan(0x380, 48).CopyTo(multi.AsSpan(512 + 600));
        W32(512 + 148, 34);
        W16(0x320 + 4, 2);
        multi.AsSpan(0x320 + 6, 14).CopyTo(multi.AsSpan(0x320 + 20));
        W32(0x320 + 28, 48);
        W16(0x320 + 32, 2);
        var extracted = PeIconReader.Extract(new MemoryStream(multi));
        var firstLength = BitConverter.ToInt32(extracted, 14);
        Assert.Equal((ushort)2, BitConverter.ToUInt16(extracted, 4));
        Assert.Equal(38, BitConverter.ToInt32(extracted, 18));
        Assert.Equal(38 + firstLength, BitConverter.ToInt32(extracted, 34));
        Assert.Equal(multi.AsSpan(0x380, firstLength).ToArray(), extracted.AsSpan(38, firstLength).ToArray());
        Assert.Equal(multi.AsSpan(512 + 600, 48).ToArray(), extracted.AsSpan(38 + firstLength, 48).ToArray());
        using var decodedMulti = SKBitmap.Decode(extracted);
        Assert.NotNull(decodedMulti);
        Assert.Equal(1, decodedMulti.Width);
        Assert.Equal(1, decodedMulti.Height);
    }
}
