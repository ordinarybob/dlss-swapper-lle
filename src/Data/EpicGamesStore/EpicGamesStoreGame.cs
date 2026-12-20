using System;
using System.IO;
using System.Threading.Tasks;
using DLSS_Swapper.Interfaces;
using SQLite;

namespace DLSS_Swapper.Data.EpicGamesStore;

[Table("epic_games_store_game")]
internal class EpicGamesStoreGame : Game
{
    public override GameLibrary GameLibrary => GameLibrary.EpicGamesStore;

    public override bool IsReadyToPlay => true;

    [Column("remote_header_image")]
    public string RemoteHeaderImage { get; set; } = string.Empty;

    [Column("local_cache_image")]
    public string LocalCacheImage { get; set; } = string.Empty;

    public EpicGamesStoreGame()
    {

    }

    public EpicGamesStoreGame(string catalogItemId)
    {
        PlatformId = catalogItemId;
        SetID();
    }

    protected override async Task UpdateCacheImageAsync()
    {
        if (string.IsNullOrEmpty(LocalCacheImage) == false && File.Exists(LocalCacheImage))
        {
            try
            {
                using var fileStream = File.OpenRead(LocalCacheImage);
                await ResizeCoverAsync(fileStream).ConfigureAwait(false);
                if (File.Exists(ExpectedCoverImage))
                {
                    return;
                }
            }
            catch (Exception err)
            {
                Logger.Error(err, $"Could not load local Epic Games Store cache image: {LocalCacheImage}");
            }
        }

        if (string.IsNullOrEmpty(RemoteHeaderImage))
        {
            return;
        }

        // If the remote image does not already have query arguments, add some to load a smaller image.
        if (RemoteHeaderImage.Contains('?') == false)
        {
            RemoteHeaderImage = RemoteHeaderImage + "?w=600&h=900&resize=1";
        }

        await DownloadCoverAsync(RemoteHeaderImage).ConfigureAwait(false);
    }

    public override bool UpdateFromGame(Game game)
    {
        var didChange = ParentUpdateFromGame(game);

        if (game is EpicGamesStoreGame epicGamesStoreGame)
        {
            if (RemoteHeaderImage != epicGamesStoreGame.RemoteHeaderImage)
            {
                RemoteHeaderImage = epicGamesStoreGame.RemoteHeaderImage;
                didChange = true;
            }

            if (LocalCacheImage != epicGamesStoreGame.LocalCacheImage)
            {
                LocalCacheImage = epicGamesStoreGame.LocalCacheImage;
                didChange = true;
            }
        }

        return didChange;
    }
}
