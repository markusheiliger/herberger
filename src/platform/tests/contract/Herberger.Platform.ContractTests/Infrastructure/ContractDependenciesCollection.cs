namespace Herberger.Platform.ContractTests.Infrastructure;

/// <summary>Contract tests that need the real Platform share one PostgreSQL and one RustFS container.</summary>
[CollectionDefinition(Name)]
public sealed class ContractDependenciesCollection : ICollectionFixture<PostgresFixture>, ICollectionFixture<RustFsFixture>
{
    public const string Name = "contract-dependencies";
}

