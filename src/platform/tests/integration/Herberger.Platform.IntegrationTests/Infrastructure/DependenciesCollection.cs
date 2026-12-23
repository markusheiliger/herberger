using Herberger.Platform.ContractTests.Infrastructure;

namespace Herberger.Platform.IntegrationTests.Infrastructure;

/// <summary>Tests that need both PostgreSQL and RustFS share one container of each.</summary>
[CollectionDefinition(Name)]
public sealed class DependenciesCollection : ICollectionFixture<PostgresFixture>, ICollectionFixture<RustFsFixture>
{
    public const string Name = "dependencies";
}

/// <summary>Large streaming tests use separate volumes that do not overlap other test collections.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class MediaReadCollection : ICollectionFixture<PostgresFixture>, ICollectionFixture<RustFsFixture>
{
    public const string Name = "media-read";
}

/// <summary>Tests that need only PostgreSQL.</summary>
[CollectionDefinition(Name)]
public sealed class PostgresCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "postgres";
}
