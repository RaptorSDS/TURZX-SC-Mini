using System.Drawing;
using System.Drawing.Imaging;
using System.IO.Ports;

namespace TURZX.WinUsbDisplay.Studio.NativeTheme;

/// <summary>Sends RGB565 pictures to the 3.5-inch native theme display over the CH340 serial port.</summary>
internal sealed class NativeThemeSerialSession : INativeThemeDisplaySession
{
    private readonly SerialPort port;
    private readonly object writeGate = new();

    /// <summary>Opens the given COM port.</summary>
    internal NativeThemeSerialSession(string portName)
    {
        port = new SerialPort(portName, 115200, Parity.None, 8, StopBits.One)
        {
            DtrEnable = true,
            RtsEnable = true,
            Handshake = Handshake.None,
            ReadTimeout = 1000,
            WriteTimeout = 60000
        };
        port.Open();
    }

    /// <summary>Original project order: connection probe -> wake -> mirror/orientation -> brightness.</summary>
    public void Start(bool landscape, bool invert, int width, int height, byte brightness)
    {
        Thread.Sleep(100);
        TestConnection();
        Thread.Sleep(100);
        Wake();
        Thread.Sleep(100);
        SetMirrorMode(0);
        SetRotation(((landscape ? 2 : 0) + (invert ? 1 : 0)) % 4, width, height);
        Thread.Sleep(500);
        SetBrightness(brightness);
    }

    void INativeThemeDisplaySession.SetBrightness(byte brightness) => SetBrightness(brightness);
    void INativeThemeDisplaySession.SendFrame(Bitmap bitmap) => SendFrame(bitmap);
    void INativeThemeDisplaySession.SendRegion(Bitmap bitmap, Rectangle region) => SendRegion(bitmap, region);

    /// <summary>Sends the connection probe command, which the original project sends before playback.</summary>
    internal void TestConnection() => SendRegister(255, 0, 0, 0, 0);

    /// <summary>Wakes the screen without changing the brightness.</summary>
    internal void Wake()
    {
        SendRegister(110, 0, 0, 0, 0);
        SendRegister(109, 0, 0, 0, 0);
    }

    /// <summary>Sets the mirror mode; 0 is normal display.</summary>
    internal void SetMirrorMode(int mode)
    {
        var data = new byte[16];
        data[6] = (byte)mode;
        SendRegister(122, 0, 0, 0, 0, data);
    }

    /// <summary>Sets the firmware rotation and tells it the output width and height.</summary>
    internal void SetRotation(int type, int width, int height)
    {
        if ((uint)type > 3)
            throw new ArgumentOutOfRangeException(nameof(type));
        var data = new byte[16];
        data[6] = (byte)(type + 100);
        data[7] = (byte)(width >> 8);
        data[8] = (byte)width;
        data[9] = (byte)(height >> 8);
        data[10] = (byte)height;
        SendRegister(121, 0, 0, 0, 0, data);
    }

    /// <summary>Sets the backlight brightness, 0–255.</summary>
    /// <summary>Sets the backlight brightness. Higher values of register 110 are darker, so the brightness scale is converted to an inverted register value.</summary>
    internal void SetBrightness(byte brightness) => SendRegister(110, BrightnessRegisterValue(brightness), 0, 0, 0);

    /// <summary>Converts a brightness scale from 0 (darkest) to 255 (brightest) into the darkness value of register 110.</summary>
    internal static byte BrightnessRegisterValue(byte brightness) => (byte)(255 - brightness);

    /// <summary>Sends a full RGB565 picture.</summary>
    internal void SendFrame(Bitmap bitmap) =>
        SendRegion(bitmap, new Rectangle(0, 0, bitmap.Width, bitmap.Height));

    /// <summary>Sends only the RGB565 pixels of the given rectangle, for live refresh.</summary>
    internal void SendRegion(Bitmap bitmap, Rectangle region)
    {
        if (region.Width <= 0 || region.Height <= 0)
            return;
        byte[] pixels = ToRgb565(bitmap, region);
        byte[] header = BuildRegisterPacket(197, region.X, region.Y, region.Right - 1, region.Bottom - 1, null);
        lock (writeGate)
        {
            port.Write(header, 0, header.Length);
            Thread.Sleep(10);
            port.Write(pixels, 0, pixels.Length);
            Thread.Sleep(10);
        }
    }

    private void SendRegister(int register, int x, int y, int endX, int endY, byte[]? payload = null)
    {
        byte[] packet = BuildRegisterPacket(register, x, y, endX, endY, payload);
        lock (writeGate)
            port.Write(packet, 0, packet.Length);
    }

    /// <summary>
    /// Like the original project, the register header and payload are joined into one write. The payload's first 6 bytes are a header placeholder and data starts at index 6;
    /// mirroring, for example, is a fixed 16-byte packet. Splitting it into 6+16 bytes makes the firmware read 6 extra bytes and misaligns the following brightness/picture.
    /// </summary>
    internal static byte[] BuildRegisterPacket(int register, int x, int y, int endX, int endY, byte[]? payload)
    {
        byte[] header = BuildRegisterHeader(register, x, y, endX, endY);
        if (payload is null || payload.Length <= header.Length)
            return header;

        var packet = new byte[payload.Length];
        Array.Copy(header, packet, header.Length);
        Array.Copy(payload, header.Length, packet, header.Length, payload.Length - header.Length);
        return packet;
    }

    /// <summary>Builds the register header in the original project's 10-bit coordinate format.</summary>
    internal static byte[] BuildRegisterHeader(int register, int x, int y, int endX, int endY)
    {
        var header = new byte[6];
        header[0] = (byte)(x >> 2);
        header[1] = (byte)(((x & 0x03) << 6) + (y >> 4));
        header[2] = (byte)(((y & 0x0f) << 4) + (endX >> 6));
        header[3] = (byte)(((endX & 0x3f) << 2) + (endY >> 8));
        header[4] = (byte)(endY & 0xff);
        header[5] = (byte)register;
        return header;
    }

    internal static byte[] ToRgb565(Bitmap bitmap) =>
        ToRgb565(bitmap, new Rectangle(0, 0, bitmap.Width, bitmap.Height));

    internal static byte[] ToRgb565(Bitmap bitmap, Rectangle region)
    {
        int width = bitmap.Width;
        int height = bitmap.Height;
        var result = new byte[checked(region.Width * region.Height * 2)];
        BitmapData data = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly,
            PixelFormat.Format32bppArgb);
        try
        {
            var row = new byte[Math.Abs(data.Stride)];
            int target = 0;
            for (int y = 0; y < region.Height; y++)
            {
                IntPtr source = data.Scan0 + (region.Y + y) * data.Stride;
                System.Runtime.InteropServices.Marshal.Copy(source, row, 0, row.Length);
                int offset = region.X * 4;
                for (int x = 0; x < region.Width; x++, offset += 4)
                {
                    byte blue = row[offset];
                    byte green = row[offset + 1];
                    byte red = row[offset + 2];
                    ushort value = (ushort)(((red >> 3) << 11) | ((green >> 2) << 5) | (blue >> 3));
                    result[target++] = (byte)(value & 0xff);
                    result[target++] = (byte)(value >> 8);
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
