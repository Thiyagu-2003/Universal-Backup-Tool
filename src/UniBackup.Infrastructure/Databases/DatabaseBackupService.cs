using System.Diagnostics;
using System.IO.Compression;
using System.Net.Sockets;
using Microsoft.Data.Sqlite;
using Serilog;
using UniBackup.Core.Common;
using UniBackup.Core.Interfaces;
using UniBackup.Core.Models;

namespace UniBackup.Infrastructure.Databases;

public record DatabaseBackupArtifact(string FilePath, string FileName, long SizeBytes);

public class DatabaseBackupService
{
    private readonly ICredentialProtector _crypto;

    public DatabaseBackupService(ICredentialProtector crypto)
    {
        _crypto = crypto;
    }

    public async Task<Result<string>> TestConnectionAsync(DatabaseSource source, CancellationToken ct = default)
    {
        if (source.Engine == DatabaseEngine.Sqlite)
        {
            if (string.IsNullOrWhiteSpace(source.SqliteFilePath))
                return Result<string>.Failure("SQLite file path is required.");
            if (!File.Exists(source.SqliteFilePath))
                return Result<string>.Failure($"SQLite file not found: {source.SqliteFilePath}");

            try
            {
                var cs = new SqliteConnectionStringBuilder
                {
                    DataSource = source.SqliteFilePath,
                    Mode = SqliteOpenMode.ReadOnly
                }.ToString();

                await using var conn = new SqliteConnection(cs);
                await conn.OpenAsync(ct);
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = "PRAGMA quick_check(1);";
                var check = (await cmd.ExecuteScalarAsync(ct))?.ToString();
                return string.Equals(check, "ok", StringComparison.OrdinalIgnoreCase)
                    ? Result<string>.Success($"SQLite database verified ({Path.GetFileName(source.SqliteFilePath)}).")
                    : Result<string>.Failure($"SQLite integrity check returned: {check ?? "(null)"}");
            }
            catch (Exception ex)
            {
                return Result<string>.Failure($"SQLite connection failed: {ex.Message}");
            }
        }

        var toolPath = DatabaseToolLocator.ResolveToolPath(source);
        if (toolPath is null)
        {
            var names = string.Join(" / ", DatabaseToolLocator.GetCandidateExecutableNames(source.Engine, source.AllDatabases));
            return Result<string>.Failure(
                $"Required CLI tool ({names}) was not found on PATH or standard install folders. Specify Tool Path manually.");
        }

        if (!string.IsNullOrWhiteSpace(source.ConnectionUri))
            return Result<string>.Success($"Tool found: {toolPath}. Connection URI configured.");

        var host = string.IsNullOrWhiteSpace(source.Host) ? "localhost" : source.Host.Trim();
        var port = source.EffectivePort;

        try
        {
            using var tcp = new TcpClient();
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));
            await tcp.ConnectAsync(host, port, timeoutCts.Token);
            return Result<string>.Success($"Connected to {host}:{port} and found tool: {Path.GetFileName(toolPath)}.");
        }
        catch (Exception ex)
        {
            return Result<string>.Failure($"Tool found ({Path.GetFileName(toolPath)}), but TCP check to {host}:{port} failed: {ex.Message}");
        }
    }

    public async Task<Result<DatabaseBackupArtifact>> BackupAsync(
        DatabaseSource source,
        string jobName,
        string stagingFolder,
        DateTime timestamp,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        Directory.CreateDirectory(stagingFolder);
        var cleanJob = FormattingUtils.SanitizePathSegment(string.IsNullOrWhiteSpace(jobName) ? source.EngineDisplayName : jobName);
        var cleanDb = FormattingUtils.SanitizePathSegment(
            source.AllDatabases ? "all_databases" :
            source.Engine == DatabaseEngine.Sqlite && !string.IsNullOrWhiteSpace(source.SqliteFilePath)
                ? Path.GetFileNameWithoutExtension(source.SqliteFilePath)
                : string.IsNullOrWhiteSpace(source.DatabaseName) ? "db" : source.DatabaseName);

        var stamp = timestamp.ToString("yyyyMMdd_HHmmss");

        if (source.Engine == DatabaseEngine.Sqlite)
            return await BackupSqliteAsync(source, $"{cleanJob}_{cleanDb}_{stamp}", stagingFolder, progress, ct);

        var toolPath = DatabaseToolLocator.ResolveToolPath(source);
        if (toolPath is null)
        {
            var names = string.Join(" / ", DatabaseToolLocator.GetCandidateExecutableNames(source.Engine, source.AllDatabases));
            return Result<DatabaseBackupArtifact>.Failure(
                $"Required CLI tool ({names}) was not found. Install the client tools or configure Tool Path.");
        }

        var password = string.IsNullOrEmpty(source.PasswordSealed) ? null : _crypto.Unseal(source.PasswordSealed);
        var ext = GetOutputExtension(source);
        var fileName = $"{cleanJob}_{cleanDb}_{stamp}{ext}";
        var outputPath = Path.Combine(stagingFolder, fileName);

        try
        {
            if (source.Engine is DatabaseEngine.MySql or DatabaseEngine.MariaDb ||
                (source.Engine == DatabaseEngine.PostgreSql && source.AllDatabases))
            {
                await RunStdoutDumpAsync(toolPath, source, password, outputPath, progress, ct);
            }
            else
            {
                var psi = BuildProcessStartInfo(toolPath, source, password, outputPath);
                await RunDumpProcessAsync(psi, source.CommandTimeoutSeconds, progress, ct);
            }

            if (!File.Exists(outputPath) || new FileInfo(outputPath).Length == 0)
                return Result<DatabaseBackupArtifact>.Failure("Database backup produced an empty or missing output file.");

            var size = new FileInfo(outputPath).Length;
            return Result<DatabaseBackupArtifact>.Success(new DatabaseBackupArtifact(outputPath, fileName, size));
        }
        catch (OperationCanceledException)
        {
            TryDeleteFile(outputPath);
            throw;
        }
        catch (Exception ex)
        {
            TryDeleteFile(outputPath);
            Log.Error(ex, "[DatabaseBackup] {Engine} backup failed", source.EngineDisplayName);
            return Result<DatabaseBackupArtifact>.Failure(ex.Message);
        }
    }

    public static string GetOutputExtension(DatabaseSource source) => source.Engine switch
    {
        DatabaseEngine.PostgreSql when !source.AllDatabases && source.CompressOutput => ".dump",
        DatabaseEngine.PostgreSql => source.CompressOutput ? ".sql.gz" : ".sql",
        DatabaseEngine.MySql or DatabaseEngine.MariaDb => source.CompressOutput ? ".sql.gz" : ".sql",
        DatabaseEngine.MongoDb => source.CompressOutput ? ".archive.gz" : ".archive",
        DatabaseEngine.Sqlite => source.CompressOutput ? ".sqlite.gz" : ".sqlite",
        _ => ".bak"
    };

    public static ProcessStartInfo BuildProcessStartInfo(
        string toolPath,
        DatabaseSource source,
        string? plainPassword,
        string? outputPath)
    {
        var psi = new ProcessStartInfo
        {
            FileName = toolPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = outputPath is null
        };

        var host = string.IsNullOrWhiteSpace(source.Host) ? "localhost" : source.Host.Trim();
        var port = source.EffectivePort.ToString();

        switch (source.Engine)
        {
            case DatabaseEngine.PostgreSql:
                if (!string.IsNullOrEmpty(plainPassword))
                    psi.Environment["PGPASSWORD"] = plainPassword;
                if (source.UseSsl)
                    psi.Environment["PGSSLMODE"] = "require";

                if (!string.IsNullOrWhiteSpace(source.ConnectionUri) && !source.AllDatabases)
                {
                    psi.ArgumentList.Add($"--dbname={source.ConnectionUri}");
                }
                else
                {
                    psi.ArgumentList.Add("-h");
                    psi.ArgumentList.Add(host);
                    psi.ArgumentList.Add("-p");
                    psi.ArgumentList.Add(port);
                    if (!string.IsNullOrWhiteSpace(source.Username))
                    {
                        psi.ArgumentList.Add("-U");
                        psi.ArgumentList.Add(source.Username);
                    }
                    psi.ArgumentList.Add("--no-password");

                    if (!source.AllDatabases && !string.IsNullOrWhiteSpace(source.DatabaseName))
                    {
                        psi.ArgumentList.Add("-F");
                        psi.ArgumentList.Add(source.CompressOutput ? "c" : "p");
                        if (outputPath != null)
                        {
                            psi.ArgumentList.Add("-f");
                            psi.ArgumentList.Add(outputPath);
                        }
                        psi.ArgumentList.Add(source.DatabaseName);
                    }
                }
                break;

            case DatabaseEngine.MySql:
            case DatabaseEngine.MariaDb:
                if (!string.IsNullOrEmpty(plainPassword))
                    psi.Environment["MYSQL_PWD"] = plainPassword;

                psi.ArgumentList.Add($"--host={host}");
                psi.ArgumentList.Add($"--port={port}");
                if (!string.IsNullOrWhiteSpace(source.Username))
                    psi.ArgumentList.Add($"--user={source.Username}");
                if (source.UseSsl)
                    psi.ArgumentList.Add("--ssl-mode=REQUIRED");

                psi.ArgumentList.Add("--single-transaction");
                psi.ArgumentList.Add("--routines");
                psi.ArgumentList.Add("--triggers");
                psi.ArgumentList.Add("--events");

                if (source.AllDatabases || string.IsNullOrWhiteSpace(source.DatabaseName))
                    psi.ArgumentList.Add("--all-databases");
                else
                    psi.ArgumentList.Add(source.DatabaseName);
                break;

            case DatabaseEngine.MongoDb:
                if (!string.IsNullOrWhiteSpace(source.ConnectionUri))
                {
                    psi.ArgumentList.Add($"--uri={source.ConnectionUri}");
                }
                else
                {
                    psi.ArgumentList.Add("--host");
                    psi.ArgumentList.Add(host);
                    psi.ArgumentList.Add("--port");
                    psi.ArgumentList.Add(port);
                    if (!string.IsNullOrWhiteSpace(source.Username))
                    {
                        psi.ArgumentList.Add("--username");
                        psi.ArgumentList.Add(source.Username);
                    }
                    if (!string.IsNullOrEmpty(plainPassword))
                    {
                        psi.ArgumentList.Add("--password");
                        psi.ArgumentList.Add(plainPassword);
                    }
                    if (!source.AllDatabases && !string.IsNullOrWhiteSpace(source.DatabaseName))
                    {
                        psi.ArgumentList.Add("--db");
                        psi.ArgumentList.Add(source.DatabaseName);
                    }
                    if (source.UseSsl)
                        psi.ArgumentList.Add("--ssl");
                }

                if (source.CompressOutput)
                    psi.ArgumentList.Add("--gzip");
                if (outputPath != null)
                    psi.ArgumentList.Add($"--archive={outputPath}");
                break;
        }

        if (!string.IsNullOrWhiteSpace(source.ExtraArgs))
        {
            foreach (var token in SplitArguments(source.ExtraArgs))
                psi.ArgumentList.Add(token);
        }

        return psi;
    }

    private async Task<Result<DatabaseBackupArtifact>> BackupSqliteAsync(
        DatabaseSource source,
        string baseName,
        string stagingFolder,
        IProgress<string>? progress,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(source.SqliteFilePath))
            return Result<DatabaseBackupArtifact>.Failure("SQLite file path is required.");
        if (!File.Exists(source.SqliteFilePath))
            return Result<DatabaseBackupArtifact>.Failure($"SQLite file not found: {source.SqliteFilePath}");

        var rawPath = Path.Combine(stagingFolder, $"{baseName}.sqlite");
        var finalFileName = source.CompressOutput ? $"{baseName}.sqlite.gz" : $"{baseName}.sqlite";
        var finalPath = Path.Combine(stagingFolder, finalFileName);

        try
        {
            progress?.Report($"Creating online SQLite snapshot of {Path.GetFileName(source.SqliteFilePath)}...");
            var srcCs = new SqliteConnectionStringBuilder
            {
                DataSource = source.SqliteFilePath,
                Mode = SqliteOpenMode.ReadOnly
            }.ToString();
            var dstCs = new SqliteConnectionStringBuilder
            {
                DataSource = rawPath,
                Mode = SqliteOpenMode.ReadWriteCreate
            }.ToString();

            await using (var srcConn = new SqliteConnection(srcCs))
            await using (var dstConn = new SqliteConnection(dstCs))
            {
                await srcConn.OpenAsync(ct);
                await dstConn.OpenAsync(ct);
                srcConn.BackupDatabase(dstConn);
            }
            SqliteConnection.ClearAllPools();

            if (source.CompressOutput)
            {
                progress?.Report("Compressing SQLite snapshot...");
                await using (var inFs = new FileStream(rawPath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, useAsync: true))
                await using (var outFs = new FileStream(finalPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true))
                await using (var gz = new GZipStream(outFs, CompressionLevel.Optimal))
                {
                    await inFs.CopyToAsync(gz, ct);
                }
                TryDeleteFile(rawPath);
            }

            var size = new FileInfo(finalPath).Length;
            return Result<DatabaseBackupArtifact>.Success(new DatabaseBackupArtifact(finalPath, finalFileName, size));
        }
        catch (Exception ex)
        {
            TryDeleteFile(rawPath);
            TryDeleteFile(finalPath);
            return Result<DatabaseBackupArtifact>.Failure($"SQLite backup failed: {ex.Message}");
        }
    }

    private static async Task RunStdoutDumpAsync(
        string toolPath,
        DatabaseSource source,
        string? plainPassword,
        string outputPath,
        IProgress<string>? progress,
        CancellationToken ct)
    {
        var psi = BuildProcessStartInfo(toolPath, source, plainPassword, outputPath: null);
        progress?.Report($"Running {Path.GetFileName(toolPath)}...");

        using var proc = Process.Start(psi)
            ?? throw new InvalidOperationException($"Failed to start {toolPath}");

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (source.CommandTimeoutSeconds > 0)
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(source.CommandTimeoutSeconds));

        var stderrTask = proc.StandardError.ReadToEndAsync(timeoutCts.Token);

        await using (var outFs = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true))
        {
            if (source.CompressOutput)
            {
                await using var gz = new GZipStream(outFs, CompressionLevel.Optimal);
                await proc.StandardOutput.BaseStream.CopyToAsync(gz, timeoutCts.Token);
            }
            else
            {
                await proc.StandardOutput.BaseStream.CopyToAsync(outFs, timeoutCts.Token);
            }
        }

        await proc.WaitForExitAsync(timeoutCts.Token);
        var stderr = await stderrTask;
        if (proc.ExitCode != 0)
            throw new InvalidOperationException($"{Path.GetFileName(toolPath)} exited with code {proc.ExitCode}: {stderr.Trim()}");
    }

    private static async Task RunDumpProcessAsync(
        ProcessStartInfo psi,
        int timeoutSeconds,
        IProgress<string>? progress,
        CancellationToken ct)
    {
        progress?.Report($"Running {Path.GetFileName(psi.FileName)}...");
        using var proc = Process.Start(psi)
            ?? throw new InvalidOperationException($"Failed to start {psi.FileName}");

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (timeoutSeconds > 0)
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

        var stderrTask = proc.StandardError.ReadToEndAsync(timeoutCts.Token);
        await proc.WaitForExitAsync(timeoutCts.Token);
        var stderr = await stderrTask;

        if (proc.ExitCode != 0)
            throw new InvalidOperationException($"{Path.GetFileName(psi.FileName)} exited with code {proc.ExitCode}: {stderr.Trim()}");
    }

    public static IEnumerable<string> SplitArguments(string args)
    {
        var current = new System.Text.StringBuilder();
        bool inQuotes = false;
        foreach (var c in args)
        {
            if (c == '"') { inQuotes = !inQuotes; continue; }
            if (char.IsWhiteSpace(c) && !inQuotes)
            {
                if (current.Length > 0) { yield return current.ToString(); current.Clear(); }
            }
            else
            {
                current.Append(c);
            }
        }
        if (current.Length > 0) yield return current.ToString();
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
