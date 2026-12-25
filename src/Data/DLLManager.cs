using System;
using System.Buffers;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DlssSwapper.Shared;
using DLSS_Swapper.Extensions;
using DLSS_Swapper.Helpers;

namespace DLSS_Swapper.Data;

internal class DLLManager
{
    public static DLLManager Instance { get; private set; } = new DLLManager();

    public ObservableCollection<DLLRecord> DLSSRecords { get; } = new ObservableCollection<DLLRecord>();
    public ObservableCollection<DLLRecord> DLSSGRecords { get; } = new ObservableCollection<DLLRecord>();
    public ObservableCollection<DLLRecord> DLSSDRecords { get; } = new ObservableCollection<DLLRecord>();
    public ObservableCollection<DLLRecord> FSR31DX12Records { get; } = new ObservableCollection<DLLRecord>();
    public ObservableCollection<DLLRecord> FSR31VKRecords { get; } = new ObservableCollection<DLLRecord>();
    public ObservableCollection<DLLRecord> XeSSRecords { get; } = new ObservableCollection<DLLRecord>();
    public ObservableCollection<DLLRecord> XeLLRecords { get; } = new ObservableCollection<DLLRecord>();
    public ObservableCollection<DLLRecord> XeSSFGRecords { get; } = new ObservableCollection<DLLRecord>();
    public ObservableCollection<DLLRecord> XeSSDX11Records { get; } = new ObservableCollection<DLLRecord>();

    internal Manifest? Manifest { get; private set; }
    internal Manifest? ImportedManifest { get; private set; }

    public async Task LoadManifestsAsync()
    {
        var manifestFile = Storage.GetManifestPath();
        byte[]? bundledBytes = null;
        string? bundledText = null;
        var bundledValid = false;
        DateTimeOffset bundledSignatureDate = default;
        var bundledHasDate = false;

        try
        {
            using (var staticManifestStream = Assembly.GetExecutingAssembly().GetManifestResourceStream("DLSS_Swapper.Assets.static_manifest.json"))
            {
                if (staticManifestStream is not null)
                {
                    using var bundledMemoryStream = new MemoryStream();
                    await staticManifestStream.CopyToAsync(bundledMemoryStream).ConfigureAwait(false);
                    bundledBytes = bundledMemoryStream.ToArray();
                    bundledText = Encoding.UTF8.GetString(bundledBytes);
                    bundledValid = ManifestSignatureVerifier.Verify(bundledText);
                    if (bundledValid == false)
                    {
                        Logger.Warning("Bundled static_manifest.json failed ECDSA signature verification.");
                    }
                    bundledHasDate = ManifestSignatureVerifier.TryGetSignatureDate(bundledText, out bundledSignatureDate);
                }
            }
        }
        catch (Exception err)
        {
            Logger.Error(err);
        }

        if (File.Exists(manifestFile))
        {
            try
            {
                var diskBytes = await File.ReadAllBytesAsync(manifestFile).ConfigureAwait(false);
                var diskText = Encoding.UTF8.GetString(diskBytes);
                if (ManifestSignatureVerifier.Verify(diskText) == false)
                {
                    Logger.Warning("On-disk manifest.json failed ECDSA signature verification and will be ignored.");
                }
                else
                {
                    var diskHasDate = ManifestSignatureVerifier.TryGetSignatureDate(diskText, out var diskSignatureDate);
                    if (bundledValid && bundledBytes is not null && bundledHasDate && (!diskHasDate || bundledSignatureDate > diskSignatureDate))
                    {
                        Logger.Info("Bundled static_manifest.json is newer than on-disk manifest.json; refreshing on-disk manifest.");
                        var bundledManifest = JsonSerializer.Deserialize(bundledBytes, SourceGenerationContext.Default.Manifest);
                        if (bundledManifest is not null)
                        {
                            Manifest = bundledManifest;
                            try
                            {
                                Storage.CreateDirectoryForFileIfNotExists(manifestFile);
                                using var staged = new StagedOutputFile(manifestFile);
                                await staged.Stream.WriteAsync(bundledBytes).ConfigureAwait(false);
                                staged.Commit();
                            }
                            catch (Exception err)
                            {
                                Logger.Error(err);
                                DebuggerHelper.BreakIfAttached();
                            }
                        }
                    }
                    else
                    {
                        var manifest = JsonSerializer.Deserialize(diskBytes, SourceGenerationContext.Default.Manifest);
                        if (manifest is not null)
                        {
                            Manifest = manifest;
                        }
                    }
                }
            }
            catch (Exception err)
            {
                Logger.Error(err);
            }
        }

        // If we could not load the dynamic manifest, try the static one
        if (Manifest is null && bundledBytes is not null)
        {
            Logger.Info("No manifest loaded, loading static manifest instead.");
            try
            {
                var manifest = JsonSerializer.Deserialize(bundledBytes, SourceGenerationContext.Default.Manifest);
                if (manifest is not null)
                {
                    Logger.Info("Loaded static manifest");
                    Manifest = manifest;
                }
            }
            catch (Exception err)
            {
                Logger.Error(err);
            }
        }

        // If we were still unable to load it, it will be loaded in UpdateManifestIfOldAsync.
        // If it isn't loaded there we error out for the user.
        if (Manifest is null)
        {
            Logger.Error("Could not load dynamic or static manifest. Attempting to load remote soon.");
        }

        // Load the imported manifest. If we can't load it we keep it as null. If the file does not exist we don't
        // create a new one as the user may not even be using that feature.
        var importedManifestFile = Storage.GetImportedManifestPath();
        if (File.Exists(importedManifestFile) == true)
        {
            try
            {
                using (var stream = File.OpenRead(importedManifestFile))
                {
                    var importedManifest = await JsonSerializer.DeserializeAsync(stream, SourceGenerationContext.Default.Manifest).ConfigureAwait(false);
                    if (importedManifest is not null)
                    {
                        ImportedManifest = importedManifest;
                    }
                }
            }
            catch (Exception err)
            {
                Logger.Error(err);
            }
        }
        else
        {
            // We don't save the new imported manifest until its actually changed.
            ImportedManifest = new Manifest();
        }

        // If we couldn't load the ImportedManifest we will disable the import system.
        // This helps with preventing overriding of user data.
        if (ImportedManifest is null)
        {
            Logger.Error("Could not load imported manifest, disabling import system.");
        }

        await ProcessManifestsAsync();
    }

    /// <summary>
    /// Loads a new manifest from the internet and saves it.
    /// </summary>
    /// <returns>Boolean of if we were able to fetch the manifest from the remote source.</returns>
    internal async Task<bool> UpdateManifestAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var oldManifestHash = string.Empty;

            var manifestPath = Storage.GetManifestPath();
            if (File.Exists(manifestPath))
            {
                using (var fileStream = File.OpenRead(manifestPath))
                {
                    oldManifestHash = fileStream.GetMD5Hash();
                }
            }

            using (var memoryStream = new MemoryStream())
            {
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(15));
                var fileDownloader = new FileDownloader("https://beeradmoore.github.io/dlss-swapper/manifest.json", 0);
                await fileDownloader.DownloadFileToStreamAsync(memoryStream, timeoutCts.Token);

                var manifestBytes = memoryStream.ToArray();
                var manifestText = Encoding.UTF8.GetString(manifestBytes);
                if (ManifestSignatureVerifier.Verify(manifestText) == false)
                {
                    Logger.Error("Downloaded manifest.json failed ECDSA signature verification.");
                    return false;
                }

                memoryStream.Position = 0;

                var newManifestHash = memoryStream.GetMD5Hash();

                // If the old manifest on disk is the same as the new one there is no need to do anything as it will already be loaded.
                if (oldManifestHash == newManifestHash && Manifest is not null)
                {
                    return true;
                }

                memoryStream.Position = 0;

                var manifest = await JsonSerializer.DeserializeAsync(memoryStream, SourceGenerationContext.Default.Manifest, cancellationToken).ConfigureAwait(false);
                if (manifest is null)
                {
                    throw new Exception("Could not deserialize manifest.json.");
                }

                Manifest = manifest;

                try
                {
                    Storage.CreateDirectoryForFileIfNotExists(manifestPath);
                    using var staged = new StagedOutputFile(manifestPath);
                    memoryStream.Position = 0;
                    await memoryStream.CopyToAsync(staged.Stream, cancellationToken).ConfigureAwait(false);
                    staged.Commit();
                }
                catch (Exception err)
                {
                    Logger.Error(err);
                    DebuggerHelper.BreakIfAttached();
                }

                await ProcessManifestsAsync().ConfigureAwait(false);

                return true;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested == false)
        {
            Logger.Warning("Catalog manifest refresh timed out after 15 seconds.");
            return false;
        }
        catch (OperationCanceledException)
        {
            Logger.Info("Catalog manifest refresh was cancelled.");
            return false;
        }
        catch (Exception err)
        {
            Logger.Error(err);
            DebuggerHelper.BreakIfAttached();
            return false;
        }
    }

    /// <summary>
    /// Processes manifest and imported manifest objects to the current DLL records lists.
    /// </summary>
    async Task ProcessManifestsAsync()
    {
        if (Manifest is null)
        {
            return;
        }

        foreach (var family in DllFamilyRegistry.All)
        {
            CancelDownloads(family.Records(this));
            SetGameAssetType(family.ManifestRecords(Manifest), family.Type);
            if (ImportedManifest is not null)
            {
                SetGameAssetType(family.ManifestRecords(ImportedManifest), family.Type);
            }
        }

        // Migrate records from zip to raw dlls
        var zipDirectories = Directory.GetDirectories(Storage.GetStorageFolder(), "*_zip", SearchOption.TopDirectoryOnly);
        if (zipDirectories.Length > 0)
        {
            var oldLoadingMessage = App.CurrentApp.MainWindow.ViewModel.LoadingMessage;
            App.CurrentApp.RunOnUIThread(() =>
            {
                App.CurrentApp.MainWindow.ViewModel.LoadingMessage = ResourceHelper.GetString("DllManager_MigratingDlls");
            });

            foreach (var family in DllFamilyRegistry.All)
            {
                CheckDllRecordsForMigration_117(family.ManifestRecords(Manifest),
                    ImportedManifest is null ? null : family.ManifestRecords(ImportedManifest));
            }

            App.CurrentApp.RunOnUIThread(() =>
            {
                App.CurrentApp.MainWindow.ViewModel.LoadingMessage = oldLoadingMessage;
            });
        }

        // Cleanup must follow local-record loading for every family.
        foreach (var family in DllFamilyRegistry.All)
        {
            LoadLocalRecords(family.ManifestRecords(Manifest));
            if (ImportedManifest is not null)
            {
                LoadLocalRecords(family.ManifestRecords(ImportedManifest), true);
            }
        }

        var didChangeImportedManifest = false;
        foreach (var family in DllFamilyRegistry.All)
        {
            didChangeImportedManifest |= CheckImportedManifestForCleanUp(
                family.ManifestRecords(Manifest),
                ImportedManifest is null ? null : family.ManifestRecords(ImportedManifest));
        }

        if (didChangeImportedManifest == true)
        {
            await SaveImportedManifestJsonAsync().ConfigureAwait(false);
        }

        App.CurrentApp.RunOnUIThread(() =>
        {
            foreach (var family in DllFamilyRegistry.All)
            {
                MergeManifestsIntoMasterList(family.Records(this),
                    family.ManifestRecords(Manifest),
                    ImportedManifest is null ? null : family.ManifestRecords(ImportedManifest));
            }
        });
    }

    static void CancelDownloads(ObservableCollection<DLLRecord> dllRecords)
    {
        foreach (var dllRecord in dllRecords)
        {
            dllRecord.CancelDownload();
        }
    }

    /// <summary>
    /// Updates every dllRecord to have the specific gameAssetType
    /// </summary>
    static void SetGameAssetType(List<DLLRecord> dllRecords, GameAssetType gameAssetType)
    {
        foreach (var dllRecord in dllRecords)
        {
            dllRecord.AssetType = gameAssetType;
        }
    }

    /// <summary>
    /// Looks through each DllRecord and see if they need to be migrated to new folder structure in v1.1.7
    ///
    /// This needs to be called before LoadLocalRecords
    /// </summary>
    static void CheckDllRecordsForMigration_117(List<DLLRecord> dllRecords, List<DLLRecord>? importedDllRecords)
    {
        foreach (var dllRecord in dllRecords)
        {
            CheckDllRecordForMigration_117(dllRecord, false);
        }

        if (importedDllRecords is not null)
        {
            foreach (var dllRecord in importedDllRecords)
            {
                CheckDllRecordForMigration_117(dllRecord, true);
            }
        }
    }

    /// <summary>
    /// As of v1.1.7 we migrated DLLs from being in a zip folder to being a DLL in a folder.
    /// This method will move where the zip was to where the dll will be.
    /// </summary>
    static void CheckDllRecordForMigration_117(DLLRecord dllRecord, bool isImported)
    {
        var recordType = dllRecord.GetRecordSimpleType();
        if (recordType == string.Empty)
        {
            return;
        }

        var zipPath = Path.Combine(Storage.GetStorageFolder(), (isImported ? $"imported_{recordType}_zip" : $"{recordType}_zip"));
        if (string.IsNullOrWhiteSpace(zipPath))
        {
            return;
        }

        if (Directory.Exists(zipPath) == false)
        {
            return;
        }

        var legacyExpectedPath = Path.Combine(zipPath, $"{dllRecord.Version}_{dllRecord.MD5Hash}.zip");
        if (File.Exists(legacyExpectedPath) == false)
        {
            return;
        }

        var dllPath = GetExpectedDllFileName(dllRecord, isImported);
        if (string.IsNullOrWhiteSpace(dllPath))
        {
            return;
        }

        var dllName = Path.GetFileName(dllPath);
        if (string.IsNullOrWhiteSpace(dllName))
        {
            return;
        }

        Storage.CreateDirectoryForFileIfNotExists(dllPath);

        var didExtract = false;

        try
        {
            using (var fileStream = File.OpenRead(legacyExpectedPath))
            {
                using (var zipArchive = new ZipArchive(fileStream, ZipArchiveMode.Read, true))
                {
                    var dllEntry = zipArchive.Entries.Single(x => x.Name.Equals(dllName, StringComparison.OrdinalIgnoreCase));
                    dllEntry.ExtractToFile(dllPath, true);
                    didExtract = true;
                }
            }
        }
        catch (Exception err)
        {
            Logger.Error(err, $"Could not extract {legacyExpectedPath} to {dllPath}.");
        }

        if (didExtract == true)
        {
            try
            {
                File.Delete(legacyExpectedPath);
            }
            catch (Exception err)
            {
                Logger.Error(err, $"Could not delete {legacyExpectedPath}");
            }

            if (Directory.GetFiles(zipPath).Length == 0 && Directory.GetDirectories(zipPath).Length == 0)
            {
                try
                {
                    Directory.Delete(zipPath);
                }
                catch (Exception err)
                {
                    Logger.Error(err, $"Could not delete {zipPath}");
                }
            }
        }
    }

    /// <summary>
    /// Looks through each of the imported DLL records to see if they:
    /// - Need to be deleted because the file no longer exists
    /// - Need to be migrated from imported to standard manifest
    ///
    /// This needs to be called after LoadLocalRecords
    /// </summary>
    static bool CheckImportedManifestForCleanUp(List<DLLRecord> dllRecords, List<DLLRecord>? importedDllRecords)
    {
        var didChangeImportedManifestList = false;

        if (importedDllRecords is not null)
        {
            var importedDllRecordsToDelete = new List<DLLRecord>();

            foreach (var importedDllRecord in importedDllRecords)
            {
                if (importedDllRecord.LocalRecord?.IsDownloaded == false)
                {
                    Logger.Info($"Imported file not found ({importedDllRecord.LocalRecord}), deleting imported record.");
                    importedDllRecordsToDelete.Add(importedDllRecord);
                }
            }

            // Promote imports now present in the catalog to standard library records.
            foreach (var importedDllRecord in importedDllRecords)
            {
                if (importedDllRecordsToDelete.Contains(importedDllRecord))
                {
                    continue;
                }

                var manifestDllRecord = dllRecords.FirstOrDefault(x => x.MD5Hash == importedDllRecord.MD5Hash);

                if (manifestDllRecord?.LocalRecord is not null && importedDllRecord.LocalRecord is not null)
                {
                    try
                    {
                        // If the DLL is downloaded there is nothing else to change here. Delete the imported one.
                        if (manifestDllRecord.LocalRecord.IsDownloaded == true)
                        {
                            importedDllRecordsToDelete.Add(importedDllRecord);
                            continue;
                        }

                        var oldZipPath = importedDllRecord.LocalRecord.ExpectedPath;
                        if (File.Exists(oldZipPath) == false)
                        {
                            Logger.Error($"oldZipPath ({oldZipPath}) does not exist.");
                            DebuggerHelper.BreakIfAttached();
                            continue;
                        }

                        var expectedPath = Path.GetDirectoryName(manifestDllRecord.LocalRecord.ExpectedPath);
                        if (string.IsNullOrWhiteSpace(expectedPath))
                        {
                            continue;
                        }

                        if (Directory.Exists(expectedPath) == false)
                        {
                            Directory.CreateDirectory(expectedPath);
                        }

                        File.Move(importedDllRecord.LocalRecord.ExpectedPath, manifestDllRecord.LocalRecord.ExpectedPath);

                        App.CurrentApp.RunOnUIThread(() =>
                        {
                            manifestDllRecord.LocalRecord.IsDownloaded = true;
                        });

                        importedDllRecordsToDelete.Add(importedDllRecord);
                        Logger.Info($"Moving imported record to be local record, {importedDllRecord.LocalRecord.ExpectedPath} -> {manifestDllRecord.LocalRecord.ExpectedPath}");
                    }
                    catch (Exception err)
                    {
                        Logger.Error(err);
                        DebuggerHelper.BreakIfAttached();
                    }
                }
            }

            if (importedDllRecordsToDelete.Count > 0)
            {
                foreach (var dllRecord in importedDllRecordsToDelete)
                {
                    var dllRecordPath = dllRecord.LocalRecord?.ExpectedPath;
                    if (string.IsNullOrWhiteSpace(dllRecordPath) == false && File.Exists(dllRecordPath))
                    {
                        try
                        {
                            File.Delete(dllRecordPath);
                        }
                        catch (Exception err)
                        {
                            Logger.Error(err, $"Could not delete {dllRecordPath}");
                        }
                    }

                    importedDllRecords.Remove(dllRecord);
                }

                didChangeImportedManifestList = true;
            }
        }

        return didChangeImportedManifestList;
    }

    /// <summary>
    /// Loads the local file record for each DLL.
    /// </summary>
    void LoadLocalRecords(List<DLLRecord> dllRecords, bool isImported = false)
    {
        foreach (var dllRecord in dllRecords)
        {
            LoadLocalRecord(dllRecord, isImported);
        }
    }

    void LoadLocalRecord(DLLRecord dllRecord, bool isImported)
    {
        // If we are loading a new LocalRecord we should cancel existing download.
        dllRecord.CancelDownload();

        // Null out the existing record so we can tell if loading failed.
        App.CurrentApp.RunOnUIThread(() =>
        {
            dllRecord.LocalRecord = null;
        });

        var expectedPath = GetExpectedDllFileName(dllRecord, isImported);
        if (string.IsNullOrWhiteSpace(expectedPath))
        {
            return;
        }

        var localRecord = LocalRecord.FromExpectedPath(expectedPath, isImported);
        App.CurrentApp.RunOnUIThread(() =>
        {
            dllRecord.LocalRecord = localRecord;
        });
    }

    /// <summary>
    /// Takes DLL list from manifest and imported manifest and inserts them into the master DLL records list which is bindable in the app.
    /// </summary>
    /// <returns>Returns true if importedRecords was changed and requires saving</returns>
    static void MergeManifestsIntoMasterList(ObservableCollection<DLLRecord> records, List<DLLRecord> manifestRecords, List<DLLRecord>? importedManifestRecords)
    {
        // Sort the lists first to ensure local sort, not remote sort.
        manifestRecords.Sort();
        importedManifestRecords?.Sort();

        var tempRecords = new List<DLLRecord>(records);

        foreach (var dllRecord in manifestRecords)
        {

            var insertIndex = tempRecords.BinarySearch(dllRecord);
            if (insertIndex < 0) // InsertObject
            {
                insertIndex = ~insertIndex;

                records.Insert(insertIndex, dllRecord);

                tempRecords.Insert(insertIndex, dllRecord);
            }
            else // Update object
            {
                records[insertIndex].CopyFrom(dllRecord);
                tempRecords[insertIndex] = dllRecord;
            }
        }

        if (importedManifestRecords?.Count > 0)
        {
            foreach (var importedRecord in importedManifestRecords)
            {
                var insertIndex = tempRecords.BinarySearch(importedRecord);
                if (insertIndex < 0)
                {
                    insertIndex = ~insertIndex;
                    records.Insert(insertIndex, importedRecord);
                    tempRecords.Insert(insertIndex, importedRecord);
                }
                else
                {
                    records[insertIndex].CopyFrom(importedRecord);
                    tempRecords[insertIndex] = importedRecord;
                }
            }
        }

    }

    internal bool HasLoadedManifest()
    {
        return Manifest is not null;
    }

    internal async Task<bool> SaveImportedManifestJsonAsync()
    {
        if (ImportedManifest is null)
        {
            Logger.Error("Could not save imported manifest as importing system is disabled.");
            return false;
        }

        var importedManifestFile = Storage.GetImportedManifestPath();
        try
        {
            Storage.CreateDirectoryForFileIfNotExists(importedManifestFile);
            using (var staged = new StagedOutputFile(importedManifestFile))
            {
                await JsonSerializer.SerializeAsync(staged.Stream, ImportedManifest, SourceGenerationContext.Default.Manifest).ConfigureAwait(false);
                staged.Commit();
            }
            return true;
        }
        catch (Exception err)
        {
            Logger.Error(err);
            return false;
        }
    }

    static string GetExpectedDllFileName(DLLRecord dllRecord, bool isImported)
    {
        var dllPath = GetExpectedDllPath(dllRecord, isImported);
        if (string.IsNullOrWhiteSpace(dllPath))
        {
            return string.Empty;
        }

        var dllName = DllNameForGameAssetType(dllRecord.AssetType);
        if (string.IsNullOrWhiteSpace(dllName))
        {
            return string.Empty;
        }

        return Path.Combine(dllPath, dllName);

    }
    static void ValidatePathSegment(string value, string fieldName)
    {
        if (string.IsNullOrWhiteSpace(value) ||
            value is "." or ".." ||
            value.Contains("..", StringComparison.Ordinal) ||
            value.Contains('/') ||
            value.Contains('\\') ||
            value.Contains(':') ||
            value.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            throw new InvalidDataException($"Invalid {fieldName} in DLL record path.");
        }
    }

    static string GetExpectedDllPath(DLLRecord dllRecord, bool isImported)
    {
        var recordType = dllRecord.GetRecordSimpleType();
        ValidatePathSegment(recordType, "record type");
        ValidatePathSegment(dllRecord.Version, "version");
        ValidatePathSegment(dllRecord.MD5Hash, "MD5 hash");

        var dllsPath = Path.Combine(Storage.GetStorageFolder(), "dlls", (isImported ? "imported" : string.Empty), recordType);
        if (string.IsNullOrWhiteSpace(dllsPath))
        {
            return string.Empty;
        }

        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dllsPath)) + Path.DirectorySeparatorChar;
        var individualDllPath = Path.GetFullPath(Path.Combine(fullRoot, $"{recordType}_v{dllRecord.Version}_{dllRecord.MD5Hash}"));
        if (!individualDllPath.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("DLL record path escaped the allowed storage directory.");
        }

        return individualDllPath;
    }

    public string GetAssetTypeName(GameAssetType assetType) =>
        ResourceHelper.GetString(DllFamilyRegistry.Get(assetType).NameResourceKey);

    /// <summary>
    /// Checks whether one selected DLL can replace every matching asset in a game.
    /// DLSS 1.x cannot be mixed with later generations, and a game containing both
    /// generations is skipped because UpdateDllAsync replaces every matching asset.
    /// </summary>
    internal static (bool Compatible, string ReasonKey) GetBatchCompatibility(
        Game game,
        DLLRecord dllRecord)
    {
        var existingAssets = game.GetGameAssetsSnapshot()
            .Where(asset => asset.AssetType == dllRecord.AssetType)
            .ToList();
        if (existingAssets.Count == 0)
        {
            return (false, "GamesPage_Batch_Skipped_NoAsset");
        }

        if (dllRecord.AssetType == GameAssetType.DLSS)
        {
            var hasV1Assets = existingAssets.Any(asset => asset.Version.StartsWith("1."));
            var hasV2PlusAssets = existingAssets.Any(asset => asset.Version.StartsWith("1.") == false);

            if (hasV1Assets && hasV2PlusAssets)
            {
                return (false, "GamesPage_Batch_Skipped_MixedGenerations");
            }

            var recordIsV1 = dllRecord.Version.StartsWith("1.");
            if (hasV1Assets != recordIsV1)
            {
                return (false, "GamesPage_Batch_Skipped_Incompatible");
            }
        }

        return (true, string.Empty);
    }

    public GameAssetType GetAssetBackupType(GameAssetType assetType) =>
        DllFamilyRegistry.Get(assetType).BackupType;

    internal DLLImportResult ImportDll(string filePath, string? zippedDllFullName = null, string? overrideFileName = null)
    {
        if (ImportedManifest is null)
        {
            return DLLImportResult.FromFail(zippedDllFullName ?? filePath, ResourceHelper.GetString("DllManager_ImportFeatureDisabled"));
        }

        var fileName = overrideFileName ?? Path.GetFileName(filePath);

        var family = DllFamilyRegistry.FindFile(fileName);
        var recordList = family?.Records(this);
        var importedRecordList = family?.ManifestRecords(ImportedManifest);
        GameAssetType? gameAssetType = family?.Type;

        if (gameAssetType is null || recordList is null || importedRecordList is null)
        {
            return DLLImportResult.FromFail(zippedDllFullName ?? filePath, ResourceHelper.GetString("DllManager_UnknownTypeDll"));
        }

        try
        {
            using var sourceStream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);

            var versionInfo = FileVersionInfo.GetVersionInfo(filePath);
            // A caller-assigned NGX family must agree with the payload, regardless of trust policy.
            if (overrideFileName is not null && !NgxPayloadIdentity.Matches(filePath, versionInfo.ProductName, gameAssetType.Value))
            {
                return DLLImportResult.FromFail(zippedDllFullName ?? filePath, ResourceHelper.GetString("DllManager_UnknownTypeDll"));
            }
            var isTrusted = WinTrust.VerifyEmbeddedSignature(filePath);

            if (Settings.Instance.AllowUntrusted == false && isTrusted == false)
            {
                return DLLImportResult.FromFail(zippedDllFullName ?? filePath, ResourceHelper.GetString("DllManager_UntrustedDll"));
            }

            var dllHash = sourceStream.GetMD5Hash();

            var importingAsDownloadedDll = false;
            DLLRecord? existingDll = null;
            App.CurrentApp.RunOnUIThreadAsync(() =>
            {
                // We only need to check recordList and not importedRecordList as imported DLLs are in both lists.
                existingDll = recordList.FirstOrDefault(x => string.Equals(x.MD5Hash, dllHash, StringComparison.OrdinalIgnoreCase));
                return Task.CompletedTask;
            }).GetAwaiter().GetResult();

            if (existingDll is not null)
            {
                if (existingDll.LocalRecord?.IsDownloaded == true)
                {
                    return DLLImportResult.FromSucces(zippedDllFullName ?? filePath, $"{fileName} {ResourceHelper.GetString("DllManager_AlreadyImported")}", false);
                }
                importingAsDownloadedDll = true;
            }

            var dllRecord = existingDll ?? new DLLRecord()
            {
                Version = versionInfo.GetFormattedFileVersion(),
                VersionNumber = versionInfo.GetFileVersionNumber(),
                MD5Hash = dllHash,
                FileSize = sourceStream.Length,
                ZipFileSize = 0,
                ZipMD5Hash = string.Empty,
                IsSignatureValid = isTrusted,
                IsDevFile = versionInfo.IsDebug,
                AssetType = gameAssetType.Value,
            };

            var expectedPath = GetExpectedDllFileName(dllRecord, !importingAsDownloadedDll);
            if (string.IsNullOrWhiteSpace(expectedPath))
            {
                return DLLImportResult.FromFail(zippedDllFullName ?? filePath, "Could not import DLL.");
            }
            Storage.CreateDirectoryForFileIfNotExists(expectedPath);

            using (var staged = new StagedOutputFile(expectedPath))
            {
                sourceStream.Position = 0;
                sourceStream.CopyTo(staged.Stream);
                if (!string.Equals(staged.Stream.GetMD5Hash(), dllHash, StringComparison.OrdinalIgnoreCase))
                {
                    throw new IOException("The staged DLL failed verification during import.");
                }
                staged.Commit(overwrite: true);
            }

            var newLocalRecord = LocalRecord.FromExpectedPath(expectedPath, !importingAsDownloadedDll);
            var alreadyImported = false;
            var importedAsExisting = importingAsDownloadedDll;

            App.CurrentApp.RunOnUIThreadAsync(() =>
            {
                var currentExisting = recordList.FirstOrDefault(x => string.Equals(x.MD5Hash, dllHash, StringComparison.OrdinalIgnoreCase));
                if (currentExisting is not null)
                {
                    if (currentExisting.LocalRecord?.IsDownloaded == true)
                    {
                        alreadyImported = true;
                        return Task.CompletedTask;
                    }

                    currentExisting.LocalRecord = null;
                    currentExisting.LocalRecord = newLocalRecord;
                    importedAsExisting = true;
                    return Task.CompletedTask;
                }

                dllRecord.LocalRecord = null;
                dllRecord.LocalRecord = newLocalRecord;

                var tempList = new List<DLLRecord>(recordList);
                var insertIndex = tempList.BinarySearch(dllRecord);
                if (insertIndex < 0)
                {
                    insertIndex = ~insertIndex;
                }
                recordList.Insert(insertIndex, dllRecord);

                var importedInsertIndex = importedRecordList.BinarySearch(dllRecord);
                if (importedInsertIndex < 0)
                {
                    importedInsertIndex = ~importedInsertIndex;
                }
                importedRecordList.Insert(importedInsertIndex, dllRecord);
                return Task.CompletedTask;
            }).GetAwaiter().GetResult();

            if (alreadyImported)
            {
                return DLLImportResult.FromSucces(zippedDllFullName ?? filePath, $"{fileName} {ResourceHelper.GetString("DllManager_AlreadyImported")}", false);
            }

            return DLLImportResult.FromSucces(zippedDllFullName ?? filePath, fileName, importedAsExisting);
        }
        catch (Exception err)
        {
            Logger.Error(err);
            return DLLImportResult.FromFail(zippedDllFullName ?? filePath, err.Message);
        }
    }

    internal void DeleteImportedDllRecord(DLLRecord dllRecord)
    {
        var family = DllFamilyRegistry.Find(dllRecord.AssetType);
        var recordList = family?.Records(this);
        var importedRecordList = family is null || ImportedManifest is null
            ? null : family.ManifestRecords(ImportedManifest);

        if (recordList is null)
        {
            DebuggerHelper.BreakIfAttached();
            return;
        }

        recordList.Remove(dllRecord);
        importedRecordList?.Remove(dllRecord);
    }

    internal static string DllNameForGameAssetType(GameAssetType gameAssetType) =>
        DllFamilyRegistry.Find(gameAssetType)?.FileName ?? string.Empty;

    /// <summary>
    /// This handles extracting of the DLL from both downloaded and imported zips (when imported matches the hash of one that could be downloaded)
    /// </summary>
    internal static void HandleExtractFromZip(ZipArchive zipArchive, DLLRecord dllRecord)
    {
        const long MaxExtractedDllBytes = 256L * 1024 * 1024;

        if (dllRecord.LocalRecord is null)
        {
            throw new Exception("LocalRecord was null when attempting to extract dll from zip.");
        }

        var dllName = DLLManager.DllNameForGameAssetType(dllRecord.AssetType);
        var entry = zipArchive.Entries.Single(x => x.Name.Equals(dllName, StringComparison.OrdinalIgnoreCase));
        if (entry is null)
        {
            throw new Exception("Could not find dll in zip.");
        }

        if (entry.Length < 0 || entry.Length > MaxExtractedDllBytes)
        {
            throw new InvalidDataException($"The DLL entry '{entry.FullName}' exceeds the maximum allowed size (256 MiB).");
        }

        Storage.CreateDirectoryForFileIfNotExists(dllRecord.LocalRecord.ExpectedPath);
        using var staged = new StagedOutputFile(dllRecord.LocalRecord.ExpectedPath);
        using var entryStream = entry.Open();
        var buffer = ArrayPool<byte>.Shared.Rent(81920);
        try
        {
            long totalBytes = 0;
            int bytesRead;
            while ((bytesRead = entryStream.Read(buffer, 0, buffer.Length)) > 0)
            {
                if (totalBytes > MaxExtractedDllBytes - bytesRead)
                {
                    throw new InvalidDataException($"The DLL entry '{entry.FullName}' exceeds the maximum allowed size (256 MiB).");
                }

                staged.Stream.Write(buffer, 0, bytesRead);
                totalBytes += bytesRead;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        staged.Commit(overwrite: true);
    }

}
