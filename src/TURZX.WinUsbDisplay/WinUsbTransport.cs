using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace TURZX.WinUsbDisplay;

// Manages the device handle and WinUSB endpoints; one exchange is a request write plus a reply read.
/// <summary>Enumerates and exclusively opens devices through WinUSB and performs synchronous request/reply exchanges.</summary>
internal sealed class WinUsbTransport : IDisposable
{
    /// <summary>USB OUT endpoint address of the device.</summary>
    private const byte Output = 0x01;
    /// <summary>USB IN endpoint address of the device.</summary>
    private const byte Input = 0x81;
    /// <summary>Cross-process exclusive handle held for the current interface.</summary>
    private readonly FileStream ownership;
    /// <summary>Windows file handle from opening the device interface.</summary>
    private readonly SafeFileHandle file;
    /// <summary>WinUSB interface initialized from the device file handle.</summary>
    private readonly InterfaceHandle usb;

    /// <summary>Enumerates the device paths of the given interface class GUID.</summary>
    internal static IReadOnlyList<string> Enumerate(Guid guid)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("WinUSB requires Windows.");

        using var set = SetupDiGetClassDevsW(ref guid, IntPtr.Zero, IntPtr.Zero, 0x12);
        if (set.IsInvalid)
            throw new Win32Exception();

        var paths = new List<string>();
        for (uint index = 0; ; index++)
        {
            var data = new InterfaceData { Size = Marshal.SizeOf<InterfaceData>() };
            if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, index, ref data))
            {
                int error = Marshal.GetLastWin32Error();
                if (error == 259)
                    return paths;
                throw new Win32Exception(error);
            }

            SetupDiGetDeviceInterfaceDetailW(set, ref data, IntPtr.Zero, 0, out int size, IntPtr.Zero);
            if (Marshal.GetLastWin32Error() != 122 || size < 8)
                throw new Win32Exception();

            IntPtr detail = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                if (!SetupDiGetDeviceInterfaceDetailW(set, ref data, detail, size, out _, IntPtr.Zero))
                    throw new Win32Exception();
                paths.Add(Marshal.PtrToStringUni(detail + 4)!);
            }
            finally
            {
                Marshal.FreeHGlobal(detail);
            }
        }
    }

    /// <summary>Takes device ownership, opens the interface and configures endpoint timeouts.</summary>
    internal WinUsbTransport(string path)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("WinUSB requires Windows.");

        ownership = AcquireOwnership(path);
        try
        {
            file = CreateFileW(path, 0xc0000000, 3, IntPtr.Zero, 3, 0x40000000, IntPtr.Zero);
            if (file.IsInvalid)
                throw DisplayOpenException.Classify(LastError("CreateFile"));
            if (!WinUsb_Initialize(file, out usb))
                throw DisplayOpenException.Classify(LastError("WinUsb_Initialize"));
            // While the firmware decodes an H.264 background and composites a PNG foreground, live media transfers may stall briefly.
            // Too short a timeout may interrupt large writes and jam the pipe, or miss slower replies.
            // So leave headroom for reads and writes; control commands still get their replies quickly.
            uint writeTimeout = 10000;
            uint readTimeout = 5000;
            if (!WinUsb_SetPipePolicy(usb, Output, 3, sizeof(uint), ref writeTimeout))
                throw LastError($"WinUsb_SetPipePolicy(0x{Output:X2})");
            if (!WinUsb_SetPipePolicy(usb, Input, 3, sizeof(uint), ref readTimeout))
                throw LastError($"WinUsb_SetPipePolicy(0x{Input:X2})");
        }
        catch
        {
            usb?.Dispose();
            file?.Dispose();
            ownership.Dispose();
            throw;
        }
    }

    // An exclusive file handle coordinates access to the same device interface from different processes.
    /// <summary>Takes a cross-process exclusive handle for the device interface path.</summary>
    internal static FileStream AcquireOwnership(string path)
    {
        string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinUsbDisplay", "SessionLocks");
        Directory.CreateDirectory(directory);
        string key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(path.ToUpperInvariant())));
        try
        {
            // Keep the lock file; closing the handle releases device ownership atomically.
            return new FileStream(Path.Combine(directory, key + ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException error) when (error.HResult == unchecked((int)0x80070020))
        {
            throw DisplayOpenException.Classify(new Win32Exception(32, "Another WinUsbDisplay session owns this display."));
        }
    }

    /// <summary>Sends the complete request buffer and returns the device reply.</summary>
    internal byte[] Exchange(byte[] request) => Exchange(request, request.Length);

    /// <summary>Buffer for reading frame replies the caller does not need.</summary>
    private readonly byte[] frameAcknowledgement = new byte[512];

    /// <summary>Writes a request of the given length and reads the reply, optionally recording read and write times.</summary>
    internal byte[] Exchange(byte[] request, int length, bool discardReply = false,
        Action<TimeSpan, TimeSpan>? onTransfer = null)
    {
        long started = onTransfer is null ? 0 : System.Diagnostics.Stopwatch.GetTimestamp();
        Write(request, length);
        long writeCompleted = onTransfer is null ? 0 : System.Diagnostics.Stopwatch.GetTimestamp();

        byte[] reply = ReadResponse(discardReply);
        onTransfer?.Invoke(System.Diagnostics.Stopwatch.GetElapsedTime(started, writeCompleted),
            System.Diagnostics.Stopwatch.GetElapsedTime(writeCompleted));
        return reply;
    }

    /// <summary>Only writes the complete request, for firmware commands that return no reply.</summary>
    internal void Write(byte[] request, int length)
    {
        if (!WinUsb_WritePipe(usb, Output, request, length, out int written, IntPtr.Zero))
            throw LastError("WinUsb_WritePipe");
        if (written != length)
            throw new IOException($"WinUSB short write ({written}/{length} bytes).");
    }

    /// <summary>Keeps reading device replies without resending the request, so queries can skip old pending replies.</summary>
    internal byte[] ReadResponse(bool discardReply = false)
    {
        // Frame-by-frame sending still waits for the device reply, but the caller does not need its content.
        var response = discardReply ? frameAcknowledgement : new byte[512];
        // A zero-length USB packet may arrive before the reply. Just keep reading; no need to resend the request.
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (!WinUsb_ReadPipe(usb, Input, response, response.Length, out int received, IntPtr.Zero))
            {
                var error = LastError("WinUsb_ReadPipe");
                if (error.NativeErrorCode is 121 or 1460)
                    throw new DeviceResponseException(DeviceResponseFailure.NoData, "Timed out waiting for the device response.", error);
                throw error;
            }

            if (received > 0)
            {
                if (discardReply)
                    return [];
                Array.Resize(ref response, received);
                return response;
            }
        }
        throw new DeviceResponseException(DeviceResponseFailure.NoData, "The display returned only zero-length packets.");
    }

    /// <summary>Tries to clear a pipe error on the USB OUT endpoint.</summary>
    internal bool TryResetOutputPipe() => WinUsb_ResetPipe(usb, Output);

    /// <summary>Turns the last native Windows error into an exception.</summary>
    private static Win32Exception LastError(string operation)
    {
        int code = Marshal.GetLastWin32Error();
        return new Win32Exception(code, $"{operation}: {new Win32Exception(code).Message} ({code})");
    }

    /// <summary>Releases the WinUSB interface, the device file and the cross-process exclusive handle.</summary>
    public void Dispose()
    {
        usb.Dispose();
        file.Dispose();
        ownership.Dispose();
    }

    /// <summary>Matches SetupAPI's device interface data structure.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct InterfaceData
    {
        /// <summary>Structure size; must be set before calling SetupAPI.</summary>
        internal int Size;
        /// <summary>GUID of the device interface class the interface belongs to.</summary>
        internal Guid Guid;
        /// <summary>Interface state flags returned by SetupAPI.</summary>
        internal uint Flags;
        /// <summary>Internal field reserved by SetupAPI.</summary>
        internal IntPtr Reserved;
    }

    /// <summary>Manages the device information set handle returned by SetupAPI.</summary>
    private sealed class DeviceInfoSet : SafeHandleZeroOrMinusOneIsInvalid
    {
        /// <summary>Wraps a native device information set handle.</summary>
        private DeviceInfoSet() : base(true) { }
        /// <summary>Destroys the device information set allocated by SetupAPI.</summary>
        protected override bool ReleaseHandle() => SetupDiDestroyDeviceInfoList(handle);
    }

    /// <summary>Manages the interface handle returned by WinUSB initialization.</summary>
    private sealed class InterfaceHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        /// <summary>Wraps a native WinUSB interface handle.</summary>
        private InterfaceHandle() : base(true) { }
        /// <summary>Releases the WinUSB interface handle.</summary>
        protected override bool ReleaseHandle() => WinUsb_Free(handle);
    }

    /// <summary>Gets the device information set for the given device interface class.</summary>
    [DllImport("setupapi.dll", ExactSpelling = true, SetLastError = true)]
    private static extern DeviceInfoSet SetupDiGetClassDevsW(ref Guid guid, IntPtr enumerator, IntPtr parent, uint flags);

    /// <summary>Reads an interface of the device information set by index.</summary>
    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInterfaces(DeviceInfoSet set, IntPtr info, ref Guid guid, uint index, ref InterfaceData data);

    /// <summary>Reads the device interface details and path.</summary>
    [DllImport("setupapi.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool SetupDiGetDeviceInterfaceDetailW(DeviceInfoSet set, ref InterfaceData data, IntPtr detail, int size, out int needed, IntPtr info);

    /// <summary>Destroys a SetupAPI device information set.</summary>
    [DllImport("setupapi.dll")]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

    /// <summary>Opens the device interface with the Windows file API.</summary>
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    /// <summary>Initializes WinUSB for an opened device handle.</summary>
    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_Initialize(SafeFileHandle file, out InterfaceHandle usb);

    /// <summary>Releases an initialized WinUSB interface.</summary>
    [DllImport("winusb.dll")]
    private static extern bool WinUsb_Free(IntPtr usb);

    /// <summary>Configures the transfer policy of the given USB pipe.</summary>
    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_SetPipePolicy(InterfaceHandle usb, byte endpoint, uint policy, uint size, ref uint value);

    /// <summary>Resets the given USB pipe.</summary>
    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_ResetPipe(InterfaceHandle usb, byte endpoint);

    /// <summary>Writes a request to the given USB pipe.</summary>
    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_WritePipe(InterfaceHandle usb, byte endpoint, byte[] data, int size, out int transferred, IntPtr overlapped);

    /// <summary>Reads data from the given USB pipe.</summary>
    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_ReadPipe(InterfaceHandle usb, byte endpoint, [Out] byte[] data, int size, out int transferred, IntPtr overlapped);
}
