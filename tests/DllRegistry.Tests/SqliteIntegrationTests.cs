using DLSS_Swapper;
using DLSS_Swapper.Data;
using SQLite;
using Xunit;

namespace DllRegistry.Tests;

[Collection("StaticState")]
public sealed class SqliteIntegrationTests
{
    [Fact]
    public async Task Sqlite_ConfiguresWalAndBusyTimeout_AndRollsBackTransactionsAtomically()
    {
        var tempDir = Directory.CreateTempSubdirectory("lle-sqlite-wal-").FullName;
        var dbPath = Path.Combine(tempDir, "test.db");
        SQLiteAsyncConnection? asyncConn = null;
        try
        {
            using (var syncConn = new SQLiteConnection(dbPath))
            {
                syncConn.ExecuteScalar<int>("PRAGMA busy_timeout=5000;");
                var mode = syncConn.ExecuteScalar<string>("PRAGMA journal_mode=WAL;");
                var timeout = syncConn.ExecuteScalar<int>("PRAGMA busy_timeout;");
                Assert.Equal("wal", mode, ignoreCase: true);
                Assert.Equal(5000, timeout);
                syncConn.CreateTable<Game>();
                syncConn.Close();
            }

            asyncConn = new SQLiteAsyncConnection(dbPath);
            await asyncConn.ExecuteScalarAsync<int>("PRAGMA busy_timeout=5000;");
            var asyncMode = await asyncConn.ExecuteScalarAsync<string>("PRAGMA journal_mode=WAL;");
            Assert.Equal("wal", asyncMode, ignoreCase: true);

            await asyncConn.RunInTransactionAsync(connection =>
            {
                connection.InsertOrReplace(new Game("seed", () => Task.CompletedTask) { Title = "Seed Game" });
            });

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                asyncConn.RunInTransactionAsync(connection =>
                {
                    connection.InsertOrReplace(new Game("tx-1", () => Task.CompletedTask) { Title = "Committed?" });
                    throw new InvalidOperationException("Simulated mid-transaction failure");
                }));

            var rows = await asyncConn.Table<Game>().ToListAsync();
            var only = Assert.Single(rows);
            Assert.Equal("seed", only.ID);
        }
        finally
        {
            if (asyncConn is not null)
            {
                await asyncConn.CloseAsync();
            }

            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task GameDatabaseWriteBatch_PreservesPendingEntriesOnFailureAndFlushesOnRetry()
    {
        var tempDir = Directory.CreateTempSubdirectory("lle-sqlite-batch-").FullName;
        var dbPath = Path.Combine(tempDir, "batch.db");
        var previousConn = Database.Instance.Connection;
        var previousBatchSize = Settings.Instance.DatabaseWriteBatchSize;
        SQLiteAsyncConnection? asyncConn = null;
        try
        {
            asyncConn = new SQLiteAsyncConnection(dbPath);
            await asyncConn.ExecuteScalarAsync<int>("PRAGMA busy_timeout=5000;");
            await asyncConn.ExecuteScalarAsync<string>("PRAGMA journal_mode=WAL;");
            await asyncConn.CreateTableAsync<Game>();
            await asyncConn.ExecuteAsync(
                "CREATE TRIGGER fail_bad_game BEFORE INSERT ON game WHEN NEW.title = 'FAIL_WRITE' BEGIN SELECT RAISE(ABORT, 'injected constraint failure'); END;");

            Database.Instance.Connection = asyncConn;
            Settings.Instance.DatabaseWriteBatchSize = 10;

            var goodGame = new Game("batch-good", () => Task.CompletedTask) { Title = "Good Game" };
            var badGame = new Game("batch-bad", () => Task.CompletedTask) { Title = "FAIL_WRITE" };

            var batch = GameDatabaseWriteBatch.Instance;
            batch.Begin();
            Assert.True(batch.TryEnqueue(goodGame));
            Assert.True(batch.TryEnqueue(badGame));

            await Assert.ThrowsAsync<SQLiteException>(() => batch.EndAndFlushAsync());

            // Transaction rolled back atomically: neither row should exist.
            Assert.Empty(await asyncConn.Table<Game>().ToListAsync());
            // Batch deactivated on failure until Begin() is called again.
            Assert.False(batch.TryEnqueue(new Game("ignored", () => Task.CompletedTask)));

            // Fix the failing entry and retry: both uncommitted entries retained in the batch must flush.
            badGame.Title = "Fixed Game";
            batch.Begin();
            await batch.EndAndFlushAsync();

            var flushed = await asyncConn.Table<Game>().ToListAsync();
            Assert.Equal(2, flushed.Count);
            Assert.Contains(flushed, g => g.ID == "batch-good" && g.Title == "Good Game");
            Assert.Contains(flushed, g => g.ID == "batch-bad" && g.Title == "Fixed Game");
        }
        finally
        {
            Database.Instance.Connection = previousConn;
            Settings.Instance.DatabaseWriteBatchSize = previousBatchSize;
            if (asyncConn is not null)
            {
                await asyncConn.CloseAsync();
            }

            Directory.Delete(tempDir, recursive: true);
        }
    }
}
