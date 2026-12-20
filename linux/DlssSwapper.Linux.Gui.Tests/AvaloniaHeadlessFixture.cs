using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using DlssSwapper.Linux.Gui;
using Xunit;

namespace DlssSwapper.Linux.Gui.Tests;

[CollectionDefinition("Avalonia", DisableParallelization = true)]
public sealed class AvaloniaCollection : ICollectionFixture<AvaloniaHeadlessFixture>
{
}

public sealed class AvaloniaHeadlessFixture : IDisposable
{
    private readonly CancellationTokenSource _shutdown = new();
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Thread _uiThread;
    private bool _disposed;

    public AvaloniaHeadlessFixture()
    {
        _uiThread = new Thread(RunUiLoop)
        {
            IsBackground = true,
            Name = "AvaloniaHeadlessUiThread",
        };
        if (OperatingSystem.IsWindows())
        {
            _uiThread.SetApartmentState(ApartmentState.STA);
        }
        _uiThread.Start();
        _ready.Task.GetAwaiter().GetResult();
    }

    private void RunUiLoop()
    {
        try
        {
            // No desktop lifetime: App cannot construct MainWindow or discover real libraries.
            // Use real text layout: the dummy renderer stalls on blank-line confirmation text.
            AppBuilder.Configure<App>()
                .UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
            _ready.SetResult();
            Dispatcher.UIThread.MainLoop(_shutdown.Token);
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _ready.TrySetException(ex);
        }
    }

    public void Run(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        _ready.Task.GetAwaiter().GetResult();
        if (Dispatcher.UIThread.CheckAccess())
        {
            action();
            return;
        }

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Dispatcher.UIThread.Post(() =>
        {
            try
            {
                action();
                tcs.SetResult();
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
        });
        tcs.Task.GetAwaiter().GetResult();
    }

    public void Run(Action<string> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        Run(() =>
        {
            var root = CreateTempDirectory();
            try
            {
                action(root);
            }
            finally
            {
                TestUi.Flush();
                CleanupTempDirectory(root);
            }
        });
    }

    public void RunWithOwner(Action<Window, string> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        Run(() =>
        {
            var root = CreateTempDirectory();
            var owner = new Window { Width = 1100, Height = 800 };
            owner.Show();
            try
            {
                action(owner, root);
            }
            finally
            {
                try
                {
                    owner.Close();
                }
                finally
                {
                    LanguageAppearance.Apply("en-US");
                    TestUi.Flush();
                    CleanupTempDirectory(root);
                }
            }
        });
    }

    public Task RunAsync(Func<Task> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        return RunAsyncCore(action);
    }

    private async Task RunAsyncCore(Func<Task> action)
    {
        await _ready.Task.ConfigureAwait(false);
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async void Execute()
        {
            try
            {
                await action();
                tcs.SetResult();
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
        }
        Dispatcher.UIThread.Post(Execute);
        await tcs.Task.ConfigureAwait(false);
    }

    internal static string CreateTempDirectory()
    {
        var root = Path.Combine(Path.GetTempPath(), "lle-ui-fixture-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    internal static void CleanupTempDirectory(string root)
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, true);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _shutdown.Cancel();
        _uiThread.Join(TimeSpan.FromSeconds(10));
        _shutdown.Dispose();
    }
}
