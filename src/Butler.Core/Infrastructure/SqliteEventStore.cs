using Butler.Core.Abstractions;
using Butler.Core.Models;
using Microsoft.Data.Sqlite;

namespace Butler.Core.Infrastructure;

/// <summary>SQLite 实现的行为事件存储，连接在实例生命周期内保持常开。</summary>
public sealed class SqliteEventStore : IEventStore, IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly object _gate = new();

    public SqliteEventStore(string connectionString)
    {
        _connection = new SqliteConnection(connectionString);
        _connection.Open();
        Initialize();
    }

    private void Initialize()
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS behavior_events (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                timestamp TEXT NOT NULL,
                state_id TEXT NOT NULL,
                action_type TEXT NOT NULL,
                payload TEXT NULL,
                foreground_app TEXT NULL,
                duration_ms INTEGER NULL
            );
            """;
        cmd.ExecuteNonQuery();

        EnsureColumn("foreground_app", "TEXT NULL");
        EnsureColumn("duration_ms", "INTEGER NULL");
    }

    private void EnsureColumn(string name, string declaration)
    {
        var existing = new HashSet<string>();
        using (var cmd = _connection.CreateCommand())
        {
            cmd.CommandText = "PRAGMA table_info(behavior_events);";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                existing.Add(reader.GetString(1));
        }

        if (existing.Contains(name))
            return;

        using (var cmd = _connection.CreateCommand())
        {
            cmd.CommandText = $"ALTER TABLE behavior_events ADD COLUMN {name} {declaration};";
            cmd.ExecuteNonQuery();
        }
    }

    public void Append(BehaviorEvent evt)
    {
        lock (_gate)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                INSERT INTO behavior_events
                    (timestamp, state_id, action_type, payload, foreground_app, duration_ms)
                VALUES
                    ($timestamp, $state_id, $action_type, $payload, $foreground_app, $duration_ms);
                """;
            cmd.Parameters.AddWithValue("$timestamp", evt.Timestamp.ToString("O"));
            cmd.Parameters.AddWithValue("$state_id", evt.StateId);
            cmd.Parameters.AddWithValue("$action_type", evt.ActionType);
            cmd.Parameters.AddWithValue("$payload", (object?)evt.Payload ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$foreground_app", (object?)evt.ForegroundApp ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$duration_ms", evt.DurationMs);
            cmd.ExecuteNonQuery();
        }
    }

    public IReadOnlyList<BehaviorEvent> GetAll()
    {
        lock (_gate)
        {
            var events = new List<BehaviorEvent>();
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                SELECT timestamp, state_id, action_type, payload, foreground_app, duration_ms
                FROM behavior_events
                ORDER BY id;
                """;
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                events.Add(new BehaviorEvent(
                    DateTimeOffset.Parse(reader.GetString(0)),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.IsDBNull(3) ? string.Empty : reader.GetString(3),
                    reader.IsDBNull(4) ? null : reader.GetString(4),
                    reader.IsDBNull(5) ? 0L : reader.GetInt64(5)));
            }
            return events;
        }
    }

    public void Dispose() => _connection.Dispose();
}
