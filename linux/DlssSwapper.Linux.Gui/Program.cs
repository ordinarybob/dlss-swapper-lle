using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia;

namespace DlssSwapper.Linux.Gui;

internal static class Program
{
    private static readonly Lazy<IntPtr> IsolatedHarfBuzzHandle = new(() => LoadIsolatedHarfBuzz(AppContext.BaseDirectory));

    [STAThread]
    public static void Main(string[] args)
    {
        PreloadIsolatedHarfBuzz();
        using var instance = new SingleInstance();
        if (!instance.IsPrimary)
        {
            try { instance.ActivateExisting(); }
            catch (Exception error) { AppLog.Write(ApplicationLogLevel.Error, error.Message); Console.Error.WriteLine("Could not activate the running application: " + error.Message); Environment.ExitCode = 1; }
            return;
        }
        instance.Listen(() => Avalonia.Threading.Dispatcher.UIThread.Post(App.ActivateMainWindow));
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        PreloadIsolatedHarfBuzz();
        return AppBuilder
            .Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();
    }

    internal static IntPtr PreloadIsolatedHarfBuzz(string? baseDirectory = null) =>
        baseDirectory is null ? IsolatedHarfBuzzHandle.Value : LoadIsolatedHarfBuzz(baseDirectory);

    private static IntPtr LoadIsolatedHarfBuzz(string baseDirectory)
    {
        if (!OperatingSystem.IsLinux() || string.IsNullOrWhiteSpace(baseDirectory))
        {
            return IntPtr.Zero;
        }

        string? candidate = null;
        foreach (var relativePath in new[]
        {
            "libHarfBuzzSharp.so",
            Path.Combine("runtimes", "linux-x64", "native", "libHarfBuzzSharp.so"),
            Path.Combine("runtimes", "linux-arm64", "native", "libHarfBuzzSharp.so"),
        })
        {
            var fullPath = Path.Combine(baseDirectory, relativePath);
            if (File.Exists(fullPath))
            {
                candidate = fullPath;
                break;
            }
        }

        if (candidate is null)
        {
            return IntPtr.Zero;
        }

        // On Linux distributions where libfreetype dynamically loads system libharfbuzz.so.0 with RTLD_GLOBAL
        // (e.g. Ubuntu 25.10/26.04 LTS), eagerly loading bundled libHarfBuzzSharp.so with RTLD_NOW | RTLD_DEEPBIND
        // ensures its internal hb_* PLT bindings resolve to itself rather than an ABI-incompatible system HarfBuzz.
        const int rtldNow = 0x00002;
        const int rtldDeepBind = 0x00008;
        var handle = TryDlOpen(candidate, rtldNow | rtldDeepBind);
        if (handle == IntPtr.Zero)
        {
            handle = TryDlOpen(candidate, rtldNow);
        }

        if (handle != IntPtr.Zero)
        {
            try
            {
                var hbAssembly = Assembly.Load("HarfBuzzSharp");
                NativeLibrary.SetDllImportResolver(
                    hbAssembly,
                    (libraryName, _, _) =>
                        libraryName.Contains("HarfBuzzSharp", StringComparison.OrdinalIgnoreCase)
                            ? handle
                            : IntPtr.Zero);
            }
            catch (Exception)
            {
                // Resolver may already be registered (e.g. in test hosts); glibc still caches the RTLD_DEEPBIND handle.
            }
        }

        return handle;
    }

    private static IntPtr TryDlOpen(string fileName, int flags)
    {
        try
        {
            return LibDlOpen(fileName, flags);
        }
        catch (DllNotFoundException)
        {
            try
            {
                return LibCOpen(fileName, flags);
            }
            catch (Exception)
            {
                return IntPtr.Zero;
            }
        }
        catch (EntryPointNotFoundException)
        {
            return IntPtr.Zero;
        }
    }

    [DllImport("libdl.so.2", EntryPoint = "dlopen")]
    private static extern IntPtr LibDlOpen([MarshalAs(UnmanagedType.LPUTF8Str)] string fileName, int flags);

    [DllImport("libc.so.6", EntryPoint = "dlopen")]
    private static extern IntPtr LibCOpen([MarshalAs(UnmanagedType.LPUTF8Str)] string fileName, int flags);
}
