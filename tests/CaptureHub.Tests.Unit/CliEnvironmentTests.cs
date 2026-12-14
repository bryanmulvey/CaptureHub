using CaptureHub.Host.Cli;

namespace CaptureHub.Tests.Unit;

/// <summary>
/// Regression: `migrate` ran as Production inside a container that set ASPNETCORE_ENVIRONMENT=Development,
/// because the generic host only reads DOTNET_ENVIRONMENT. CLI verbs and the web host must agree.
/// </summary>
public sealed class CliEnvironmentTests
{
    private static Func<string, string?> Env(params (string Key, string Value)[] values) =>
        key => values.Where(v => v.Key == key).Select(v => v.Value).FirstOrDefault();

    [Fact]
    public void Defaults_to_Production_when_nothing_is_set() =>
        Assert.Equal("Production", Cli.ResolveEnvironmentName(Env()));

    [Fact]
    public void Honours_ASPNETCORE_ENVIRONMENT_like_the_web_host() =>
        Assert.Equal("Development", Cli.ResolveEnvironmentName(Env(("ASPNETCORE_ENVIRONMENT", "Development"))));

    [Fact]
    public void Falls_back_to_DOTNET_ENVIRONMENT() =>
        Assert.Equal("Staging", Cli.ResolveEnvironmentName(Env(("DOTNET_ENVIRONMENT", "Staging"))));

    [Fact]
    public void ASPNETCORE_ENVIRONMENT_wins_when_both_are_set() =>
        Assert.Equal("Development", Cli.ResolveEnvironmentName(Env(("ASPNETCORE_ENVIRONMENT", "Development"), ("DOTNET_ENVIRONMENT", "Staging"))));

    [Fact]
    public void Blank_values_are_ignored() =>
        Assert.Equal("Production", Cli.ResolveEnvironmentName(Env(("ASPNETCORE_ENVIRONMENT", "  "))));
}
