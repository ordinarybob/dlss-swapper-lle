using System.IO.Pipes;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace DlssSwapper.Linux.Gui;

internal sealed class SingleInstance : IDisposable
{
    private const int MaxUnixSocketPathBytes = 107;
    private readonly Mutex _mutex;
    private readonly string _name;
    private readonly string? _unixSocketPath;
    private readonly CancellationTokenSource _stop = new();
    private Task? _listener;
    private bool _disposed;
    public bool IsPrimary { get; }

    public SingleInstance(string? identity = null)
    {
        identity ??= Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
        _name = "LLE.GUI." + hash[..24];
        if (!OperatingSystem.IsWindows())
        {
            _unixSocketPath = ResolveUnixSocketPath(hash[..16]);
        }
        // Separate Linux terminals/WSL launches have different sessions. The
        // existing window must still be shared by launches from the same user.
        _mutex = new Mutex(false, _name, new NamedWaitHandleOptions
        {
            CurrentUserOnly = true,
            CurrentSessionOnly = false,
        });
        try { IsPrimary = _mutex.WaitOne(0); }
        catch (AbandonedMutexException) { IsPrimary = true; }
    }

    public void Listen(Action activate)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!IsPrimary || _listener is not null) throw new InvalidOperationException("Only the primary instance can listen.");
        _listener = OperatingSystem.IsWindows()
            ? Task.Run(() => ListenWindowsPipeAsync(activate))
            : Task.Run(() => ListenUnixSocketAsync(activate));
    }

    public void ActivateExisting()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (IsPrimary) throw new InvalidOperationException("The primary instance cannot activate itself.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        if (OperatingSystem.IsWindows())
        {
            using var pipe = new NamedPipeClientStream(".", _name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            pipe.ConnectAsync(timeout.Token).GetAwaiter().GetResult();
            pipe.WriteAsync(new byte[] { 1 }, timeout.Token).AsTask().GetAwaiter().GetResult();
            var response = new byte[1];
            if (pipe.ReadAsync(response, timeout.Token).AsTask().GetAwaiter().GetResult() != 1 || response[0] != 1)
                throw new IOException("The running application did not acknowledge activation.");
            return;
        }

        ActivateUnixSocket(timeout.Token);
    }

    private async Task ListenWindowsPipeAsync(Action activate)
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                await using var pipe = new NamedPipeServerStream(_name, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(_stop.Token);
                var request = new byte[1];
                using var requestTimeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                requestTimeout.CancelAfter(TimeSpan.FromSeconds(3));
                try
                {
                    if (await pipe.ReadAsync(request, requestTimeout.Token) == 1 && request[0] == 1)
                    {
                        activate();
                        await pipe.WriteAsync(new byte[] { 1 }, requestTimeout.Token);
                    }
                }
                catch (IOException) { /* A departing secondary must not stop activation for later launches. */ }
                catch (OperationCanceledException) when (!_stop.IsCancellationRequested) { }
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or SocketException or UnauthorizedAccessException)
        {
            AppLog.Write(ApplicationLogLevel.Error, "Single-instance listener failed: " + error.Message);
        }
    }

    private async Task ListenUnixSocketAsync(Action activate)
    {
        var socketPath = _unixSocketPath;
        if (socketPath is null)
        {
            AppLog.Write(ApplicationLogLevel.Error, "Single-instance listener disabled: no private Unix socket directory was available.");
            return;
        }

        try
        {
            EnsureSocketDirectoryForPath(socketPath);
            if (File.Exists(socketPath))
            {
                File.Delete(socketPath);
            }

            using var server = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            server.Bind(new UnixDomainSocketEndPoint(socketPath));
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(socketPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            server.Listen(4);

            while (!_stop.IsCancellationRequested)
            {
                using var client = await server.AcceptAsync(_stop.Token);
                using var requestTimeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                requestTimeout.CancelAfter(TimeSpan.FromSeconds(3));
                try
                {
                    var request = new byte[1];
                    if (await client.ReceiveAsync(request, SocketFlags.None, requestTimeout.Token) == 1 && request[0] == 1)
                    {
                        activate();
                        await client.SendAsync(new byte[] { 1 }, SocketFlags.None, requestTimeout.Token);
                    }
                }
                catch (Exception error) when (error is IOException or SocketException)
                {
                    // A departing secondary must not stop activation for later launches.
                }
                catch (OperationCanceledException) when (!_stop.IsCancellationRequested) { }
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or SocketException or UnauthorizedAccessException)
        {
            AppLog.Write(ApplicationLogLevel.Error, "Single-instance Unix socket listener failed: " + error.Message);
        }
        finally
        {
            try
            {
                if (File.Exists(socketPath))
                {
                    File.Delete(socketPath);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                AppLog.Write(ApplicationLogLevel.Warning, "Could not remove single-instance socket: " + error.Message);
            }
        }
    }

    private void ActivateUnixSocket(CancellationToken cancellationToken)
    {
        var socketPath = _unixSocketPath
            ?? throw new IOException("No private Unix socket directory is available for single-instance activation.");
        EnsureSocketDirectoryForPath(socketPath);

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!File.Exists(socketPath))
            {
                Thread.Sleep(25);
                continue;
            }

            using var client = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            try
            {
                client.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), cancellationToken).AsTask().GetAwaiter().GetResult();
                client.SendAsync(new byte[] { 1 }, SocketFlags.None, cancellationToken).AsTask().GetAwaiter().GetResult();
                var response = new byte[1];
                if (client.ReceiveAsync(response, SocketFlags.None, cancellationToken).AsTask().GetAwaiter().GetResult() != 1 || response[0] != 1)
                    throw new IOException("The running application did not acknowledge activation.");
                return;
            }
            catch (SocketException error) when (error.SocketErrorCode is SocketError.ConnectionRefused
                or SocketError.AddressNotAvailable
                or SocketError.TryAgain)
            {
                Thread.Sleep(25);
            }
            catch (SocketException error)
            {
                throw new IOException("Could not connect to the running application: " + error.Message, error);
            }
        }
    }

    private static string? ResolveUnixSocketPath(string hash16)
    {
        var fileName = $"lle-{hash16.ToLowerInvariant()}.sock";
        var xdg = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        if (!string.IsNullOrWhiteSpace(xdg) && Path.IsPathFullyQualified(xdg))
        {
            var trimmed = Path.TrimEndingDirectorySeparator(xdg);
            if (IsPrivateDirectory(trimmed))
            {
                var candidate = Path.Combine(trimmed, fileName);
                if (Encoding.UTF8.GetByteCount(candidate) <= MaxUnixSocketPathBytes)
                {
                    return candidate;
                }
            }
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(home))
        {
            home = Environment.GetEnvironmentVariable("HOME") ?? string.Empty;
        }
        if (!string.IsNullOrWhiteSpace(home) && Path.IsPathFullyQualified(home))
        {
            var fallbackDir = Path.Combine(Path.TrimEndingDirectorySeparator(home), ".cache", "dlss-swapper-lle", "run");
            var candidate = Path.Combine(fallbackDir, fileName);
            if (Encoding.UTF8.GetByteCount(candidate) <= MaxUnixSocketPathBytes)
            {
                return candidate;
            }
        }

        return null;
    }

    private static bool IsPrivateDirectory(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return Directory.Exists(path);
        }

        try
        {
            var info = new DirectoryInfo(path);
            if (!info.Exists || info.LinkTarget is not null)
            {
                return false;
            }

            var mode = File.GetUnixFileMode(path);
            const UnixFileMode sharedBits =
                UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
                UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;
            return (mode & sharedBits) == 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void EnsureSocketDirectoryForPath(string socketPath)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var directory = Path.GetDirectoryName(socketPath)
            ?? throw new IOException("Single-instance socket path has no parent directory.");
        const UnixFileMode userOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        if (!Directory.Exists(directory))
        {
            Directory.CreateDirectory(directory, userOnly);
        }

        var info = new DirectoryInfo(directory);
        if (info.LinkTarget is not null)
        {
            throw new IOException("Single-instance socket directory cannot be a symbolic link.");
        }

        var mode = File.GetUnixFileMode(directory);
        const UnixFileMode sharedBits =
            UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
            UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;
        if ((mode & sharedBits) != 0)
        {
            File.SetUnixFileMode(directory, userOnly);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _stop.Cancel(); }
        catch (ObjectDisposedException) { }
        try { _listener?.GetAwaiter().GetResult(); }
        catch (Exception error)
        {
            AppLog.Write(ApplicationLogLevel.Warning, "Single-instance listener did not stop cleanly: " + error.Message);
        }
        finally
        {
            if (IsPrimary)
            {
                try { _mutex.ReleaseMutex(); }
                catch (ApplicationException) { }
            }
            _mutex.Dispose();
            _stop.Dispose();
        }
    }
}
