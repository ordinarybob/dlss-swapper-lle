using DLSS_Swapper.Data.Streamline;
using Xunit;

namespace DlssSwapper.Linux.Tests;

public sealed class StreamlineConcurrencyTests
{
    [Fact]
    public async Task IndependentTransactions_OverlapWhileConflictingSetsAreExcluded()
    {
        var root = Directory.CreateTempSubdirectory("lle-streamline-concurrency-");
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        Task<StreamlineComponentOperationResult>? owner = null;
        try
        {
            var package = Directory.CreateDirectory(Path.Combine(root.FullName, "sdk")).FullName;
            var ownerDirectory = Directory.CreateDirectory(Path.Combine(root.FullName, "z-owner")).FullName;
            var otherDirectory = Directory.CreateDirectory(Path.Combine(root.FullName, "a-independent")).FullName;
            var failedDirectory = Directory.CreateDirectory(Path.Combine(root.FullName, "rollback")).FullName;
            const string name = "sl.common.dll";
            foreach (var component in new[] { name, "sl.reflex.dll" })
            {
                StreamlineSafetyTests.WriteDll(Path.Combine(package, component), "new");
            }

            var ownerTarget = Path.Combine(ownerDirectory, name);
            var otherTarget = Path.Combine(otherDirectory, name);
            var failedTargets = new[] { name, "sl.reflex.dll" }.Select(file => Path.Combine(failedDirectory, file)).ToArray();
            foreach (var path in failedTargets.Append(ownerTarget).Append(otherTarget))
            {
                StreamlineSafetyTests.WriteDll(path, "old");
            }

            owner = Task.Run(() => StreamlineComponentSet.UpdateExisting(package, [ownerTarget], (_, _) =>
            {
                entered.Set();
                if (!release.Wait(TimeSpan.FromSeconds(15))) throw new IOException("Timed out waiting for test release.");
            }));
            Assert.True(entered.Wait(TimeSpan.FromSeconds(10)), "First game never reached replacement.");

            var conflict = StreamlineComponentSet.UpdateExisting(package, [otherTarget, ownerTarget]);
            Assert.False(conflict.Success);
            Assert.Equal("old", StreamlineSafetyTests.ReadLabel(otherTarget));
            Assert.False(StreamlineComponentSet.RestoreOriginals([ownerTarget]).Success);
            Assert.False(StreamlineComponentSet.RecoverInterrupted(ownerDirectory).Success);

            var other = await Task.Run(() => StreamlineComponentSet.UpdateExisting(package, [otherTarget]))
                .WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(other.Success);
            Assert.False(owner.IsCompleted);
            Assert.True(StreamlineComponentSet.RestoreOriginals([otherTarget]).Success);

            FileStream? held = null;
            try
            {
                var failed = StreamlineComponentSet.UpdateExisting(package, failedTargets, (index, _) =>
                {
                    if (index != 1) return;
                    held = new FileStream(failedTargets[0], FileMode.Open, FileAccess.Read, FileShare.None);
                    throw new IOException("Injected failure during independent transaction.");
                });
                Assert.False(failed.Success);
                Assert.True(StreamlineComponentSet.HasPendingRecovery(failedDirectory));
            }
            finally
            {
                held?.Dispose();
            }

            Assert.True(StreamlineComponentSet.RecoverInterrupted(failedDirectory).Success);
            Assert.All(failedTargets, path => Assert.Equal("old", StreamlineSafetyTests.ReadLabel(path)));
            Assert.Equal("old", StreamlineSafetyTests.ReadLabel(ownerTarget));
            Assert.False(owner.IsCompleted);

            release.Set();
            var completed = await owner.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(completed.Success);
            Assert.Equal("new", StreamlineSafetyTests.ReadLabel(ownerTarget));
            Assert.Equal("old", StreamlineSafetyTests.ReadLabel(ownerTarget + StreamlineComponentSet.BackupSuffix));
            Assert.False(StreamlineComponentSet.HasPendingRecovery(ownerDirectory));
            Assert.True(StreamlineComponentSet.RestoreOriginals([ownerTarget]).Success);
        }
        finally
        {
            release.Set();
            if (owner is not null) await owner.WaitAsync(TimeSpan.FromSeconds(20));
            root.Delete(true);
        }
    }
}
