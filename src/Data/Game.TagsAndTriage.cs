using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DlssSwapper.Shared;
using DLSS_Swapper.Data.Streamline;
using SQLite;

namespace DLSS_Swapper.Data;

public abstract partial class Game
{
    string _tagsJson = string.Empty;
    IReadOnlyList<string> _tags = Array.Empty<string>();
    volatile bool _hasStreamlineComponents;
    volatile bool _hasStreamlineBackups;

    [Column("tags")]
    public string TagsJson
    {
        get => _tagsJson;
        set
        {
            var parsed = GameTagRules.DeserializeJson(value);
            var normalizedJson = GameTagRules.SerializeJson(parsed);
            if (string.Equals(_tagsJson, normalizedJson, StringComparison.Ordinal)
                && _tags.SequenceEqual(parsed, StringComparer.Ordinal))
            {
                return;
            }

            _tags = parsed;
            _tagsJson = normalizedJson;
            NotifyTagPropertiesChanged();
        }
    }

    [Ignore]
    public IReadOnlyList<string> Tags => _tags;

    [Ignore]
    public bool HasTags => _tags.Count > 0;

    [Ignore]
    public string TagsDisplay => GameTagRules.FormatSummary(_tags);

    [Ignore]
    public bool HasTagsForSort => _tags.Count > 0;

    [Ignore]
    public string TagSortKey => GameTagRules.BuildSortKey(_tags);

    [Ignore]
    public bool HasStreamlineComponents => _hasStreamlineComponents;

    [Ignore]
    public bool HasStreamlineBackups => _hasStreamlineBackups;

    public void SetTags(IEnumerable<string>? tags)
    {
        var normalized = GameTagRules.NormalizeTags(tags);
        TagsJson = GameTagRules.SerializeJson(normalized);
    }

    public void AddTags(IEnumerable<string> tags)
    {
        var updated = GameTagRules.AddTags(_tags, tags);
        TagsJson = GameTagRules.SerializeJson(updated);
    }

    public void RemoveTags(IEnumerable<string> tags)
    {
        var updated = GameTagRules.RemoveTags(_tags, tags);
        TagsJson = GameTagRules.SerializeJson(updated);
    }

    internal void SetStreamlineFlags(bool hasComponents, bool hasBackups)
    {
        var changed = _hasStreamlineComponents != hasComponents || _hasStreamlineBackups != hasBackups;
        _hasStreamlineComponents = hasComponents;
        _hasStreamlineBackups = hasBackups;
        if (changed)
        {
            NotifyTriagePropertiesChanged();
        }
    }

    internal void RefreshStreamlineFlags(IReadOnlyList<string>? installedStreamlineFiles = null)
    {
        try
        {
            var files = installedStreamlineFiles ?? StreamlineComponentSet.FindInstalled(InstallPath);
            var hasComponents = files.Count > 0;
            var hasBackups = hasComponents
                && files.Any(static path => File.Exists(path + StreamlineComponentSet.BackupSuffix));
            SetStreamlineFlags(hasComponents, hasBackups);
        }
        catch (Exception err)
        {
            Logger.Warning($"Could not refresh Streamline flags for {Title}: {err.Message}");
        }
    }

    [Ignore]
    public bool HasBackupAssets
    {
        get
        {
            if (_hasStreamlineBackups)
            {
                return true;
            }

            lock (_assetsLock)
            {
                foreach (var asset in GameAssets)
                {
                    if (DllFamilyRegistry.IsBackupType(asset.AssetType))
                    {
                        return true;
                    }
                }
            }

            return false;
        }
    }

    [Ignore]
    public bool HasOutdatedAssets
    {
        get
        {
            var assetsSnapshot = GetGameAssetsSnapshot();
            if (assetsSnapshot.Count == 0)
            {
                return false;
            }

            var allowDebug = Settings.Instance.AllowDebugDlls;
            var allowUntrusted = Settings.Instance.AllowUntrusted;
            var dllManager = DLLManager.Instance;

            foreach (var family in DllFamilyRegistry.All)
            {
                List<GameAsset>? familyAssets = null;
                foreach (var asset in assetsSnapshot)
                {
                    if (asset.AssetType == family.Type)
                    {
                        familyAssets ??= new List<GameAsset>();
                        familyAssets.Add(asset);
                    }
                }

                if (familyAssets is null || familyAssets.Count == 0)
                {
                    continue;
                }

                var records = family.Records(dllManager);
                if (records.Count == 0)
                {
                    continue;
                }

                foreach (var asset in familyAssets)
                {
                    var isDlssV1 = family.Type == GameAssetType.DLSS
                        && asset.Version.StartsWith("1.", StringComparison.Ordinal);

                    DLLRecord? latest = null;
                    foreach (var record in records)
                    {
                        if ((record.IsDevFile && !allowDebug) || (!record.IsSignatureValid && !allowUntrusted))
                        {
                            continue;
                        }

                        if (family.Type == GameAssetType.DLSS
                            && record.Version.StartsWith("1.", StringComparison.Ordinal) != isDlssV1)
                        {
                            continue;
                        }

                        if (latest is null || IsRecordNewer(record, latest))
                        {
                            latest = record;
                        }
                    }

                    if (latest is not null && IsAssetOutdated(asset, latest, records))
                    {
                        return true;
                    }
                }
            }

            return false;
        }
    }

    public bool MatchesFamilyFilter(GameTriageFamilyFilter filter)
    {
        if (filter == GameTriageFamilyFilter.None)
        {
            return true;
        }

        if ((filter & GameTriageFamilyFilter.Streamline) != 0 && _hasStreamlineComponents)
        {
            return true;
        }

        lock (_assetsLock)
        {
            foreach (var asset in GameAssets)
            {
                var matches = asset.AssetType switch
                {
                    GameAssetType.DLSS => (filter & GameTriageFamilyFilter.Dlss) != 0,
                    GameAssetType.DLSS_G => (filter & GameTriageFamilyFilter.DlssFg) != 0,
                    GameAssetType.DLSS_D => (filter & GameTriageFamilyFilter.DlssRr) != 0,
                    GameAssetType.FSR_31_DX12 or GameAssetType.FSR_31_VK => (filter & GameTriageFamilyFilter.Fsr31) != 0,
                    GameAssetType.XeSS or GameAssetType.XeSS_FG or GameAssetType.XeSS_DX11 or GameAssetType.XeLL => (filter & GameTriageFamilyFilter.XeSs) != 0,
                    _ => false,
                };

                if (matches)
                {
                    return true;
                }
            }
        }

        return false;
    }

    internal void NotifyTriagePropertiesChanged()
    {
        RunPropertyNotificationsOnUIThread(() =>
        {
            OnPropertyChanged(nameof(HasStreamlineComponents));
            OnPropertyChanged(nameof(HasStreamlineBackups));
            OnPropertyChanged(nameof(HasBackupAssets));
            OnPropertyChanged(nameof(HasOutdatedAssets));
        });
    }

    void NotifyTagPropertiesChanged()
    {
        RunPropertyNotificationsOnUIThread(() =>
        {
            OnPropertyChanged(nameof(TagsJson));
            OnPropertyChanged(nameof(Tags));
            OnPropertyChanged(nameof(HasTags));
            OnPropertyChanged(nameof(TagsDisplay));
            OnPropertyChanged(nameof(HasTagsForSort));
            OnPropertyChanged(nameof(TagSortKey));
        });
    }

    void RunPropertyNotificationsOnUIThread(Action notifyAction)
    {
        if (GameManager.Instance.ContainsGame(this))
        {
            App? app = null;
            try
            {
                app = Microsoft.UI.Xaml.Application.Current as App;
            }
            catch
            {
                // WinUI Application.Current may be unavailable in non-UI test hosts.
            }

            if (app is not null && app.RunOnUIThread(notifyAction))
            {
                return;
            }
        }

        notifyAction();
    }

    static bool IsFsr31AssetType(GameAssetType assetType) =>
        assetType is GameAssetType.FSR_31_DX12 or GameAssetType.FSR_31_VK
            or GameAssetType.FSR_31_DX12_BACKUP or GameAssetType.FSR_31_VK_BACKUP;

    static bool IsRecordNewer(DLLRecord candidate, DLLRecord current)
    {
        if (IsFsr31AssetType(candidate.AssetType))
        {
            var displayComparison = VersionTextComparer.Instance.Compare(candidate.DisplayVersion, current.DisplayVersion);
            if (displayComparison != 0)
            {
                return displayComparison > 0;
            }
        }

        if (candidate.VersionNumber != 0 && current.VersionNumber != 0)
        {
            return candidate.VersionNumber > current.VersionNumber;
        }

        return VersionTextComparer.Instance.Compare(candidate.Version, current.Version) > 0;
    }

    static bool IsAssetOutdated(GameAsset asset, DLLRecord latest, IReadOnlyCollection<DLLRecord> records)
    {
        if (string.IsNullOrWhiteSpace(asset.Version))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(asset.Hash)
            && !string.IsNullOrWhiteSpace(latest.MD5Hash)
            && string.Equals(asset.Hash, latest.MD5Hash, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (IsFsr31AssetType(asset.AssetType))
        {
            var assetDisplayVersion = ResolveFsr31AssetDisplayVersion(asset, records);
            if (!string.IsNullOrWhiteSpace(assetDisplayVersion) && !string.IsNullOrWhiteSpace(latest.DisplayVersion))
            {
                var displayComparison = VersionTextComparer.Instance.Compare(latest.DisplayVersion, assetDisplayVersion);
                if (displayComparison != 0)
                {
                    return displayComparison > 0;
                }
            }
        }

        if (latest.VersionNumber > 0 && TryParseVersionNumber(asset.Version, out var assetVersionNumber))
        {
            return latest.VersionNumber > assetVersionNumber;
        }

        return VersionTextComparer.Instance.Compare(latest.Version, asset.Version) > 0;
    }

    static string? ResolveFsr31AssetDisplayVersion(GameAsset asset, IReadOnlyCollection<DLLRecord> records)
    {
        if (!string.IsNullOrWhiteSpace(asset.Hash))
        {
            var matchedByHash = records.FirstOrDefault(r =>
                !string.IsNullOrWhiteSpace(r.MD5Hash)
                && string.Equals(r.MD5Hash, asset.Hash, StringComparison.OrdinalIgnoreCase));
            if (matchedByHash is not null && !string.IsNullOrWhiteSpace(matchedByHash.DisplayVersion))
            {
                return matchedByHash.DisplayVersion;
            }
        }

        var rawDisplay = asset.DisplayVersion;
        if (!string.IsNullOrWhiteSpace(rawDisplay)
            && VersionTextComparer.Instance.Compare(rawDisplay, asset.Version) != 0)
        {
            return rawDisplay;
        }

        string? matchedByVersion = null;
        foreach (var record in records)
        {
            if (!string.Equals(record.Version, asset.Version, StringComparison.OrdinalIgnoreCase)
                || string.IsNullOrWhiteSpace(record.DisplayVersion))
            {
                continue;
            }

            if (matchedByVersion is null)
            {
                matchedByVersion = record.DisplayVersion;
            }
            else if (!string.Equals(matchedByVersion, record.DisplayVersion, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
        }

        return matchedByVersion;
    }

    static bool TryParseVersionNumber(string? versionText, out ulong versionNumber)
    {
        if (string.IsNullOrWhiteSpace(versionText) || System.Version.TryParse(versionText, out var parsed) == false)
        {
            versionNumber = 0;
            return false;
        }

        static ulong Component(int value) => (ulong)Math.Clamp(value, 0, ushort.MaxValue);

        versionNumber = (Component(parsed.Major) << 48)
            | (Component(parsed.Minor) << 32)
            | (Component(parsed.Build) << 16)
            | Component(parsed.Revision);
        return true;
    }
}
