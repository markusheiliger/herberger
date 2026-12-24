using Npgsql;
using Testcontainers.PostgreSql;

namespace Herberger.Platform.ContractTests.Infrastructure;

/// <summary>A real PostgreSQL server in a container, shared by a test collection (FR-044).</summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    private readonly System.Collections.Concurrent.ConcurrentBag<string> _stateFiles = [];
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:17-alpine")
        .WithCommand("-c", "max_connections=300")
        .Build();

    public string ConnectionString => _container.GetConnectionString();

    public string NewInitializationStatePath()
    {
        var path = Path.Combine(Path.GetTempPath(), $"herberger-{Guid.NewGuid():N}.state");
        _stateFiles.Add(path);
        return path;
    }

    /// <summary>Creates an empty database so a test can start from a fresh schema.</summary>
    public async Task<string> CreateDatabaseAsync()
    {
        var name = "t_" + Guid.NewGuid().ToString("N");
        await using (var connection = new NpgsqlConnection(ConnectionString))
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand($"CREATE DATABASE \"{name}\"", connection);
            await command.ExecuteNonQueryAsync();
        }

        return new NpgsqlConnectionStringBuilder(ConnectionString) { Database = name }.ConnectionString;
    }

    public async ValueTask InitializeAsync() => await _container.StartAsync();

    public async ValueTask DisposeAsync()
    {
        await _container.DisposeAsync();
        foreach (var path in _stateFiles)
        {
            File.Delete(path);
        }
    }
}
