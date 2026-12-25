using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using DLSS_Swapper.Data;
using DLSS_Swapper.UserControls;

namespace DLSS_Swapper.Pages;

public partial class GameGridPageModel
{
    [RelayCommand]
    async Task EditGameTagsAsync(Game? game)
    {
        if (game is null || game.Processing)
        {
            return;
        }

        await GameTagsDialog.ShowAsync(gameGridPage.XamlRoot, game);
    }

    [RelayCommand(CanExecute = nameof(CanApplyBatchDll))]
    async Task BatchTagSelectedGamesAsync()
    {
        var games = SelectedGames.ToList();
        if (games.Count == 0 || CanApplyBatchDll == false)
        {
            return;
        }

        var updatedCount = await BatchTagsDialog.ShowAsync(gameGridPage.XamlRoot, games);
        if (updatedCount.HasValue)
        {
            ExitSelectionMode();
        }
    }

    [RelayCommand(CanExecute = nameof(CanApplyBatchDll))]
    async Task BatchRestoreSelectedGamesAsync()
    {
        var games = SelectedGames.ToList();
        if (games.Count == 0 || CanApplyBatchDll == false)
        {
            return;
        }

        IsBatchUpdateRunning = true;
        var didRestore = false;
        try
        {
            didRestore = await BatchRestoreWorkflow.RunAsync(gameGridPage.XamlRoot, games);
        }
        finally
        {
            IsBatchUpdateRunning = false;
        }

        if (didRestore)
        {
            ExitSelectionMode();
        }
    }
}
