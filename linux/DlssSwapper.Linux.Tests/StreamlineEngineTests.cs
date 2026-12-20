using System.IO.Compression;
using DLSS_Swapper.Data.Streamline;
using DlssSwapper.Linux.Cli.Core;
using Xunit;

namespace DlssSwapper.Linux.Tests;

public sealed class StreamlineEngineTests
{
    [Fact]
    public void SelectedStreamlineWorkflow_ApplyRestoreAndStaleSnapshot()
    {
        using var temporary = new TemporaryDirectory();
        var game = Directory.CreateDirectory(Path.Combine(temporary.Path, "game")).FullName;
        var package = Directory.CreateDirectory(Path.Combine(temporary.Path, "package")).FullName;
        foreach (var name in StreamlineComponentSet.FileNames)
        {
            File.WriteAllBytes(Path.Combine(package, name), StreamlineSafetyTests.DllBytes("new:" + name));
        }

        var selected = Path.Combine(game, "sl.common.dll");
        var other = Path.Combine(game, "sl.reflex.dll");
        File.WriteAllBytes(selected, StreamlineSafetyTests.DllBytes("original"));
        File.WriteAllBytes(other, StreamlineSafetyTests.DllBytes("untouched"));
        var preview = StreamlineWorkflow.Preview(game, package).SelectTargets([selected]);
        var result = StreamlineWorkflow.ApplySelection(game, package, preview, false);
        Assert.True(result.Success);
        Assert.Equal(1, result.ComponentCount);
        Assert.Equal("untouched", StreamlineSafetyTests.ReadLabel(other));
        var restore = StreamlineWorkflow.Preview(game, package).SelectTargets([selected]);
        Assert.True(StreamlineWorkflow.ApplySelection(game, package, restore, true).Success);
        Assert.Equal("original", StreamlineSafetyTests.ReadLabel(selected));
        Assert.True(File.Exists(selected + StreamlineComponentSet.BackupSuffix));
        var stale = StreamlineWorkflow.Preview(game, package).SelectTargets([selected]);
        File.WriteAllBytes(selected, StreamlineSafetyTests.DllBytes("external change"));
        Assert.False(StreamlineWorkflow.ApplySelection(game, package, stale, false).Success);
        Assert.Equal("external change", StreamlineSafetyTests.ReadLabel(selected));
    }

    [Fact]
    public void StreamlineProductionExtraction_SelectsProductionBinariesOnly()
    {
        using var temporary = new TemporaryDirectory();
        var archivePath = Path.Combine(temporary.Path, "streamline.zip");
        using (var archive = ZipFile.Open(archivePath, ZipArchiveMode.Create))
        {
            foreach (var fileName in StreamlineComponentSet.FileNames)
            {
                using (var output = archive.CreateEntry($"bin/x64/{fileName}").Open())
                {
                    output.Write(StreamlineSafetyTests.DllBytes($"production:{fileName}"));
                }

                TestSupport.WriteZipEntry(archive, $"bin/x64/development/{fileName}", $"development:{fileName}");
            }
        }

        var destination = Path.Combine(temporary.Path, "staged");
        var extracted = StreamlineComponentSet.ExtractProductionFiles(archivePath, destination);
        Assert.Equal(StreamlineComponentSet.FileNames.Count, extracted.Count);
        foreach (var path in extracted)
        {
            Assert.StartsWith("production:", StreamlineSafetyTests.ReadLabel(path), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void StreamlineTransactionalUpdate_RollbackAndOriginalRestore()
    {
        using var temporary = new TemporaryDirectory();
        var gameRoot = Directory.CreateDirectory(Path.Combine(temporary.Path, "game")).FullName;
        var sourceOne = Directory.CreateDirectory(Path.Combine(temporary.Path, "sdk-one")).FullName;
        var sourceTwo = Directory.CreateDirectory(Path.Combine(temporary.Path, "sdk-two")).FullName;
        var names = StreamlineComponentSet.FileNames.Take(3).ToArray();
        var targets = new List<string>();
        foreach (var fileName in names)
        {
            var target = Path.Combine(gameRoot, fileName);
            StreamlineSafetyTests.WriteDll(target, $"original:{fileName}");
            StreamlineSafetyTests.WriteDll(Path.Combine(sourceOne, fileName), $"release-one:{fileName}");
            StreamlineSafetyTests.WriteDll(Path.Combine(sourceTwo, fileName), $"release-two:{fileName}");
            targets.Add(target);
        }

        var first = StreamlineComponentSet.UpdateExisting(sourceOne, targets);
        Assert.True(first.Success, first.Message);
        foreach (var target in targets)
        {
            Assert.StartsWith("release-one:", StreamlineSafetyTests.ReadLabel(target), StringComparison.Ordinal);
            Assert.StartsWith("original:", StreamlineSafetyTests.ReadLabel(target + StreamlineComponentSet.BackupSuffix), StringComparison.Ordinal);
        }

        var second = StreamlineComponentSet.UpdateExisting(sourceTwo, targets);
        Assert.True(second.Success, second.Message);
        foreach (var target in targets)
        {
            Assert.StartsWith("release-two:", StreamlineSafetyTests.ReadLabel(target), StringComparison.Ordinal);
            Assert.StartsWith("original:", StreamlineSafetyTests.ReadLabel(target + StreamlineComponentSet.BackupSuffix), StringComparison.Ordinal);
        }

        var failed = StreamlineComponentSet.UpdateExisting(
            sourceOne,
            targets,
            (index, _) =>
            {
                if (index == 1)
                {
                    throw new IOException("Injected replacement failure.");
                }
            });
        Assert.False(failed.Success);
        Assert.All(targets, target => Assert.StartsWith("release-two:", StreamlineSafetyTests.ReadLabel(target), StringComparison.Ordinal));

        var restored = StreamlineComponentSet.RestoreOriginals(targets);
        Assert.True(restored.Success, restored.Message);
        foreach (var target in targets)
        {
            Assert.StartsWith("original:", StreamlineSafetyTests.ReadLabel(target), StringComparison.Ordinal);
            Assert.True(File.Exists(target + StreamlineComponentSet.BackupSuffix));
        }
    }

    [Fact]
    public void Streamline_DanglingSymlinkLockOrTargetRejected()
    {
        using var temporary = new TemporaryDirectory("lle-sl-dangling-");
        var game = Directory.CreateDirectory(Path.Combine(temporary.Path, "game")).FullName;
        var sdk = Directory.CreateDirectory(Path.Combine(temporary.Path, "sdk")).FullName;
        var target = Path.Combine(game, "sl.common.dll");
        StreamlineSafetyTests.WriteDll(target, "old");
        StreamlineSafetyTests.WriteDll(Path.Combine(sdk, "sl.common.dll"), "new");

        var lockPath = Path.Combine(game, ".streamline-operation.lock");
        var danglingTarget = Path.Combine(temporary.Path, "nonexistent-lock-target");
        try
        {
            File.CreateSymbolicLink(lockPath, danglingTarget);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return;
        }

        var lockRejected = StreamlineComponentSet.UpdateExisting(sdk, [target], boundaryRoot: game);
        Assert.False(lockRejected.Success);
        Assert.Contains("Linked", lockRejected.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("old", StreamlineSafetyTests.ReadLabel(target));

        File.Delete(lockPath);
        File.Delete(target);
        File.CreateSymbolicLink(target, Path.Combine(temporary.Path, "nonexistent-dll-target"));
        var targetRejected = StreamlineComponentSet.UpdateExisting(sdk, [target], boundaryRoot: game);
        Assert.False(targetRejected.Success);
        Assert.Contains("Linked", targetRejected.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Streamline_SymlinkedAncestorAboveBoundaryRootAllowed()
    {
        using var temporary = new TemporaryDirectory("lle-sl-ancestor-");
        var realHome = Directory.CreateDirectory(Path.Combine(temporary.Path, "var", "home")).FullName;
        var linkedHome = Path.Combine(temporary.Path, "home");
        try
        {
            Directory.CreateSymbolicLink(linkedHome, realHome);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return;
        }

        var realGame = Directory.CreateDirectory(Path.Combine(realHome, "game")).FullName;
        var realSdk = Directory.CreateDirectory(Path.Combine(realHome, "sdk")).FullName;
        StreamlineSafetyTests.WriteDll(Path.Combine(realGame, "sl.common.dll"), "old");
        StreamlineSafetyTests.WriteDll(Path.Combine(realSdk, "sl.common.dll"), "new");

        // Access both game and SDK through the symlinked ancestor above boundaryRoot (like /home -> /var/home).
        var gameViaLink = Path.Combine(linkedHome, "game");
        var sdkViaLink = Path.Combine(linkedHome, "sdk");
        var targetViaLink = Path.Combine(gameViaLink, "sl.common.dll");

        var result = StreamlineComponentSet.UpdateExisting(sdkViaLink, [targetViaLink], boundaryRoot: gameViaLink);
        Assert.True(result.Success, result.Message);
        Assert.Equal("new", StreamlineSafetyTests.ReadLabel(targetViaLink));
    }

    [Fact]
    public void Streamline_MixedCaseZipExtractsToCanonicalLowercaseAndUpdates()
    {
        using var temporary = new TemporaryDirectory("lle-sl-case-");
        var archivePath = Path.Combine(temporary.Path, "mixed-case.zip");
        using (var archive = ZipFile.Open(archivePath, ZipArchiveMode.Create))
        {
            foreach (var (entryName, label) in new[]
                     {
                         ("bin/x64/SL.Common.dll", "new-common"),
                         ("bin/x64/SL.Interposer.DLL", "new-interposer"),
                     })
            {
                using var output = archive.CreateEntry(entryName).Open();
                output.Write(StreamlineSafetyTests.DllBytes(label));
            }
        }

        var packageDir = Path.Combine(temporary.Path, "pkg");
        var extracted = StreamlineComponentSet.ExtractProductionFiles(archivePath, packageDir);
        Assert.Equal(2, extracted.Count);
        Assert.Contains(Path.Combine(packageDir, "sl.common.dll"), extracted);
        Assert.Contains(Path.Combine(packageDir, "sl.interposer.dll"), extracted);
        Assert.True(File.Exists(Path.Combine(packageDir, "sl.common.dll")));
        Assert.True(File.Exists(Path.Combine(packageDir, "sl.interposer.dll")));

        var gameDir = Directory.CreateDirectory(Path.Combine(temporary.Path, "game")).FullName;
        var commonTarget = Path.Combine(gameDir, "sl.common.dll");
        StreamlineSafetyTests.WriteDll(commonTarget, "old-common");
        var result = StreamlineComponentSet.UpdateExisting(packageDir, [commonTarget], boundaryRoot: gameDir);
        Assert.True(result.Success, result.Message);
        Assert.Equal("new-common", StreamlineSafetyTests.ReadLabel(commonTarget));
    }

    [Fact]
    public void Streamline_PreCommitAbortCleansUpNewlyCreatedBackups()
    {
        using var temporary = new TemporaryDirectory("lle-sl-backup-cleanup-");
        var game = Directory.CreateDirectory(Path.Combine(temporary.Path, "game")).FullName;
        var sdk = Directory.CreateDirectory(Path.Combine(temporary.Path, "sdk")).FullName;
        var firstTarget = Path.Combine(game, "sl.common.dll");
        var secondTarget = Path.Combine(game, "sl.interposer.dll");
        StreamlineSafetyTests.WriteDll(firstTarget, "old-common");
        StreamlineSafetyTests.WriteDll(secondTarget, "old-interposer");
        StreamlineSafetyTests.WriteDll(secondTarget + StreamlineComponentSet.BackupSuffix, "preexisting-backup");
        StreamlineSafetyTests.WriteDll(Path.Combine(sdk, "sl.common.dll"), "new-common");
        StreamlineSafetyTests.WriteDll(Path.Combine(sdk, "sl.interposer.dll"), "new-interposer");

        var failed = StreamlineComponentSet.UpdateExisting(
            sdk,
            [firstTarget, secondTarget],
            (index, _) =>
            {
                if (index == 0)
                {
                    throw new IOException("Abort before first replacement.");
                }
            },
            boundaryRoot: game);

        Assert.False(failed.Success);
        Assert.False(StreamlineComponentSet.HasPendingRecovery(game));
        Assert.Equal("old-common", StreamlineSafetyTests.ReadLabel(firstTarget));
        Assert.Equal("old-interposer", StreamlineSafetyTests.ReadLabel(secondTarget));
        Assert.False(File.Exists(firstTarget + StreamlineComponentSet.BackupSuffix));
        Assert.Equal("preexisting-backup", StreamlineSafetyTests.ReadLabel(secondTarget + StreamlineComponentSet.BackupSuffix));
    }

    [Fact]
    public void StreamlineWorkflow_EnforcesVerifierUnlessAllowUntrusted()
    {
        using var temporary = new TemporaryDirectory("lle-sl-workflow-auth-");
        var game = Directory.CreateDirectory(Path.Combine(temporary.Path, "game")).FullName;
        var package = Directory.CreateDirectory(Path.Combine(temporary.Path, "package")).FullName;
        foreach (var name in StreamlineComponentSet.FileNames)
        {
            StreamlineSafetyTests.WriteDll(Path.Combine(package, name), "new");
        }

        var target = Path.Combine(game, "sl.common.dll");
        StreamlineSafetyTests.WriteDll(target, "old");
        var preview = StreamlineWorkflow.Preview(game, package).SelectTargets([target]);
        var verifier = new FixtureSignatureVerifier(false, "Untrusted SDK component.");

        var rejectedSelection = StreamlineWorkflow.ApplySelection(game, package, preview, false, verifier: verifier, allowUntrusted: false);
        Assert.False(rejectedSelection.Success);
        Assert.Equal("old", StreamlineSafetyTests.ReadLabel(target));
        Assert.Equal(1, verifier.CallCount);

        var rejectedExecute = StreamlineWorkflow.Execute(game, "update", package, verifier: verifier, allowUntrusted: false);
        Assert.False(rejectedExecute.Success);
        Assert.Equal("old", StreamlineSafetyTests.ReadLabel(target));
        Assert.Equal(2, verifier.CallCount);

        var allowedSelection = StreamlineWorkflow.ApplySelection(game, package, preview, false, verifier: verifier, allowUntrusted: true);
        Assert.True(allowedSelection.Success, allowedSelection.Message);
        Assert.Equal("new", StreamlineSafetyTests.ReadLabel(target));
    }

    [Fact]
    public async Task BatchUpdateWorkflow_EnforcesVerifierUnlessAllowUntrusted()
    {
        using var temporary = new TemporaryDirectory("lle-batch-auth-");
        var game = Directory.CreateDirectory(Path.Combine(temporary.Path, "game")).FullName;
        var package = Directory.CreateDirectory(Path.Combine(temporary.Path, "package")).FullName;
        foreach (var name in StreamlineComponentSet.FileNames)
        {
            StreamlineSafetyTests.WriteDll(Path.Combine(package, name), "new");
        }

        var slTarget = Path.Combine(game, "sl.common.dll");
        StreamlineSafetyTests.WriteDll(slTarget, "old");
        var dllTarget = Path.Combine(game, "nvngx_dlssg.dll");
        var oldDll = StreamlineSafetyTests.DllBytes("old-dll");
        var newDll = StreamlineSafetyTests.DllBytes("new-dll");
        File.WriteAllBytes(dllTarget, oldDll);
        var payloadPath = Path.Combine(temporary.Path, "payload.dll");
        File.WriteAllBytes(payloadPath, newDll);
        var candidate = TestSupport.Candidate(DllType.DlssFrameGeneration, "3.0.0.0", newDll);
        var scan = new ScanResult(
            new SelectedGame("Game", game, null),
            [new DetectedDll(candidate.Type, dllTarget, "nvngx_dlssg.dll", DllScanner.ComputeMd5(dllTarget), "2.0.0.0")],
            []);
        var verifier = new FixtureSignatureVerifier(false, "Signature invalid.");

        var rejectedPlan = await BatchUpdateWorkflow.PrepareAsync(
            [scan],
            new Dictionary<DllType, DllCatalogEntry> { [candidate.Type] = candidate },
            ["sl.common.dll"],
            _ => Task.FromResult(package),
            CancellationToken.None,
            verifier: verifier,
            allowUntrusted: false);
        var rejectedResults = await BatchUpdateWorkflow.ApplyAsync(
            rejectedPlan,
            (_, _) => Task.FromResult(payloadPath),
            CancellationToken.None,
            verifier: verifier,
            allowUntrusted: false);

        Assert.Equal(2, rejectedResults.Count);
        Assert.All(rejectedResults, result => Assert.False(result.Success));
        Assert.Equal("old", StreamlineSafetyTests.ReadLabel(slTarget));
        Assert.Equal(oldDll, File.ReadAllBytes(dllTarget));

        var allowedPlan = await BatchUpdateWorkflow.PrepareAsync(
            [scan],
            new Dictionary<DllType, DllCatalogEntry> { [candidate.Type] = candidate },
            ["sl.common.dll"],
            _ => Task.FromResult(package),
            CancellationToken.None,
            verifier: verifier,
            allowUntrusted: true);
        var allowedResults = await BatchUpdateWorkflow.ApplyAsync(
            allowedPlan,
            (_, _) => Task.FromResult(payloadPath),
            CancellationToken.None,
            verifier: verifier,
            allowUntrusted: true);

        Assert.Equal(2, allowedResults.Count);
        Assert.All(allowedResults, result => Assert.True(result.Success));
        Assert.Equal("new", StreamlineSafetyTests.ReadLabel(slTarget));
        Assert.Equal(newDll, File.ReadAllBytes(dllTarget));
    }
}
