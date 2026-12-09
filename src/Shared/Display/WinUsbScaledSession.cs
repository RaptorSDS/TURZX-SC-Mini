using System.IO;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Security.Cryptography;
using TURZX.WinUsbDisplay;

namespace TURZX.WinUsbDisplay.Studio.NativeTheme;

/// <summary>
/// Shows a 3.5-inch theme frame (320 x 480 or 480 x 320) on a larger Turzx USB display (Win207 / WinUSB,
/// e.g. 4.6" 960 x 320 or 5.2" 1280 x 720): the frame is turned to the panel's native orientation if needed,
/// scaled up to fit (black bars, aspect kept) and sent as one JPEG. Port names are "usb:0050" (product ID),
/// "usb:0050:2" for a second display of the same model.
/// </summary>
internal sealed class WinUsbScaledSession : INativeThemeDisplaySession
{
    internal const string Prefix = "usb:";
    private const int JpegQuality = 90;

    private readonly DisplaySession session;
    private readonly DisplayModel model;
    private bool invert;
    private bool first = true;

    /// <summary>True for a port name of this kind ("usb:…").</summary>
    internal static bool IsUsbPort(string? port) => port?.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>The connected Turzx USB displays as port name and menu label, e.g. ("usb:0050", "USB 5.2 inch (1280x720)").</summary>
    internal static IReadOnlyList<(string Port, string Label)> List()
    {
        try
        {
            var result = new List<(string, string)>();
            foreach (IGrouping<ushort, DisplayDevice> group in DisplayDevice.Discover(DisplayDevice.WinUsbDeviceInterface)
                .GroupBy(d => d.Model.ProductId))
            {
                int index = 0;
                foreach (DisplayDevice device in group)
                {
                    index++;
                    string port = $"{Prefix}{device.Model.ProductId:x4}" + (index > 1 ? $":{index}" : "");
                    string size = $"{Math.Max(device.Model.Width, device.Model.Height)}x{Math.Min(device.Model.Width, device.Model.Height)}";
                    result.Add((port, $"USB {device.Model.Name} ({size})" + (index > 1 ? $" #{index}" : "")));
                }
            }
            return result;
        }
        catch (Exception error) when (error is Win32Exception or IOException or PlatformNotSupportedException)
        {
            return [];
        }
    }

    /// <summary>Menu text for a saved port name, also when the display is not plugged in.</summary>
    internal static string Label(string port)
    {
        if (List().FirstOrDefault(d => d.Port.Equals(port, StringComparison.OrdinalIgnoreCase)) is { Label: { } label })
            return label;
        return TryParse(port, out ushort productId, out _) && DisplayModel.Known.FirstOrDefault(m => m.ProductId == productId) is { } model
            ? $"USB {model.Name}"
            : port;
    }

    internal WinUsbScaledSession(string port)
    {
        if (!TryParse(port, out ushort productId, out int index))
            throw new ArgumentException($"Unbekannter USB-Anschluss: {port}");
        DisplayDevice? device = DisplayDevice.Discover(DisplayDevice.WinUsbDeviceInterface)
            .Where(d => d.Model.ProductId == productId).Skip(index - 1).FirstOrDefault();
        if (device is null)
        {
            string name = DisplayModel.Known.FirstOrDefault(m => m.ProductId == productId)?.Name ?? $"PID {productId:x4}";
            throw new IOException($"USB-Display {name} nicht gefunden (angesteckt? WinUSB-Treiber installiert?)");
        }
        model = device.Model;
        byte[] key = DisplaySettings.ReadCommandKey();
        try { session = device.Open(key); }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    private static bool TryParse(string port, out ushort productId, out int index)
    {
        productId = 0;
        index = 1;
        if (!IsUsbPort(port))
            return false;
        string[] parts = port[Prefix.Length..].Split(':');
        return ushort.TryParse(parts[0], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out productId)
            && (parts.Length == 1 || (int.TryParse(parts[1], out index) && index >= 1));
    }

    /// <summary>Whole JPEG frames only: callers send the full frame instead of changed tiles.</summary>
    public bool SendsWholeFrames => true;

    /// <summary>Same start as the Studio's playback: stop what runs, native orientation, no clock layer, backlight.</summary>
    public void Start(bool landscape, bool invert, int width, int height, byte brightness)
    {
        this.invert = invert;
        session.StopPlayback();
        session.SetRotation(0);   // frames are turned on the host, so firmware and raster always agree
        Thread.Sleep(50);
        if (model.ProductId == 0x0046)
            session.SynchronizeClock();
        session.ShowDefaultClock(false);
        SetBrightness(brightness);
    }

    /// <summary>0-255 like the serial displays; the USB firmware takes percent.</summary>
    public void SetBrightness(byte brightness) => session.SetBrightness((byte)(brightness * 100 / 255));

    public void SendFrame(Bitmap bitmap)
    {
        byte[] jpeg = Compose(bitmap, model.Width, model.Height, invert);
        if (first)
        {
            session.ShowImage(jpeg);   // answers each step, so a wrong device fails here and not silently
            first = false;
        }
        else
            session.ShowJpegFrame(jpeg);
    }

    public void SendRegion(Bitmap bitmap, Rectangle region) => SendFrame(bitmap);

    /// <summary>Turns the frame to the panel's orientation, scales it up to fit and encodes it as JPEG.</summary>
    internal static byte[] Compose(Bitmap frame, int width, int height, bool invert)
    {
        using var source = new Bitmap(frame);
        if (width >= height != frame.Width >= frame.Height)
            source.RotateFlip(RotateFlipType.Rotate90FlipNone);
        if (invert)
            source.RotateFlip(RotateFlipType.Rotate180FlipNone);

        double scale = Math.Min((double)width / source.Width, (double)height / source.Height);
        int w = (int)Math.Round(source.Width * scale), h = (int)Math.Round(source.Height * scale);
        using var canvas = new Bitmap(width, height, PixelFormat.Format24bppRgb);
        canvas.SetResolution(96, 96);
        using (Graphics g = Graphics.FromImage(canvas))
        {
            g.Clear(Color.Black);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.CompositingQuality = CompositingQuality.HighQuality;
            using var attributes = new ImageAttributes();
            attributes.SetWrapMode(WrapMode.TileFlipXY);   // no grey seam at the edges when scaling up
            g.DrawImage(source, new Rectangle((width - w) / 2, (height - h) / 2, w, h),
                0, 0, source.Width, source.Height, GraphicsUnit.Pixel, attributes);
        }

        ImageCodecInfo codec = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
        for (long quality = JpegQuality; ; quality -= 15)
        {
            using var parameters = new EncoderParameters(1);
            parameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
            using var stream = new MemoryStream();
            canvas.Save(stream, codec, parameters);
            if (stream.Length <= DisplaySession.MaxEncodedFrameBytes || quality <= 30)
                return stream.ToArray();
        }
    }

    public void Dispose() => session.Dispose();
}
