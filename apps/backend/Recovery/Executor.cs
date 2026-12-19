using System.Diagnostics;
using System.Reflection;
using System.Runtime.Versioning;
using System.ServiceProcess;
using System.Text.Json;
using System.Text.Json.Serialization;

// Only the bundled, non-production worker participates in this protocol.
record Pulse([property: JsonRequired] string Instance, [property: JsonRequired] int ProcessId,
    [property: JsonRequired] DateTime At, [property: JsonRequired] bool Ready, [property: JsonRequired] bool Idle);

static class RecoveryHost
{
    public const string ServiceName = "EquipmentAIPlatform.TestWorker";
    public static async Task Run(string mode, Policy policy)
    {
        var worker = mode == "--test-worker";
        if (!policy.Enabled) throw new InvalidOperationException("Enable a recovery driver first.");
        if (policy.Driver == "windows" && !OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        Directory.CreateDirectory(policy.WorkerDir);
        using var single = new FileStream(Path.Combine(worker ? policy.WorkerDir : policy.Root, worker ? "worker.lock" : "executor.lock"),
            FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var host = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { ContentRootPath = AppContext.BaseDirectory });
        host.Services.AddSingleton(policy);
        host.Services.AddWindowsService(o => o.ServiceName = worker ? ServiceName : "EquipmentAIPlatform.Executor");
        if (worker) host.Services.AddHostedService<TestWorker>();
        else
        {
            host.Services.AddSingleton<Journal>();
            host.Services.AddHostedService<Executor>();
        }
        await host.Build().RunAsync();
    }
}

sealed class TestWorker(Policy policy, IHostApplicationLifetime lifetime) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        var instance = Guid.NewGuid().ToString("N");
        if (policy.Driver == "lab") _ = Task.Run(() => WaitForParent(lifetime, stop), stop);
        var path = Path.Combine(policy.WorkerDir, "worker.json");
        while (!stop.IsCancellationRequested)
        {
            // A local test marker names a specific instance, never the next one.
            bool ready = !File.Exists(Path.Combine(policy.WorkerDir, instance + ".fault"));
            bool idle = !File.Exists(Path.Combine(policy.WorkerDir, instance + ".busy"));
            var pulse = new Pulse(instance, Environment.ProcessId, DateTime.UtcNow, ready, idle);
            await File.WriteAllTextAsync(path + ".tmp", JsonSerializer.Serialize(pulse), stop);
            File.Move(path + ".tmp", path, true);
            await Task.Delay(500, stop);
        }
    }
    static async Task WaitForParent(IHostApplicationLifetime lifetime, CancellationToken stop)
    {
        // EOF also terminates this child if the lab executor dies.
        await Console.In.ReadLineAsync(stop);
        lifetime.StopApplication();
    }
}

sealed class Executor(Policy policy, Journal db, ILogger<Executor> log) : BackgroundService
{
    Process? child;

    [SupportedOSPlatform("windows")]
    static ServiceControllerStatus Status()
    {
        using var service = new ServiceController(RecoveryHost.ServiceName);
        return service.Status;
    }

    Observation Inspect() => Inspect(out _);
    Observation Inspect(out DateTime pulseAt)
    {
        pulseAt = default;
        try
        {
            var windows = policy.Driver == "windows";
            var running = false;
            if (windows)
            {
                if (!OperatingSystem.IsWindows()) return Observation.Unknown;
                var state = Status();
                if (state is not (ServiceControllerStatus.Stopped or ServiceControllerStatus.Running)) return Observation.Unknown;
                running = state == ServiceControllerStatus.Running;
            }
            else running = child is { HasExited: false };
            if (!running)
            {
                // A leftover child (or another lab instance) owns the worker lock.
                using var check = new FileStream(Path.Combine(policy.WorkerDir, "worker.lock"), FileMode.OpenOrCreate,
                    FileAccess.ReadWrite, FileShare.None);
                return new("stopped", "", true);
            }
            using var file = new FileStream(Path.Combine(policy.WorkerDir, "worker.json"), FileMode.Open,
                FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var p = JsonSerializer.Deserialize<Pulse>(file);
            if (p == null || p.At > DateTime.UtcNow || DateTime.UtcNow - p.At > TimeSpan.FromSeconds(3)
                || !Guid.TryParseExact(p.Instance, "N", out _) || (!windows && p.ProcessId != child!.Id)) return Observation.Unknown;
            pulseAt = p.At;
            return new(p.Ready ? "ready" : "not_ready", p.Instance, p.Idle);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException
            or JsonException or System.ComponentModel.Win32Exception)
        { return Observation.Unknown; }
    }

    async Task StartOrRestart(bool restart, CancellationToken stop)
    {
        if (policy.Driver == "windows" && OperatingSystem.IsWindows())
        {
            using var service = new ServiceController(RecoveryHost.ServiceName);
            if (restart)
            {
                foreach (var dependency in service.DependentServices)
                {
                    using (dependency)
                    {
                        if (dependency.Status != ServiceControllerStatus.Stopped)
                            throw new InvalidOperationException("Active dependent service");
                    }
                }
                service.Stop(stopDependentServices: false);
                service.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(20));
            }
            stop.ThrowIfCancellationRequested();
            service.Start();
            return;
        }
        if (policy.Driver != "lab") throw new InvalidOperationException();
        if (restart)
        {
            child!.StandardInput.Close();
            await child.WaitForExitAsync(stop).WaitAsync(TimeSpan.FromSeconds(15), stop);
        }
        stop.ThrowIfCancellationRequested();
        child?.Dispose();
        var path = Environment.ProcessPath!;
        var info = new ProcessStartInfo(path)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            WorkingDirectory = AppContext.BaseDirectory
        };
        if (Path.GetFileNameWithoutExtension(path).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            info.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
        info.ArgumentList.Add("--test-worker");
        info.Environment["Platform__DataDir"] = policy.Root;
        info.Environment["Platform__RecoveryDriver"] = "lab";
        child = Process.Start(info) ?? throw new InvalidOperationException("Worker start failed");
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        db.Recover();
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var before = Inspect();
                var request = db.Observe(before, true);
                if (request != null) await Execute(request, before, stop);
                await Task.Delay(1000, stop);
            }
        }
        finally
        {
            if (child is not null)
            {
                child.StandardInput.Close();
                child.Dispose();
            }
        }
    }

    async Task Execute(Ticket ticket, Observation before, CancellationToken stop)
    {
        var phase = "executing";
        try
        {
            if (Inspect() != before || !before.Allows(ticket.Action) || !db.StillAuthorized(ticket))
            {
                db.Transition(ticket.RequestId, phase, "invalidated", "FINAL_CHECK_FAILED");
                return;
            }
            var lastPulse = DateTime.UtcNow;
            try { await StartOrRestart(ticket.Action == "restart", stop); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                db.Transition(ticket.RequestId, phase, "failed", "COMMAND_FAILED");
                return;
            }
            db.Transition(ticket.RequestId, phase, "verifying");
            phase = "verifying";
            var watch = Stopwatch.StartNew();
            string? previous = null;
            bool definiteFailure = false;
            while (watch.Elapsed < TimeSpan.FromSeconds(90))
            {
                await Task.Delay(1000, stop);
                var after = Inspect(out var pulseAt);
                db.Observe(after, false);
                definiteFailure = after.State is "stopped" or "not_ready";
                if (after.State == "ready" && after.Instance != before.Instance && pulseAt > lastPulse)
                {
                    if (previous == after.Instance && watch.Elapsed <= TimeSpan.FromSeconds(90))
                    {
                        db.Transition(ticket.RequestId, phase, "succeeded", "READY_TWICE");
                        return;
                    }
                    previous = after.Instance;
                    lastPulse = pulseAt;
                }
                else previous = null;
            }
            db.Transition(ticket.RequestId, phase, definiteFailure ? "failed" : "indeterminate", "VERIFY_TIMEOUT");
        }
        catch (Exception ex)
        {
            log.LogWarning("Uncertain operation {Id} ({Error})", ticket.RequestId, ex.GetType().Name);
            db.Transition(ticket.RequestId, phase, "indeterminate", "EXECUTION_UNCERTAIN");
        }
    }
}
