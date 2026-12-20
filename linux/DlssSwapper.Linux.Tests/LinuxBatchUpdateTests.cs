using DlssSwapper.Linux.Cli.Core;
using DLSS_Swapper.Data.Streamline;
using Xunit;

namespace DlssSwapper.Linux.Tests;

public sealed class LinuxBatchUpdateTests
{
    [Fact]
    public async Task CombinedBatch_AcquisitionSelectionAndFailureIsolation()
    {
        var temporary = Directory.CreateTempSubdirectory("lle-linux-batch-");
        try
        {
            var package = Directory.CreateDirectory(Path.Combine(temporary.FullName, "package")).FullName;
            foreach (var name in StreamlineComponentSet.FileNames)
            {
                StreamlineSafetyTests.WriteDll(Path.Combine(package, name), "new");
            }

            var scans = Enumerable.Range(1, 2).Select(index =>
            {
                var root = Directory.CreateDirectory(Path.Combine(temporary.FullName, $"game{index}")).FullName;
                StreamlineSafetyTests.WriteDll(Path.Combine(root, "sl.common.dll"), "old");
                StreamlineSafetyTests.WriteDll(Path.Combine(root, "sl.reflex.dll"), "keep");
                return new ScanResult(new SelectedGame($"Game {index}", root, null), [], []);
            }).ToArray();
            var acquisitions = 0;
            Task<string> Acquire(CancellationToken token) { acquisitions++; return Task.FromResult(package); }
            var plan = await BatchUpdateWorkflow.PrepareAsync(scans, new Dictionary<DllType, DllCatalogEntry>(), ["sl.common.dll"], Acquire, default);
            Assert.Equal(1, acquisitions);
            Assert.All(plan.Games, game => Assert.True(game.PartialStreamline));
            Assert.All(scans, scan => Assert.Equal("old", StreamlineSafetyTests.ReadLabel(Path.Combine(scan.Game.RootPath, "sl.common.dll"))));
            StreamlineSafetyTests.WriteDll(Path.Combine(scans[0].Game.RootPath, "sl.common.dll"), "external");
            var results = await BatchUpdateWorkflow.ApplyAsync(plan, (_, _) => throw new InvalidOperationException("unexpected DLL download"), default);
            Assert.Equal(2, results.Count);
            Assert.False(results[0].Success);
            Assert.True(results[1].Success);
            Assert.Equal("external", StreamlineSafetyTests.ReadLabel(Path.Combine(scans[0].Game.RootPath, "sl.common.dll")));
            Assert.Equal("new", StreamlineSafetyTests.ReadLabel(Path.Combine(scans[1].Game.RootPath, "sl.common.dll")));
            Assert.All(scans, scan => Assert.Equal("keep", StreamlineSafetyTests.ReadLabel(Path.Combine(scan.Game.RootPath, "sl.reflex.dll"))));
            var failed = await BatchUpdateWorkflow.PrepareAsync(scans, new Dictionary<DllType, DllCatalogEntry>(), ["sl.common.dll"], _ => throw new IOException("offline"), default);
            var failedResults = await BatchUpdateWorkflow.ApplyAsync(failed, (_, _) => throw new InvalidOperationException("unexpected DLL download"), default);
            Assert.Equal(2, failedResults.Count);
            Assert.All(failedResults, result =>
            {
                Assert.False(result.Success);
                Assert.Contains("offline", result.Message, StringComparison.Ordinal);
            });
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            var cancelledResults = await BatchUpdateWorkflow.ApplyAsync(plan, (_, _) => throw new InvalidOperationException("unexpected download"), cancelled.Token);
            Assert.Equal(2, cancelledResults.Count);
            Assert.All(cancelledResults, result => Assert.False(result.Success));
            acquisitions = 0;
            var noSelection = await BatchUpdateWorkflow.PrepareAsync(scans, new Dictionary<DllType, DllCatalogEntry>(), [], Acquire, default);
            Assert.Equal(0, acquisitions);
            Assert.All(noSelection.Games, game => Assert.Null(game.Streamline));

            var dll = Path.Combine(scans[0].Game.RootPath, "libxess.dll");
            File.WriteAllText(dll, "old ordinary DLL");
            var payload = Path.Combine(temporary.FullName, "payload.dll");
            File.WriteAllText(payload, "new ordinary DLL");
            var type = DllTypes.All.Single(family => family.FileName == "libxess.dll").Type;
            var entry = new DllCatalogEntry(type, "2.0", 2, DllScanner.ComputeMd5(payload), new string('0', 32), new Uri("https://example.invalid/payload.zip"), 1, 1, true, false);
            var ordinaryScan = scans[0] with { Dlls = [new DetectedDll(type, dll, "libxess.dll", DllScanner.ComputeMd5(dll), "1.0")] };
            var combined = await BatchUpdateWorkflow.PrepareAsync([ordinaryScan], new Dictionary<DllType, DllCatalogEntry> { [type] = entry }, ["sl.common.dll"], Acquire, default);
            var dllAcquired = 0;
            var combinedResults = await BatchUpdateWorkflow.ApplyAsync(combined, (_, _) => { dllAcquired++; return Task.FromResult(payload); }, default);
            Assert.Equal(1, dllAcquired);
            Assert.Equal("new ordinary DLL", File.ReadAllText(dll));
            Assert.Equal(2, combinedResults.Count);
            Assert.All(combinedResults, result => Assert.True(result.Success));
            File.WriteAllText(dll, "old ordinary DLL");
            var secondDll = Path.Combine(scans[1].Game.RootPath, "libxess.dll");
            File.WriteAllText(secondDll, "old ordinary DLL");
            var secondScan = scans[1] with { Dlls = [new DetectedDll(type, secondDll, "libxess.dll", DllScanner.ComputeMd5(secondDll), "1.0")] };
            var cancellationPlan = await BatchUpdateWorkflow.PrepareAsync([ordinaryScan, secondScan], new Dictionary<DllType, DllCatalogEntry> { [type] = entry }, [], Acquire, default);
            using var midway = new CancellationTokenSource();
            var calls = 0;
            var partialResults = await BatchUpdateWorkflow.ApplyAsync(cancellationPlan, (_, token) =>
            {
                if (++calls == 2) { midway.Cancel(); token.ThrowIfCancellationRequested(); }
                return Task.FromResult(payload);
            }, midway.Token);
            Assert.Equal(2, partialResults.Count);
            Assert.True(partialResults[0].Success);
            Assert.False(partialResults[1].Success);
            Assert.Equal("old ordinary DLL", File.ReadAllText(secondDll));
            File.WriteAllText(dll, "old ordinary DLL");
            var abortedCalls = 0;
            var aborted = await BatchUpdateWorkflow.ApplyAsync(cancellationPlan, (_, _) =>
            {
                abortedCalls++;
                throw new OperationCanceledException("download cancelled independently");
            }, default);
            Assert.Equal(1, abortedCalls);
            Assert.Equal(2, aborted.Count);
            Assert.All(aborted, result => Assert.False(result.Success));
            Assert.Equal("old ordinary DLL", File.ReadAllText(dll));
            Assert.Equal("old ordinary DLL", File.ReadAllText(secondDll));
            var invalidPackage = await BatchUpdateWorkflow.PrepareAsync(scans, new Dictionary<DllType, DllCatalogEntry>(), ["sl.common.dll"], _ => Task.FromResult(temporary.FullName), default);
            Assert.All(invalidPackage.Games, game => Assert.NotNull(game.StreamlineError));

            var language = new Translations("en-US");
            var text = (Dictionary<string, string>)language.Values;
            text["Linux_PlanUpdate"] = "PLAN {0}";
            text["Linux_OperationUpdated"] = "UPDATED {0}";
            text["Linux_OperationCancelled"] = "CANCELLED";
            text["Linux_BatchSdkFailed"] = "SDK FAILURE {0}";
            text["Linux_StreamlineUpdated"] = "SDK UPDATED {0}";
            var localized = await BatchUpdateWorkflow.PrepareAsync([ordinaryScan], new Dictionary<DllType, DllCatalogEntry> { [type] = entry }, [], Acquire, default, language);
            Assert.Equal("PLAN 2.0", Assert.Single(Assert.Single(localized.Games).Dlls).Message);
            var localizedResults = await BatchUpdateWorkflow.ApplyAsync(localized, (_, _) => Task.FromResult(payload), default, 2, language);
            Assert.Equal("UPDATED 2.0", Assert.Single(localizedResults).Message);
            Assert.Equal("new ordinary DLL", File.ReadAllText(dll));
            var localizedCancel = Assert.Single(await BatchUpdateWorkflow.ApplyAsync(localized, (_, _) => throw new InvalidOperationException("unexpected acquisition"), cancelled.Token, 2, language));
            Assert.Equal("CANCELLED", localizedCancel.Message);
            Assert.Equal(OperationOutcome.Cancelled, localizedCancel.EffectiveOutcome);
            var localizedFailure = await BatchUpdateWorkflow.PrepareAsync(scans, new Dictionary<DllType, DllCatalogEntry>(), ["sl.common.dll"], _ => throw new IOException("offline"), default, language);
            Assert.All(localizedFailure.Games, game => Assert.Equal("SDK FAILURE offline", game.StreamlineError));
            StreamlineSafetyTests.WriteDll(Path.Combine(scans[0].Game.RootPath, "sl.common.dll"), "old");
            var localizedSdk = await BatchUpdateWorkflow.PrepareAsync([scans[0]], new Dictionary<DllType, DllCatalogEntry>(), ["sl.common.dll"], Acquire, default, language);
            var localizedSdkResult = Assert.Single(await BatchUpdateWorkflow.ApplyAsync(localizedSdk, (_, _) => throw new InvalidOperationException("unexpected acquisition"), default, translations: language));
            Assert.Equal("SDK UPDATED 1", localizedSdkResult.Message);
            Assert.True(localizedSdkResult.Success);
            Assert.Equal("Update to 2.0.", Assert.Single(new UpdatePlanner().Plan([ordinaryScan], new Dictionary<DllType, DllCatalogEntry> { [type] = entry })).Message);

            // An SDK-only game must finish while an independent game's DLL
            // acquisition is waiting, not queue behind a global SDK phase.
            File.WriteAllText(dll, "old ordinary DLL");
            foreach (var scan in scans) StreamlineSafetyTests.WriteDll(Path.Combine(scan.Game.RootPath, "sl.common.dll"), "old");
            var concurrent = await BatchUpdateWorkflow.PrepareAsync([ordinaryScan, scans[1]],
                new Dictionary<DllType, DllCatalogEntry> { [type] = entry }, ["sl.common.dll"], Acquire, default);
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var operation = BatchUpdateWorkflow.ApplyAsync(concurrent, async (_, _) =>
            {
                entered.TrySetResult();
                await release.Task;
                return payload;
            }, default, 2);
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
                var target = Path.Combine(scans[1].Game.RootPath, "sl.common.dll");
                string ReadUpdatingLabel()
                {
                    using var stream = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    stream.Position = 512;
                    using var reader = new StreamReader(stream);
                    return reader.ReadToEnd().TrimEnd('\0');
                }

                var deadline = DateTime.UtcNow.AddSeconds(10);
                while (ReadUpdatingLabel() != "new" && DateTime.UtcNow < deadline)
                {
                    await Task.Delay(20);
                }

                Assert.Equal("new", ReadUpdatingLabel());
                Assert.False(operation.IsCompleted);
            }
            finally
            {
                release.TrySetResult();
                await operation.WaitAsync(TimeSpan.FromSeconds(20));
            }

            var concurrentResults = await operation;
            Assert.Equal(3, concurrentResults.Count);
            Assert.All(concurrentResults, result => Assert.True(result.Success));
            Assert.Equal(scans[0].Game, concurrentResults[0].Game);
            Assert.Equal(scans[1].Game, concurrentResults[2].Game);
        }
        finally
        {
            temporary.Delete(true);
        }
    }
}
