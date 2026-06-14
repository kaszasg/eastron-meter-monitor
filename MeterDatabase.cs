using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Power;

/// <summary>
/// Persists each meter reading cycle into a local SQLite database.
/// The database file is created on first use; its path is configurable
/// via <see cref="PowerOptions.DatabasePath"/>. One row is written per poll,
/// with a column per measurement (missing values are stored as NULL).
/// </summary>
public sealed class MeterDatabase(IOptions<PowerOptions> options, ILogger<MeterDatabase> logger)
{
    private readonly string _databasePath = options.Value.DatabasePath;
    private readonly string _connectionString = new SqliteConnectionStringBuilder
    {
        DataSource = options.Value.DatabasePath,
        Mode = SqliteOpenMode.ReadWriteCreate,
    }.ToString();

    private string[] _columns = [];

    /// <summary>
    /// Creates the database and the <c>readings</c> table if they do not exist.
    /// <paramref name="columns"/> defines the measurement columns (REAL).
    /// </summary>
    public void Initialize(IEnumerable<string> columns)
    {
        _columns = columns.ToArray();

        using var connection = new SqliteConnection(_connectionString);
        connection.Open();

        var columnsDdl = string.Join(", ", _columns.Select(c => $"\"{c}\" REAL"));
        using var command = connection.CreateCommand();
        command.CommandText =
            $"CREATE TABLE IF NOT EXISTS readings (" +
            $"id INTEGER PRIMARY KEY AUTOINCREMENT, " +
            $"timestamp TEXT NOT NULL, {columnsDdl});";
        command.ExecuteNonQuery();

        logger.LogInformation("SQLite database ready at {Path}", _databasePath);
    }

    /// <summary>
    /// Inserts one row for the given timestamp. Values are keyed by column name;
    /// any configured column missing from the dictionary is stored as NULL.
    /// </summary>
    public async Task SaveAsync(DateTimeOffset timestamp, IReadOnlyDictionary<string, double> valuesByColumn,
        CancellationToken ct = default)
    {
        if (_columns.Length == 0)
            return; // not initialized

        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(ct);

            await using var command = connection.CreateCommand();
            var columnList = string.Join(", ", new[] { "timestamp" }.Concat(_columns).Select(c => $"\"{c}\""));
            var paramList = string.Join(", ", new[] { "$timestamp" }.Concat(_columns.Select(c => "$" + c)));
            command.CommandText = $"INSERT INTO readings ({columnList}) VALUES ({paramList});";

            command.Parameters.AddWithValue("$timestamp", timestamp.ToString("o"));
            foreach (var column in _columns)
                command.Parameters.AddWithValue("$" + column,
                    valuesByColumn.TryGetValue(column, out var value) ? value : DBNull.Value);

            await command.ExecuteNonQueryAsync(ct);
        }
        catch (Exception ex)
        {
            logger.LogWarning("Database write failed: {Error}", ex.Message);
        }
    }
}
