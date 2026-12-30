using UniBackup.Core.Models;

namespace UniBackup.Core.Common;

/// The single place a destination's base folder is resolved. Never empty, no trailing '/'.
/// Precedence: per-job per-provider override -> legacy job.CloudFolder -> global config -> server default.
public static class DestinationFolders
{
    public static string Resolve(string provider, AppConfig config, BackupJob job)
    {
        if (job.DestinationPaths != null)
        {
            var matchKey = job.DestinationPaths.Keys
                .FirstOrDefault(k => string.Equals(k, provider, StringComparison.OrdinalIgnoreCase));
            if (matchKey != null && !string.IsNullOrWhiteSpace(job.DestinationPaths[matchKey]))
            {
                return job.DestinationPaths[matchKey].TrimEnd('\\', '/');
            }
        }

        if (!string.IsNullOrWhiteSpace(job.CloudFolder))
            return job.CloudFolder.TrimEnd('\\', '/');

        return ResolveGlobalDefault(provider, config);
    }

    public static string ResolveGlobalDefault(string provider, AppConfig config)
    {
        var isS3 = provider.Equals("s3", StringComparison.OrdinalIgnoreCase);
        if (provider.Equals("azure", StringComparison.OrdinalIgnoreCase)) return "backups";
        if (provider.Equals("local", StringComparison.OrdinalIgnoreCase))
            return string.IsNullOrWhiteSpace(config.Local.TargetPath) ? @"C:\UniBackup\Backups" : config.Local.TargetPath.TrimEnd('\\', '/');
        if (provider.Equals("ftp", StringComparison.OrdinalIgnoreCase))
            return string.IsNullOrWhiteSpace(config.Ftp.RemoteFolder) ? "/backups" : config.Ftp.RemoteFolder.TrimEnd('/');
        if (provider.Equals("sftp", StringComparison.OrdinalIgnoreCase))
            return string.IsNullOrWhiteSpace(config.Sftp.RemoteFolder) ? "/backups" : config.Sftp.RemoteFolder.TrimEnd('/');
        if (provider.Equals("webdav", StringComparison.OrdinalIgnoreCase))
            return string.IsNullOrWhiteSpace(config.WebDav.RemoteFolder) ? "/backups" : config.WebDav.RemoteFolder.TrimEnd('/');
        if (provider.Equals("dropbox", StringComparison.OrdinalIgnoreCase))
            return string.IsNullOrWhiteSpace(config.Dropbox.RemoteFolder) ? "/UniBackup" : config.Dropbox.RemoteFolder.TrimEnd('/');
        if (provider.Equals("onedrive", StringComparison.OrdinalIgnoreCase))
            return string.IsNullOrWhiteSpace(config.OneDrive.RemoteFolder) ? "/Backups" : config.OneDrive.RemoteFolder.TrimEnd('/');
        if (provider.Equals("box", StringComparison.OrdinalIgnoreCase))
            return string.IsNullOrWhiteSpace(config.Box.FolderId) ? "0" : config.Box.FolderId.Trim();

        var configured = isS3 ? config.Aws.S3Prefix : config.GDrive.TargetFolder;
        if (!string.IsNullOrWhiteSpace(configured)) return configured.TrimEnd('/');

        return (isS3 ? ServerIdentity.Current.DefaultS3Prefix : ServerIdentity.Current.DefaultGDriveFolder).TrimEnd('/');
    }

    public static int ResolveRetentionDays(string provider, AppConfig config, BackupJob job)
    {
        if (job.RetentionDaysOverride.HasValue)
            return job.RetentionDaysOverride.Value;

        if (job.Retention != null && job.Retention.KeepDays > 0)
            return job.Retention.KeepDays;

        return provider.ToLowerInvariant() switch
        {
            "s3" => config.Aws.RetentionDays,
            "gdrive" => config.GDrive.RetentionDays,
            "azure" => config.Azure.RetentionDays,
            "local" => config.Local.RetentionDays,
            "ftp" => config.Ftp.RetentionDays,
            "sftp" => config.Sftp.RetentionDays,
            "webdav" => config.WebDav.RetentionDays,
            "dropbox" => config.Dropbox.RetentionDays,
            "onedrive" => config.OneDrive.RetentionDays,
            "box" => config.Box.RetentionDays,
            _ => config.GDrive.RetentionDays
        };
    }
}

