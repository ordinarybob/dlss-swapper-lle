using Xunit;

namespace DllRegistry.Tests;

internal static class TestHelpers
{
    internal sealed class DisposableTempDirectory : IDisposable
    {
        public DisposableTempDirectory(string prefix)
        {
            Path = Directory.CreateTempSubdirectory(prefix).FullName;
        }

        public string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
    }

    internal static void MustFail(Action action, bool allowCanceled = false)
    {
        var ex = Assert.ThrowsAny<Exception>(action);
        Assert.True(
            ex is IOException or UnauthorizedAccessException
                || (allowCanceled && ex is OperationCanceledException),
            $"Unexpected exception type: {ex.GetType()}");
    }
}
