using Serilog;
using UniBackup.Core.Common;
using UniBackup.Core.Interfaces;
using UniBackup.Core.Models;

namespace UniBackup.Engine.Pipeline;

public partial class BackupPipeline
{
    private async Task RunDatabaseJobAsync(
        AppConfig config,
        BackupJob job,
        RunHistoryRecord history,
        Action<string, double, string> report,
        CancellationToken ct)
    {
        var dbSource = job.Database;
        if (dbSource is null)
        {
            Fail(history, "Database job has no 'database' settings.");
            return;
        }

        history.Kind = "database";
        history.SourceFolder = dbSource.Engine == DatabaseEngine.Sqlite
            ? (dbSource.SqliteFilePath ?? "")
            : $"{dbSource.EngineDisplayName}://{dbSource.Host}:{dbSource.EffectivePort}/{(dbSource.AllDatabases ? "*" : dbSource.DatabaseName)}";

        var activeProviders = ActiveProviders(config, job);
        if (activeProviders.Count == 0)
        {
            Fail(history, "No valid cloud destinations enabled for this job.");
            return;
        }

        var tempFolder = config.Backup.TempFolder;
        if (!AppPaths.EnsureWritableDirectory(tempFolder, out tempFolder))
            Log.Warning("Configured temp directory unwritable. Falling back to {Fallback}", tempFolder);

        var stagingDir = Path.Combine(tempFolder, "db_staging", job.Id);
        Directory.CreateDirectory(stagingDir);

        string? stagedFile = null;
        string? encryptedFile = null;

        try
        {
            report("Backing up", 15, $"Running {dbSource.EngineDisplayName} backup...");
            var progressAdapter = new Progress<string>(msg => report("Backing up", 25, msg));
            var backupRes = await _database.BackupAsync(dbSource, job.Name, stagingDir, DateTime.Now, progressAdapter, ct);
            if (backupRes.IsFailure)
            {
                Fail(history, backupRes.Error!);
                return;
            }

            stagedFile = backupRes.Value.FilePath;
            history.ArchiveName = backupRes.Value.FileName;
            history.ArchiveSizeBytes = backupRes.Value.SizeBytes;

            var fileToUpload = stagedFile;
            if (!string.IsNullOrWhiteSpace(job.EncryptionPassphrase))
            {
                report("Encrypting", 50, $"AES-256-GCM streaming encryption ({backupRes.Value.FileName})...");
                encryptedFile = stagedFile + ".ubenc";
                await _encryption.EncryptFileAsync(stagedFile, encryptedFile, job.EncryptionPassphrase, ct);
                fileToUpload = encryptedFile;
                history.ArchiveName = Path.GetFileName(encryptedFile);
                history.ArchiveSizeBytes = new FileInfo(encryptedFile).Length;
            }

            report("Uploading", 60, $"Uploading {history.ArchiveName} to {activeProviders.Count} destination(s)...");
            var uploadTasks = activeProviders.Select(async provider =>
            {
                var uploadResult = await UploadWithRetryAsync(provider, config, job, fileToUpload, null, null, ct);
                return (Provider: provider.Name, Result: uploadResult);
            }).ToList();

            var results = await Task.WhenAll(uploadTasks);
            foreach (var r in results)
            {
                history.Destinations.Add(r.Result.IsSuccess
                    ? r.Result.Value
                    : new DestinationRunResult
                    {
                        Destination = r.Provider,
                        Status = "FAILED",
                        ErrorMessage = r.Result.Error
                    });
            }

            var okCount = history.Destinations.Count(d => d.Status == "SUCCESS");
            if (okCount == activeProviders.Count)
                history.Status = "SUCCESS";
            else if (okCount > 0)
            {
                history.Status = "PARTIAL";
                history.ErrorMessage = string.Join("; ",
                    history.Destinations.Where(d => d.Status == "FAILED").Select(d => $"{d.Destination}: {d.ErrorMessage}"));
            }
            else
            {
                history.Status = "FAILED";
                history.ErrorMessage = string.Join("; ",
                    history.Destinations.Select(d => $"{d.Destination}: {d.ErrorMessage}"));
            }

            if (okCount > 0)
            {
                var succeededNames = history.Destinations
                    .Where(d => d.Status == "SUCCESS")
                    .Select(d => d.Destination)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);

                foreach (var provider in activeProviders.Where(p => succeededNames.Contains(p.Name)))
                {
                    try
                    {
                        var days = DestinationFolders.ResolveRetentionDays(provider.Name, config, job);
                        if (days > 0)
                        {
                            report("Retention", 92, $"Applying retention ({days} days) on {provider.Name.ToUpperInvariant()}...");
                            var folder = DestinationFolders.Resolve(provider.Name, config, job);
                            await provider.CleanupRetentionAsync(config, folder, days, ct);
                        }
                    }
                    catch (Exception ex)
                    {
                        Log.Warning(ex, "[Database Retention] Cleanup failed on {Provider}", provider.Name);
                    }
                }
            }
        }
        finally
        {
            try { if (stagedFile != null && File.Exists(stagedFile)) File.Delete(stagedFile); } catch { }
            try { if (encryptedFile != null && File.Exists(encryptedFile)) File.Delete(encryptedFile); } catch { }
        }
    }
}
