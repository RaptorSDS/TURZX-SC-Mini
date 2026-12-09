using System.IO.Ports;
using System.Text.Json;
using TURZX.NativeTheme.Runner;
using TURZX.WinUsbDisplay.Studio.NativeTheme;

namespace TURZX.StarCitizen.Mini;

/// <summary>%APPDATA%\TURZX.SC.Mini\settings.json: game address and the two displays.</summary>
internal sealed class MiniSettings
{
    /// <summary>The game's local gRPC server.</summary>
    public string Target { get; set; } = "http://127.0.0.1:2942";
    /// <summary>Optional Game.log; when set, the server address is read from it on every connect.</summary>
    public string? GameLog { get; set; }
    public List<DisplaySlot> Displays { get; set; } = [];
    /// <summary>Stars drifting round the ring after 15 minutes offline or in the menu (screen saver).</summary>
    public bool Stars { get; set; } = true;

    internal static string Folder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TURZX.SC.Mini");

    private static string File_ => Path.Combine(Folder, "settings.json");

    internal static MiniSettings Load()
    {
        MiniSettings? loaded = null;
        try
        {
            if (File.Exists(File_))
                loaded = JsonSerializer.Deserialize<MiniSettings>(File.ReadAllText(File_));
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
        bool fresh = loaded is null;
        loaded ??= new MiniSettings();
        while (loaded.Displays.Count < 2)
            loaded.Displays.Add(new DisplaySlot());
        if (fresh)
            loaded.AssignDetectedPorts();
        return loaded;
    }

    /// <summary>First start: Turzx port to display 1, XuanFang port to display 2, when Windows tells them apart.</summary>
    private void AssignDetectedPorts()
    {
        foreach (string port in SerialPort.GetPortNames().Order())
        {
            switch (PortIdentity.Detect(port))
            {
                case NativeThemeProtocol.Turzx when Displays[0].Port.Length == 0: Displays[0].Port = port; break;
                case NativeThemeProtocol.XuanFang when Displays[1].Port.Length == 0: Displays[1].Port = port; break;
            }
        }
    }

    internal void Save()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(File_, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

/// <summary>One display: COM port (empty = off), protocol, backlight and 180° turn.</summary>
internal sealed class DisplaySlot
{
    public string Port { get; set; } = "";
    /// <summary>"auto" (from the USB serial, Turzx if unknown), "turzx" or "xuanfang".</summary>
    public string Protocol { get; set; } = "auto";
    public int Brightness { get; set; } = 25;
    public bool Invert { get; set; }
    /// <summary>Turned 90°: 480 x 320, ship on the left half, pilot on the right half.</summary>
    public bool Landscape { get; set; }

    internal DisplaySlot Copy() => (DisplaySlot)MemberwiseClone();

    internal byte BrightnessByte => (byte)(Math.Clamp(Brightness, 0, 100) * 255 / 100);

    /// <summary>The protocol to speak and, for a fixed choice, why not to (other display on that port).</summary>
    internal (NativeThemeProtocol Protocol, string? Problem) Resolve()
    {
        NativeThemeProtocol? detected = PortIdentity.Detect(Port);
        if (Protocol.Equals("auto", StringComparison.OrdinalIgnoreCase))
            return (detected ?? NativeThemeProtocol.Turzx, null);
        NativeThemeProtocol wanted = NativeThemeDisplaySession.ParseProtocol(Protocol);
        return (wanted, PortIdentity.Mismatch(wanted, detected));
    }
}
