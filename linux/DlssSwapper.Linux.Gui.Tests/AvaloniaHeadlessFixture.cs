using System.Runtime.CompilerServices;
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
    private volatile string? _wedgedByTest;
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

    private static readonly TimeSpan HeadlessTestTimeout = TimeSpan.FromSeconds(60);

    public void Run(Action action, [CallerMemberName] string callerName = "")
    {
        ArgumentNullException.ThrowIfNull(action);
        ThrowIfWedged(callerName);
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
        if (!tcs.Task.Wait(HeadlessTestTimeout))
        {
            HandleHeadlessHang(callerName);
        }

        tcs.Task.GetAwaiter().GetResult();
    }

    public void Run(Action<string> action, [CallerMemberName] string callerName = "")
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
        }, callerName);
    }

    public void RunWithOwner(Action<Window, string> action, [CallerMemberName] string callerName = "")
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
        }, callerName);
    }

    public Task RunAsync(Func<Task> action, [CallerMemberName] string callerName = "")
    {
        ArgumentNullException.ThrowIfNull(action);
        return RunAsyncCore(action, callerName);
    }

    private async Task RunAsyncCore(Func<Task> action, string callerName)
    {
        ThrowIfWedged(callerName);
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
        try
        {
            await tcs.Task.WaitAsync(HeadlessTestTimeout).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            HandleHeadlessHang(callerName);
        }
    }

    private void ThrowIfWedged(string callerName)
    {
        if (_wedgedByTest is { } priorHang)
        {
            var label = string.IsNullOrWhiteSpace(callerName) ? "<unknown>" : callerName;
            throw new InvalidOperationException(
                $"Skipping '{label}' because AvaloniaHeadlessUiThread was wedged by earlier hung test '{priorHang}'.");
        }
    }

    private void HandleHeadlessHang(string callerName)
    {
        var label = string.IsNullOrWhiteSpace(callerName) ? "<unknown>" : callerName;
        _wedgedByTest ??= label;
        var state = _uiThread.ThreadState;
        Console.Error.WriteLine($"[HUNG-UI-TEST] '{label}' stalled >{(int)HeadlessTestTimeout.TotalSeconds}s on AvaloniaHeadlessUiThread (ThreadState={state}).");
        try { _shutdown.Cancel(); } catch { }
        throw new TimeoutException(
            $"Headless Avalonia UI test '{label}' timed out after {(int)HeadlessTestTimeout.TotalSeconds}s (UI thread state: {state}).");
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
