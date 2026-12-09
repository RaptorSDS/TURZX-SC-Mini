using System.Text.RegularExpressions;
using Grpc.Core;
using Grpc.Net.Client;
using TURZX.StarCitizen.Bridge.Telemetry;

namespace TURZX.StarCitizen.Bridge;

// Shared with TURZX.StarCitizen.Mini (linked there): the gRPC reader, its live state and the telemetry setup.

/// <summary>Reads the game's telemetry stream into a <see cref="LiveState"/>, reconnecting while the game is closed.</summary>
internal static class TelemetryReader
{
    public static async Task RunAsync(string target, string? gameLog, LiveState live, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            string address = Setup.AddressFromGameLog(gameLog) ?? target;
            try
            {
                using GrpcChannel channel = GrpcChannel.ForAddress(address);
                // The call itself is lazy: only report "connected" once the game's server actually answers.
                using (var connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    connectTimeout.CancelAfter(TimeSpan.FromSeconds(3));
                    await channel.ConnectAsync(connectTimeout.Token);
                }
                var client = new GameTelemetryService.GameTelemetryServiceClient(channel);
                using AsyncServerStreamingCall<TelemetryStreamResponse> call =
                    client.TelemetryStream(new TelemetryStreamRequest(), cancellationToken: ct);
                live.Connected(true);
                await foreach (TelemetryStreamResponse frame in call.ResponseStream.ReadAllAsync(ct))
                    live.Update(frame);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (RpcException e) when (e.StatusCode == StatusCode.Cancelled && ct.IsCancellationRequested) { break; }
            catch (Exception)
            {
                // Game not running, still loading, or closed: try again shortly.
            }
            live.Connected(false);
            try { await Task.Delay(3000, ct); } catch (OperationCanceledException) { break; }
        }
    }
}

/// <summary>The newest frame from the stream, shared between the reader and the writer loop.</summary>
internal sealed class LiveState
{
    private static readonly TimeSpan FrameTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan EventShown = TimeSpan.FromSeconds(10);

    private readonly Lock gate = new();
    private bool connected;
    private TelemetryStreamResponse? frame;
    private DateTime frameTime, eventTime;
    private string? lastEvent;

    public void Connected(bool value) { lock (gate) { connected = value; if (!value) frame = null; } }

    public void Update(TelemetryStreamResponse f)
    {
        lock (gate)
        {
            frame = f;
            frameTime = DateTime.UtcNow;
            if (f.Events is { Events.Count: > 0 } events)
            {
                lastEvent = TelemetryValues.EventName(events.Events[^1].Type);
                eventTime = frameTime;
            }
        }
    }

    /// <summary>state: "offline" (no connection), "menu" (connected, no frames yet: frames start after spawning), "ship" or "foot".</summary>
    public (TelemetryStreamResponse? Frame, string State, string? LastEvent) Snapshot()
    {
        lock (gate)
        {
            DateTime now = DateTime.UtcNow;
            string? ev = lastEvent is not null && now - eventTime < EventShown ? lastEvent : null;
            if (!connected) return (null, "offline", null);
            if (frame is null || now - frameTime > FrameTimeout) return (null, "menu", ev);
            return (frame, frame.Vehicle?.State is null ? "foot" : "ship", ev);
        }
    }
}

internal static partial class Setup
{
    [GeneratedRegex(@"Local services server is running on\s+(\S+)")]
    private static partial Regex ServerLine();

    /// <summary>The address of the game's gRPC server from the newest line in Game.log, or null.</summary>
    public static string? AddressFromGameLog(string? gameLog)
    {
        if (string.IsNullOrEmpty(gameLog) || !File.Exists(gameLog)) return null;
        try
        {
            using var stream = new FileStream(gameLog, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            Match? last = null;
            while (reader.ReadLine() is { } line)
                if (ServerLine().Match(line) is { Success: true } m) last = m;
            if (last is null) return null;
            string address = last.Groups[1].Value.Trim('"', '\'', '.', ',');
            address = address.Replace("0.0.0.0", "127.0.0.1").Replace("[::]", "127.0.0.1");
            return address.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? address : "http://" + address;
        }
        catch (IOException) { return null; }
    }

    /// <summary>Turns the telemetry on: user variable GRPC_CLIENT_SERVER_ENABLED (4.10 LIVE) and user.cfg (5.0).</summary>
    public static int Enable(string channelFolder)
    {
        if (!Directory.Exists(channelFolder))
        {
            Console.Error.WriteLine($"Folder not found: {channelFolder} (e.g. C:\\Program Files\\Roberts Space Industries\\StarCitizen\\LIVE)");
            return 1;
        }
        Environment.SetEnvironmentVariable("GRPC_CLIENT_SERVER_ENABLED", "true", EnvironmentVariableTarget.User);
        Console.WriteLine("Set user variable GRPC_CLIENT_SERVER_ENABLED=true.");

        string cfg = Path.Combine(channelFolder, "user.cfg");
        string current = File.Exists(cfg) ? File.ReadAllText(cfg) : "";
        if (current.Contains("server.game.telemetry.enabled", StringComparison.OrdinalIgnoreCase))
            Console.WriteLine($"{cfg} already sets server.game.telemetry.enabled - left as it is.");
        else
        {
            if (File.Exists(cfg)) File.Copy(cfg, $"{cfg}.bak-{DateTime.Now:yyyyMMdd-HHmmss}");
            string prefix = current.Length > 0 && !current.EndsWith('\n') ? Environment.NewLine : "";
            File.AppendAllText(cfg, prefix + "server.game.telemetry.enabled = 1" + Environment.NewLine);
            Console.WriteLine($"Added server.game.telemetry.enabled = 1 to {cfg}.");
        }
        Console.WriteLine("Quit the RSI Launcher completely (tray icon too), start it again and launch the game.");
        return 0;
    }
}
