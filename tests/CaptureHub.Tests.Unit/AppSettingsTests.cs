using CaptureHub.Host.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace CaptureHub.Tests.Unit;

public sealed class AppSettingsTests : IDisposable
{
    private readonly string _secretFile = Path.Combine(Path.GetTempPath(), $"ch-secret-{Guid.NewGuid():N}");

    public AppSettingsTests() => File.WriteAllText(_secretFile, "Host=db;Database=x;Username=u;Password=SuperSecretPassword123");

    public void Dispose() => File.Delete(_secretFile);

    private IConfiguration Config(params (string Key, string? Value)[] values)
    {
        var all = new Dictionary<string, string?>
        {
            ["PUBLIC_ORIGIN"] = "https://capture.example.org",
            ["DB_CONNECTION_FILE"] = _secretFile,
            ["DATA_ROOT"] = "/data",
        };
        foreach (var (key, value) in values)
        {
            all[key] = value;
        }

        return new ConfigurationBuilder().AddInMemoryCollection(all).Build();
    }

    [Fact]
    public void Production_defaults_match_the_spec()
    {
        var s = AppSettings.Load(Config(), isProduction: true);
        Assert.Equal(10_737_418_240, s.OwnerQuotaBytes);
        Assert.Equal(26_214_400, s.MaxUploadBytes);
        Assert.Equal(30, s.TrashRetentionDays);
        Assert.True(s.WebhooksEnabled);
        Assert.Equal(LogLevel.Information, s.LogLevel);
        Assert.Contains("SuperSecretPassword123", s.ResolveConnectionString());
    }

    [Theory]
    [InlineData("http://capture.example.org")]
    [InlineData("https://capture.example.org/app")]
    [InlineData("https://capture.example.org/?x=1")]
    [InlineData("https://user:pw@capture.example.org")]
    [InlineData("capture.example.org")]
    [InlineData("")]
    public void Production_rejects_bad_origins(string origin)
    {
        var ex = Assert.Throws<AppConfigurationException>(() => AppSettings.Load(Config(("PUBLIC_ORIGIN", origin)), isProduction: true));
        Assert.Contains(ex.Problems, p => p.Contains("PUBLIC_ORIGIN"));
    }

    [Fact]
    public void Localhost_http_is_allowed_only_outside_production()
    {
        var dev = AppSettings.Load(Config(("PUBLIC_ORIGIN", "http://localhost:5080")), isProduction: false);
        Assert.Equal("localhost", dev.PublicOrigin.Host);
        Assert.Throws<AppConfigurationException>(() => AppSettings.Load(Config(("PUBLIC_ORIGIN", "http://localhost:5080")), isProduction: true));
        Assert.Throws<AppConfigurationException>(() => AppSettings.Load(Config(("PUBLIC_ORIGIN", "http://capture.example.org")), isProduction: false));
    }

    [Theory]
    [InlineData("MAX_UPLOAD_BYTES", "26214401")]
    [InlineData("MAX_UPLOAD_BYTES", "0")]
    [InlineData("OWNER_QUOTA_BYTES", "-5")]
    [InlineData("TRASH_RETENTION_DAYS", "0")]
    [InlineData("TRASH_RETENTION_DAYS", "366")]
    [InlineData("LOG_LEVEL", "Loud")]
    [InlineData("WEBHOOKS_ENABLED", "maybe")]
    [InlineData("TRUSTED_PROXY", "not-an-ip")]
    [InlineData("VAPID_SUBJECT", "ftp://x")]
    [InlineData("BACKUP_RECIPIENT", "ssh-rsa AAAA")]
    public void Invalid_optional_settings_are_rejected(string key, string value)
    {
        var ex = Assert.Throws<AppConfigurationException>(() => AppSettings.Load(Config((key, value)), isProduction: true));
        Assert.Contains(ex.Problems, p => p.Contains(key));
    }

    [Fact]
    public void Production_requires_a_connection_file_and_refuses_inline_connection_strings()
    {
        Assert.Throws<AppConfigurationException>(() => AppSettings.Load(Config(("DB_CONNECTION_FILE", null)), isProduction: true));
        Assert.Throws<AppConfigurationException>(() => AppSettings.Load(Config(("DB_CONNECTION_FILE", "/nonexistent/secret")), isProduction: true));
        Assert.Throws<AppConfigurationException>(() => AppSettings.Load(Config(("DB_CONNECTION", "Host=x")), isProduction: true));
    }

    [Fact]
    public void Configuration_errors_never_contain_secret_values()
    {
        var ex = Assert.Throws<AppConfigurationException>(() =>
            AppSettings.Load(Config(("PUBLIC_ORIGIN", "http://nope.example"), ("TRASH_RETENTION_DAYS", "0")), isProduction: true));
        Assert.DoesNotContain("SuperSecretPassword123", ex.Message);
        Assert.All(ex.Problems, p => Assert.DoesNotContain("SuperSecretPassword123", p));
    }

    [Fact]
    public void Accepts_proxy_address_and_cidr()
    {
        Assert.NotNull(AppSettings.Load(Config(("TRUSTED_PROXY", "172.18.0.0/16")), isProduction: true).TrustedProxy);
        Assert.NotNull(AppSettings.Load(Config(("TRUSTED_PROXY", "10.0.0.5")), isProduction: true).TrustedProxy);
    }
}
