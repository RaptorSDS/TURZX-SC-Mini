using System.IO;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO.Ports;

namespace TURZX.WinUsbDisplay.Studio.NativeTheme;

/// <summary>
/// BETA: XuanFang 3.5" display (hardware revision B / flagship, board "Q002_V2.0").
/// Written from the public protocol description of turing-smart-screen-python (lcd_comm_rev_b);
/// not yet tested on real hardware.
/// Every command is a 10-byte frame: command, 8 data bytes, command again.
/// The panel is 320x480 portrait; portrait/landscape are done by the firmware,
/// the 180° variants are done here in software.
/// </summary>
internal sealed class XuanFangSerialSession : INativeThemeDisplaySession
{
    internal const byte Hello = 0xCA;
    internal const byte SetOrientationCommand = 0xCB;
    internal const byte DisplayBitmap = 0xCC;
    internal const byte SetLighting = 0xCD;
    internal const byte SetBrightnessCommand = 0xCE;

    /// <summary>Pause after each bitmap; the reference uses it to avoid corrupted images.</summary>
    private const int BitmapCooldownMs = 50;

    private readonly SerialPort port;
    private readonly object writeGate = new();
    private bool invert;
    private int width = 320;
    private int height = 480;

    /// <summary>Sub-revision reported by HELLO; decides brightness range and backplate LEDs.</summary>
    internal XuanFangSubRevision SubRevision { get; private set; } = XuanFangSubRevision.Unknown;

    internal XuanFangSerialSession(string portName)
    {
        port = new SerialPort(portName, 115200, Parity.None, 8, StopBits.One)
        {
            Handshake = Handshake.RequestToSend,
            // pyserial (the reference) raises DTR on open; .NET does not unless asked. Many CDC firmwares
            // ignore the host until DTR is set.
            DtrEnable = true,
            ReadTimeout = 1000,
            WriteTimeout = 60000
        };
        port.Open();
    }

    public void Start(bool landscape, bool invert, int width, int height, byte brightness)
    {
        this.invert = invert;
        this.width = width;
        this.height = height;
        Thread.Sleep(100);
        SubRevision = SendHello();
        SetOrientation(landscape);
        SetBrightness(brightness);
    }

    /// <summary>Sends HELLO and reads the 10-byte answer with the sub-revision.</summary>
    internal XuanFangSubRevision SendHello()
    {
        lock (writeGate)
        {
            port.DiscardInBuffer();
            byte[] hello = BuildCommand(Hello, "HELLO"u8.ToArray());
            port.Write(hello, 0, hello.Length);
            var response = new byte[10];
            int read = 0;
            try
            {
                while (read < response.Length)
                    read += port.Read(response, read, response.Length - read);
            }
            catch (TimeoutException)
            {
            }
            port.DiscardInBuffer();
            if (read == 0)
                throw new IOException("XuanFang display did not answer HELLO. Is this the right COM port and protocol?");
            return ParseHello(response.AsSpan(0, read));
        }
    }

    internal void SetOrientation(bool landscape) =>
        Send(BuildCommand(SetOrientationCommand, [(byte)(landscape ? 1 : 0)]));

    public void SetBrightness(byte brightness) =>
        Send(BuildCommand(SetBrightnessCommand, [BrightnessValue(brightness, SubRevision)]));

    /// <summary>Backplate RGB LEDs, only on the "flagship" variant.</summary>
    internal void SetBackplateColor(Color color)
    {
        if (IsFlagship(SubRevision))
            Send(BuildCommand(SetLighting, [color.R, color.G, color.B]));
    }

    public void SendFrame(Bitmap bitmap) => SendRegion(bitmap, new Rectangle(0, 0, bitmap.Width, bitmap.Height));

    public void SendRegion(Bitmap bitmap, Rectangle region)
    {
        if (region.Width <= 0 || region.Height <= 0)
            return;
        Rectangle target = MapRegion(region, width, height, invert);
        byte[] header = BuildCommand(DisplayBitmap,
        [
            (byte)(target.X >> 8), (byte)target.X,
            (byte)(target.Y >> 8), (byte)target.Y,
            (byte)((target.Right - 1) >> 8), (byte)(target.Right - 1),
            (byte)((target.Bottom - 1) >> 8), (byte)(target.Bottom - 1)
        ]);
        byte[] pixels = ToRgb565BigEndian(bitmap, region, invert);
        int chunk = width * 8;
        lock (writeGate)
        {
            port.Write(header, 0, header.Length);
            for (int offset = 0; offset < pixels.Length; offset += chunk)
                port.Write(pixels, offset, Math.Min(chunk, pixels.Length - offset));
            Thread.Sleep(BitmapCooldownMs);
        }
    }

    private void Send(byte[] packet)
    {
        lock (writeGate)
            port.Write(packet, 0, packet.Length);
    }

    /// <summary>Frames a command: [cmd, 8 data bytes (zero padded), cmd].</summary>
    internal static byte[] BuildCommand(byte command, ReadOnlySpan<byte> payload)
    {
        if (payload.Length > 8)
            throw new ArgumentException("XuanFang commands carry at most 8 data bytes.", nameof(payload));
        var packet = new byte[10];
        packet[0] = command;
        payload.CopyTo(packet.AsSpan(1));
        packet[9] = command;
        return packet;
    }

    /// <summary>Reads the sub-revision from a HELLO answer: [0xCA, 'HELLO', 0x0A, rev, 0xCA].</summary>
    internal static XuanFangSubRevision ParseHello(ReadOnlySpan<byte> response)
    {
        if (response.Length < 8 || response[0] != Hello || !response.Slice(1, 5).SequenceEqual("HELLO"u8))
            return XuanFangSubRevision.Unknown;
        if (response[6] != 0x0A)
            return XuanFangSubRevision.Unknown;
        return response[7] switch
        {
            0x01 => XuanFangSubRevision.A01,
            0x02 => XuanFangSubRevision.A02,
            0x11 => XuanFangSubRevision.A11,
            0x12 => XuanFangSubRevision.A12,
            _ => XuanFangSubRevision.Unknown
        };
    }

    internal static bool IsFlagship(XuanFangSubRevision revision) =>
        revision is XuanFangSubRevision.A02 or XuanFangSubRevision.A12;

    /// <summary>
    /// A11/A12 take 0–255 directly. A01/A02 (and unknown) only know on/off,
    /// where 0 is full brightness and 1 is off.
    /// </summary>
    internal static byte BrightnessValue(byte brightness, XuanFangSubRevision revision) =>
        revision is XuanFangSubRevision.A11 or XuanFangSubRevision.A12
            ? brightness
            : (byte)(brightness == 0 ? 1 : 0);

    /// <summary>For the 180° variants the rectangle is mirrored to the opposite corner of the screen.</summary>
    internal static Rectangle MapRegion(Rectangle region, int width, int height, bool invert) =>
        invert
            ? new Rectangle(width - region.Right, height - region.Bottom, region.Width, region.Height)
            : region;

    /// <summary>RGB565, high byte first; with invert the pixels are emitted rotated by 180°.</summary>
    internal static byte[] ToRgb565BigEndian(Bitmap bitmap, Rectangle region, bool invert)
    {
        var result = new byte[checked(region.Width * region.Height * 2)];
        BitmapData data = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height), ImageLockMode.ReadOnly,
            PixelFormat.Format32bppArgb);
        try
        {
            var row = new byte[Math.Abs(data.Stride)];
            for (int y = 0; y < region.Height; y++)
            {
                System.Runtime.InteropServices.Marshal.Copy(data.Scan0 + (region.Y + y) * data.Stride, row, 0, row.Length);
                int outY = invert ? region.Height - 1 - y : y;
                for (int x = 0; x < region.Width; x++)
                {
                    int offset = (region.X + x) * 4;
                    ushort value = (ushort)(((row[offset + 2] >> 3) << 11) | ((row[offset + 1] >> 2) << 5) | (row[offset] >> 3));
                    int outX = invert ? region.Width - 1 - x : x;
                    int target = (outY * region.Width + outX) * 2;
                    result[target] = (byte)(value >> 8);
                    result[target + 1] = (byte)value;
                }
            }
            return result;
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }

    public void Dispose() => port.Dispose();
}

/// <summary>Hardware sub-revision reported in the HELLO answer.</summary>
internal enum XuanFangSubRevision
{
    Unknown,
    /// <summary>Revision B, brightness on/off only.</summary>
    A01,
    /// <summary>Flagship, brightness on/off only.</summary>
    A02,
    /// <summary>Revision B, brightness 0–255.</summary>
    A11,
    /// <summary>Flagship, brightness 0–255.</summary>
    A12
}
