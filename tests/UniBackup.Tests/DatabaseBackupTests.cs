using System.IO.Compression;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using UniBackup.Core.Models;
using UniBackup.Infrastructure.Databases;
using UniBackup.Infrastructure.Security;
using Xunit;

namespace UniBackup.Tests;

public class DatabaseBackupTests
{
    [Fact]
    public void DatabaseJob_RoundTrips_WithSnakeCaseJson()
    {
        var job = new BackupJob
        {
            Name = "Prod Postgres",
            Kind = "database",
            Database = new DatabaseSource
            {
                Engine = DatabaseEngine.PostgreSql,
                Host = "db.internal",
                Username = "backup_user",
                DatabaseName = "orders",
                UseSsl = true,
                CompressOutput = true
            }
        };

        var json = JsonSerializer.Serialize(job);
        Assert.Contains("\"database\"", json);
        Assert.Contains("\"database_name\":\"orders\"", json);

        var roundTripped = JsonSerializer.Deserialize<BackupJob>(json)!;
        Assert.True(roundTripped.IsDatabase);
        Assert.False(roundTripped.IsSqlServer);
        Assert.Equal(DatabaseEngine.PostgreSql, roundTripped.Database!.Engine);
        Assert.Equal(5432, roundTripped.Database.EffectivePort);
        Assert.Equal("orders", roundTripped.Database.DatabaseName);
        Assert.True(roundTripped.Database.UseSsl);
    }

    [Fact]
    public void PostgresAndMySql_PassPasswordsViaEnvironmentVariablesOnly()
    {
        var pg = new DatabaseSource
        {
            Engine = DatabaseEngine.PostgreSql,
            Host = "pg.local",
            Username = "pguser",
            DatabaseName = "appdb",
            UseSsl = true
        };

        var pgPsi = DatabaseBackupService.BuildProcessStartInfo("pg_dump", pg, "s3cr3t!", "out.dump");
        Assert.Equal("s3cr3t!", pgPsi.Environment["PGPASSWORD"]);
        Assert.Equal("require", pgPsi.Environment["PGSSLMODE"]);
        Assert.DoesNotContain(pgPsi.ArgumentList, a => a.Contains("s3cr3t!"));

        var my = new DatabaseSource
        {
            Engine = DatabaseEngine.MySql,
            Host = "mysql.local",
            Username = "myuser",
            DatabaseName = "shop"
        };

        var myPsi = DatabaseBackupService.BuildProcessStartInfo("mysqldump", my, "myS3cr3t!", null);
        Assert.Equal("myS3cr3t!", myPsi.Environment["MYSQL_PWD"]);
        Assert.DoesNotContain(myPsi.ArgumentList, a => a.Contains("myS3cr3t!"));
        Assert.Contains("--single-transaction", myPsi.ArgumentList);
    }

    [Fact]
    public async Task Sqlite_TestConnection_And_OnlineBackup_Succeed()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "UniBackup_DbTest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            var dbPath = Path.Combine(tempDir, "source.sqlite");
            var cs = new SqliteConnectionStringBuilder { DataSource = dbPath }.ToString();
            await using (var conn = new SqliteConnection(cs))
            {
                await conn.OpenAsync();
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = "CREATE TABLE items (id INTEGER PRIMARY KEY, name TEXT); INSERT INTO items (name) VALUES ('hello-backup');";
                await cmd.ExecuteNonQueryAsync();
            }
            SqliteConnection.ClearAllPools();

            var svc = new DatabaseBackupService(new CredentialProtector());
            var src = new DatabaseSource
            {
                Engine = DatabaseEngine.Sqlite,
                SqliteFilePath = dbPath,
                CompressOutput = false
            };

            var testRes = await svc.TestConnectionAsync(src);
            Assert.True(testRes.IsSuccess, testRes.Error);

            var stagingDir = Path.Combine(tempDir, "staging");
            var backupRes = await svc.BackupAsync(src, "SqliteTest", stagingDir, DateTime.UtcNow);
            Assert.True(backupRes.IsSuccess, backupRes.Error);
            Assert.True(File.Exists(backupRes.Value.FilePath));

            // Verify backed-up database contains the row
            var verifyCs = new SqliteConnectionStringBuilder
            {
                DataSource = backupRes.Value.FilePath,
                Mode = SqliteOpenMode.ReadOnly
            }.ToString();
            await using (var verifyConn = new SqliteConnection(verifyCs))
            {
                await verifyConn.OpenAsync();
                await using var verifyCmd = verifyConn.CreateCommand();
                verifyCmd.CommandText = "SELECT name FROM items WHERE id = 1;";
                var name = (await verifyCmd.ExecuteScalarAsync())?.ToString();
                Assert.Equal("hello-backup", name);
            }
            SqliteConnection.ClearAllPools();

            // Also verify compressed (.sqlite.gz) output
            src.CompressOutput = true;
            var gzRes = await svc.BackupAsync(src, "SqliteGz", stagingDir, DateTime.UtcNow.AddSeconds(1));
            Assert.True(gzRes.IsSuccess, gzRes.Error);
            Assert.EndsWith(".sqlite.gz", gzRes.Value.FileName);
            using var fs = File.OpenRead(gzRes.Value.FilePath);
            using var gz = new GZipStream(fs, CompressionMode.Decompress);
            var header = new byte[16];
            var read = await gz.ReadAsync(header);
            Assert.Equal(16, read);
            Assert.StartsWith("SQLite format 3", System.Text.Encoding.ASCII.GetString(header));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }
}
