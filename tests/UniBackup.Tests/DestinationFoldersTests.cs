using System.Text.Json;
using UniBackup.Core.Common;
using UniBackup.Core.Models;
using Xunit;

namespace UniBackup.Tests;

public class DestinationFoldersTests
{
    [Fact]
    public void Resolve_PrefersPerProviderOverride_OverLegacyAndGlobal()
    {
        var config = new AppConfig
        {
            GDrive = new GDriveSettings { TargetFolder = "/GlobalDrive" },
            Local = new LocalStorageSettings { TargetPath = @"D:\GlobalLocal" }
        };
        var job = new BackupJob
        {
            CloudFolder = "/LegacyShared",
            DestinationPaths = new Dictionary<string, string>
            {
                ["local"] = @"E:\ProjectB\",
                ["GDrive"] = "/Finance/Drive/"
            }
        };

        Assert.Equal(@"E:\ProjectB", DestinationFolders.Resolve("local", config, job));
        Assert.Equal("/Finance/Drive", DestinationFolders.Resolve("gdrive", config, job));
        // Provider not in DestinationPaths falls back to legacy CloudFolder
        Assert.Equal("/LegacyShared", DestinationFolders.Resolve("s3", config, job));
    }

    [Fact]
    public void Resolve_FallsBackToGlobal_WhenJobOverridesBlank()
    {
        var config = new AppConfig
        {
            GDrive = new GDriveSettings { TargetFolder = "/GlobalDrive/" },
            Local = new LocalStorageSettings { TargetPath = @"D:\GlobalLocal\" }
        };
        var job = new BackupJob
        {
            DestinationPaths = new Dictionary<string, string>
            {
                ["local"] = "   "
            }
        };

        Assert.Equal(@"D:\GlobalLocal", DestinationFolders.Resolve("local", config, job));
        Assert.Equal("/GlobalDrive", DestinationFolders.Resolve("gdrive", config, job));
    }

    [Fact]
    public void ResolveGlobalDefault_ReturnsExpectedDefaults()
    {
        var config = new AppConfig();
        Assert.Equal(@"C:\UniBackup\Backups", DestinationFolders.ResolveGlobalDefault("local", config));
        Assert.Equal("/Backups", DestinationFolders.ResolveGlobalDefault("gdrive", config));
    }

    [Fact]
    public void BackupJob_JsonRoundTrip_PreservesDestinationPaths_AndLoadsLegacyJson()
    {
        var original = new BackupJob
        {
            Name = "Finance Backup",
            Destinations = ["gdrive", "local"],
            DestinationPaths = new Dictionary<string, string>
            {
                ["gdrive"] = "/Backups/Finance",
                ["local"] = @"D:\Finance"
            }
        };

        var json = JsonSerializer.Serialize(original);
        var loaded = JsonSerializer.Deserialize<BackupJob>(json);
        Assert.NotNull(loaded?.DestinationPaths);
        Assert.Equal("/Backups/Finance", loaded!.DestinationPaths!["gdrive"]);
        Assert.Equal(@"D:\Finance", loaded.DestinationPaths["local"]);

        // Legacy job JSON without destination_paths deserializes cleanly
        var legacy = JsonSerializer.Deserialize<BackupJob>("""{"name":"Old Job","cloud_folder":"/OldFolder"}""");
        Assert.NotNull(legacy);
        Assert.Null(legacy!.DestinationPaths);
        Assert.Equal("/OldFolder", legacy.CloudFolder);
    }

    [Fact]
    public void AppConfig_DefaultsHaveAllProvidersDisabled()
    {
        var config = new AppConfig();
        Assert.False(config.Aws.Enabled);
        Assert.Equal("", config.Aws.BucketName);
        Assert.False(config.GDrive.Enabled);
        Assert.False(config.Email.Enabled);
        Assert.Equal("", config.Email.SmtpHost);
        Assert.Empty(new BackupJob().Destinations);
    }
}
