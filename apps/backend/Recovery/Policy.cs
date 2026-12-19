using System.Security.Cryptography;
using System.Text;

sealed class Policy(string root, string driver, string configVersion, Managed? managed = null)
{
    public Managed? Service => managed;
    public string Target => managed?.Id ?? "test-worker";
    public string Data => managed == null ? root : Path.Combine(root, Target);
    public const string Analyst = "analyst";
    public const string Assistant = "assistant";
    public const string Reader = "reader";
    public const string Operator = "operator", Approver = "approver", Viewer = "local-viewer";
    public string Root => root;
    public string WorkerDir => Path.Combine(Data, "worker");
    public string Driver => driver;
    public bool Enabled => managed != null || driver is "lab" or "windows";
    public string Version => $"{driver}:{configVersion}" + managed?.Fingerprint;
    readonly Dictionary<string, string> csrf = new() { [Analyst] = NewKey(), [Assistant] = NewKey(), [Reader] = NewKey(), [Operator] = NewKey(), [Approver] = NewKey() };
    public string? Csrf(string role) => csrf.GetValueOrDefault(role);
    public static string NewKey() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    string RolePath(string role) => Path.Combine(root, (managed == null || role is Reader or Assistant or Analyst ? "" : "managed-") + role + ".sha256");
    public void Issue(string role)
    {
        if (role is not (Operator or Approver or Reader or Assistant or Analyst)) throw new ArgumentException("Use analyst, assistant, reader, operator or approver");
        var token = NewKey();
        var path = RolePath(role);
        var temp = path + "." + Guid.NewGuid().ToString("N");
        File.WriteAllText(temp, Hash(token));
        File.Move(temp, path, true);
        Console.WriteLine(token);
    }

    // Re-read on each request and before execution. Rotation revokes pending grants.
    public (string Operator, string Approver)? Roles()
    {
        try
        {
            var a = File.ReadAllText(RolePath(Operator)).Trim().ToUpperInvariant();
            var b = File.ReadAllText(RolePath(Approver)).Trim().ToUpperInvariant();
            if (a.Length == 64 && b.Length == 64 && a.All(Uri.IsHexDigit) && b.All(Uri.IsHexDigit) && a != b)
                return (a, b);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return null;
    }

    public string? Identify(string header)
    {
        if (!header.StartsWith("Bearer ", StringComparison.Ordinal) || header.Length != 71) return null;
        var hash = Convert.FromHexString(Hash(header[7..]));
        foreach (var role in new[] { Reader, Assistant, Analyst })
        {
            try
            {
                var path = RolePath(role);
                if (File.Exists(path) && CryptographicOperations.FixedTimeEquals(hash, Convert.FromHexString(File.ReadAllText(path).Trim()))) return role;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException) { }
        }
        if (!Enabled || Roles() is not { } roles) return null;
        if (CryptographicOperations.FixedTimeEquals(hash, Convert.FromHexString(roles.Operator))) return Operator;
        if (CryptographicOperations.FixedTimeEquals(hash, Convert.FromHexString(roles.Approver))) return Approver;
        return null;
    }
}
