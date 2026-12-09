using Butler.Core.Abstractions;
using Butler.Core.Models;
using Microsoft.Data.Sqlite;

namespace Butler.Core.Infrastructure;

/// <summary>SQLite 实现的行为事件存储，连接在实例生命周期内保持常开。</summary>
public sealed class SqliteEventStore : IEventStore, IDisposable
{
    private readonly SqliteConnection _connection;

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
                payload TEXT NULL
            );
            """;
        cmd.ExecuteNonQuery();
    }

    public void Append(BehaviorEvent evt)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO behavior_events (timestamp, state_id, action_type, payload)
            VALUES ($timestamp, $state_id, $action_type, $payload);
            """;
        cmd.Parameters.AddWithValue("$timestamp", evt.Timestamp.ToString("O"));
        cmd.Parameters.AddWithValue("$state_id", evt.StateId);
        cmd.Parameters.AddWithValue("$action_type", evt.ActionType);
        cmd.Parameters.AddWithValue("$payload", (object?)evt.Payload ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyList<BehaviorEvent> GetAll()
    {
        var events = new List<BehaviorEvent>();
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = """
            SELECT timestamp, state_id, action_type, payload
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
                reader.IsDBNull(3) ? string.Empty : reader.GetString(3)));
        }
        return events;
    }

    public void Dispose() => _connection.Dispose();
}
