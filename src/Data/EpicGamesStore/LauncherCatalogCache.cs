using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace DLSS_Swapper.Data.EpicGamesStore;

internal class LauncherCatalogCache
{
    [JsonPropertyName("items")]
    public Dictionary<string, CatalogCacheEntry> Items { get; set; } = new();

    internal class CatalogCacheEntry
    {
        [JsonPropertyName("item")]
        public CacheItem? Item { get; set; }
    }
}
