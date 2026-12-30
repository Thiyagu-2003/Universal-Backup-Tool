using UniBackup.Core.Interfaces;
using UniBackup.Core.Models;
using UniBackup.Infrastructure.Storage;
using Xunit;

namespace UniBackup.Tests;

public class LocalStorageProviderTests : StorageProviderContractTests
{
    private readonly string _storageTargetDir;

    public LocalStorageProviderTests()
    {
        _storageTargetDir = Path.Combine(TestDir, "TargetStorage");
        Directory.CreateDirectory(_storageTargetDir);
    }

    protected override IStorageProvider CreateProvider() => new LocalStorageProvider();

    protected override AppConfig CreateConfig() => new()
    {
        Local = new LocalStorageSettings
        {
            Enabled = true,
            TargetPath = _storageTargetDir,
            RetentionDays = 30
        }
    };

    protected override bool IsConfigured() => true;

    [Fact]
    public async Task ValidateConnection_WithValidDirectory_ReturnsSuccess()
    {
        var provider = new LocalStorageProvider();
        var config = CreateConfig();

        var res = await provider.ValidateConnectionAsync(config);
        Assert.True(res.IsSuccess);
    }

    [Fact]
    public async Task CleanupRetention_DeletesFilesOlderThanRetentionDays()
    {
        var provider = new LocalStorageProvider();
        var config = CreateConfig();

        // Create an old file
        var oldFile = Path.Combine(_storageTargetDir, "OldArchive_20200101_000000.zip");
        await File.WriteAllTextAsync(oldFile, "old archive");
        File.SetLastWriteTimeUtc(oldFile, DateTime.UtcNow.AddDays(-40));

        // Create a new file
        var newFile = Path.Combine(_storageTargetDir, "NewArchive_20261121_000000.zip");
        await File.WriteAllTextAsync(newFile, "new archive");

        var cleanupRes = await provider.CleanupRetentionAsync(config, _storageTargetDir, 30);
        Assert.True(cleanupRes.IsSuccess);
        Assert.Equal(1, cleanupRes.Value);

        Assert.False(File.Exists(oldFile));
        Assert.True(File.Exists(newFile));
    }

    [Fact]
    public async Task UploadAsync_MissingSourceFile_ReturnsFailure()
    {
        var provider = new LocalStorageProvider();
        var config = CreateConfig();
        var job = new BackupJob { Id = "missing", Name = "Missing" };

        var res = await provider.UploadAsync(config, job, Path.Combine(TestDir, "does_not_exist.zip"));
        Assert.True(res.IsFailure);
    }

    [Fact]
    public async Task CleanupRetention_PreservesSqlBakAndTrnFiles()
    {
        var provider = new LocalStorageProvider();
        var config = CreateConfig();

        var oldBak = Path.Combine(_storageTargetDir, "Shop_FULL_20200101_000000.bak");
        var oldTrn = Path.Combine(_storageTargetDir, "Shop_LOG_20200101_010000.trn");
        var oldZip = Path.Combine(_storageTargetDir, "Folder_20200101_000000.zip");
        await File.WriteAllTextAsync(oldBak, "bak");
        await File.WriteAllTextAsync(oldTrn, "trn");
        await File.WriteAllTextAsync(oldZip, "zip");
        File.SetLastWriteTimeUtc(oldBak, DateTime.UtcNow.AddDays(-90));
        File.SetLastWriteTimeUtc(oldTrn, DateTime.UtcNow.AddDays(-90));
        File.SetLastWriteTimeUtc(oldZip, DateTime.UtcNow.AddDays(-90));

        var cleanupRes = await provider.CleanupRetentionAsync(config, _storageTargetDir, 30);
        Assert.True(cleanupRes.IsSuccess);
        Assert.Equal(1, cleanupRes.Value);
        Assert.True(File.Exists(oldBak));
        Assert.True(File.Exists(oldTrn));
        Assert.False(File.Exists(oldZip));
    }

    [Fact]
    public async Task ListArchives_IncludesSqlAndDatabaseExtensions()
    {
        var provider = new LocalStorageProvider();
        var config = CreateConfig();

        foreach (var name in new[] { "a.zip", "b.bak", "c.trn", "d.ubenc", "e.sql", "f.dump", "g.gz", "h.sqlite", "i.db", "skip.txt" })
        {
            await File.WriteAllTextAsync(Path.Combine(_storageTargetDir, name), "data");
        }

        var list = await provider.ListArchivesAsync(config, _storageTargetDir);
        Assert.True(list.IsSuccess);
        Assert.Equal(9, list.Value.Count);
        Assert.DoesNotContain(list.Value, x => x.DisplayName == "skip.txt");
    }
}

