using System.Security.Cryptography;
using DLSS_Swapper.Data.Streamline;

namespace DlssSwapper.Linux.Cli.Core;

public sealed record BatchGamePlan(SelectedGame Game, IReadOnlyList<UpdatePlanItem> Dlls,
    StreamlinePreviewSnapshot? Streamline, string? StreamlineError, bool PartialStreamline);

public sealed record BatchUpdatePlan(IReadOnlyList<BatchGamePlan> Games, string? PackageDirectory);

/// <summary>One confirmed selection across DLL families and optional Streamline components.</summary>
public static class BatchUpdateWorkflow
{
    public static async Task<BatchUpdatePlan> PrepareAsync(IReadOnlyList<ScanResult> scans,
        IReadOnlyDictionary<DllType, DllCatalogEntry> candidates, IReadOnlyList<string> componentNames,
        Func<CancellationToken, Task<string>> acquirePackage, CancellationToken token, Translations? translations = null,
        IDllSignatureVerifier? verifier = null, bool allowUntrusted = false)
    {
        string T(string key, string fallback, params object?[] args) => translations?.Format(key, fallback, args) ?? string.Format(fallback, args);

        // Validate the selection even when no game contains these components.
        StreamlineBatchSelection.SelectPaths([], componentNames);
        var installed = new List<(ScanResult Scan, IReadOnlyList<string> Paths, int Total, string? Error)>();
        foreach (var scan in scans)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var all = componentNames.Count == 0 ? [] : StreamlineComponentSet.FindInstalled(StreamlineWorkflow.ValidateGameRoot(scan.Game.RootPath));
                installed.Add((scan, StreamlineBatchSelection.SelectPaths(all, componentNames), all.Count, null));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            { installed.Add((scan, [], 0, ex.Message)); }
        }
        string? package = null, acquisitionError = null;
        var selectedTargets = installed.SelectMany(item => item.Paths).ToArray();
        if (selectedTargets.Length > 0)
        {
            try
            {
                package = await acquirePackage(token).ConfigureAwait(false);
                StreamlineComponentSet.ValidatePackage(package);
                if (verifier is not null && !allowUntrusted)
                {
                    var (leases, sigError) = await StreamlineWorkflow.VerifyPackageSourcesAsync(
                        package, selectedTargets, verifier, allowUntrusted, translations, token).ConfigureAwait(false);
                    leases?.Dispose();
                    if (sigError is not null)
                    {
                        acquisitionError = sigError;
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { acquisitionError = T("Linux_BatchSdkFailed", "SDK download failed: {0}", ex.Message); }
        }
        var games = new List<BatchGamePlan>();
        foreach (var item in installed)
        {
            token.ThrowIfCancellationRequested();
            StreamlinePreviewSnapshot? preview = null;
            var error = item.Error ?? (item.Paths.Count > 0 ? acquisitionError : null);
            if (item.Paths.Count > 0 && error is null)
            {
                try
                {
                    if (StreamlineComponentSet.HasPendingRecovery(item.Scan.Game.RootPath))
                        throw new IOException(T("Linux_BatchRecoveryRequired", "Recover the interrupted Streamline operation before updating."));
                    preview = StreamlineWorkflow.Preview(item.Scan.Game.RootPath, package).SelectTargets(item.Paths);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                { error = ex.Message; }
            }
            games.Add(new(item.Scan.Game, new UpdatePlanner().Plan([item.Scan], candidates, translations), preview, error,
                item.Paths.Count > 0 && item.Paths.Count < item.Total));
        }
        return new(games, package);
    }

    public static async Task<IReadOnlyList<OperationResult>> ApplyAsync(BatchUpdatePlan plan,
        Func<DllCatalogEntry, CancellationToken, Task<string>> acquireDll, CancellationToken token, int concurrency = 1,
        Translations? translations = null, IDllSignatureVerifier? verifier = null, bool allowUntrusted = false)
    {
        if (concurrency is < 1 or > 26) throw new ArgumentOutOfRangeException(nameof(concurrency));
        using var verificationCache = new BatchVerificationCache(verifier, allowUntrusted, translations);
        if (concurrency == 1)
        {
            return await ApplySequentialAsync(plan, acquireDll, token, translations, verificationCache).ConfigureAwait(false);
        }

        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        async Task<string> Acquire(DllCatalogEntry entry, CancellationToken ct)
        {
            try { return await acquireDll(entry, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { cancellation.Cancel(); throw; }
        }

        // Pass CancellationToken.None to the scheduler so queued games still enter
        // ApplySequentialAsync and return explicit OperationOutcome.Cancelled results.
        var batches = await DlssSwapper.Shared.OverlappingRootScheduler.RunAsync(
            plan.Games,
            static game => game.Game.RootPath,
            concurrency,
            (game, _) => ApplySequentialAsync(new([game], plan.PackageDirectory), Acquire, cancellation.Token, translations, verificationCache),
            CancellationToken.None).ConfigureAwait(false);
        var results = new List<OperationResult>();
        foreach (var batch in batches)
        {
            results.AddRange(batch);
        }
        return results;
    }

    private static async Task<IReadOnlyList<OperationResult>> ApplySequentialAsync(BatchUpdatePlan plan,
        Func<DllCatalogEntry, CancellationToken, Task<string>> acquireDll, CancellationToken token, Translations? translations,
        BatchVerificationCache verificationCache)
    {
        string T(string key, string fallback, params object?[] args) => translations?.Format(key, fallback, args) ?? string.Format(fallback, args);

        var results = new List<OperationResult>();
        var cancelled = false;
        foreach (var game in plan.Games)
        {
            foreach (var item in game.Dlls)
            {
                if (item.Status != UpdatePlanStatus.Ready)
                {
                    results.Add(new(game.Game, item.Family.DisplayName, game.Game.RootPath,
                        item.Status == UpdatePlanStatus.AlreadyCurrent, item.Message,
                        item.Status == UpdatePlanStatus.AlreadyCurrent ? OperationOutcome.AlreadyCurrent : OperationOutcome.Skipped));
                    continue;
                }
                foreach (var target in item.Targets)
                {
                    if (cancelled || token.IsCancellationRequested)
                    { results.Add(new(game.Game, item.Family.DisplayName, target.RelativePath, false, T("Linux_OperationCancelled", "Not applied: cancelled."), OperationOutcome.Cancelled)); continue; }
                    try
                    {
                        // One target per call retains completed results if a later acquisition is cancelled.
                        results.AddRange(await DllOperations.ApplyUpdatesAsync([item with { Targets = [target] }], async (entry, ct) =>
                        {
                            var payload = await acquireDll(entry, ct).ConfigureAwait(false);
                            if (target.HasHash && !DllScanner.ComputeMd5(target.Path).Equals(target.Md5, StringComparison.OrdinalIgnoreCase))
                                throw new IOException(T("Linux_OperationChanged", "The installed file changed since confirmation. Review it and try again."));
                            await verificationCache.EnsureOrdinaryDllVerifiedAsync(entry, payload, ct).ConfigureAwait(false);
                            return payload;
                        }, token, translations, verifier: null, allowUntrusted: true).ConfigureAwait(false));
                    }
                    catch (OperationCanceledException)
                    { cancelled = true; results.Add(new(game.Game, item.Family.DisplayName, target.RelativePath, false, T("Linux_OperationCancelled", "Not applied: cancelled."), OperationOutcome.Cancelled)); }
                    catch (Exception ex)
                    { results.Add(new(game.Game, item.Family.DisplayName, target.RelativePath, false, ex.Message)); }
                }
            }
            if (game.StreamlineError is not null)
                results.Add(new(game.Game, "Streamline", game.Game.RootPath, false, game.StreamlineError));
            else if (game.Streamline is { } preview)
            {
                if (cancelled || token.IsCancellationRequested)
                    results.Add(new(game.Game, "Streamline", game.Game.RootPath, false, T("Linux_OperationCancelled", "Not applied: cancelled."), OperationOutcome.Cancelled));
                else
                {
                    try
                    {
                        var targets = preview.Components.Select(item => item.TargetPath).ToArray();
                        if (preview.Components.All(item => item.Update.Kind == StreamlineChangeKind.Identical))
                        {
                            // Re-check disk state instead of trusting the prepared snapshot blindly.
                            var root = StreamlineWorkflow.ValidateGameRoot(game.Game.RootPath);
                            if (StreamlineComponentSet.HasPendingRecovery(root))
                                results.Add(new(game.Game, "Streamline", game.Game.RootPath, false, T("Linux_StreamlineRecoveryRequired", "Recover the interrupted operation before applying or restoring files.")));
                            else
                            {
                                var fresh = StreamlineWorkflow.Preview(root, plan.PackageDirectory).SelectTargets(targets);
                                if (!preview.IsEquivalentTo(fresh, false))
                                    results.Add(new(game.Game, "Streamline", game.Game.RootPath, false, T("Linux_StreamlineFilesChanged", "Files changed since confirmation. Review the refreshed versions and try again.")));
                                else
                                    results.Add(new(game.Game, "Streamline", game.Game.RootPath, true, T("Linux_OperationCurrent", "Already current."), OperationOutcome.AlreadyCurrent));
                            }
                        }
                        else
                        {
                            if (plan.PackageDirectory is not null)
                            {
                                var verificationError = await verificationCache.EnsureStreamlinePackageVerifiedAsync(
                                    plan.PackageDirectory, targets, token).ConfigureAwait(false);
                                if (verificationError is not null)
                                {
                                    results.Add(new(game.Game, "Streamline", game.Game.RootPath, false, verificationError));
                                    continue;
                                }
                            }

                            var result = StreamlineWorkflow.ApplySelection(
                                game.Game.RootPath, plan.PackageDirectory, preview, false, translations,
                                verifier: null, allowUntrusted: true, cancellationToken: token);
                            results.Add(new(game.Game, "Streamline", game.Game.RootPath, result.Success, result.Message));
                        }
                    }
                    catch (OperationCanceledException)
                    { cancelled = true; results.Add(new(game.Game, "Streamline", game.Game.RootPath, false, T("Linux_OperationCancelled", "Not applied: cancelled."), OperationOutcome.Cancelled)); }
                    catch (Exception ex)
                    { results.Add(new(game.Game, "Streamline", game.Game.RootPath, false, ex.Message)); }
                }
            }
            if (game.Dlls.Count == 0 && game.Streamline is null && game.StreamlineError is null)
                results.Add(new(game.Game, "Selection", game.Game.RootPath, true, T("Linux_OperationNoMatch", "No matching installed components; nothing changed."), OperationOutcome.Skipped));
        }
        return results;
    }

    private sealed class BatchVerificationCache(
        IDllSignatureVerifier? verifier,
        bool allowUntrusted,
        Translations? translations) : IDisposable
    {
        private readonly SemaphoreSlim _gate = new(1, 1);
        private readonly Dictionary<(string Kind, string Md5, string NormalizedPath), FileStream> _leases = new();
        private bool _disposed;

        private static string NormalizeLeasePath(string path)
        {
            var fullPath = Path.GetFullPath(path);
            return OperatingSystem.IsWindows() ? fullPath.ToUpperInvariant() : fullPath;
        }

        private string T(string key, string fallback, params object?[] args) =>
            translations?.Format(key, fallback, args) ?? string.Format(fallback, args);

        public async Task EnsureOrdinaryDllVerifiedAsync(DllCatalogEntry entry, string sourcePath, CancellationToken token)
        {
            if (allowUntrusted || verifier is null)
            {
                return;
            }

            var fullPath = Path.GetFullPath(sourcePath);
            var key = (entry.Type.ToString(), entry.Md5.ToUpperInvariant(), NormalizeLeasePath(fullPath));
            await _gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (_leases.ContainsKey(key))
                {
                    return;
                }

                var lease = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                try
                {
                    var computedMd5 = Convert.ToHexString(MD5.HashData(lease));
                    lease.Position = 0;
                    if (!computedMd5.Equals(entry.Md5, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidDataException(
                            T("Linux_OperationHashChanged", "Downloaded DLL hash no longer matches the selected manifest entry."));
                    }

                    var signature = await verifier.VerifyAsync(fullPath, token).ConfigureAwait(false);
                    if (!signature.IsValid)
                    {
                        throw new InvalidDataException(signature.Message);
                    }

                    _leases.Add(key, lease);
                }
                catch
                {
                    lease.Dispose();
                    throw;
                }
            }
            finally
            {
                _gate.Release();
            }
        }

        public async Task<string?> EnsureStreamlinePackageVerifiedAsync(
            string packageDirectory,
            IEnumerable<string> targetPaths,
            CancellationToken token)
        {
            if (allowUntrusted || verifier is null)
            {
                return null;
            }

            var fullPackage = Path.TrimEndingDirectorySeparator(Path.GetFullPath(packageDirectory));
            var sourcePaths = StreamlineWorkflow.ResolvePackageSourcePaths(fullPackage, targetPaths);
            if (sourcePaths.Count == 0)
            {
                return null;
            }

            await _gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                foreach (var sourcePath in sourcePaths)
                {
                    token.ThrowIfCancellationRequested();
                    var key = ("streamline", string.Empty, NormalizeLeasePath(sourcePath));
                    if (_leases.ContainsKey(key))
                    {
                        continue;
                    }

                    FileStream? lease = null;
                    try
                    {
                        StreamlineWorkflow.RejectLinks(sourcePath, fullPackage);
                        lease = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read);
                        var signature = await verifier.VerifyAsync(sourcePath, token).ConfigureAwait(false);
                        if (!signature.IsValid)
                        {
                            lease.Dispose();
                            return T("Linux_StreamlineSignatureFailed",
                                "Streamline component {0} failed signature verification: {1}",
                                Path.GetFileName(sourcePath),
                                signature.Message);
                        }

                        _leases.Add(key, lease);
                        lease = null;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                    {
                        lease?.Dispose();
                        return ex.Message;
                    }
                    catch
                    {
                        lease?.Dispose();
                        throw;
                    }
                }

                return null;
            }
            finally
            {
                _gate.Release();
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            foreach (var lease in _leases.Values)
            {
                lease.Dispose();
            }

            _leases.Clear();
            _gate.Dispose();
        }
    }
}
