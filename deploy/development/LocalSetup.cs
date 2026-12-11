#:property PublishAot=false

using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

// Both shell entry points run here from the checkout root so global.json selects the same SDK.
try
{
    return PrepareDevelopment();
}
catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException
                              or System.ComponentModel.Win32Exception or CryptographicException)
{
    Console.Error.WriteLine($"Setup failed. {error.Message}");
    return 1;
}

/// <summary>Share generated values across Compose projects and import the IDE settings only when complete.</summary>
static int PrepareDevelopment()
{
    var infrastructure = new EnvFile("deploy/infrastructure/.env");
    var app = new EnvFile("deploy/app/.env");
    var development = new EnvFile("deploy/development/.env");
    var telemetry = new EnvFile("deploy/telemetry/.env");

    foreach (var key in new[] { "POSTGRES_PASSWORD", "REDIS_PASSWORD" })
    {
        var password = infrastructure[key] ?? app[key] ?? NewSecret();
        infrastructure.Fill(key, password);
        app.Fill(key, password);
        if (app[key] != password)
            throw new InvalidOperationException($"Reconcile {key} in deploy/infrastructure/.env and deploy/app/.env.");
    }

    var pilot = Path.GetFullPath(telemetry["TELEMETRY_SECRETS_DIR"] ?? ".telemetry/pilot").Replace('\\', '/');
    if (!File.Exists($"{pilot}/compose.env"))
    {
        if (telemetry["TELEMETRY_SECRETS_DIR"] != null || telemetry["OBJECT_STORAGE_SECRET_KEY"] != null ||
            app["TELEMETRY_INGEST_TOKEN"] != null ||
            Directory.Exists(pilot) && Directory.EnumerateFileSystemEntries(pilot).Any())
            throw new InvalidOperationException("Restore the existing .telemetry/pilot files before running setup.");
        CreatePilot(pilot);
    }

    foreach (var name in new[] { "automate.env", "htpasswd", "tls.crt", "tls.key" })
        if (!File.Exists($"{pilot}/{name}"))
            throw new InvalidOperationException($"Restore the missing {name} in the telemetry secrets directory.");

    var compose = new EnvFile($"{pilot}/compose.env");
    var gateway = new EnvFile($"{pilot}/automate.env");
    foreach (var key in new[] { "OBJECT_STORAGE_ACCESS_KEY", "OBJECT_STORAGE_SECRET_KEY", "TELEMETRY_INGEST_TOKEN" })
    {
        var value = compose.Required(key);
        telemetry.Fill(key, value);
        if (telemetry[key] != value)
            throw new InvalidOperationException($"Reconcile {key} in deploy/telemetry/.env and .telemetry/pilot/compose.env.");
    }
    telemetry.Fill("TELEMETRY_SECRETS_DIR", pilot);
    var token = compose.Required("TELEMETRY_INGEST_TOKEN");
    app.Fill("TELEMETRY_INGEST_TOKEN", token);
    if (token.Length < 32 || token != app["TELEMETRY_INGEST_TOKEN"] || token != gateway.Required("TelemetryStorage__GatewayToken"))
        throw new InvalidOperationException("Check the ingestion token in deploy/app/.env and .telemetry/pilot.");

    if (app["PROJECTS_ROOT"] == null)
        app.Fill("PROJECTS_ROOT", Directory.CreateDirectory(".automate/projects").FullName.Replace('\\', '/'));

    development.Fill("ConnectionStrings__DefaultConnection",
        $"Host=localhost;Port=5432;Database=automate;Username=automate;Password={infrastructure["POSTGRES_PASSWORD"]}");
    development.Fill("ConnectionStrings__Redis", $"localhost:6379,password={infrastructure["REDIS_PASSWORD"]}");

    var missing = new List<string>();
    foreach (var (provider, field, suffix) in new[]
             {
                 ("GitHub", "ClientId", "CLIENT_ID"), ("GitHub", "ClientSecret", "CLIENT_SECRET"),
                 ("Microsoft", "ClientId", "CLIENT_ID"), ("Microsoft", "ClientSecret", "CLIENT_SECRET"),
                 ("Microsoft", "TenantId", "TENANT_ID")
             })
    {
        var key = $"AUTH_{provider.ToUpperInvariant()}_{suffix}";
        var ideKey = $"Authentication__{provider}__{field}";
        var value = app[key] ?? development[ideKey] ?? (field == "TenantId" ? "organizations" : null);
        if (value == null)
            missing.Add(key);
        else
        {
            app.Fill(key, value);
            development.Fill(ideKey, value);
        }
    }

    infrastructure.Save();
    telemetry.Save();
    app.Save();
    development.Save();
    if (missing.Count > 0)
    {
        Console.Error.WriteLine($"Fill {string.Join(", ", missing)} in deploy/app/.env and run setup again.");
        return 2;
    }

    var settings = development.Settings();
    foreach (var (key, value) in gateway.Settings())
        if (key.StartsWith("TelemetryStorage:", StringComparison.OrdinalIgnoreCase))
            settings[key] = value;
    settings["TelemetryStorage:CaCertificatePath"] = $"{pilot}/tls.crt";
    gateway.Required("TelemetryStorage__GatewayUrl");
    gateway.Required("TelemetryStorage__Authorization");
    Run("dotnet", "user-secrets set --project Web/Web.csproj", JsonSerializer.Serialize(settings));
    Console.WriteLine("Local configuration ready. Run ./deploy/manage.ps1 start -Ide or bash deploy/manage.sh start --ide.");
    return 0;
}

/// <summary>Generate independent credentials suitable for connection strings and Compose interpolation.</summary>
static string NewSecret() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

/// <summary>Send credentials only on stdin. Keep subprocess output out of the setup log.</summary>
static string Run(string executable, string arguments, string input)
{
    using var process = Process.Start(new ProcessStartInfo(executable, arguments)
    {
        UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
        StandardInputEncoding = new UTF8Encoding(false)
    }) ?? throw new InvalidOperationException($"Could not start {executable}.");
    process.StandardInput.Write(input + "\n");
    process.StandardInput.Close();
    var result = process.StandardOutput.ReadToEnd().Trim();
    process.WaitForExit();
    if (process.ExitCode != 0)
        throw new InvalidOperationException($"{executable} {arguments} failed (exit code {process.ExitCode}).");
    return result;
}

/// <summary>Create the private TLS gateway and object-store credentials once, before any Compose project starts.</summary>
static void CreatePilot(string directory)
{
    var password = NewSecret();
    var hash = Run("docker", "run --rm -i httpd:2.4-alpine htpasswd -niB automate", password);
    if (!hash.StartsWith("automate:$2", StringComparison.Ordinal))
        throw new InvalidOperationException("Docker could not generate gateway credentials.");

    using var rsa = RSA.Create(3072);
    var request = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
    var san = new SubjectAlternativeNameBuilder();
    san.AddDnsName("localhost");
    san.AddIpAddress(System.Net.IPAddress.Loopback);
    request.CertificateExtensions.Add(san.Build());
    using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(90));

    if (OperatingSystem.IsWindows())
    {
        var folder = Directory.CreateDirectory(directory);
        var acl = new DirectorySecurity();
        using var identity = WindowsIdentity.GetCurrent();
        acl.SetAccessRuleProtection(true, false);
        acl.AddAccessRule(new FileSystemAccessRule(identity.User!, FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        folder.SetAccessControl(acl);
    }
    else
    {
        Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    var token = NewSecret();
    var authorization = Convert.ToBase64String(Encoding.UTF8.GetBytes($"automate:{password}"));
    File.WriteAllText($"{directory}/htpasswd", hash + "\n");
    File.WriteAllText($"{directory}/tls.crt", certificate.ExportCertificatePem());
    File.WriteAllText($"{directory}/tls.key", rsa.ExportPkcs8PrivateKeyPem());
    File.WriteAllLines($"{directory}/automate.env",
    [
        "TelemetryStorage__Backend=LokiMimir",
        "TelemetryStorage__DeliveryMode=DiskGateway",
        "TelemetryStorage__GatewayUrl=http://localhost:9450",
        "TelemetryStorage__AllowInsecureDevelopment=true",
        $"TelemetryStorage__GatewayToken={token}",
        "TelemetryStorage__LokiUrl=https://localhost:9443/loki",
        "TelemetryStorage__MetricsWriteUrl=https://localhost:9443/mimir/otlp/v1/metrics",
        "TelemetryStorage__MetricsQueryUrl=https://localhost:9443/mimir/prometheus",
        $"TelemetryStorage__CaCertificatePath={directory}/tls.crt",
        $"TelemetryStorage__Authorization=Basic {authorization}"
    ]);
    File.WriteAllLines($"{directory}/compose.env",
    [
        "OBJECT_STORAGE_ACCESS_KEY=automate-pilot", $"OBJECT_STORAGE_SECRET_KEY={NewSecret()}",
        $"TELEMETRY_SECRETS_DIR={directory}", $"TELEMETRY_INGEST_TOKEN={token}"
    ]);
    if (!OperatingSystem.IsWindows())
    {
        const UnixFileMode ownerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        foreach (var file in new[] { "tls.key", "automate.env", "compose.env" })
            File.SetUnixFileMode($"{directory}/{file}", ownerOnly);
        // The non-root Nginx worker reads this individual mount. Its host parent remains private (0700).
        File.SetUnixFileMode($"{directory}/htpasswd", ownerOnly | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
    }
}

/// <summary>Read the repository's single-line KEY=value format without executing shell expressions.</summary>
sealed class EnvFile
{
    private readonly string path;
    private readonly List<string> lines;
    private readonly Dictionary<string, int> indices = new(StringComparer.OrdinalIgnoreCase);
    private bool changed;

    /// <summary>Use the module template only for a new file. Retain local comments and additional settings.</summary>
    public EnvFile(string path)
    {
        this.path = path;
        changed = !File.Exists(path);
        lines = File.ReadAllLines(changed ? path + ".example" : path).ToList();
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var separator = line.IndexOf('=');
            if (separator <= 0 || !indices.TryAdd(line[..separator].Trim(), i))
                throw new InvalidOperationException($"Invalid or duplicate entry in {path} at line {i + 1}.");
        }
    }

    /// <summary>Strip optional enclosing quotes and recognize the templates' password placeholders.</summary>
    public string? this[string key]
    {
        get
        {
            if (!indices.TryGetValue(key, out var index)) return null;
            var value = lines[index].Split('=', 2)[1].Trim();
            if (value.Length >= 2 && value[0] is '\'' or '"' && value[^1] == value[0])
                value = value[0] == '\'' ? value[1..^1].Replace("\\'", "'") : value[1..^1];
            if (string.IsNullOrWhiteSpace(value) || value.StartsWith("replace-with-", StringComparison.Ordinal) ||
                value.EndsWith("=replace-with-postgres-password", StringComparison.Ordinal) ||
                value.EndsWith("=replace-with-redis-password", StringComparison.Ordinal))
                return null;
            return value;
        }
    }

    /// <summary>Report missing keys without including the credential in the message.</summary>
    public string Required(string key) => this[key] ?? throw new InvalidOperationException($"Missing {key} in {path}.");

    /// <summary>Only fill missing values. Quote generated Compose values to prevent variable expansion.</summary>
    public void Fill(string key, string value)
    {
        if (this[key] != null) return;
        if (!indices.TryGetValue(key, out var index))
        {
            index = lines.Count;
            indices.Add(key, index);
            lines.Add("");
        }
        lines[index] = key + "=" + (path.StartsWith("deploy/development/", StringComparison.Ordinal)
            ? value : "'" + value.Replace("'", "\\'") + "'");
        changed = true;
    }

    /// <summary>Convert .NET environment keys to configuration paths, including developer-specific additions.</summary>
    public Dictionary<string, string> Settings() => indices.Keys
        .Where(key => this[key] != null)
        .ToDictionary(key => key.Replace("__", ":"), Required, StringComparer.OrdinalIgnoreCase);

    /// <summary>Do not rewrite a configured file during a subsequent setup run.</summary>
    public void Save()
    {
        if (!changed) return;
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using var writer = new StreamWriter(path, options);
        foreach (var line in lines) writer.WriteLine(line);
    }
}
