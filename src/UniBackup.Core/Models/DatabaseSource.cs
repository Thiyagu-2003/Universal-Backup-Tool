using System.Text.Json.Serialization;

namespace UniBackup.Core.Models;

[JsonConverter(typeof(JsonStringEnumConverter<DatabaseEngine>))]
public enum DatabaseEngine
{
    PostgreSql,
    MySql,
    MariaDb,
    Sqlite,
    MongoDb
}

public class DatabaseSource
{
    [JsonPropertyName("engine")]
    public DatabaseEngine Engine { get; set; } = DatabaseEngine.PostgreSql;

    [JsonPropertyName("host")]
    public string Host { get; set; } = "localhost";

    [JsonPropertyName("port")]
    public int? Port { get; set; }

    [JsonPropertyName("username")]
    public string? Username { get; set; }

    [JsonPropertyName("password_sealed")]
    public string? PasswordSealed { get; set; }

    [JsonPropertyName("database_name")]
    public string? DatabaseName { get; set; }

    [JsonPropertyName("all_databases")]
    public bool AllDatabases { get; set; }

    [JsonPropertyName("sqlite_file_path")]
    public string? SqliteFilePath { get; set; }

    [JsonPropertyName("connection_uri")]
    public string? ConnectionUri { get; set; }

    [JsonPropertyName("tool_path")]
    public string? ToolPath { get; set; }

    [JsonPropertyName("use_ssl")]
    public bool UseSsl { get; set; }

    [JsonPropertyName("compress_output")]
    public bool CompressOutput { get; set; } = true;

    [JsonPropertyName("extra_args")]
    public string? ExtraArgs { get; set; }

    [JsonPropertyName("command_timeout_seconds")]
    public int CommandTimeoutSeconds { get; set; } = 3600;

    public int EffectivePort => Port ?? Engine switch
    {
        DatabaseEngine.PostgreSql => 5432,
        DatabaseEngine.MySql => 3306,
        DatabaseEngine.MariaDb => 3306,
        DatabaseEngine.MongoDb => 27017,
        _ => 0
    };

    public string EngineDisplayName => Engine switch
    {
        DatabaseEngine.PostgreSql => "PostgreSQL",
        DatabaseEngine.MySql => "MySQL",
        DatabaseEngine.MariaDb => "MariaDB",
        DatabaseEngine.Sqlite => "SQLite",
        DatabaseEngine.MongoDb => "MongoDB",
        _ => Engine.ToString()
    };
}
