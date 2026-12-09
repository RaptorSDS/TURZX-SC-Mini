using System.Drawing;

namespace TURZX.WinUsbDisplay.Studio.NativeTheme;

/// <summary>Serial protocol spoken by a 3.5-inch theme display.</summary>
internal enum NativeThemeProtocol
{
    /// <summary>Turzx / Turing 3.5" (serial USB35INCHIPS…), the original protocol of this project.</summary>
    Turzx,
    /// <summary>XuanFang 3.5" (hardware revision B / flagship). Beta: not yet tested on real hardware.</summary>
    XuanFang
}

/// <summary>A serial session that can show rendered theme frames on a 3.5-inch display.</summary>
internal interface INativeThemeDisplaySession : IDisposable
{
    /// <summary>Runs the protocol's start sequence: handshake, orientation and backlight.</summary>
    void Start(bool landscape, bool invert, int width, int height, byte brightness);

    /// <summary>Sets the backlight, 0 (darkest) to 255 (brightest).</summary>
    void SetBrightness(byte brightness);

    /// <summary>Sends the whole frame.</summary>
    void SendFrame(Bitmap bitmap);

    /// <summary>Sends only one rectangle of the frame.</summary>
    void SendRegion(Bitmap bitmap, Rectangle region);

    /// <summary>True when the display takes only whole frames (USB displays): send the full frame instead of the changed tiles.</summary>
    bool SendsWholeFrames => false;
}

/// <summary>Opens the session that matches a protocol.</summary>
internal static class NativeThemeDisplaySession
{
    /// <summary>Parses "turzx" or "xuanfang" (case-insensitive); anything else falls back to Turzx.</summary>
    internal static NativeThemeProtocol ParseProtocol(string? value) =>
        string.Equals(value?.Trim(), "xuanfang", StringComparison.OrdinalIgnoreCase)
            ? NativeThemeProtocol.XuanFang
            : NativeThemeProtocol.Turzx;

    /// <summary>
    /// Opens the COM port with the session class of the given protocol; a "usb:…" port is a larger Turzx USB display
    /// (4.6", 5.2", …), which gets the frame scaled up whatever the protocol says.
    /// </summary>
    internal static INativeThemeDisplaySession Open(NativeThemeProtocol protocol, string portName) =>
        WinUsbScaledSession.IsUsbPort(portName) ? new WinUsbScaledSession(portName) : protocol switch
        {
            NativeThemeProtocol.XuanFang => new XuanFangSerialSession(portName),
            _ => new NativeThemeSerialSession(portName)
        };
}
