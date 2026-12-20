using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using DLSS_Swapper.Extensions;
using DLSS_Swapper.Helpers.FSR31;
using SQLite;

namespace DLSS_Swapper.Data;

[Table("game_asset")]
public class GameAsset : IEquatable<GameAsset>
{
    [Indexed]
    [property: Column("id")]
    public string Id { get; set; } = string.Empty;

    [property: Column("asset_type")]
    public GameAssetType AssetType { get; set; } = GameAssetType.Unknown;

    [property: Column("path")]
    public string Path { get; set; } = string.Empty;

    [property: Column("version")]
    public string Version { get; set; } = string.Empty;

    string _cachedFsr31Version = string.Empty;

    string _displayVersion = string.Empty;

    [property: Ignore]
    public string DisplayVersion
    {
        get
        {
            if (string.IsNullOrWhiteSpace(_displayVersion) == false)
            {
                return _displayVersion;
            }

            if (IsFsr31AssetType())
            {
                // First try get it from the DLLManager (in-memory only, no disk I/O).
                var matchedRecordVersion = GetKnownFsr31DisplayVersion();
                if (string.IsNullOrWhiteSpace(matchedRecordVersion) == false)
                {
                    _displayVersion = matchedRecordVersion;
                    return _displayVersion;
                }

                if (string.IsNullOrWhiteSpace(_cachedFsr31Version) == false)
                {
                    _displayVersion = _cachedFsr31Version;
                    return _displayVersion;
                }
            }

            var version = Version.AsSpan();

            // Remove all the .0's, such that 2.5.0.0 becomes 2.5
            while (version.EndsWith(".0"))
            {
                version = version.Slice(0, version.Length - 2);
            }

            _displayVersion = version.ToString();

            // If the value is a single value, eg 1, make it 1.0
            if (_displayVersion.Contains('.') == false)
            {
                _displayVersion = $"{_displayVersion}.0";
            }

            return _displayVersion;
        }
    }

    string _displayName = string.Empty;

    [property: Ignore]
    public string DisplayName
    {
        get
        {
            if (string.IsNullOrWhiteSpace(_displayName) == false)
            {
                return _displayName;
            }

            if (AssetType == GameAssetType.FSR_31_DX12 || AssetType == GameAssetType.FSR_31_DX12_BACKUP ||
                AssetType == GameAssetType.FSR_31_VK || AssetType == GameAssetType.FSR_31_VK_BACKUP)
            {
                _displayName = $"v{DisplayVersion} (v{Version})";
                return _displayName;
            }

            _displayName = $"v{DisplayVersion}";
            return _displayName;
        }
    }

    [property: Column("hash")]
    public string Hash { get; set; } = string.Empty;

    [property: Column("file_length")]
    public long FileLength { get; set; }

    [property: Column("last_write_time_utc_ticks")]
    public long LastWriteTimeUtcTicks { get; set; }

    internal void LoadVersion(GameAsset? cachedAsset = null)
    {
        if (File.Exists(Path) == false)
        {
            return;
        }

        var fileInfo = new FileInfo(Path);
        Version = FileVersionInfo.GetVersionInfo(Path).GetFormattedFileVersion();
        var canReuseCached = cachedAsset is not null && cachedAsset.HasHashFor(fileInfo);
        var reusableHash = canReuseCached
            ? cachedAsset!.Hash
            : string.Empty;
        CaptureFileIdentity(fileInfo);
        Hash = reusableHash;
        if (IsFsr31AssetType())
        {
            if (canReuseCached && string.IsNullOrWhiteSpace(cachedAsset!._cachedFsr31Version) == false)
            {
                _cachedFsr31Version = cachedAsset._cachedFsr31Version;
            }
            else if (string.IsNullOrWhiteSpace(GetKnownFsr31DisplayVersion()))
            {
                _cachedFsr31Version = FSR31Helper.GetLatestVersion(Path);
            }
        }
        _displayVersion = string.Empty;
        _displayName = string.Empty;
    }

    internal bool HasCurrentHash()
    {
        if (string.IsNullOrWhiteSpace(Hash) || File.Exists(Path) == false)
        {
            return false;
        }

        return HasHashFor(new FileInfo(Path));
    }

    internal string EnsureHashLoaded()
    {
        if (File.Exists(Path) == false)
        {
            Hash = string.Empty;
            return Hash;
        }

        var fileInfo = new FileInfo(Path);
        if (HasHashFor(fileInfo))
        {
            return Hash;
        }

        var fileVersionInfo = FileVersionInfo.GetVersionInfo(Path);
        var initialLength = fileInfo.Length;
        var initialLastWriteTimeUtcTicks = fileInfo.LastWriteTimeUtc.Ticks;
        var hash = fileVersionInfo.GetMD5Hash();
        fileInfo.Refresh();

        Version = fileVersionInfo.GetFormattedFileVersion();
        CaptureFileIdentity(fileInfo);
        Hash = fileInfo.Length == initialLength
            && fileInfo.LastWriteTimeUtc.Ticks == initialLastWriteTimeUtcTicks
            ? hash
            : string.Empty;
        if (IsFsr31AssetType() && string.IsNullOrWhiteSpace(GetKnownFsr31DisplayVersion()) && string.IsNullOrWhiteSpace(_cachedFsr31Version))
        {
            _cachedFsr31Version = FSR31Helper.GetLatestVersion(Path);
        }
        _displayVersion = string.Empty;
        _displayName = string.Empty;
        return Hash;
    }

    bool IsFsr31AssetType() =>
        AssetType == GameAssetType.FSR_31_DX12 || AssetType == GameAssetType.FSR_31_DX12_BACKUP ||
        AssetType == GameAssetType.FSR_31_VK || AssetType == GameAssetType.FSR_31_VK_BACKUP;

    string GetKnownFsr31DisplayVersion()
    {
        if (string.IsNullOrWhiteSpace(Hash))
        {
            return string.Empty;
        }

        var records = AssetType == GameAssetType.FSR_31_DX12 || AssetType == GameAssetType.FSR_31_DX12_BACKUP
            ? DLLManager.Instance.FSR31DX12Records
            : DLLManager.Instance.FSR31VKRecords;
        var record = records.FirstOrDefault(x => string.Equals(x.MD5Hash, Hash, StringComparison.OrdinalIgnoreCase));
        return record?.DisplayVersion ?? string.Empty;
    }

    internal void SetKnownVersionAndHash(string version, string hash)
    {
        Version = version;
        Hash = hash;
        if (File.Exists(Path))
        {
            CaptureFileIdentity(new FileInfo(Path));
        }
        _displayVersion = string.Empty;
        _displayName = string.Empty;
    }

    bool HasHashFor(FileInfo fileInfo)
    {
        return string.IsNullOrWhiteSpace(Hash) == false
            && FileLength == fileInfo.Length
            && LastWriteTimeUtcTicks == fileInfo.LastWriteTimeUtc.Ticks;
    }

    void CaptureFileIdentity(FileInfo fileInfo)
    {
        FileLength = fileInfo.Length;
        LastWriteTimeUtcTicks = fileInfo.LastWriteTimeUtc.Ticks;
    }

    public GameAsset? GetBackup()
    {
        var backupType = DllFamilyRegistry.Find(AssetType)?.BackupType ?? GameAssetType.Unknown;

        if (backupType == GameAssetType.Unknown)
        {
            return null;
        }

        var backupPath = Path + ".dlsss";
        if (File.Exists(backupPath) == false)
        {
            return null;
        }

        var backupGameAsset = new GameAsset()
        {
            Id = Id,
            AssetType = backupType,
            Path = backupPath,
        };
        backupGameAsset.LoadVersion();

        return backupGameAsset;
    }

    public bool Equals(GameAsset? other)
    {
        if (other is null)
        {
            return false;
        }

        if (ReferenceEquals(this, other))
        {
            return true;
        }

        return Id.Equals(other.Id) &&
            AssetType.Equals(other.AssetType) &&
            Path.Equals(other.Path) &&
            Version.Equals(other.Version) &&
            Hash.Equals(other.Hash) &&
            FileLength.Equals(other.FileLength) &&
            LastWriteTimeUtcTicks.Equals(other.LastWriteTimeUtcTicks);
    }

    public override bool Equals(object? obj) => obj is GameAsset other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(Id, AssetType, Path, Version, Hash, FileLength, LastWriteTimeUtcTicks);
}
