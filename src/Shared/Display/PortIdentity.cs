using Microsoft.Win32;
using TURZX.WinUsbDisplay.Studio.NativeTheme;

namespace TURZX.NativeTheme.Runner;

/// <summary>
/// Finds which display sits behind a COM port, from the USB serial number Windows stores in the registry.
/// Turzx reports "USB35INCHIPS…", XuanFang (rev. B) "2017-2-25" (per turing-smart-screen-python).
/// Used so a runner never sends the wrong protocol to a display.
/// </summary>
internal static class PortIdentity
{
    /// <summary>The protocol the device on this port speaks, or null when it cannot be told.</summary>
    internal static NativeThemeProtocol? Detect(string port) => FromSerial(SerialOf(port));

    internal static NativeThemeProtocol? FromSerial(string? serial)
    {
        if (string.IsNullOrEmpty(serial))
            return null;
        if (serial.Contains("USB35INCH", StringComparison.OrdinalIgnoreCase))
            return NativeThemeProtocol.Turzx;
        if (serial.Equals("2017-2-25", StringComparison.OrdinalIgnoreCase))
            return NativeThemeProtocol.XuanFang;
        return null;
    }

    /// <summary>Reason not to open the port with this protocol, or null when it is fine.</summary>
    internal static string? Mismatch(NativeThemeProtocol wanted, NativeThemeProtocol? detected) =>
        detected is { } found && found != wanted
            ? $"Am Port hängt ein {Name(found)}-Display, eingestellt ist {Name(wanted)}. Nichts gesendet."
            : null;

    internal static string Name(NativeThemeProtocol protocol) =>
        protocol == NativeThemeProtocol.XuanFang ? "XuanFang" : "Turzx";

    /// <summary>USB serial (instance key name) of the device whose PortName is the given port.</summary>
    private static string? SerialOf(string port)
    {
        try
        {
            using RegistryKey? usb = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\USB");
            if (usb is null)
                return null;
            foreach (string device in usb.GetSubKeyNames())
            {
                using RegistryKey? deviceKey = usb.OpenSubKey(device);
                if (deviceKey is null)
                    continue;
                foreach (string instance in deviceKey.GetSubKeyNames())
                {
                    using RegistryKey? parameters = deviceKey.OpenSubKey(instance + @"\Device Parameters");
                    if (parameters?.GetValue("PortName") is string name
                        && name.Equals(port, StringComparison.OrdinalIgnoreCase))
                        return instance;
                }
            }
        }
        catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
        }
        return null;
    }
}
