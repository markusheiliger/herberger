using Npgsql;
using Testcontainers.PostgreSql;

namespace Herberger.Platform.ContractTests.Infrastructure;

/// <summary>A real PostgreSQL server in a container, shared by an integration or contract test collection (FR-044).</summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres@sha256:84962f84a57fd2e6333de040999ad81cb6497e10bbf428579955fec06c5db325")
        .WithCommand("-c", "max_connections=300")
        .Build();

    internal string ImageName => _container.Image.FullName;

    public string ConnectionString => _container.GetConnectionString();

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

    public async ValueTask DisposeAsync() => await _container.DisposeAsync();
}
