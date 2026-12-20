using System.Text.Json.Serialization;

namespace DLSS_Swapper.Data.EpicGamesStore;

internal class InstallationEntry
{
    [JsonPropertyName("installationId")]
    public string InstallationId { get; set; } = string.Empty;

    [JsonPropertyName("complete")]
    public bool Complete { get; set; }

    [JsonPropertyName("dir")]
    public string Dir { get; set; } = string.Empty;

    [JsonPropertyName("namespace")]
    public string Namespace { get; set; } = string.Empty;

    [JsonPropertyName("itemId")]
    public string ItemId { get; set; } = string.Empty;

    [JsonPropertyName("artifactId")]
    public string ArtifactId { get; set; } = string.Empty;

    [JsonPropertyName("parentInstallationId")]
    public string? ParentInstallationId { get; set; }

    [JsonPropertyName("writtenAt")]
    public string? WrittenAt { get; set; }
}
