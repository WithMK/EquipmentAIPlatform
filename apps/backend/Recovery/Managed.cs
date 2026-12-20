using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;

// Installation paths belong to the local administrator. No command line comes from HTTP.
sealed record Managed(string Id, string Python, string DirectoryPath, int Port, int RagPort, string Workspace, string WorkspaceId, string StateDb, string Context, string RagConfig = "config.yaml", string ContextModel = "")
{
    [System.Text.Json.Serialization.JsonIgnore] public string Fingerprint => ":" + Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(this)));

    public static IEnumerable<Managed> Read(IConfiguration section, Settings settings)
    {
        string PathSetting(string name, bool file = false)
        {
            var value = section[name];
            if (value == null || !Path.IsPathFullyQualified(value) || !(file ? File.Exists(value) : Directory.Exists(value)))
                throw new InvalidOperationException("Missing managed path: " + name);
            return Path.GetFullPath(value);
        }
        int PortFor(string id)
        {
            var uri = settings.Targets.Single(t => t.Id == id).Endpoint;
            if (uri.Scheme != "http" || uri.Host != "127.0.0.1" || uri.Port < 1024)
                throw new InvalidOperationException("Managed endpoints require local IPv4 HTTP.");
            return uri.Port;
        }
        var ragRoot = PathSetting("RagRoot");
        var ragConfig = section.GetValue("RagLocalConfig", false) ? "config.local.yaml" : "config.yaml";
        var hermesRoot = PathSetting("HermesRoot");
        if (!File.Exists(Path.Combine(ragRoot, "app", "api.py")) ||
            !File.Exists(Path.Combine(ragRoot, "config", ragConfig)) ||
            !File.Exists(Path.Combine(hermesRoot, "src", "hermes_equipment_poc", "web_cli.py")))
            throw new InvalidOperationException("Check managed source roots and RAG configuration.");
        var context = section["ContextOrigin"];
        if (!Uri.TryCreate(context, UriKind.Absolute, out var endpoint) || endpoint.Host != "127.0.0.1" || endpoint.Scheme != "http" || endpoint.AbsolutePath != "/" || endpoint.UserInfo != "" || endpoint.Query != "" || endpoint.Fragment != "") throw new InvalidOperationException("Invalid ContextOrigin");
        var rag = PortFor("rag");
        var workspaceId = section["WorkspaceId"] ?? "local";
        if (!System.Text.RegularExpressions.Regex.IsMatch(workspaceId, @"\A[A-Za-z0-9_][A-Za-z0-9_-]{0,79}\z"))
            throw new InvalidOperationException("Invalid workspace ID");
        var db = section["HermesStateDb"];
        if (db == null || !Path.IsPathFullyQualified(db) || !Directory.Exists(Path.GetDirectoryName(db)))
            throw new InvalidOperationException("Invalid Hermes state path");
        yield return new("rag", PathSetting("RagPython", true), ragRoot, rag, rag, "", "", "", "", ragConfig);
        yield return new("hermes", PathSetting("HermesPython", true), hermesRoot, PortFor("hermes"), rag,
            PathSetting("WorkspaceRoot"), workspaceId, db, context!, ContextModel: section["ContextModel"]?.Trim() ?? "");
    }

    public bool Available()
    {
        if (Id == "hermes" && File.Exists(StateDb + ".web.db.worker.lock")) return false;
        try
        {
            using var probe = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            if (OperatingSystem.IsWindows()) probe.ExclusiveAddressUse = true;
            else probe.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            probe.Bind(new IPEndPoint(IPAddress.Loopback, Port));
            return true;
        }
        catch (SocketException) { return false; }
    }

    public Process Start(string dir, string instance)
    {
        var info = new ProcessStartInfo(Python)
        {
            WorkingDirectory = DirectoryPath,
            UseShellExecute = false,
            RedirectStandardInput = true,
            CreateNoWindow = true
        };
        info.Environment["PLATFORM_RAG_CONFIG"] = RagConfig;
        if (Id == "rag")
        {
            info.Environment.Remove("AO_API_KEY");
            info.Environment.Remove("CONTEXT_MANAGER_API_KEY");
        }
        else info.Environment.Remove("EQUIPMENT_RAG_PORTAL_KEY");
        info.Environment["PLATFORM_CONTEXT_MODEL"] = ContextModel;
        info.Environment["PLATFORM_INSTANCE"] = instance;
        foreach (var value in new[]{"-I",Path.Combine(AppContext.BaseDirectory,"Recovery","host.py"),Id,
            Port.ToString(),dir,RagPort.ToString(),Workspace,WorkspaceId,StateDb,Context}) info.ArgumentList.Add(value);
        return Process.Start(info) ?? throw new InvalidOperationException("Managed start failed");
    }
}
