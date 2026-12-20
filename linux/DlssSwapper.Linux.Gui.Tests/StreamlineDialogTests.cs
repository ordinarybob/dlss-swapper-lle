using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using System.Text.Json;
using DlssSwapper.Linux.Gui;
using Xunit;

namespace DlssSwapper.Linux.Gui.Tests;

[Collection("Avalonia")]
public sealed class StreamlineDialogTests(AvaloniaHeadlessFixture fixture)
{
    [Fact]
    public void StreamlineDialog_OfflineSelectionFooterRespectsTranslations() => fixture.RunWithOwner((owner, fixtureRoot) =>
    {
        var root = Path.Combine(fixtureRoot, "streamline-game"); Directory.CreateDirectory(root);
        foreach (var name in new[] { "sl.common.dll", "sl.dlss_g.dll", "sl.interposer.dll", "sl.reflex.dll" })
            File.WriteAllBytes(Path.Combine(root, name), [1,2,3]);
        var network = new OfflineMetadata();
        LanguageAppearance.Apply("en-US", new Dictionary<string, string>
        {
            ["Linux_Streamline_Unknown"] = "Fixture unknown version",
            ["Linux_Streamline_NoBackup"] = "Fixture no backup",
            ["Linux_StreamlineDescription_common"] = "Fixture common services"
        });
        try
        {
            var window = new StreamlineGameWindow(root, "Fixture", null, network, Path.Combine(fixtureRoot, "sdk-cache"));
            var closed = window.ShowDialog(owner);
            Button Action(string name) => window.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, name));
            CheckBox? SelectAll() => window.GetVisualDescendants().OfType<CheckBox>().SingleOrDefault(box => Equals(box.Content, "Select all components"));
            var timeout = System.Diagnostics.Stopwatch.StartNew();
            while ((network.Requests == 0
                || SelectAll()?.IsEnabled != true
                || window.GetVisualDescendants().OfType<TextBlock>().Count(text => text.Text == "Fixture unknown version") < 4)
                && timeout.Elapsed < TimeSpan.FromSeconds(5))
            { TestUi.Flush(); Thread.Sleep(1); }
            Check(SelectAll()?.IsEnabled == true && !Action("Apply all").IsEnabled && Action("Close").IsEnabled,
                "Offline dialog must not offer an unspecified SDK update");
            Check(window.GetVisualDescendants().OfType<TextBlock>().Any(text => Equals(ToolTip.GetTip(text), "Fixture common services")),
                "Streamline component description ignored translation");
            Check(window.GetVisualDescendants().OfType<TextBlock>().Count(text => text.Text == "Fixture unknown version") >= 4
                && window.GetVisualDescendants().OfType<TextBlock>().Count(text => text.Text?.StartsWith("Restore: Fixture no backup") == true) == 4,
                "Streamline component rows ignored translated version/backup labels");
            var all = SelectAll()!;
            Check(!Action("Apply selected").IsEnabled, "Empty selection enabled Apply selected");
            all.IsChecked = true;
            var components = window.GetVisualDescendants().OfType<CheckBox>().Where(box => !ReferenceEquals(box, all)).ToArray();
            Check(components.Length == 4 && components.All(box => box.IsChecked == true) && !Action("Apply selected").IsEnabled, "Selection was lost or an unspecified SDK update was enabled");
            components[0].IsChecked = false;
            Check(all.IsChecked is null, "Partial selection not shown in select-all box");
            all.IsChecked = false; // Clicking an indeterminate header selects the remaining items.
            Check(all.IsChecked == true, "Partial select-all did not complete selection");
            all.IsChecked = false;
            Check(!Action("Apply selected").IsEnabled, "Clear all retained selected operation");
            Check(!Action("Restore selected").IsEnabled && !Action("Restore all originals").IsEnabled, "Restore enabled without backups");
            window.Width = window.MinWidth; window.Height = window.MinHeight; TestUi.Flush();
            foreach (var name in new[] { "Download selected package", "Use local package", "Restore all originals", "Restore selected", "Recover interrupted operation", "Apply selected", "Apply all", "Close" })
            {
                var button = Action(name); var point = button.TranslatePoint(default, window)!.Value;
                Check(point.Y >= 0 && point.Y + button.Bounds.Height <= window.ClientSize.Height + 1
                    && point.X >= 0 && point.X + button.Bounds.Width <= window.ClientSize.Width + 1, "Clipped Streamline action: " + name);
                Check(!button.GetVisualAncestors().OfType<ScrollViewer>().Any(), "Streamline action inside scroll: " + name);
            }
            Action("Close").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(closed.IsCompleted, "Close did not finish");
        }
        finally { LanguageAppearance.Apply("en-US"); }
        Check(network.Requests == 1 && Directory.GetFiles(root).Length == 4
            && Directory.GetFiles(root).All(file => File.ReadAllBytes(file).SequenceEqual(new byte[] {1,2,3})), "Selection changed files or acquired a package");
        Console.WriteLine("PASS headless Streamline selection/footer (not native Linux acceptance)");
    });

    [Fact]
    public void StreamlineDialog_MetadataAndFailedApplyPreserveSelectionAndCache() => fixture.RunWithOwner((owner, fixtureRoot) =>
    {
        var root = Path.Combine(fixtureRoot, "streamline-version"); Directory.CreateDirectory(root);
        foreach (var name in new[] { "sl.common.dll", "sl.dlss_g.dll", "sl.interposer.dll", "sl.reflex.dll" })
            File.WriteAllBytes(Path.Combine(root, name), [1,2,3]);
        VerifyVersionAndFailedApply(owner, root, fixtureRoot);
    });

    [Fact]
    public void StreamlineDialog_PendingRecovery_ShowsBannerAndDisablesApplyAndRestore() => fixture.RunWithOwner((owner, fixtureRoot) =>
    {
        var root = Path.Combine(fixtureRoot, "streamline-recovery");
        Directory.CreateDirectory(root);
        foreach (var name in new[] { "sl.common.dll", "sl.dlss_g.dll", "sl.interposer.dll", "sl.reflex.dll" })
        {
            File.WriteAllBytes(Path.Combine(root, name), StreamlineMutationDialogTests.DllBytes("current:" + name));
            File.WriteAllBytes(Path.Combine(root, name + ".dlsss"), StreamlineMutationDialogTests.DllBytes("orig:" + name));
        }
        File.WriteAllText(Path.Combine(root, ".streamline-transaction.json"), "{}");
        var network = new StreamlineMutationDialogTests.PackageHandler();
        var window = new StreamlineGameWindow(root, "Recovery fixture", null, network, Path.Combine(fixtureRoot, "sdk-recovery-cache"));
        var closed = window.ShowDialog(owner);
        Button Action(string name) => window.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, name));
        try
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            while (window.GetVisualDescendants().OfType<CheckBox>().SingleOrDefault(box => Equals(box.Content, "Select all components"))?.IsEnabled != true
                && timer.Elapsed < TimeSpan.FromSeconds(10))
            { TestUi.Flush(); Thread.Sleep(1); }
            var all = window.GetVisualDescendants().OfType<CheckBox>().Single(box => Equals(box.Content, "Select all components"));
            Check(all.IsEnabled, "Streamline recovery fixture did not finish loading components");
            all.IsChecked = true;
            TestUi.Flush();
            var banner = window.GetVisualDescendants().OfType<Border>().FirstOrDefault(border =>
                border.GetVisualDescendants().OfType<TextBlock>().Any(text =>
                    text.Text?.Contains("interrupted Streamline operation", StringComparison.OrdinalIgnoreCase) == true));
            Check(banner is { IsVisible: true }, "Recovery banner was not shown when .streamline-transaction.json exists");
            Check(!Action("Apply all").IsEnabled && !Action("Apply selected").IsEnabled
                && !Action("Restore all originals").IsEnabled && !Action("Restore selected").IsEnabled,
                "Apply/Restore buttons must be disabled when recovery is pending");
            Check(Action("Recover interrupted operation").IsEnabled && Action("Close").IsEnabled,
                "Recovery and Close buttons must remain enabled when recovery is pending");
        }
        finally
        {
            if (window.IsVisible) Action("Close").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var timer = System.Diagnostics.Stopwatch.StartNew();
            while (!closed.IsCompleted && timer.Elapsed < TimeSpan.FromSeconds(5)) { TestUi.Flush(); Thread.Sleep(1); }
        }
    });

    [Fact]
    public void StreamlineDialog_ClosingDuringStartup_CancelsCleanlyWithoutTrapping() => fixture.RunWithOwner((owner, fixtureRoot) =>
    {
        var root = Path.Combine(fixtureRoot, "streamline-startup-cancel");
        Directory.CreateDirectory(root);
        File.WriteAllBytes(Path.Combine(root, "sl.common.dll"), [1, 2, 3]);
        var handler = new BlockingMetadata();
        var window = new StreamlineGameWindow(root, "Cancel startup fixture", null, handler, Path.Combine(fixtureRoot, "sdk-cancel-cache"));
        var closed = window.ShowDialog(owner);
        Button Action(string name) => window.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, name));
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (!handler.Started.Task.IsCompleted && timer.Elapsed < TimeSpan.FromSeconds(5))
        { TestUi.Flush(); Thread.Sleep(1); }
        Check(handler.Started.Task.IsCompleted, "Startup metadata request did not begin");
        Check(Action("Close").IsEnabled, "Close button must stay enabled during startup so users can cancel");
        window.Close();
        timer.Restart();
        while ((!closed.IsCompleted || !handler.Cancelled) && timer.Elapsed < TimeSpan.FromSeconds(5))
        { TestUi.Flush(); Thread.Sleep(1); }
        Check(closed.IsCompleted && !window.IsVisible, "Closing StreamlineGameWindow during startup trapped the dialog open");
        Check(handler.Cancelled, "Closing StreamlineGameWindow during startup did not cancel _startupCancellation");
    });
    private static void VerifyVersionAndFailedApply(Window owner, string root, string fixtureRoot)
    {
        var network = new VersionMetadata();
        var cache = Path.Combine(fixtureRoot, "sdk-failure-cache");
        var window = new StreamlineGameWindow(root, "Version fixture", null, network, cache);
        var closed = window.ShowDialog(owner);
        Button Action(string name) => window.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, name));
        void Until(Func<bool> condition)
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            while (!condition() && timer.Elapsed < TimeSpan.FromSeconds(5)) { TestUi.Flush(); Thread.Sleep(1); }
            Check(condition(), "Streamline dialog did not finish the expected state transition");
        }
        Until(() => Action("Apply all").IsEnabled && window.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text?.Contains("Latest SDK: v2.12.0") == true));
        Check(network.Packages == 0, "Opening dialog downloaded the SDK");
        Check(window.GetVisualDescendants().OfType<TextBlock>().Count(text => text.Text == "v2.12.0 SDK") == 4, "Available rows did not update after version lookup");
        var versions = window.GetVisualDescendants().OfType<ComboBox>().Single();
        Check(versions.Items.Count == 2, "Historical SDK version missing from game picker");
        versions.SelectedIndex = 1;
        Until(() => Action("Apply all").IsEnabled && window.GetVisualDescendants().OfType<TextBlock>().Count(text => text.Text == "v2.7.32 SDK") == 4);
        window.GetVisualDescendants().OfType<CheckBox>().Single(box => Equals(box.Content, "Select all components")).IsChecked = true;
        Action("Apply selected").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Until(() => network.Packages == 1 && Action("Apply selected").IsEnabled);
        Check(network.LastPackage?.EndsWith("v2.7.32.zip") == true && versions.SelectedItem?.ToString() == "v2.7.32", "Apply or failure reset the selected historical SDK");
        Check(window.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text?.Contains("503") == true), "Failed acquisition not reported");
        Check(window.GetVisualDescendants().OfType<CheckBox>().All(box => box.IsChecked == true), "Failed acquisition lost selected components");
        Check(Directory.GetFiles(root).Length == 4 && Directory.GetFiles(root).All(file => File.ReadAllBytes(file).SequenceEqual(new byte[] {1,2,3})), "Failed acquisition changed game files");
        Check(!Directory.Exists(cache) || Directory.GetFiles(cache, "*", SearchOption.AllDirectories)
            .All(path => string.Equals(Path.GetFileName(path), ".prepare.lock", StringComparison.Ordinal)),
            "Failed acquisition retained partial package");
        Action("Close").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(closed.IsCompleted, "Failed operation prevented closing");
        Console.WriteLine("PASS headless Streamline metadata and failed apply (not native Linux acceptance)");
    }
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    private sealed class BlockingMetadata : HttpMessageHandler
    {
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal volatile bool Cancelled;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Started.TrySetResult();
            try { await Task.Delay(Timeout.Infinite, cancellationToken); }
            catch (OperationCanceledException) { Cancelled = true; throw; }
            throw new Exception("Blocking metadata request completed unexpectedly.");
        }
    }
    private sealed class OfflineMetadata : HttpMessageHandler
    {
        internal int Requests;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Requests);
            return Task.FromException<HttpResponseMessage>(new HttpRequestException(string.Concat(Enumerable.Repeat("Metadata server is unavailable. ", 100))));
        }
    }
    private sealed class VersionMetadata : HttpMessageHandler
    {
        internal int Packages;
        internal string? LastPackage;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri?.Host == "api.github.com")
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    RequestMessage = request,
                    Content = new StringContent(JsonSerializer.Serialize(new[] { "v2.12.0", "v2.7.32" }.Select(tag => new { tag_name = tag, assets = new[]
                    { new { name = $"streamline-sdk-{tag}.zip", browser_download_url = $"https://github.com/NVIDIA-RTX/Streamline/releases/download/{tag}/{tag}.zip" } } })))
                });
            Interlocked.Increment(ref Packages);
            LastPackage = request.RequestUri?.AbsoluteUri;
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable) { RequestMessage = request });
        }
    }
}
