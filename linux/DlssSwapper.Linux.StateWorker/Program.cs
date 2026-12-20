using System.Text.Json;
using DlssSwapper.Linux.Cli.Core;

namespace DlssSwapper.Linux.StateWorker;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        if (args.Length == 3 && args[0] == "--state-worker")
        {
            return RunStateWorker(args[1], args[2]);
        }

        if (args.Length == 2 && args[0] == "--hold-file")
        {
            return RunHoldFileWorker(args[1]);
        }

        if (args.Length == 2 && args[0] == "--verify-signature")
        {
            var result = await new DllSignatureVerifier().VerifyAsync(args[1], CancellationToken.None).ConfigureAwait(false);
            Console.WriteLine(JsonSerializer.Serialize(result));
            return result.IsValid ? 0 : 1;
        }

        Console.Error.WriteLine("Usage: DlssSwapper.Linux.StateWorker --state-worker <directory> <mode> | --hold-file <path> | --verify-signature <path>");
        return 2;
    }

    private static int RunStateWorker(string directory, string mode)
    {
        var store = new LibraryStateStore(directory);
        var state = store.Load();
        using var heldLock = mode == "hold"
            ? new FileStream(Path.Combine(directory, ".state.write.lock"), FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None)
            : null;
        Console.WriteLine("ready");
        if (Console.ReadLine() != "go")
        {
            return 2;
        }

        if (mode == "hold")
        {
            return 0;
        }

        state.HddMode = true;
        try
        {
            store.Save(state);
            return 0;
        }
        catch (IOException)
        {
            return 20;
        }
    }

    private static int RunHoldFileWorker(string lockPath)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(lockPath));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        using var heldLock = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        Console.WriteLine("ready");
        Console.Out.Flush();
        return Console.ReadLine() == "go" ? 0 : 2;
    }
}
