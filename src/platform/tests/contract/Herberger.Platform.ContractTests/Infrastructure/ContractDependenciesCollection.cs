namespace Herberger.Platform.ContractTests.Infrastructure;

/// <summary>Client contract tests share one PostgreSQL and one RustFS container.</summary>
[CollectionDefinition(Name)]
public sealed class ClientContractCollection : ICollectionFixture<PostgresFixture>, ICollectionFixture<RustFsFixture>
{
    public const string Name = "client-contracts";
}

/// <summary>Staff contract tests use separate containers, so they can run alongside Client tests.</summary>
[CollectionDefinition(Name)]
public sealed class StaffContractCollection : ICollectionFixture<PostgresFixture>, ICollectionFixture<RustFsFixture>
{
    public const string Name = "staff-contracts";
}

