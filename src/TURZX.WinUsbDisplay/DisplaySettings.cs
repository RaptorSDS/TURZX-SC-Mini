namespace TURZX.WinUsbDisplay;

/// <summary>Device communication settings.</summary>
public static class DisplaySettings
{
    /// <summary>Built-in eight-byte firmware command key.</summary>
    private static readonly byte[] BuiltInCommandKey = Convert.FromHexString("736c763374757a78");

    /// <summary>WinUSB device interface GUID used by this process.</summary>
    private static Guid interfaceGuid = DisplayDevice.WinUsbDeviceInterface;

    /// <summary>Gets or sets the WinUSB device interface GUID; defaults to the standard WinUSB interface.</summary>
    public static Guid InterfaceGuid
    {
        get => interfaceGuid;
        set => interfaceGuid = value;
    }

    /// <summary>Gets the built-in firmware command key.</summary>
    public static byte[] ReadCommandKey() => (byte[])BuiltInCommandKey.Clone();
}
