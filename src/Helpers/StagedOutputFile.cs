using System;
using System.IO;
using System.Threading;

namespace DLSS_Swapper.Helpers;

// The destination is not touched until a complete sibling file has been flushed.
internal sealed class StagedOutputFile : IDisposable
{
    readonly string _destination;
    readonly string _staging;
    public FileStream Stream { get; }

    public StagedOutputFile(string destination)
    {
        _destination = Path.GetFullPath(destination);
        RejectReparsePoint(_destination);
        _staging = Path.Combine(Path.GetDirectoryName(_destination)!, $".{Path.GetFileName(destination)}.{Guid.NewGuid():N}.tmp");
        Stream = new FileStream(_staging, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
    }

    public void Commit(bool overwrite = true)
    {
        RejectReparsePoint(_destination);
        Stream.Flush(true);
        Stream.Dispose();

        const int maxRetries = 3;
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                RejectReparsePoint(_destination);
                File.Move(_staging, _destination, overwrite);
                break;
            }
            catch (Exception ex) when (attempt < maxRetries &&
                (ex is IOException or UnauthorizedAccessException) &&
                (overwrite || !File.Exists(_destination)))
            {
                Thread.Sleep(50);
            }
        }
    }

    public void Dispose()
    {
        Stream.Dispose();
        try
        {
            if (File.Exists(_staging))
            {
                File.Delete(_staging);
            }
        }
        catch
        {
            // Never mask the original exception during staging cleanup.
        }
    }

    static void RejectReparsePoint(string path)
    {
        FileSystemInfo? target = null;
        try
        {
            target = File.ResolveLinkTarget(path, returnFinalTarget: false);
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
        if (target is not null)
        {
            throw new IOException($"Linked destination paths are not supported: {path}");
        }

        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            {
                throw new IOException($"Linked destination paths are not supported: {path}");
            }
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
    }
}
