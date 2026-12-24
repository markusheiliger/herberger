using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.IntegrationTests.Infrastructure;
using Herberger.Platform.Persistence.Migrations;
using Npgsql;

namespace Herberger.Platform.IntegrationTests.Operations;

[Collection(PostgresCollection.Name)]
public sealed class FoundationMigrationTests(PostgresFixture postgres)
{
    [Fact]
    public async Task Upgrading_an_initialized_database_preserves_its_club_and_rejects_a_second()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var connectionString = await postgres.CreateDatabaseAsync();
        var runner = new MigrationRunner(connectionString);
        runner.MigrateUp(202612210004);
        await using var database = NpgsqlDataSource.Create(connectionString);
        await using var insert = database.CreateCommand("""
            INSERT INTO app.club (id, name, created_at)
            VALUES ($1, 'Test Club', TIMESTAMPTZ '2026-12-21 09:00:00+00')
            """);
        var id = new Guid("019b3f53-c900-7000-8000-000000000001");
        insert.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = id });
        Assert.Equal(1, await insert.ExecuteNonQueryAsync(cancellation));

        runner.MigrateUp();

        await using var club = database.CreateCommand("SELECT id FROM app.club");
        Assert.Equal(id, await club.ExecuteScalarAsync(cancellation));
        insert.Parameters[0].Value = new Guid("019b3f53-c900-7000-8000-000000000002");
        var failure = await Assert.ThrowsAsync<PostgresException>(() => insert.ExecuteNonQueryAsync(cancellation));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, failure.SqlState);
        Assert.Equal("ux_club_singleton", failure.ConstraintName);
    }
}
