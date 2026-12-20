using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DLSS_Swapper.Data;
using SQLite;
using Xunit;

[CollectionDefinition("StaticState", DisableParallelization = true)]
public sealed class StaticStateCollection;

internal static class SymlinkTestHelper
{
    public static bool TryCreateFileSymlink(string linkPath, string targetPath)
    {
        try
        {
            File.CreateSymbolicLink(linkPath, targetPath);
            return true;
        }
        catch (Exception ex) when (OperatingSystem.IsWindows() && (ex is UnauthorizedAccessException or IOException))
        {
            return false;
        }
    }

    public static bool TryCreateDirectorySymlink(string linkPath, string targetPath)
    {
        try
        {
            Directory.CreateSymbolicLink(linkPath, targetPath);
            return true;
        }
        catch (Exception ex) when (OperatingSystem.IsWindows() && (ex is UnauthorizedAccessException or IOException))
        {
            return false;
        }
    }
}

namespace DLSS_Swapper
{
    internal enum LoggingLevel { Normal, Verbose }

    internal sealed class App
    {
        public static App CurrentApp { get; } = new();
        public HttpClient HttpClient { get; set; } = null!;
        public bool RunOnUIThread(Action action) { action(); return true; }
    }

    internal sealed class Settings
    {
        public static Settings Instance { get; } = new();
        public static ProxySettings ProxySettings { get; set; } = new();
        public const int MaxCoverHydrationConcurrency = 64;
        public int CoverHydrationConcurrency => 2;
        public int RecursiveScanConcurrency => 2;
        public int DatabaseWriteBatchSize { get; set; } = 550;
        public string[] CustomGameAssetDirectoryPatterns { get; set; } = [];
        public LoggingLevel LoggingLevel => LoggingLevel.Normal;
        public bool DontShowManualLaunchPrompt { get; set; }
        public bool SetupManualLaunchOnImport { get; set; }
        internal bool SaveResult { get; set; }
        internal int SaveCalls { get; set; }
        internal bool SaveJson() { SaveCalls++; return SaveResult; }
    }

    internal static class Logger
    {
        public static void Error(Exception error, string message) { }
        public static void Error(Exception error) { }
        public static void Error(string message) { }
        public static void Verbose(string message) { }
        public static void Info(string message) { }
    }

    internal sealed class AsyncMutex
    {
        readonly SemaphoreSlim _semaphore = new(1, 1);

        public async Task<IDisposable> LockAsync()
        {
            await _semaphore.WaitAsync().ConfigureAwait(false);
            return new Releaser(_semaphore);
        }

        sealed class Releaser(SemaphoreSlim semaphore) : IDisposable
        {
            int _disposed;
            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) == 0)
                {
                    semaphore.Release();
                }
            }
        }
    }

    internal sealed class Database
    {
        internal static Database Instance { get; } = new();
        internal AsyncMutex Mutex { get; } = new();
        internal SQLiteAsyncConnection Connection { get; set; } = null!;
    }

    public partial class NetworkTesterWindowModel : ObservableObject
    {
        public string Domain { get; set; } = "127.0.0.1";
        string _dlssSwapperDomainTestLink => Domain;
        public bool CancelBeforeStart { get; set; }
        public bool RunningTest9 { get; set; }
        public string Test9Result { get; set; } = "";
        public int Completed { get; private set; }
        public List<string> Messages { get; } = [];
        CancellationTokenSource StartTest()
        {
            var source = new CancellationTokenSource();
            if (CancelBeforeStart) source.Cancel();
            return source;
        }
        void CompleteTest(CancellationTokenSource source) { Completed++; source.Dispose(); }
        void AppendTestResults(string name, string message) => Messages.Add(message);
    }
}

namespace DLSS_Swapper.Data
{
    internal record DLLRecord
    {
        [JsonIgnore]
        public LocalRecord? LocalRecord { get; set; } = new();
        [JsonIgnore]
        public Func<Task<(bool Success, string Message, bool Cancelled)>> Download { get; set; } =
            () => Task.FromResult((true, "", false));
        public Task<(bool Success, string Message, bool Cancelled)> DownloadAsync() => Download();
        public GameAssetType AssetType { get; init; }
        public bool IsDevFile { get; init; }
        public ulong VersionNumber { get; init; }
        public Version DisplayVersionVersion { get; init; } = new(0, 0);
        public int CompareTo(DLLRecord other) => other.VersionNumber.CompareTo(VersionNumber);
    }

    internal sealed class LocalRecord
    {
        public object? FileDownloader { get; set; }
        public bool IsDownloaded { get; set; }
    }

    internal class DLLManager
    {
        public ObservableCollection<DLLRecord> DLSSRecords { get; } = [];
        public ObservableCollection<DLLRecord> DLSSGRecords { get; } = [];
        public ObservableCollection<DLLRecord> DLSSDRecords { get; } = [];
        public ObservableCollection<DLLRecord> FSR31DX12Records { get; } = [];
        public ObservableCollection<DLLRecord> FSR31VKRecords { get; } = [];
        public ObservableCollection<DLLRecord> XeSSRecords { get; } = [];
        public ObservableCollection<DLLRecord> XeLLRecords { get; } = [];
        public ObservableCollection<DLLRecord> XeSSFGRecords { get; } = [];
        public ObservableCollection<DLLRecord> XeSSDX11Records { get; } = [];
    }

    [Table("game")]
    internal sealed class Game
    {
        readonly Func<Task> _work;

        public Game() : this(string.Empty, () => Task.CompletedTask)
        {
        }

        public Game(string id, Func<Task> work)
        {
            ID = id;
            Title = id;
            _work = work;
        }

        internal event PropertyChangedEventHandler? PropertyChanged;
        internal int ScanSubscribers => PropertyChanged?.GetInvocationList().Length ?? 0;
        internal bool Processing { get; private set; }
        internal bool NeedsProcessing { get; set; }
        internal Action<Game> StartScan { get; set; } = game => game.SetProcessing(true);
        internal void ProcessGame(bool forceNeedsProcessing) => StartScan(this);
        internal void SetProcessing(bool processing)
        {
            Processing = processing;
            PropertyChanged?.Invoke(this, new(nameof(Processing)));
        }
        internal Func<DLLRecord, Task<(bool Success, string Message, bool PromptToRelaunchAsAdmin)>> Update { get; set; } =
            _ => Task.FromResult((true, "", false));
        internal Task<(bool Success, string Message, bool PromptToRelaunchAsAdmin)> UpdateDllAsync(DLLRecord record) => Update(record);

        [PrimaryKey]
        [Column("id")]
        public string ID { get; set; }

        [Column("title")]
        public string Title { get; set; }

        [Column("is_favourite")]
        public bool IsFavourite { get; set; }

        [Column("is_hidden")]
        public bool? IsHidden { get; set; }

        [Ignore]
        public bool SaveResult { get; set; }

        [Column("notes")]
        public string Notes { get; set; } = "";

        [Ignore]
        public bool DeleteResult { get; set; }

        public Task<bool> DeleteAsync()
        {
            if (DeleteResult)
            {
                GameManager.Instance.RemoveGame(this);
            }
            return Task.FromResult(DeleteResult);
        }

        [Ignore]
        public bool? LastBypassBatch { get; private set; }
        public Task<bool> SaveToDatabaseAsync(bool bypassBatch = false)
        {
            LastBypassBatch = bypassBatch;
            return Task.FromResult(SaveResult);
        }
        public Task LoadCoverImageAsync() => _work();
        public Task RefreshCoverFromSourceAsync() => _work();
    }

    internal sealed class GameManager
    {
        public static GameManager Instance { get; } = new();
        public bool Removed { get; set; }
        public void RemoveGame(Game game) => Removed = true;
    }
}

namespace DLSS_Swapper.Data.ManuallyAdded
{
    internal sealed class ManuallyAddedGame
    {
        public string Title { get; set; } = "";
        public string InstallPath { get; set; } = "";
        public string? LaunchExecutable { get; set; }
        public string? LaunchArguments { get; set; }
        public string? LaunchWorkingDirectory { get; set; }
        public bool SaveResult { get; set; } = true;
        public int SaveCalls { get; private set; }
        public Task<bool> SaveToDatabaseAsync(bool bypassBatch)
        {
            if (!bypassBatch) throw new Exception("Bulk launch must persist each accepted choice immediately.");
            SaveCalls++;
            return Task.FromResult(SaveResult);
        }
    }
}

namespace DLSS_Swapper.UserControls
{
    public partial class DLLPickerControlModel : ObservableObject
    {
        bool _applying;
        readonly WeakReference<ApplyDialog> _parentDialogWeakReference;
        internal ApplyDialog Dialog { get; } = new();
        internal DLLRecord? SelectedDLLRecord { get; set; }
        internal Game Game { get; } = new("apply-fixture", () => Task.CompletedTask);
        public bool CanSwap { get; set; } = true;
        public bool CanCloseParentDialog { get; set; }
        public IAsyncRelayCommand ResetDllCommand { get; } = new AsyncRelayCommand(() => Task.CompletedTask);
        public List<string> Messages { get; } = [];
        public DLLPickerControlModel() => _parentDialogWeakReference = new(Dialog);
        void ShowTempInfoBar(string title, string message,
            Microsoft.UI.Xaml.Controls.InfoBarSeverity severity = Microsoft.UI.Xaml.Controls.InfoBarSeverity.Informational)
            => Messages.Add(message);
    }

    internal sealed class ApplyDialog
    {
        public bool IsSecondaryButtonEnabled { get; set; } = true;
        public bool Hidden { get; private set; }
        public void Hide() => Hidden = true;
    }

    public partial class GameControlModel : ObservableObject
    {
        internal Game Game { get; } = new("metadata-fixture", () => Task.CompletedTask);
        public string GameTitle { get; set; } = "";
        public bool GameTitleHasChanged => GameTitle != Game.Title;
        public List<string> Errors { get; } = [];
        public bool IsManuallyAdded { get; set; } = true;
        internal FakeGameControl Control { get; } = new();
        void Close() => Control.Hide();
        bool TryGetActionHost(out FakeGameControl host) { host = Control; return true; }
        bool TryGetGameControl(out FakeGameControl control) { control = Control; return true; }
        Task ShowPersistenceErrorAsync(string key) { Errors.Add(key); return Task.CompletedTask; }
    }

    internal sealed class GameControl(Game game)
    {
        internal static int Opened { get; set; }
        internal Game Game { get; } = game;
        public Task ShowAsync() { Opened++; return Task.CompletedTask; }
    }

    internal sealed class FakeGameControl
    {
        public object XamlRoot { get; } = new();
        public bool Hidden { get; private set; }
        public void Hide() => Hidden = true;
    }
}

namespace DLSS_Swapper.Helpers
{
    public partial class ResourceHelper
    {
        public static string GetString(string key) => key;
        public static string GetFormattedResourceTemplate(string key, params object[] args) => key;
    }

    public sealed class EasyContentDialog(object root)
    {
        public static Func<EasyContentDialog, Task<Microsoft.UI.Xaml.Controls.ContentDialogResult>>? Interact { get; set; }
        public object Root { get; } = root;
        public string Title { get; set; } = "";
        public string PrimaryButtonText { get; set; } = "";
        public string CloseButtonText { get; set; } = "";
        public Microsoft.UI.Xaml.Controls.ContentDialogButton DefaultButton { get; set; }
        public object? Content { get; set; }
        public Dictionary<string, object> Resources { get; } = [];
        public event EventHandler<Microsoft.UI.Xaml.Controls.TestClickArgs>? PrimaryButtonClick;
        public bool Hidden { get; private set; }
        public void Hide() => Hidden = true;
        public Task<Microsoft.UI.Xaml.Controls.ContentDialogResult> ShowAsync() => Interact!(this);
        public async Task<bool> ClickSaveAsync()
        {
            var args = new Microsoft.UI.Xaml.Controls.TestClickArgs();
            PrimaryButtonClick?.Invoke(this, args);
            await args.Completion.Task;
            return args.Cancel;
        }
    }
}

namespace Microsoft.UI.Xaml
{
    public enum TextWrapping { Wrap }
    public enum Visibility { Visible, Collapsed }
}

namespace Microsoft.UI.Xaml.Controls
{
    public enum InfoBarSeverity { Informational, Error }
    public sealed class ProgressRing { public bool IsIndeterminate { get; set; } }
    public enum ContentDialogButton { Primary }
    public enum ContentDialogResult { Primary, None }
    public sealed class TextBox
    {
        public double MinHeight { get; set; }
        public Microsoft.UI.Xaml.TextWrapping TextWrapping { get; set; }
        public bool AcceptsReturn { get; set; }
        public string Text { get; set; } = "";
    }
    public sealed class TextBlock
    {
        public string Text { get; set; } = "";
        public Microsoft.UI.Xaml.TextWrapping TextWrapping { get; set; }
        public Microsoft.UI.Xaml.Visibility Visibility { get; set; }
    }
    public sealed class StackPanel
    {
        public double Spacing { get; set; }
        public List<object> Children { get; } = [];
    }
    public sealed class TestClickArgs
    {
        public bool Cancel { get; set; }
        public TaskCompletionSource Completion { get; } = new();
        public TestDeferral GetDeferral() => new(Completion);
    }
    public sealed class TestDeferral(TaskCompletionSource completion)
    {
        public void Complete() => completion.SetResult();
    }
}

// Test-only in-memory vault. No Windows credential APIs are loaded or called.
namespace Windows.Security.Credentials
{
    public sealed class PasswordCredential(string resource, string userName, string password)
    {
        public string Resource => resource;
        public string UserName => userName;
        public string Password => password;
        public void RetrievePassword() { }
    }

    public sealed class PasswordVault
    {
        internal static PasswordCredential? Stored;
        internal static bool Fail;
        public PasswordCredential Retrieve(string resource, string userName)
        {
            if (Fail) throw new IOException("Fixture vault failure.");
            return Stored ?? throw new COMException("Not found", -2147023728);
        }
        public void Add(PasswordCredential credential)
        {
            if (Fail) throw new IOException("Fixture vault failure.");
            Stored = credential;
        }
        public void Remove(PasswordCredential credential)
        {
            if (Fail) throw new IOException("Fixture vault failure.");
            Stored = null;
        }
    }
}
