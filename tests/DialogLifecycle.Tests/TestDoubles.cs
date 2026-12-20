using Xunit;

[CollectionDefinition("StaticState", DisableParallelization = true)]
public sealed class StaticStateCollection;

namespace DLSS_Swapper
{
    internal sealed class Settings
    {
        internal static Settings Instance { get; } = new();
        internal int AppTheme => 0;
        internal bool HasCompletedInitialDeepScan { get; set; }
    }
}

namespace DLSS_Swapper.Data
{
    internal sealed class GameManager
    {
        internal static GameManager Instance { get; } = new();
        internal Func<Task> LoadCache { get; set; } = () => Task.CompletedTask;
        internal Task LoadGamesFromCacheAsync() => LoadCache();
    }
}

namespace DLSS_Swapper.Helpers
{
    internal static class ResourceHelper
    {
        internal static string GetString(string key) => key;
    }
}

namespace DLSS_Swapper.Pages
{
    public partial class GameGridPageModel
    {
        internal bool IsGameListLoading { get; set; }
        internal bool IsDLSSLoading { get; set; }
        internal bool IsBackgroundScanRunning { get; set; }
        internal string ScanProgressText { get; set; } = "";
        internal int PublishedCounts { get; private set; }
        internal readonly FakeGamePage gameGridPage = new();
        internal Func<bool, bool, Func<Task>, Task> Scan { get; set; } = (_, _, _) => Task.CompletedTask;
        private Task LoadGamesWithProgressAsync(bool forceNeedsProcessing, bool exhaustiveScan, Func<Task> candidateLibraryReady)
            => Scan(forceNeedsProcessing, exhaustiveScan, candidateLibraryReady);
        private void PublishVisibleGameCount()
        {
            if (IsGameListLoading || IsDLSSLoading || IsBackgroundScanRunning)
                throw new Exception("Cleanup must precede publishing the visible count.");
            PublishedCounts++;
        }
    }

    internal sealed class FakeGamePage
    {
        internal Action Prepare { get; set; } = () => { };
        internal Func<Task> Wait { get; set; } = () => Task.CompletedTask;
        internal void PrepareVisibleCoverWait() => Prepare();
        internal Task WaitForVisibleCoverAsync() => Wait();
    }
}

namespace Microsoft.UI.Xaml
{
    public sealed class XamlRoot;
}

namespace Microsoft.UI.Xaml.Controls
{
    public enum ContentDialogResult { None, Primary }

    public class ContentDialog
    {
        public Dictionary<string, object> TemplateParts { get; } = [];
        protected object? GetTemplateChild(string name) => TemplateParts.GetValueOrDefault(name);
        protected virtual void OnApplyTemplate() { }
        public void ApplyTemplate() => OnApplyTemplate();

        static int _active;
        public static int Peak { get; private set; }

        public static void ResetPeak()
        {
            Peak = 0;
        }

        public XamlRoot? XamlRoot { get; set; }
        public int RequestedTheme { get; set; }
        public bool FailOnShow { get; init; }
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        readonly TaskCompletionSource<ContentDialogResult> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public event EventHandler? Closed;

        public Task<ContentDialogResult> ShowAsync()
        {
            if (FailOnShow) throw new IOException("Injected native ShowAsync failure.");
            var count = Interlocked.Increment(ref _active);
            Peak = Math.Max(Peak, count);
            if (count != 1) throw new Exception("Only a single ContentDialog can be open at any time.");
            Started.TrySetResult();
            return _completion.Task;
        }

        public void BeginClose() => Closed?.Invoke(this, EventArgs.Empty);

        public void Complete(ContentDialogResult result)
        {
            Interlocked.Decrement(ref _active);
            _completion.SetResult(result);
        }

        public void Hide()
        {
            BeginClose();
            Complete(ContentDialogResult.None);
        }

        public void Fail()
        {
            Interlocked.Decrement(ref _active);
            _completion.SetException(new IOException("Injected native completion failure."));
        }
    }
}
