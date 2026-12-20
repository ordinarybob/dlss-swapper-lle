using System.IO.Compression;
using System.Security.Cryptography;
using DlssSwapper.Linux.Cli.Core;
using Xunit;

namespace DlssSwapper.Linux.Tests;

public sealed class DllWorkflowTests
{
    [Fact]
    public void Planning_DetectedFamilyAndCompatibility()
    {
        var game = new SelectedGame("Fixture", "/fixture", null);
        var dlssCandidate = TestSupport.Candidate(DllType.Dlss, "3.0.0.0", "A");
        var frameCandidate = TestSupport.Candidate(DllType.DlssFrameGeneration, "3.0.0.0", "B");
        var frameTarget = new DetectedDll(
            DllType.DlssFrameGeneration,
            "/fixture/nvngx_dlssg.dll",
            "nvngx_dlssg.dll",
            frameCandidate.Md5,
            "2.0.0.0");
        var detectedOnlyPlan = new UpdatePlanner().Plan(
            [new ScanResult(game, [frameTarget], [])],
            new Dictionary<DllType, DllCatalogEntry>
            {
                [DllType.Dlss] = dlssCandidate,
                [DllType.DlssFrameGeneration] = frameCandidate,
            });
        var current = Assert.Single(detectedOnlyPlan);
        Assert.Equal(DllType.DlssFrameGeneration, current.Family.Type);
        Assert.Equal(UpdatePlanStatus.AlreadyCurrent, current.Status);

        var mixedPlan = new UpdatePlanner().Plan(
            [
                new ScanResult(
                    game,
                    [
                        new DetectedDll(DllType.Dlss, "/fixture/a/nvngx_dlss.dll", "a/nvngx_dlss.dll", TestSupport.HashOf("one"), "1.5.0.0"),
                        new DetectedDll(DllType.Dlss, "/fixture/b/nvngx_dlss.dll", "b/nvngx_dlss.dll", TestSupport.HashOf("two"), "3.0.0.0"),
                    ],
                    []),
            ],
            new Dictionary<DllType, DllCatalogEntry> { [DllType.Dlss] = dlssCandidate });
        Assert.Equal(UpdatePlanStatus.Skipped, Assert.Single(mixedPlan).Status);

        var unknownPlan = new UpdatePlanner().Plan(
            [
                new ScanResult(
                    game,
                    [new DetectedDll(DllType.Dlss, "/fixture/nvngx_dlss.dll", "nvngx_dlss.dll", TestSupport.HashOf("unknown"), "unknown")],
                    []),
            ],
            new Dictionary<DllType, DllCatalogEntry> { [DllType.Dlss] = dlssCandidate });
        Assert.Equal(UpdatePlanStatus.Skipped, Assert.Single(unknownPlan).Status);
    }

    [Fact]
    public void Planner_DoesNotMutate()
    {
        using var temporary = new TemporaryDirectory();
        var targetPath = Path.Combine(temporary.Path, "nvngx_dlssg.dll");
        var original = "old"u8.ToArray();
        File.WriteAllBytes(targetPath, original);
        var candidate = TestSupport.Candidate(DllType.DlssFrameGeneration, "3.0.0.0", "new");
        var target = new DetectedDll(
            DllType.DlssFrameGeneration,
            targetPath,
            Path.GetFileName(targetPath),
            Convert.ToHexString(MD5.HashData(original)),
            "2.0.0.0");
        var plan = new UpdatePlanner().Plan(
            [new ScanResult(new SelectedGame("Fixture", temporary.Path, null), [target], [])],
            new Dictionary<DllType, DllCatalogEntry> { [candidate.Type] = candidate });
        Assert.Equal(UpdatePlanStatus.Ready, Assert.Single(plan).Status);
        Assert.Equal(original, File.ReadAllBytes(targetPath));
        Assert.False(File.Exists(targetPath + ".dlsss"));
    }

    [Fact]
    public async Task UpdateAndRestore_AdjacentBackupLifecycle()
    {
        using var temporary = new TemporaryDirectory();
        var original = "original"u8.ToArray();
        var replacement = "replacement"u8.ToArray();
        var targetPath = Path.Combine(temporary.Path, "nvngx_dlssg.dll");
        var payloadPath = Path.Combine(temporary.Path, "candidate.dll");
        File.WriteAllBytes(targetPath, original);
        File.WriteAllBytes(payloadPath, replacement);

        var game = new SelectedGame("Fixture", temporary.Path, null);
        var candidate = TestSupport.Candidate(DllType.DlssFrameGeneration, "3.0.0.0", replacement);
        var target = new DetectedDll(
            candidate.Type, targetPath, Path.GetFileName(targetPath), Convert.ToHexString(MD5.HashData(original)), "2.0.0.0");
        var plan = new UpdatePlanner().Plan(
            [new ScanResult(game, [target], [])],
            new Dictionary<DllType, DllCatalogEntry> { [candidate.Type] = candidate });
        var results = await DllOperations.ApplyUpdatesAsync(plan, (_, _) => Task.FromResult(payloadPath), CancellationToken.None);
        Assert.True(Assert.Single(results).Success);
        Assert.Equal(replacement, File.ReadAllBytes(targetPath));
        var backupPath = targetPath + ".dlsss";
        Assert.Equal(original, File.ReadAllBytes(backupPath));

        var secondReplacement = "replacement-two"u8.ToArray();
        var secondPayloadPath = Path.Combine(temporary.Path, "candidate-two.dll");
        File.WriteAllBytes(secondPayloadPath, secondReplacement);
        var secondCandidate = TestSupport.Candidate(DllType.DlssFrameGeneration, "3.1.0.0", secondReplacement);
        var secondTarget = target with { Md5 = candidate.Md5, Version = candidate.Version };
        var secondPlan = new UpdatePlanner().Plan(
            [new ScanResult(game, [secondTarget], [])],
            new Dictionary<DllType, DllCatalogEntry> { [secondCandidate.Type] = secondCandidate });
        var secondResults = await DllOperations.ApplyUpdatesAsync(secondPlan, (_, _) => Task.FromResult(secondPayloadPath), CancellationToken.None);
        Assert.True(Assert.Single(secondResults).Success);
        Assert.Equal(secondReplacement, File.ReadAllBytes(targetPath));
        Assert.Equal(original, File.ReadAllBytes(backupPath));

        var restore = new RestorePlanItem(game, DllTypes.Get(candidate.Type), backupPath, targetPath, Path.GetFileName(targetPath));
        var restoreResults = DllOperations.ApplyRestores([restore]);
        Assert.True(Assert.Single(restoreResults).Success);
        Assert.Equal(original, File.ReadAllBytes(targetPath));
        Assert.False(File.Exists(backupPath));
    }

    [Fact]
    public async Task DllOperations_ApplyUpdatesEnforcesVerifierUnlessAllowUntrusted()
    {
        using var temporary = new TemporaryDirectory("lle-dll-auth-");
        var original = StreamlineSafetyTests.DllBytes("original");
        var replacement = StreamlineSafetyTests.DllBytes("unsigned");
        var targetPath = Path.Combine(temporary.Path, "nvngx_dlssg.dll");
        var payloadPath = Path.Combine(temporary.Path, "unsigned.dll");
        File.WriteAllBytes(targetPath, original);
        File.WriteAllBytes(payloadPath, replacement);

        var game = new SelectedGame("Fixture", temporary.Path, null);
        var candidate = TestSupport.Candidate(DllType.DlssFrameGeneration, "3.0.0.0", replacement);
        var target = new DetectedDll(
            candidate.Type, targetPath, Path.GetFileName(targetPath), Convert.ToHexString(MD5.HashData(original)), "2.0.0.0");
        var plan = new UpdatePlanner().Plan(
            [new ScanResult(game, [target], [])],
            new Dictionary<DllType, DllCatalogEntry> { [candidate.Type] = candidate });

        var rejectingVerifier = new FixtureSignatureVerifier(false, "Unsigned test DLL.");
        var rejected = await DllOperations.ApplyUpdatesAsync(
            plan,
            (_, _) => Task.FromResult(payloadPath),
            CancellationToken.None,
            verifier: rejectingVerifier,
            allowUntrusted: false);
        Assert.False(Assert.Single(rejected).Success);
        Assert.Equal(1, rejectingVerifier.CallCount);
        Assert.Equal(original, File.ReadAllBytes(targetPath));
        Assert.False(File.Exists(targetPath + ".dlsss"));

        var allowed = await DllOperations.ApplyUpdatesAsync(
            plan,
            (_, _) => Task.FromResult(payloadPath),
            CancellationToken.None,
            verifier: rejectingVerifier,
            allowUntrusted: true);
        Assert.True(Assert.Single(allowed).Success);
        Assert.Equal(replacement, File.ReadAllBytes(targetPath));
    }

    [Fact]
    public async Task MutationBoundary_RejectsTamperingAndSymlinks()
    {
        using var temporary = new TemporaryDirectory();
        var gameRoot = Directory.CreateDirectory(Path.Combine(temporary.Path, "game")).FullName;
        var targetPath = Path.Combine(gameRoot, "nvngx_dlssg.dll");
        var payloadPath = Path.Combine(temporary.Path, "payload.dll");
        var original = "original"u8.ToArray();
        var expected = "expected"u8.ToArray();
        var mismatched = "mismatched"u8.ToArray();
        File.WriteAllBytes(targetPath, original);
        File.WriteAllBytes(payloadPath, mismatched);

        var game = new SelectedGame("Fixture", gameRoot, null);
        var candidate = TestSupport.Candidate(DllType.DlssFrameGeneration, "3.0.0.0", expected);
        var target = new DetectedDll(
            candidate.Type, targetPath, Path.GetFileName(targetPath), Convert.ToHexString(MD5.HashData(original)), "2.0.0.0");
        var plan = new UpdatePlanner().Plan(
            [new ScanResult(game, [target], [])],
            new Dictionary<DllType, DllCatalogEntry> { [candidate.Type] = candidate });

        var mismatchResults = await DllOperations.ApplyUpdatesAsync(plan, (_, _) => Task.FromResult(payloadPath), CancellationToken.None);
        Assert.False(Assert.Single(mismatchResults).Success);
        Assert.Equal(original, File.ReadAllBytes(targetPath));
        Assert.False(File.Exists(targetPath + ".dlsss"));

        File.WriteAllBytes(payloadPath, expected);
        var outsidePath = Path.Combine(temporary.Path, "outside.dll");
        var outside = "outside"u8.ToArray();
        File.WriteAllBytes(outsidePath, outside);
        var linkCreated = false;
        File.Delete(targetPath);
        try
        {
            File.CreateSymbolicLink(targetPath, outsidePath);
            linkCreated = true;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or PlatformNotSupportedException)
        {
            File.WriteAllBytes(targetPath, original);
        }

        if (linkCreated)
        {
            var linkResults = await DllOperations.ApplyUpdatesAsync(plan, (_, _) => Task.FromResult(payloadPath), CancellationToken.None);
            Assert.False(Assert.Single(linkResults).Success);
            Assert.Equal(outside, File.ReadAllBytes(outsidePath));
            Assert.False(File.Exists(targetPath + ".dlsss"));

            var backupPath = targetPath + ".dlsss";
            File.WriteAllBytes(backupPath, original);
            var restoreResults = DllOperations.ApplyRestores(
                [new RestorePlanItem(game, DllTypes.Get(candidate.Type), backupPath, targetPath, Path.GetFileName(targetPath))]);
            Assert.False(Assert.Single(restoreResults).Success);
            Assert.True(File.Exists(backupPath));
            Assert.Equal(outside, File.ReadAllBytes(outsidePath));
        }
    }

    [Fact]
    public async Task DllImportCommit_CacheDuplicatesPersistenceAndTrustBoundary()
    {
        using var temporary = new TemporaryDirectory();
        var knownBytes = StreamlineSafetyTests.DllBytes("known");
        var manifest = TestSupport.WriteManifest(temporary.Path, knownBytes);
        var catalog = DllCatalog.Load(manifest);
        var library = new PersistentLibrary(new LibraryStateStore(Path.Combine(temporary.Path, "state")));
        using var cache = new DownloadCache(cacheRoot: Path.Combine(temporary.Path, "cache"));
        var workflow = new DllImportWorkflow(catalog, cache, library, new FixtureSignatureVerifier(true));
        using (var input = new MemoryStream(knownBytes))
        {
            await workflow.ImportAsync("libxess.dll", input, default);
        }

        Assert.Empty(library.State.ImportedDlls);
        var bytes = StreamlineSafetyTests.DllBytes("unknown");
        var strictWorkflow = new DllImportWorkflow(catalog, cache, library, new FixtureSignatureVerifier(false));
        using (var input = new MemoryStream(bytes))
        {
            await Assert.ThrowsAsync<IOException>(() => strictWorkflow.ImportAsync("libxess.dll", input, default));
        }

        Assert.Empty(library.State.ImportedDlls);
        catalog.Policy = new(AllowUntrusted: true);
        using (var input = new MemoryStream(bytes))
        {
            await strictWorkflow.ImportAsync("libxess.dll", input, default);
        }

        using (var input = new MemoryStream(bytes))
        {
            await strictWorkflow.ImportAsync("libxess.dll", input, default);
        }

        Assert.Single(library.State.ImportedDlls);
        var imported = Assert.Single(new PersistentLibrary(new LibraryStateStore(library.StateDirectory)).State.ImportedDlls);
        Assert.True(imported.IsImported);
        Assert.Null(imported.DownloadUri);
        Assert.False(imported.IsSignatureValid);
        Assert.False((await cache.AcquireAsync(imported, default)).WasDownloaded);
        File.WriteAllText(cache.GetCachedPath(imported), "corrupt");
        Assert.False(cache.IsCached(imported));
        await Assert.ThrowsAsync<IOException>(() => cache.AcquireAsync(imported, default));

        // A stale settings writer must not publish a previously unknown cache payload.
        var staleLibrary = new PersistentLibrary(new LibraryStateStore(library.StateDirectory));
        library.UpdateState(state => state.AllowDebugDlls = !state.AllowDebugDlls);
        var otherBytes = StreamlineSafetyTests.DllBytes("stale import");
        var otherHash = Convert.ToHexString(MD5.HashData(otherBytes));
        using (var input = new MemoryStream(otherBytes))
        {
            await Assert.ThrowsAsync<IOException>(() =>
                new DllImportWorkflow(catalog, cache, staleLibrary, new FixtureSignatureVerifier(true)).ImportAsync("libxess.dll", input, default));
        }

        Assert.Null(catalog.FindByHash(imported.Type, otherHash));
        Assert.DoesNotContain(
            Directory.EnumerateFiles(Path.Combine(temporary.Path, "cache"), "*", SearchOption.AllDirectories),
            path => path.Contains(otherHash, StringComparison.Ordinal));

        // A cache-copy failure leaves a visible, repeatable record, never an installation success.
        var cacheBlocker = Path.Combine(temporary.Path, "blocked-cache");
        File.WriteAllText(cacheBlocker, "fixture blocker");
        using var blockedCache = new DownloadCache(cacheRoot: cacheBlocker);
        var currentLibrary = new PersistentLibrary(new LibraryStateStore(library.StateDirectory));
        IOException copyError;
        using (var input = new MemoryStream(otherBytes))
        {
            copyError = await Assert.ThrowsAsync<IOException>(() =>
                new DllImportWorkflow(catalog, blockedCache, currentLibrary, new FixtureSignatureVerifier(true)).ImportAsync("libxess.dll", input, default));
        }

        Assert.Contains("reimport", copyError.Message, StringComparison.Ordinal);
        Assert.Contains(currentLibrary.State.ImportedDlls, entry => entry.Md5 == otherHash);
        using (var input = new MemoryStream(otherBytes))
        {
            await new DllImportWorkflow(catalog, cache, currentLibrary, new FixtureSignatureVerifier(true)).ImportAsync("libxess.dll", input, default);
        }

        Assert.Equal(1, currentLibrary.State.ImportedDlls.Count(entry => entry.Md5 == otherHash));
        Assert.False((await cache.AcquireAsync(catalog.FindByHash(imported.Type, otherHash)!, default)).WasDownloaded);

        catalog.Policy = new();
        var verifiedBytes = StreamlineSafetyTests.DllBytes("verifier adapter fixture");
        var verifiedHash = Convert.ToHexString(MD5.HashData(verifiedBytes));
        using (var input = new MemoryStream(verifiedBytes))
        {
            await new DllImportWorkflow(catalog, cache, currentLibrary, new FixtureSignatureVerifier(true))
                .ImportAsync("libxess.dll", input, default);
        }

        Assert.Contains(catalog.GetEntries(imported.Type), entry => entry.Md5 == verifiedHash && entry.IsSignatureValid);
        var reopenedCatalog = DllCatalog.Load(manifest);
        foreach (var entry in new PersistentLibrary(new LibraryStateStore(library.StateDirectory)).State.ImportedDlls)
        {
            reopenedCatalog.AddImported(entry);
        }

        Assert.Contains(reopenedCatalog.GetEntries(imported.Type), entry => entry.Md5 == verifiedHash);
        using (var input = new MemoryStream(verifiedBytes))
        {
            await Assert.ThrowsAsync<IOException>(() =>
                new DllImportWorkflow(catalog, cache, currentLibrary, new FixtureSignatureVerifier(false)).ImportAsync("libxess.dll", input, default));
        }

        var unavailable = await new DllSignatureVerifier(Path.Combine(temporary.Path, "missing-verifier"))
            .VerifyAsync(manifest, default);
        Assert.False(unavailable.IsValid);
        Assert.Contains("unavailable", unavailable.Message, StringComparison.Ordinal);
        Assert.Equal(DllType.Dlss, NgxModelIdentity.Identify("NGX DL SuperSampling")?.Type);
        Assert.Equal(DllType.DlssRayReconstruction, NgxModelIdentity.Identify("NVIDIA DLSS Ray Reconstruction")?.Type);
        Assert.Equal(DllType.DlssFrameGeneration, NgxModelIdentity.Identify("NVIDIA DLSS-G MFGLW")?.Type);
        Assert.Null(NgxModelIdentity.Identify("unrelated"));
        catalog.Policy = new(AllowUntrusted: true);
        var modelPath = Path.Combine(temporary.Path, "unrelated.bin");
        File.WriteAllBytes(modelPath, verifiedBytes);
        var modelError = await Assert.ThrowsAsync<IOException>(() =>
            new DllImportWorkflow(catalog, cache, currentLibrary, new FixtureSignatureVerifier(true)).ImportModelAsync(modelPath, default));
        Assert.Contains("not a recognized", modelError.Message, StringComparison.Ordinal);
        var stateBefore = File.ReadAllBytes(new LibraryStateStore(library.StateDirectory).StatePath);
        var changedError = await Assert.ThrowsAsync<IOException>(() =>
            workflow.ImportModelAsync(modelPath, default, new string('0', 32)));
        Assert.Contains("changed after inspection", changedError.Message, StringComparison.Ordinal);
        using var stopped = new CancellationTokenSource();
        stopped.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            workflow.ImportModelAsync(Path.Combine(temporary.Path, "absent.bin"), stopped.Token));
        Assert.Equal(stateBefore, File.ReadAllBytes(new LibraryStateStore(library.StateDirectory).StatePath));
    }

    [Fact]
    public async Task DllImportCommit_CatalogMd5MatchDoesNotBypassSignatureVerification()
    {
        using var temporary = new TemporaryDirectory("lle-import-md5-bypass-");
        var knownBytes = StreamlineSafetyTests.DllBytes("known-md5-unsigned");
        var manifest = TestSupport.WriteManifest(temporary.Path, knownBytes);
        var catalog = DllCatalog.Load(manifest);
        Assert.False(catalog.Policy.AllowUntrusted);
        var library = new PersistentLibrary(new LibraryStateStore(Path.Combine(temporary.Path, "state")));
        using var cache = new DownloadCache(cacheRoot: Path.Combine(temporary.Path, "cache"));
        var verifier = new FixtureSignatureVerifier(false, "Signature invalid.");
        var workflow = new DllImportWorkflow(catalog, cache, library, verifier);

        using var input = new MemoryStream(knownBytes);
        await Assert.ThrowsAsync<IOException>(() => workflow.ImportAsync("libxess.dll", input, CancellationToken.None));
        Assert.Equal(1, verifier.CallCount);
        Assert.Empty(library.State.ImportedDlls);
    }

    [Fact]
    public async Task DllExport_ZipRoundTripAndDestinationPreservation()
    {
        using var temporary = new TemporaryDirectory();
        var bytes = StreamlineSafetyTests.DllBytes("export fixture");
        var catalog = DllCatalog.Load(TestSupport.WriteManifest(temporary.Path, bytes));
        using var cache = new DownloadCache(cacheRoot: Path.Combine(temporary.Path, "cache"));
        var entries = catalog.GetExportEntries().Take(2).ToArray();
        foreach (var entry in entries)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(cache.GetCachedPath(entry))!);
            File.WriteAllBytes(cache.GetCachedPath(entry), bytes);
        }

        var destination = Path.Combine(temporary.Path, "export.zip");
        Assert.Equal(2, await DllExportWorkflow.ExportAsync(entries, cache, destination, default));
        var imported = 0;
        var results = await DllImportSources.ReadAsync([destination], async (_, stream, token) =>
        {
            using var output = new MemoryStream();
            await stream.CopyToAsync(output, token);
            Assert.Equal(bytes, output.ToArray());
            imported++;
            return "fixture read";
        }, default);
        Assert.Equal(2, imported);
        Assert.All(results, result => Assert.True(result.Success));
        await DllExportWorkflow.ExportAsync([entries[0]], cache, destination, default);
        using (var single = ZipFile.OpenRead(destination))
        {
            Assert.Equal(DllTypes.Get(entries[0].Type).FileName, Assert.Single(single.Entries).FullName);
        }

        await DllExportWorkflow.ExportAsync([entries[0] with { IsImported = true }, entries[1]], cache, destination, default);
        using (var mixed = ZipFile.OpenRead(destination))
        {
            Assert.Equal(2, mixed.Entries.Count);
            Assert.Equal(1, mixed.Entries.Count(entry => entry.FullName.StartsWith("Imported/", StringComparison.Ordinal)));
        }

        var original = File.ReadAllBytes(destination);
        File.WriteAllText(cache.GetCachedPath(entries[0]), "corrupt");
        await Assert.ThrowsAsync<IOException>(() => DllExportWorkflow.ExportAsync(entries, cache, destination, default));
        Assert.Equal(original, File.ReadAllBytes(destination));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => DllExportWorkflow.ExportAsync(entries, cache, destination, cancelled.Token));
        Assert.Equal(original, File.ReadAllBytes(destination));
        Assert.Empty(Directory.EnumerateFiles(temporary.Path, "*.export-*"));
    }
}
