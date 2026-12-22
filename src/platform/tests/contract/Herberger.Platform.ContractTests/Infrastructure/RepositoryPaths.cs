namespace Herberger.Platform.ContractTests.Infrastructure;

/// <summary>Locates the committed contract documents from the test's output directory.</summary>
public static class RepositoryPaths
{
    public static string Root { get; } = FindRoot();

    public static string ClientDocument => Path.Combine(Root, "src", "shared", "platform-api", "client.v1.openapi.yaml");

    public static string StaffDocument => Path.Combine(Root, "src", "shared", "platform-api", "staff.v1.openapi.yaml");

    public static string ManagementDocument =>
        Path.Combine(Root, "src", "platform", "src", "Herberger.Platform.Api", "openapi", "management.v1.openapi.yaml");

    private static string FindRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, "src", "shared", "platform-api")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("The repository root was not found above " + AppContext.BaseDirectory);
    }
}
