using System.Xml.Linq;
using Dapper;
using Herberger.Platform.Persistence.Sql;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Npgsql;

namespace Herberger.Platform.Persistence.DataProtection;

/// <summary>Persists ASP.NET Core Data Protection keys in <c>app.data_protection_key</c> so they survive restarts (research R2).</summary>
public sealed class PostgresXmlRepository(NpgsqlDataSource dataSource) : IXmlRepository
{
    public IReadOnlyCollection<XElement> GetAllElements()
    {
        using var connection = dataSource.OpenConnection();
        return connection.Query<string>(SqlResource.For<PostgresXmlRepository>(nameof(GetAllElements)))
            .Select(XElement.Parse)
            .ToArray();
    }

    public void StoreElement(XElement element, string friendlyName)
    {
        ArgumentNullException.ThrowIfNull(element);
        using var connection = dataSource.OpenConnection();
        connection.Execute(
            SqlResource.For<PostgresXmlRepository>(nameof(StoreElement)),
            new { FriendlyName = friendlyName, Xml = element.ToString(SaveOptions.DisableFormatting) });
    }
}
