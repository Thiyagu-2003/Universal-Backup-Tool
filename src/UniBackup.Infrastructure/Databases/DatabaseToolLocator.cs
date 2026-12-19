using UniBackup.Core.Models;

namespace UniBackup.Infrastructure.Databases;

public static class DatabaseToolLocator
{
    public static string? ResolveToolPath(DatabaseSource source)
    {
        if (!string.IsNullOrWhiteSpace(source.ToolPath) && File.Exists(source.ToolPath))
            return source.ToolPath;

        var candidates = GetCandidateExecutableNames(source.Engine, source.AllDatabases);
        foreach (var exe in candidates)
        {
            var fromPath = FindInPath(exe);
            if (fromPath != null) return fromPath;
        }

        foreach (var dir in GetKnownInstallDirectories(source.Engine))
        {
            if (!Directory.Exists(dir)) continue;
            foreach (var exe in candidates)
            {
                var full = Path.Combine(dir, exe);
                if (File.Exists(full)) return full;
            }
        }

        return null;
    }

    public static IReadOnlyList<string> GetCandidateExecutableNames(DatabaseEngine engine, bool allDatabases) =>
        engine switch
        {
            DatabaseEngine.PostgreSql => allDatabases ? ["pg_dumpall.exe", "pg_dumpall"] : ["pg_dump.exe", "pg_dump"],
            DatabaseEngine.MySql => ["mysqldump.exe", "mysqldump"],
            DatabaseEngine.MariaDb => ["mariadb-dump.exe", "mysqldump.exe", "mariadb-dump", "mysqldump"],
            DatabaseEngine.MongoDb => ["mongodump.exe", "mongodump"],
            _ => []
        };

    private static string? FindInPath(string executable)
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathEnv)) return null;

        foreach (var segment in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                var candidate = Path.Combine(segment, executable);
                if (File.Exists(candidate)) return candidate;
            }
            catch
            {
                // Ignore malformed PATH entries
            }
        }
        return null;
    }

    private static IEnumerable<string> GetKnownInstallDirectories(DatabaseEngine engine)
    {
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);

        var roots = new[] { programFiles, programFilesX86 }
            .Where(r => !string.IsNullOrWhiteSpace(r) && Directory.Exists(r))
            .Distinct(StringComparer.OrdinalIgnoreCase);

        switch (engine)
        {
            case DatabaseEngine.PostgreSql:
                foreach (var root in roots)
                {
                    var pgRoot = Path.Combine(root, "PostgreSQL");
                    if (!Directory.Exists(pgRoot)) continue;
                    foreach (var verDir in Directory.EnumerateDirectories(pgRoot).OrderDescending())
                        yield return Path.Combine(verDir, "bin");
                }
                break;

            case DatabaseEngine.MySql:
                foreach (var root in roots)
                {
                    var mysqlRoot = Path.Combine(root, "MySQL");
                    if (!Directory.Exists(mysqlRoot)) continue;
                    foreach (var verDir in Directory.EnumerateDirectories(mysqlRoot).OrderDescending())
                        yield return Path.Combine(verDir, "bin");
                }
                yield return @"C:\xampp\mysql\bin";
                yield return @"C:\laragon\bin\mysql";
                break;

            case DatabaseEngine.MariaDb:
                foreach (var root in roots)
                {
                    foreach (var dir in Directory.EnumerateDirectories(root, "MariaDB*").OrderDescending())
                        yield return Path.Combine(dir, "bin");
                }
                yield return @"C:\xampp\mysql\bin";
                break;

            case DatabaseEngine.MongoDb:
                foreach (var root in roots)
                {
                    var toolsRoot = Path.Combine(root, "MongoDB", "Tools");
                    if (Directory.Exists(toolsRoot))
                    {
                        foreach (var verDir in Directory.EnumerateDirectories(toolsRoot).OrderDescending())
                            yield return Path.Combine(verDir, "bin");
                    }
                    var serverRoot = Path.Combine(root, "MongoDB", "Server");
                    if (Directory.Exists(serverRoot))
                    {
                        foreach (var verDir in Directory.EnumerateDirectories(serverRoot).OrderDescending())
                            yield return Path.Combine(verDir, "bin");
                    }
                }
                break;
        }
    }
}
