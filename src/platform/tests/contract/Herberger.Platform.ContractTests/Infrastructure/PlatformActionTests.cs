namespace Herberger.Platform.ContractTests.Infrastructure;

public sealed class PlatformActionTests
{
    [Theory]
    [InlineData("build", "prepare")]
    [InlineData("test", "build")]
    public void A_clean_checkout_invokes_its_prerequisite_before_using_local_outputs(string entry, string prerequisite)
    {
        var action = YamlJson.Load(Path.Combine(RepositoryPaths.Root, "src", "platform", "actions", entry, "action.yml"));
        Assert.Equal("composite", action["runs"]?["using"]?.GetValue<string>());
        var firstStep = action["runs"]?["steps"]?[0];
        Assert.Equal($"./src/platform/actions/{prerequisite}", firstStep?["uses"]?.GetValue<string>());
        Assert.Null(firstStep?["if"]);
        Assert.Null(firstStep?["with"]);
    }
}
