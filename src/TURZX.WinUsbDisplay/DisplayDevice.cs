using System.Text.RegularExpressions;

namespace TURZX.WinUsbDisplay;

/// <summary>Describes a Win207 device model and its native pixel size.</summary>
/// <param name="Name">Model name shown in the device picker.</param>
/// <param name="ProductId">USB product ID used to match enumeration results.</param>
/// <param name="Width">Native pixel width.</param>
/// <param name="Height">Native pixel height.</param>
public sealed record DisplayModel(string Name, ushort ProductId, int Width, int Height)
{
    /// <summary>Gets the logical canvas size for the selected screen orientation.</summary>
    public DisplayModel ForRotation(int quarterTurns) =>
        (quarterTurns & 1) == 0 ? this : this with { Width = Height, Height = Width };

    /// <summary>USB vendor ID of the Win207 models this library supports.</summary>
    public const ushort VendorId = 0x1cbe;

    /// <summary>Gets the built-in list of supported models.</summary>
    public static IReadOnlyList<DisplayModel> Known { get; } = Array.AsReadOnly<DisplayModel>(
    [
        new("4.6 inch", 0x0046, 320, 960),
        new("8.8 inch", 0x0088, 480, 1920),
        new("9.2 inch", 0x0092, 464, 1920),
        new("9.2 inch A092", 0xa092, 464, 1920),
        new("2.1 inch", 0x0021, 480, 480),
        new("2.1 inch SLC", 0xb021, 480, 480),
        new("12.3 inch", 0x0123, 720, 1920),
        new("7 inch", 0x0070, 800, 1280),
        new("8 inch", 0x0080, 800, 1280),
        new("5.2 inch", 0x0050, 720, 1280),
        new("5 inch", 0x0055, 720, 1280),
        new("4 inch", 0x0040, 720, 720),
        new("4.5 inch", 0x0045, 1024, 768),
        new("6.2 inch", 0xa062, 368, 960),
        new("6.2 inch V2", 0xb062, 448, 1280),
        // The C062's vendor theme canvas is 448 × 1280, but it is extended to 480 × 1280 before sending.
        new("6.2 inch V3", 0xc062, 480, 1280),
        new("6.5 inch", 0xa065, 720, 1472),
        new("6.5 inch 1568", 0xb065, 720, 1568),
        new("6.8 inch", 0x0068, 1080, 2320),
        new("6.8 inch 2288", 0xa068, 1080, 2288),
        new("1.6 inch", 0x0005, 400, 400),
        new("1.8 inch", 0xa018, 400, 400),
        new("2.8 inch square", 0x0016, 400, 400),
        new("2.8 inch round", 0x0028, 480, 480),
        new("2.88 inch round", 0x0288, 480, 480),
        new("2.1 inch A021", 0xa021, 480, 480),
        new("3.4 inch round", 0x0034, 480, 480),
        new("3.4 inch SLC", 0xb034, 480, 480),
        new("3.5 inch", 0x0035, 640, 480),
        new("3.92 inch", 0x0392, 1080, 1240),
        new("10 inch", 0x0109, 1200, 1920),
        new("11.3 inch", 0x0113, 440, 1920),
        new("12.4 inch", 0x0124, 2560, 666),
        new("12.68 inch", 0x0126, 1920, 140),
        new("14.5 inch", 0x0145, 2560, 720)
    ]);
}

/// <summary>Identifies an enumerated WinUSB interface and its device model.</summary>
/// <param name="Path">WinUSB interface path used to open the device.</param>
/// <param name="Model">Model matching the interface's USB product ID.</param>
public sealed record DisplayDevice(string Path, DisplayModel Model)
{
    /// <summary>Enumerates matching Win207 devices by the given driver interface GUID.</summary>
    public static IReadOnlyList<DisplayDevice> Discover(Guid interfaceGuid)
    {
        var models = DisplayModel.Known.ToDictionary(model => model.ProductId);

        var devices = new List<DisplayDevice>();
        foreach (string path in WinUsbTransport.Enumerate(interfaceGuid))
        {
            var match = Regex.Match(path, @"#vid_1cbe&pid_([0-9a-f]{4})(?:&|#)", RegexOptions.IgnoreCase);
            if (match.Success && models.TryGetValue(Convert.ToUInt16(match.Groups[1].Value, 16), out var model))
                devices.Add(new DisplayDevice(path, model));
        }

        return devices.OrderBy(device => device.Path, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    /// <summary>Gets the default WinUSB interface class GUID used for enumeration.</summary>
    public static Guid WinUsbDeviceInterface { get; } = new("dee824ef-729b-4a0e-9c14-b7117d33a817");

    /// <summary>Opens a separate session with the firmware's eight-byte command key.</summary>
    public DisplaySession Open(ReadOnlySpan<byte> commandKey) => new(Path, commandKey, Model.ProductId);
}
