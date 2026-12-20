using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DLSS_Swapper.Data.Streamline;
using Xunit;

namespace DlssSwapper.Linux.Tests;

public sealed class StreamlineSafetyTests
{
    public static byte[] DllBytes(string label)
    {
        var bytes = new byte[1024];
        void U16(int offset, ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(offset), value);
        void U32(int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset), value);
        U16(0, 0x5a4d); U32(60, 128); U32(128, 0x4550);
        U16(132, 0x8664); U16(134, 1); U16(148, 240); U16(150, 0x2022);
        U16(152, 0x20b); U32(184, 4096); U32(188, 512); U32(208, 8192); U32(212, 512);
        U16(220, 3); U32(260, 16);
        Encoding.ASCII.GetBytes(".text").CopyTo(bytes, 392);
        U32(400, 512); U32(404, 4096); U32(408, 512); U32(412, 512); U32(428, 0x60000020);
        Encoding.UTF8.GetBytes(label).CopyTo(bytes, 512);
        return bytes;
    }

    internal static void WriteDll(string path, string label) => File.WriteAllBytes(path, DllBytes(label));

    public static string ReadLabel(string path) => Encoding.UTF8.GetString(File.ReadAllBytes(path).AsSpan(512)).TrimEnd('\0');

    [Fact]
    public void Safety_NoOpFailureRecoveryAndMutualExclusion()
    {
        TestPreparationFailure();
        TestMultiDirectoryCommit();
        using var fixture = new Fixture();
        var targets = fixture.Targets;
        var first = StreamlineComponentSet.UpdateExisting(fixture.Source, targets);
        Assert.True(first.Success, first.Message);
        var timestamp = File.GetLastWriteTimeUtc(targets[0]);
        var noOp = StreamlineComponentSet.UpdateExisting(fixture.Source, targets);
        Assert.True(noOp.Success);
        Assert.Equal(0, noOp.ComponentCount);
        Assert.Equal(timestamp, File.GetLastWriteTimeUtc(targets[0]));

        File.WriteAllText(Path.Combine(fixture.Source, Path.GetFileName(targets[1])), "not a DLL");
        var invalid = StreamlineComponentSet.UpdateExisting(fixture.Source, targets);
        Assert.False(invalid.Success);
        Assert.All(targets, path => Assert.Equal("new", ReadLabel(path)));
        fixture.SetSource("newer");

        var conflict = StreamlineComponentSet.UpdateExisting(fixture.Source, targets, (index, _) =>
        {
            if (index == 2)
            {
                WriteDll(targets[0], "external");
                throw new IOException("Injected replacement failure");
            }
        });
        Assert.False(conflict.Success);
        Assert.Equal("external", ReadLabel(targets[0]));
        Assert.Equal("new", ReadLabel(targets[1]));
        Assert.True(StreamlineComponentSet.HasPendingRecovery(fixture.Game));
        Assert.Equal(3, Directory.GetFiles(fixture.Game, "*.streamline-rollback-*").Length);
        Assert.False(StreamlineComponentSet.UpdateExisting(fixture.Source, targets).Success);
        Assert.False(StreamlineComponentSet.RecoverInterrupted(fixture.Game).Success);
        Assert.Equal("external", ReadLabel(targets[0]));
        WriteDll(targets[0], "newer");
        var recovery = StreamlineComponentSet.RecoverInterrupted(fixture.Game);
        Assert.True(recovery.Success, recovery.Message);
        Assert.All(targets, path => Assert.Equal("new", ReadLabel(path)));

        FileStream? held = null;
        try
        {
            var failed = StreamlineComponentSet.UpdateExisting(fixture.Source, targets, (index, _) =>
            {
                if (index == 1)
                {
                    held = new FileStream(targets[0], FileMode.Open, FileAccess.Read, FileShare.None);
                    throw new IOException("Injected failure with locked rollback target");
                }
            });
            Assert.False(failed.Success);
            Assert.True(StreamlineComponentSet.HasPendingRecovery(fixture.Game));
        }
        finally
        {
            held?.Dispose();
        }

        Assert.True(StreamlineComponentSet.RecoverInterrupted(fixture.Game).Success);

        StreamlineComponentOperationResult? overlap = null;
        var owner = StreamlineComponentSet.UpdateExisting(fixture.Source, targets, (index, _) =>
        {
            if (index == 0)
            {
                using var threadDone = new ManualResetEventSlim();
                var thread = new Thread(() =>
                {
                    overlap = StreamlineComponentSet.RestoreOriginals([targets[0]]);
                    threadDone.Set();
                });
                thread.Start();
                Assert.True(threadDone.Wait(TimeSpan.FromSeconds(10)));
                thread.Join();
            }
        });
        Assert.True(owner.Success);
        Assert.NotNull(overlap);
        Assert.False(overlap.Success);
        Assert.All(targets, path => Assert.Equal("old", ReadLabel(path + StreamlineComponentSet.BackupSuffix)));

        TestInterruptedPreparation(fixture);
        TestInterruptedReplacement(fixture);
        TestCommittedCleanup(fixture);
        Assert.True(StreamlineComponentSet.RestoreOriginals(targets).Success);
        Assert.All(targets, path => Assert.Equal("old", ReadLabel(path)));
    }

    private static void TestPreparationFailure()
    {
        using var fixture = new Fixture();
        Directory.CreateDirectory(fixture.Targets[0] + StreamlineComponentSet.BackupSuffix);
        var failed = StreamlineComponentSet.UpdateExisting(fixture.Source, fixture.Targets);
        Assert.False(failed.Success);
        Assert.All(fixture.Targets, path => Assert.Equal("old", ReadLabel(path)));
        Assert.False(StreamlineComponentSet.HasPendingRecovery(fixture.Game));
        Assert.DoesNotContain(
            Directory.EnumerateFiles(fixture.Game),
            path => path.Contains(".streamline-rollback-", StringComparison.Ordinal)
                || path.Contains(".streamline-incoming-", StringComparison.Ordinal)
                || path.Contains(".streamline-original-", StringComparison.Ordinal));
    }

    private static void TestMultiDirectoryCommit()
    {
        using var fixture = new Fixture();
        var nested = Directory.CreateDirectory(Path.Combine(fixture.Game, "nested")).FullName;
        var second = Path.Combine(nested, Path.GetFileName(fixture.Targets[0]));
        WriteDll(second, "old");
        var journal = MakeJournal(fixture);
        journal.Entries =
        [
            journal.Entries[0],
            new StreamlineComponentSet.Entry
            {
                Target = second,
                OldHash = journal.Entries[0].OldHash,
                NewHash = journal.Entries[0].NewHash,
            },
        ];
        foreach (var entry in journal.Entries)
        {
            File.Copy(entry.Target, entry.Target + ".streamline-rollback-" + journal.Id);
            WriteDll(entry.Target, "interrupted-new");
        }

        File.WriteAllText(Path.Combine(nested, ".streamline-transaction.json"), JsonSerializer.Serialize(journal));
        journal.Committed = true;
        Persist(fixture, journal);
        var recovered = StreamlineComponentSet.RecoverInterrupted(fixture.Game);
        Assert.True(recovered.Success);
        Assert.All(journal.Entries, entry => Assert.Equal("interrupted-new", ReadLabel(entry.Target)));
        Assert.False(StreamlineComponentSet.HasPendingRecovery(fixture.Game));

        var replica = Path.Combine(nested, ".streamline-transaction.json");
        File.WriteAllText(replica, JsonSerializer.Serialize(journal));
        var incomplete = StreamlineComponentSet.RecoverInterrupted(fixture.Game);
        Assert.False(incomplete.Success);
        Assert.True(File.Exists(replica));
        Assert.All(journal.Entries, entry => Assert.Equal("interrupted-new", ReadLabel(entry.Target)));
    }

    private static void TestInterruptedPreparation(Fixture fixture)
    {
        var journal = MakeJournal(fixture);
        Persist(fixture, journal);
        File.WriteAllText(journal.Entries[0].Target + ".streamline-rollback-" + journal.Id, "partial");
        var recovered = StreamlineComponentSet.RecoverInterrupted(fixture.Game);
        Assert.True(recovered.Success);
        Assert.False(StreamlineComponentSet.HasPendingRecovery(fixture.Game));
        Assert.DoesNotContain(Directory.EnumerateFiles(fixture.Game), path => path.Contains(journal.Id, StringComparison.Ordinal));
    }

    private static void TestInterruptedReplacement(Fixture fixture)
    {
        var journal = MakeJournal(fixture);
        foreach (var entry in journal.Entries)
        {
            File.Copy(entry.Target, entry.Target + ".streamline-rollback-" + journal.Id);
        }

        Persist(fixture, journal);
        WriteDll(journal.Entries[0].Target, "interrupted-new");
        var recovered = StreamlineComponentSet.RecoverInterrupted(fixture.Game);
        Assert.True(recovered.Success);
        Assert.All(fixture.Targets, path => Assert.Equal("newer", ReadLabel(path)));
    }

    private static void TestCommittedCleanup(Fixture fixture)
    {
        var journal = MakeJournal(fixture);
        journal.Committed = true;
        Persist(fixture, journal);
        WriteDll(journal.Entries[0].Target, "interrupted-new");
        var recovered = StreamlineComponentSet.RecoverInterrupted(fixture.Game);
        Assert.True(recovered.Success);
        Assert.Equal("interrupted-new", ReadLabel(journal.Entries[0].Target));
    }

    private static StreamlineComponentSet.Journal MakeJournal(Fixture fixture) => new()
    {
        Id = Guid.NewGuid().ToString("N"),
        Entries = fixture.Targets.Select(path => new StreamlineComponentSet.Entry
        {
            Target = path,
            OldHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))),
            NewHash = Convert.ToHexString(SHA256.HashData(DllBytes("interrupted-new"))),
        }).ToList(),
    };

    private static void Persist(Fixture fixture, StreamlineComponentSet.Journal journal) =>
        File.WriteAllText(Path.Combine(fixture.Game, ".streamline-transaction.json"), JsonSerializer.Serialize(journal));

    private sealed class Fixture : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "streamline-safety-" + Guid.NewGuid().ToString("N"));
        public string Game { get; }
        public string Source { get; }
        public string[] Targets { get; }

        public Fixture()
        {
            Game = Directory.CreateDirectory(Path.Combine(_root, "game")).FullName;
            Source = Directory.CreateDirectory(Path.Combine(_root, "sdk")).FullName;
            Targets = StreamlineComponentSet.FileNames.Take(3)
                .Select(name => Path.Combine(Game, name))
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            foreach (var path in Targets) WriteDll(path, "old");
            SetSource("new");
        }

        public void SetSource(string label)
        {
            foreach (var path in Targets) WriteDll(Path.Combine(Source, Path.GetFileName(path)), label);
        }

        public void Dispose() => Directory.Delete(_root, true);
    }
}
