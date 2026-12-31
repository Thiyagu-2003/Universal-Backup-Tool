using System.IO.Compression;
using UniBackup.Core.Common;
using UniBackup.Core.Interfaces;
using UniBackup.Core.Models;
using UniBackup.Engine.Services;
using UniBackup.Infrastructure.Compression;
using UniBackup.Infrastructure.Security;
using UniBackup.Infrastructure.Storage;
using Xunit;

namespace UniBackup.Tests;

public class BackupAuditFixesTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"UniBackup_AuditTests_{Guid.NewGuid():N}");

    public BackupAuditFixesTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void CredentialProtector_SealsAndUnseals_GDriveClientSecret()
    {
        var crypto = new CredentialProtector();
        var config = new AppConfig
        {
            GDrive = new GDriveSettings
            {
                ClientId = "test-client-id",
                ClientSecret = "test-gdrive-secret-value"
            }
        };

        crypto.SealConfig(config);
        Assert.NotEqual("test-gdrive-secret-value", config.GDrive.ClientSecret);

        crypto.UnsealConfig(config);
        Assert.Equal("test-gdrive-secret-value", config.GDrive.ClientSecret);
    }

    [Fact]
    public void CredentialProtector_SealsAndUnseals_ProxyPassword()
    {
        var crypto = new CredentialProtector();
        var config = new AppConfig
        {
            Proxy = new ProxySettings
            {
                Enabled = true,
                ProxyUrl = "http://proxy.example.com:8080",
                Password = "test-proxy-password"
            }
        };

        crypto.SealConfig(config);
        Assert.NotEqual("test-proxy-password", config.Proxy.Password);
        Assert.StartsWith(CredentialProtector.AesGcmPrefix, config.Proxy.Password);

        crypto.UnsealConfig(config);
        Assert.Equal("test-proxy-password", config.Proxy.Password);
    }

    [Fact]
    public async Task Providers_ValidateRequiredConfigAndMissingFiles()
    {
        var missingFile = Path.Combine(_tempDir, "missing.zip");
        var job = new BackupJob { Id = "t1", Name = "Test" };
        var emptyConfig = new AppConfig();

        Assert.True((await new AwsS3StorageProvider().ValidateConnectionAsync(emptyConfig)).IsFailure);
        Assert.True((await new AzureBlobStorageProvider().ValidateConnectionAsync(emptyConfig)).IsFailure);
        Assert.True((await new WebDavStorageProvider().ValidateConnectionAsync(emptyConfig)).IsFailure);
        Assert.True((await new FtpStorageProvider().ValidateConnectionAsync(emptyConfig)).IsFailure);
        Assert.True((await new SftpStorageProvider().ValidateConnectionAsync(emptyConfig)).IsFailure);
        Assert.True((await new DropboxStorageProvider().ValidateConnectionAsync(emptyConfig)).IsFailure);
        Assert.True((await new OneDriveStorageProvider().ValidateConnectionAsync(emptyConfig)).IsFailure);
        Assert.True((await new BoxStorageProvider().ValidateConnectionAsync(emptyConfig)).IsFailure);

        Assert.True((await new AzureBlobStorageProvider().UploadAsync(emptyConfig, job, missingFile)).IsFailure);
        Assert.True((await new WebDavStorageProvider().UploadAsync(emptyConfig, job, missingFile)).IsFailure);
        Assert.True((await new FtpStorageProvider().UploadAsync(emptyConfig, job, missingFile)).IsFailure);
        Assert.True((await new SftpStorageProvider().UploadAsync(emptyConfig, job, missingFile)).IsFailure);
        Assert.True((await new LocalStorageProvider().UploadAsync(emptyConfig, job, missingFile)).IsFailure);
    }

    [Fact]
    public async Task RecoveryService_BlocksZipSlipSiblingPrefixAttack()
    {
        var storageDir = Path.Combine(_tempDir, "storage");
        var restoreDir = Path.Combine(_tempDir, "Restore");
        var siblingDir = Path.Combine(_tempDir, "Restore_evil");
        Directory.CreateDirectory(storageDir);
        Directory.CreateDirectory(restoreDir);

        var zipPath = Path.Combine(storageDir, "test_slip.zip");
        using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            var safeEntry = archive.CreateEntry("good.txt");
            using (var w = new StreamWriter(safeEntry.Open())) w.Write("safe");

            var slipEntry = archive.CreateEntry("../Restore_evil/pwned.txt");
            using (var w = new StreamWriter(slipEntry.Open())) w.Write("evil");
        }

        var localProvider = new LocalStorageProvider();
        var recovery = new RecoveryService([localProvider], new HighSpeedZipArchiveService());
        var config = new AppConfig
        {
            Backup = new BackupSettings { TempFolder = _tempDir },
            Local = new LocalStorageSettings { Enabled = true, TargetPath = storageDir }
        };
        var item = new CloudArchiveItem
        {
            Destination = "local",
            KeyOrId = zipPath,
            DisplayName = "test_slip.zip"
        };

        var res = await recovery.RestoreSelectiveAsync(config, item, null, restoreDir, writeMode: "overwrite");
        Assert.True(res.IsSuccess);
        Assert.True(File.Exists(Path.Combine(restoreDir, "good.txt")));
        Assert.False(Directory.Exists(siblingDir));
        Assert.False(File.Exists(Path.Combine(siblingDir, "pwned.txt")));
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, true); } catch { }
    }
}
