using System.Xml.Linq;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.IntegrationTests.Infrastructure;
using Herberger.Platform.Persistence.DataProtection;
using Herberger.Platform.Persistence.Migrations;
using Npgsql;

namespace Herberger.Platform.IntegrationTests.Persistence;

[Collection(PostgresCollection.Name)]
public sealed class FoundationMigrationTests(PostgresFixture postgres)
{
    [Fact]
    public async Task A_fresh_data_protection_repository_reads_previously_stored_keys()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        new MigrationRunner(connectionString).MigrateUp(202612210001);
        var key = new XElement("key", new XAttribute("id", Guid.NewGuid()), new XElement("descriptor", "test key"));
        await using (var writer = NpgsqlDataSource.Create(connectionString))
        {
            new PostgresXmlRepository(writer).StoreElement(key, "test-key");
        }

        await using var reader = NpgsqlDataSource.Create(connectionString);
        var stored = Assert.Single(new PostgresXmlRepository(reader).GetAllElements());
        Assert.True(XNode.DeepEquals(key, stored));
    }

    [Fact]
    public async Task Foundation_schema_rejects_a_second_club_even_with_a_distinct_id()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        new MigrationRunner(connectionString).MigrateUp(202612210001);
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            "INSERT INTO app.club (id, name, created_at) VALUES ($1, 'Test Club', $2)", connection);
        var id = new NpgsqlParameter<Guid> { TypedValue = Guid.CreateVersion7() };
        command.Parameters.Add(id);
        command.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = PlatformFactory.Start });
        await command.ExecuteNonQueryAsync(cancellationToken);

        id.TypedValue = Guid.CreateVersion7();
        var error = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync(cancellationToken));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, error.SqlState);
        Assert.Equal("ux_club_singleton", error.ConstraintName);
    }
}
