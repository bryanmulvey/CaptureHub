using System.Globalization;
using System.Net;

namespace CaptureHub.Host.Configuration;

/// <summary>Thrown at startup when configuration is invalid. Messages name settings, never secret values.</summary>
public sealed class AppConfigurationException(IReadOnlyList<string> problems)
    : Exception("Invalid configuration: " + string.Join("; ", problems))
{
    public IReadOnlyList<string> Problems { get; } = problems;
}

/// <summary>
/// The configuration contract from spec 09. Settings are read from environment variables (or any
/// IConfiguration source in tests). Production requires an https origin and a secret DB connection file.
/// </summary>
public sealed record AppSettings
{
    public const long MaxUploadBytesCeiling = 25L * 1024 * 1024;

    public required Uri PublicOrigin { get; init; }

    public string? DbConnectionFile { get; init; }

    /// <summary>Direct connection string; honoured only outside Production (tests, local dev).</summary>
    public string? DbConnectionDirect { get; init; }

    public required string DataRoot { get; init; }

    public string? VapidSubject { get; init; }

    public long OwnerQuotaBytes { get; init; } = 10_737_418_240;

    public long MaxUploadBytes { get; init; } = MaxUploadBytesCeiling;

    public int TrashRetentionDays { get; init; } = 30;

    public LogLevel LogLevel { get; init; } = LogLevel.Information;

    public bool WebhooksEnabled { get; init; } = true;

    public IPNetwork? TrustedProxy { get; init; }

    public string? BackupRecipient { get; init; }

    public bool IsProduction { get; init; }

    public static AppSettings Load(IConfiguration configuration, bool isProduction)
    {
        var problems = new List<string>();

        var origin = ParseOrigin(configuration["PUBLIC_ORIGIN"], isProduction, problems);

        var dbFile = Blank(configuration["DB_CONNECTION_FILE"]);
        var dbDirect = Blank(configuration["DB_CONNECTION"]);
        if (dbFile is null && (isProduction || dbDirect is null))
        {
            problems.Add("DB_CONNECTION_FILE is required (path to a secret file holding the connection string).");
        }
        else if (dbFile is not null && !File.Exists(dbFile))
        {
            problems.Add("DB_CONNECTION_FILE does not point to a readable file.");
        }

        if (isProduction && dbDirect is not null)
        {
            problems.Add("DB_CONNECTION is not accepted in Production; use DB_CONNECTION_FILE.");
        }

        var dataRoot = Blank(configuration["DATA_ROOT"]) ?? "/data";
        var quota = ParseLong(configuration, "OWNER_QUOTA_BYTES", 10_737_418_240, 1, long.MaxValue, problems);
        var maxUpload = ParseLong(configuration, "MAX_UPLOAD_BYTES", MaxUploadBytesCeiling, 1, MaxUploadBytesCeiling, problems);
        var retention = (int)ParseLong(configuration, "TRASH_RETENTION_DAYS", 30, 1, 365, problems);

        var logLevel = LogLevel.Information;
        var rawLevel = Blank(configuration["LOG_LEVEL"]);
        if (rawLevel is not null && !Enum.TryParse(rawLevel, ignoreCase: true, out logLevel))
        {
            problems.Add("LOG_LEVEL must be one of Trace, Debug, Information, Warning, Error, Critical.");
        }

        var webhooks = true;
        var rawWebhooks = Blank(configuration["WEBHOOKS_ENABLED"]);
        if (rawWebhooks is not null && !bool.TryParse(rawWebhooks, out webhooks))
        {
            problems.Add("WEBHOOKS_ENABLED must be true or false.");
        }

        IPNetwork? proxy = null;
        var rawProxy = Blank(configuration["TRUSTED_PROXY"]);
        if (rawProxy is not null && !TryParseNetwork(rawProxy, out proxy))
        {
            problems.Add("TRUSTED_PROXY must be an IP address or CIDR network of the internal proxy.");
        }

        var vapid = Blank(configuration["VAPID_SUBJECT"]);
        if (vapid is not null && !(vapid.StartsWith("mailto:", StringComparison.Ordinal) || vapid.StartsWith("https://", StringComparison.Ordinal)))
        {
            problems.Add("VAPID_SUBJECT must be a mailto: or https: URL.");
        }

        var recipient = Blank(configuration["BACKUP_RECIPIENT"]);
        if (recipient is not null && !recipient.StartsWith("age1", StringComparison.Ordinal))
        {
            problems.Add("BACKUP_RECIPIENT must be an age public recipient (age1...).");
        }

        if (problems.Count > 0)
        {
            throw new AppConfigurationException(problems);
        }

        return new AppSettings
        {
            PublicOrigin = origin!,
            DbConnectionFile = dbFile,
            DbConnectionDirect = dbDirect,
            DataRoot = dataRoot,
            VapidSubject = vapid,
            OwnerQuotaBytes = quota,
            MaxUploadBytes = maxUpload,
            TrashRetentionDays = retention,
            LogLevel = logLevel,
            WebhooksEnabled = webhooks,
            TrustedProxy = proxy,
            BackupRecipient = recipient,
            IsProduction = isProduction,
        };
    }

    /// <summary>Reads the secret connection string. Called once at startup; the value is never logged.</summary>
    public string ResolveConnectionString()
    {
        if (DbConnectionFile is not null)
        {
            var text = File.ReadAllText(DbConnectionFile).Trim();
            if (text.Length == 0)
            {
                throw new AppConfigurationException(["DB_CONNECTION_FILE is empty."]);
            }

            return text;
        }

        return DbConnectionDirect ?? throw new AppConfigurationException(["DB_CONNECTION_FILE is required."]);
    }

    private static Uri? ParseOrigin(string? raw, bool isProduction, List<string> problems)
    {
        raw = Blank(raw);
        if (raw is null)
        {
            problems.Add("PUBLIC_ORIGIN is required (e.g. https://capture.example.org).");
            return null;
        }

        if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            problems.Add("PUBLIC_ORIGIN must be an absolute http(s) origin.");
            return null;
        }

        var hasExtras = (uri.AbsolutePath is not "/" and not "") || uri.Query.Length > 0 || uri.Fragment.Length > 0 || uri.UserInfo.Length > 0;
        if (hasExtras)
        {
            problems.Add("PUBLIC_ORIGIN must be an origin only (no path, query, fragment or credentials).");
            return null;
        }

        if (uri.Scheme == Uri.UriSchemeHttp)
        {
            var isLocalhost = uri.IsLoopback;
            if (isProduction)
            {
                problems.Add("PUBLIC_ORIGIN must use https in Production.");
                return null;
            }

            if (!isLocalhost)
            {
                problems.Add("PUBLIC_ORIGIN may use http only for localhost development.");
                return null;
            }
        }

        return uri;
    }

    private static long ParseLong(IConfiguration configuration, string key, long fallback, long min, long max, List<string> problems)
    {
        var raw = Blank(configuration[key]);
        if (raw is null)
        {
            return fallback;
        }

        if (!long.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value < min || value > max)
        {
            problems.Add($"{key} must be an integer between {min} and {max}.");
            return fallback;
        }

        return value;
    }

    private static bool TryParseNetwork(string raw, out IPNetwork? network)
    {
        if (IPNetwork.TryParse(raw, out var parsed))
        {
            network = parsed;
            return true;
        }

        if (IPAddress.TryParse(raw, out var address))
        {
            network = new IPNetwork(address, address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 32 : 128);
            return true;
        }

        network = null;
        return false;
    }

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
