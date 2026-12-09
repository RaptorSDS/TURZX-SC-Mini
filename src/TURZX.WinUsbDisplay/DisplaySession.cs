using System.Buffers;
using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace TURZX.WinUsbDisplay;

/// <summary>An open Win207 device session. Dispose it only after all transfers have stopped.</summary>
public sealed class DisplaySession : IDisposable
{
    /// <summary>Win207 request header length in bytes.</summary>
    private const int HeaderSize = 512;
    /// <summary>Lock that serializes device commands and reply reads.</summary>
    private readonly Lock gate = new();
    /// <summary>Prevents several video streams from using the same session at once.</summary>
    private readonly Lock videoGate = new();
    /// <summary>WinUSB transport held by this session.</summary>
    private readonly WinUsbTransport transport;
    /// <summary>The session's own copy of the firmware command key.</summary>
    private readonly byte[] key;
    /// <summary>Brightness limit per device model.</summary>
    private readonly byte brightnessLimit;
    // Keep the host timestamp base of the original Win207 control program.
    /// <summary>Epoch used to convert host time into Win207 timestamps.</summary>
    private readonly DateTime timestampEpoch = DateTime.Today.AddDays(-1);
    /// <summary>Whether this session has been disposed.</summary>
    private bool disposed;

    private readonly ushort productId;
    private static readonly Lazy<byte[]> Native0123ClearOverlay = new(() =>
    {
        DisplayModel model = DisplayModel.Known.Single(model => model.ProductId == 0x0123);
        return RgbaPng.CreateTransparent(model.Width, model.Height);
    });

    /// <summary>Opens an exclusive device session and keeps the command key and model.</summary>
    internal DisplaySession(string path, ReadOnlySpan<byte> commandKey, ushort productId)
    {
        if (commandKey.Length != 8)
            throw new ArgumentException("The firmware command key must be 8 bytes.", nameof(commandKey));

        this.productId = productId;
        brightnessLimit = productId == 0x0123 ? (byte)80 : (byte)100;
        key = commandKey.ToArray();
        try
        {
            using var des = DES.Create();
            des.Key = key;
            transport = new WinUsbTransport(path);
        }
        catch
        {
            CryptographicOperations.ZeroMemory(key);
            throw;
        }
    }

    /// <summary>Reads the UTF-8 firmware version returned by the device.</summary>
    public string ReadFirmwareVersion() => ReadFirmwareVersion(CancellationToken.None);

    /// <summary>Reads the firmware version, checking for cancellation between USB requests.</summary>
    public string ReadFirmwareVersion(CancellationToken cancellation)
    {
        byte[] reply = ReadVerifiedQueryResponse(10, cancellation);
        return Encoding.UTF8.GetString(reply.AsSpan(8, 32)).TrimEnd('\0');
    }

    /// <summary>Sets the brightness percentage from 0 to 100; the actual value is limited by the model's maximum.</summary>
    public void SetBrightness(byte percent)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(percent, (byte)100);
        Command(14, (byte)(percent * brightnessLimit / 100));
    }

    /// <summary>Sets the display orientation, 0 to 3; each step rotates another 90 degrees.</summary>
    public void SetRotation(byte quarterTurns)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(quarterTurns, (byte)3);
        Command(13, quarterTurns);
    }

    /// <summary>Stops the host video stream on the device. Cancel any running PlayVideo call before starting a new scene.</summary>
    public void StopVideo() => Command(123);

    /// <summary>Stops the host video stream and clock layer, then shows an 8-bit RGBA PNG or JPEG of at most <see cref="MaxEncodedFrameBytes"/> bytes.</summary>
    public void ShowImage(ReadOnlySpan<byte> image) =>
        ShowImage(image, GetImageCommand(image), CancellationToken.None);

    private void ShowImage(ReadOnlySpan<byte> image, byte command, CancellationToken cancellation)
    {
        lock (videoGate)
        lock (gate)
        {
            SendVerifiedImageCommand(123, [], cancellation);
            SendVerifiedImageCommand(52, [], cancellation);
            if (productId == 0x0123 && command == 101)
                ClearOverlayWithoutResponse(Native0123ClearOverlay.Value, cancellation);
            if (command == 101)
                SendVerifiedImageCommand(command, image, cancellation);
            else
                Exchange(command, image);
        }
    }

    private void SendVerifiedImageCommand(byte command, ReadOnlySpan<byte> image, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        ReadMatchingReply(command, 2, Exchange(command, image), () => transport.ReadResponse(), cancellation);
    }

    /// <summary>Shows a static picture and refreshes it once a second until cancelled.</summary>
    public void PlayImage(ReadOnlyMemory<byte> image, CancellationToken cancellation, Action? onStarted = null)
        => PlayImage(image, 1, cancellation, onStarted);

    /// <summary>Keeps sending the same picture at the given frame rate until cancelled.</summary>
    public void PlayImage(ReadOnlyMemory<byte> image, byte fps, CancellationToken cancellation,
        Action? onStarted = null, Action? onFrameSent = null)
        => PlayImage(image, fps, cancellation, onStarted, onFrameSent, null);

    /// <summary>Keeps sending a picture and records USB write and reply times after the first frame.</summary>
    public void PlayImage(ReadOnlyMemory<byte> image, byte fps, CancellationToken cancellation,
        Action? onStarted, Action? onFrameSent, Action<TimeSpan, TimeSpan>? onTransfer)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(fps, (byte)1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(fps, (byte)60);
        byte command = GetImageCommand(image.Span);
        lock (videoGate)
        {
            cancellation.ThrowIfCancellationRequested();
            ShowImage(image.Span, command, cancellation);
            byte[] packet = new byte[checked(HeaderSize + image.Length)];
            image.Span.CopyTo(packet.AsSpan(HeaderSize));
            var clock = System.Diagnostics.Stopwatch.StartNew();
            double interval = (double)System.Diagnostics.Stopwatch.Frequency / fps;
            double nextFrame = interval;
            WaitHandle cancelSignal = cancellation.WaitHandle;
            using var frameTimer = ImageFrameTimer.TryCreate();
            WaitHandle[]? waitHandles = frameTimer is null ? null : [cancelSignal, frameTimer];
            onFrameSent?.Invoke();
            onStarted?.Invoke();
            while (true)
            {
                cancellation.ThrowIfCancellationRequested();
                long elapsed = clock.ElapsedTicks;
                if (nextFrame < elapsed)
                    nextFrame += Math.Floor((elapsed - nextFrame) / interval) * interval;
                double waitMs = (nextFrame - elapsed) * 1000 / System.Diagnostics.Stopwatch.Frequency;
                // The synchronous send thread waits on the cancellation signal directly, so frames do not depend on thread pool wake-ups.
                if (waitMs > 0)
                {
                    if (waitHandles is not null && frameTimer!.Arm(waitMs))
                        WaitHandle.WaitAny(waitHandles);
                    else
                        cancelSignal.WaitOne((int)Math.Ceiling(waitMs));
                }
                cancellation.ThrowIfCancellationRequested();
                lock (gate)
                {
                    ObjectDisposedException.ThrowIf(disposed, this);
                    EncodeHeader(packet, key,
                        unchecked((uint)Convert.ToInt64((DateTime.UtcNow - timestampEpoch).TotalMilliseconds)),
                        command, image.Length, 0, false, default, true);
                    transport.Exchange(packet, packet.Length, discardReply: true, onTransfer: onTransfer);
                }
                onFrameSent?.Invoke();
                nextFrame += interval;
            }
        }
    }

    /// <summary>Provides relative-time waits for continuous picture sending.</summary>
    private sealed class ImageFrameTimer : WaitHandle
    {
        /// <summary>Tries to create a high-resolution waitable timer.</summary>
        internal static ImageFrameTimer? TryCreate()
        {
            if (!OperatingSystem.IsWindows() || Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
                return null;

            // A high-resolution waitable timer wakes at a relative deadline without changing the process timer resolution.
            // Flag used to create a high-resolution Windows timer.
            const uint highResolution = 0x2;
            // Access rights needed to wait on and set the timer.
            const uint synchronizeAndModify = 0x00100002;
            var handle = CreateWaitableTimerExW(0, 0, highResolution, synchronizeAndModify);
            if (handle.IsInvalid)
            {
                handle.Dispose();
                return null;
            }
            return new ImageFrameTimer { SafeWaitHandle = handle };
        }

        /// <summary>Sets the next wake-up after the given milliseconds.</summary>
        internal bool Arm(double milliseconds)
        {
            long dueTime = -(long)Math.Ceiling(milliseconds * TimeSpan.TicksPerMillisecond);
            return SetWaitableTimer(SafeWaitHandle, in dueTime, 0, 0, 0, false);
        }

        /// <summary>Creates a waitable timer through the Windows API.</summary>
        [System.Runtime.InteropServices.DllImport("kernel32.dll", ExactSpelling = true)]
        private static extern Microsoft.Win32.SafeHandles.SafeWaitHandle CreateWaitableTimerExW(
            nint attributes, nint name, uint flags, uint access);

        /// <summary>Sets the timer's due time through the Windows API.</summary>
        [System.Runtime.InteropServices.DllImport("kernel32.dll", ExactSpelling = true)]
        private static extern bool SetWaitableTimer(Microsoft.Win32.SafeHandles.SafeWaitHandle timer,
            in long dueTime, int period, nint completion, nint argument, bool resume);
    }

    /// <summary>Chooses the device display command by picture format.</summary>
    /// <summary>Maximum bytes of one encoded picture to send.</summary>
    public const int MaxEncodedFrameBytes = 950_000;

    internal static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4e, 0x47, 13, 10, 26, 10];
    internal static ReadOnlySpan<byte> JpegSignature => [0xff, 0xd8, 0xff];

    private static byte GetImageCommand(ReadOnlySpan<byte> image)
    {
        if (image.StartsWith(PngSignature))
        {
            ValidateOverlay(image);
            return 102;
        }

        ValidateFrameSize(image.Length);
        return image.StartsWith(JpegSignature) ? (byte)101 : throw new InvalidDataException("Expected a PNG or JPEG image.");
    }

    /// <summary>Validates the size, 8-bit RGBA format, chunk checksums and compressed pixel data of a PNG to send.</summary>
    /// <param name="png">Complete PNG data.</param>
    /// <exception cref="InvalidDataException">The data does not meet the PNG requirements for sending.</exception>
    public static void ValidateOverlay(ReadOnlySpan<byte> png)
    {
        ValidateOverlayStructure(png);
        RgbaPng.ValidateImageData(png);
    }

    private static void ValidateOverlayStructure(ReadOnlySpan<byte> png)
    {
        ValidateFrameSize(png.Length);
        if (png.Length < 33 || !png.StartsWith(PngSignature) ||
            BinaryPrimitives.ReadUInt32BigEndian(png[8..]) != 13 || !png.Slice(12, 4).SequenceEqual("IHDR"u8) ||
            BinaryPrimitives.ReadUInt32BigEndian(png[16..]) == 0 || BinaryPrimitives.ReadUInt32BigEndian(png[20..]) == 0 ||
            png[24] != 8 || png[25] != 6)
            throw new InvalidDataException("The display requires an 8-bit RGBA PNG.");

        ReadOnlySpan<byte> remaining = png[33..];
        bool hasImageData = false;
        while (remaining.Length >= 12)
        {
            uint length = BinaryPrimitives.ReadUInt32BigEndian(remaining);
            if (length > remaining.Length - 12)
                break;

            ReadOnlySpan<byte> type = remaining.Slice(4, 4);
            remaining = remaining[((int)length + 12)..];
            if (type.SequenceEqual("IDAT"u8))
                hasImageData |= length != 0;
            else if (type.SequenceEqual("IEND"u8))
            {
                if (hasImageData && length == 0 && remaining.IsEmpty)
                    return;
                break;
            }
        }

        throw new InvalidDataException("The PNG must contain complete image data and an end chunk.");
    }

    private static void ValidateFrameSize(int length)
    {
        if (length is < 1 or > MaxEncodedFrameBytes)
            throw new InvalidDataException($"Display images must be between 1 and {MaxEncodedFrameBytes} bytes.");
    }

    /// <summary>Shows an 8-bit RGBA PNG of at most <see cref="MaxEncodedFrameBytes"/> bytes as foreground, keeping the H.264 background.</summary>
    public void ShowOverlay(ReadOnlySpan<byte> png)
    {
        ValidateOverlay(png);
        Exchange(102, png, discardReply: true);
    }

    /// <summary>Sends a PNG already encoded or checked by the capture side, so the send thread does not decompress every frame again.</summary>
    internal void SendEncodedOverlay(ReadOnlySpan<byte> png)
    {
        ValidateOverlayStructure(png);
        Exchange(102, png, discardReply: true);
    }

    /// <summary>Writes a layer-clearing frame for firmware that does not answer PNGs, leaving processing time inside the same lock.</summary>
    internal void ClearOverlayWithoutResponse(ReadOnlySpan<byte> png, CancellationToken cancellation)
    {
        ValidateOverlayStructure(png);
        lock (gate)
        {
            cancellation.ThrowIfCancellationRequested();
            Exchange(102, png, waitForResponse: false);
            Delay(100, cancellation);
        }
    }

    /// <summary>Sends one JPEG frame, for continuous output without a video background.</summary>
    public void ShowJpegFrame(ReadOnlySpan<byte> jpeg) => ShowJpegFrame(jpeg, null);

    /// <summary>Sends a JPEG frame, optionally recording USB write and reply wait times.</summary>
    public void ShowJpegFrame(ReadOnlySpan<byte> jpeg, Action<TimeSpan, TimeSpan>? onTransfer)
    {
        if (GetImageCommand(jpeg) != 101)
            throw new InvalidDataException("Expected a JPEG frame.");
        Exchange(101, jpeg, discardReply: true, onTransfer: onTransfer);
    }

    /// <summary>Stops host streaming and media playback from device storage.</summary>
    public void StopPlayback()
    {
        lock (gate)
            StopPlaybackLayers(StopVideo, StopLocalVideo, StopImageLoop);
    }

    internal static void StopPlaybackLayers(params Action[] stopLayers)
    {
        List<Exception>? failures = null;
        foreach (Action stop in stopLayers)
        {
            try
            {
                stop();
            }
            catch (Exception error) when (error is IOException or Win32Exception)
            {
                if (error is Win32Exception { NativeErrorCode: 6 or 1167 })
                    throw;
                (failures ??= []).Add(error);
            }
        }

        if (failures is { Count: 1 })
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failures[0]);
        if (failures is { Count: > 1 })
            throw new AggregateException("Could not stop all playback layers.", failures);
    }

    /// <summary>Reads SD card and internal flash capacity in KiB.</summary>
    public StorageCapacity ReadStorageCapacity() => ReadStorageCapacity(CancellationToken.None);

    /// <summary>Reads storage capacity in KiB, checking for cancellation between USB requests.</summary>
    public StorageCapacity ReadStorageCapacity(CancellationToken cancellation)
    {
        var reply = ReadVerifiedQueryResponse(100, cancellation);
        return new StorageCapacity(ReadVolume(8), ReadVolume(20));

        // Read the three capacity fields of one storage volume at the given reply offset.
        StorageVolume ReadVolume(int offset) => new(
            BinaryPrimitives.ReadUInt32LittleEndian(reply.AsSpan(offset)),
            BinaryPrimitives.ReadUInt32LittleEndian(reply.AsSpan(offset + 4)),
            BinaryPrimitives.ReadUInt32LittleEndian(reply.AsSpan(offset + 8)));
    }

    /// <summary>Reads the supply voltage in millivolts on firmware that supports the voltage query.</summary>
    public uint ReadSupplyVoltageMillivolts() => ReadSupplyVoltageMillivolts(CancellationToken.None);

    /// <summary>Reads the supply voltage in millivolts, checking for cancellation between USB requests.</summary>
    public uint ReadSupplyVoltageMillivolts(CancellationToken cancellation)
    {
        var reply = ReadVerifiedQueryResponse(50, cancellation);
        return BinaryPrimitives.ReadUInt32BigEndian(reply.AsSpan(8));
    }

    /// <summary>Writes the Win207's persistent start-up configuration.</summary>
    public void SetStartupConfiguration(byte brightness, byte startupMode, byte rotation,
        bool keepAwakeOffline, byte offlineClockRotation)
    {
        byte[] arguments = EncodeStartupConfiguration(brightness, brightnessLimit, startupMode, rotation,
            keepAwakeOffline, offlineClockRotation);
        ExchangeMatchingCommand(125, arguments, [], 2, CancellationToken.None);
    }

    /// <summary>Builds the persistent start-up configuration in the firmware's field order.</summary>
    internal static byte[] EncodeStartupConfiguration(byte brightness, byte brightnessLimit, byte startupMode,
        byte rotation, bool keepAwakeOffline, byte offlineClockRotation)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(brightness, (byte)100);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(startupMode, (byte)2);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(rotation, (byte)3);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(offlineClockRotation, (byte)3);

        // The original Win207 UI hid the sleep timer; new configurations use zero.
        return [(byte)(brightness * brightnessLimit / 100), startupMode, 0, rotation, 0,
            keepAwakeOffline ? (byte)1 : (byte)0, offlineClockRotation];
    }

    /// <summary>Asks the display firmware to restart.</summary>
    public void RestartDevice() => Command(11);

    /// <summary>Sends the device a request to delete the given entry.</summary>
    public void DeleteDeviceFile(string path)
    {
        byte[] arguments = EncodeDevicePath(path);
        if (path.EndsWith('/'))
            throw new ArgumentException("Expected a file path.", nameof(path));
        ExchangeMatchingCommand(42, arguments, [], 2);
    }

    /// <summary>Lists the file names the display returns for the given folder.</summary>
    public IReadOnlyList<string> ListDeviceFiles(string directory) => ReadDeviceDirectory(directory).Files;

    /// <summary>Reads a folder and tells whether a complete reply with folder information was received.</summary>
    public (IReadOnlyList<string> Files, bool IsComplete) ReadDeviceDirectory(string directory) =>
        ReadDeviceDirectory(directory, CancellationToken.None);

    /// <summary>Reads a folder, checking for cancellation between USB requests.</summary>
    public (IReadOnlyList<string> Files, bool IsComplete) ReadDeviceDirectory(string directory, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        byte[] arguments = EncodeDevicePath(directory);
        (byte[] Response, bool IsComplete) replies;
        lock (gate)
            replies = CollectDirectoryReplies(directory, () => ExchangeCommand(99, arguments), cancellation,
                allowPathlessReply: productId == 0x0123);

        cancellation.ThrowIfCancellationRequested();
        return (ParseDeviceFileList(Encoding.UTF8.GetString(replies.Response), replies.IsComplete), replies.IsComplete);
    }

    /// <summary>Collects the segmented folder reply and tells whether it is complete.</summary>
    internal static (byte[] Response, bool IsComplete) CollectDirectoryReplies(string directory, Func<byte[]> request,
        CancellationToken cancellation, bool allowPathlessReply = false)
    {
        using var response = new MemoryStream();
        string text = "";
        int matchingStart = -1;
        // The firmware returns the folder listing in at most 20 replies of 512 bytes.
        for (int i = 0; i < 20; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            try
            {
                byte[] packet = request();
                // Known control and picture replies may linger on the IN endpoint and must not be joined into the folder text.
                if (IsNonDirectoryReply(packet))
                    continue;
                response.Write(packet);
            }
            catch (DeviceResponseException ex) when (ex.Failure == DeviceResponseFailure.NoData)
            {
                cancellation.ThrowIfCancellationRequested();
                if (response.Length == 0)
                    throw;
                break;
            }

            cancellation.ThrowIfCancellationRequested();
            text = Encoding.UTF8.GetString(response.GetBuffer(), 0, (int)response.Length).Replace("\0", "");
            if (IsEmptyDirectoryStatus(text) || text == "result:nodir-createfailed")
                return (Encoding.UTF8.GetBytes(text), true);

            matchingStart = FindRequestedDirectory(text, directory);
            if (matchingStart >= 0 && IsDirectoryReplyComplete(text, matchingStart))
                return (Encoding.UTF8.GetBytes(text[matchingStart..]), true);
        }

        cancellation.ThrowIfCancellationRequested();
        if (matchingStart >= 0)
            return (Encoding.UTF8.GetBytes(text[matchingStart..]), false);
        // Some 12.3-inch firmware does not echo the folder; repeated empty path headers cannot prove the same folder was read completely.
        if (allowPathlessReply && text.StartsWith("result:dir:file:", StringComparison.Ordinal))
            return (Encoding.UTF8.GetBytes(text), false);
        if (text.Length == 0)
            return (response.ToArray(), false);

        throw new DeviceResponseException(DeviceResponseFailure.UnexpectedReply,
            "The display did not return a listing for the requested directory.", response: response.ToArray());
    }

    private static bool IsNonDirectoryReply(ReadOnlySpan<byte> packet)
    {
        if (packet.Length != 512 || packet is not [_, 200, _, _, _, _, 0, 0, ..])
            return false;

        // 0xC8 may also be the lead byte of a UTF-8 character in a file name. Keep fragments that may belong to text.
        if (packet[2] is >= 0x80 and <= 0xbf && !packet.Slice(2, 4).ContainsAnyInRange((byte)1, (byte)31))
            return false;

        int end = packet[0] switch
        {
            42 or 52 or 101 or 102 or 123 => 8,
            98 => 12, // The file size is a four-byte little-endian field at reply offset 8.
            _ => 0
        };
        return end != 0 && !packet[end..].ContainsAnyExcept((byte)0);
    }

    private static int FindRequestedDirectory(string text, string directory)
    {
        ReadOnlySpan<char> expected = directory.AsSpan().TrimEnd('/');
        for (int marker = text.IndexOf("file:", StringComparison.Ordinal); marker >= 0;
            marker = text.IndexOf("file:", marker + "file:".Length, StringComparison.Ordinal))
        {
            int header = text.LastIndexOf("dir:", marker, StringComparison.Ordinal);
            if (header >= 0)
            {
                var path = text.AsSpan(header + "dir:".Length, marker - header - "dir:".Length);
                if (path.StartsWith("/") && path.TrimEnd('/').SequenceEqual(expected))
                    return header;
            }
        }
        return -1;
    }

    private static bool IsDirectoryReplyComplete(string text, int start)
    {
        int marker = text.IndexOf("file:", start, StringComparison.Ordinal);
        return FindNextDirectoryListing(text, marker).RepeatsDirectory;
    }

    private static (int Boundary, bool RepeatsDirectory) FindNextDirectoryListing(string text, int firstMarker)
    {
        int entries = firstMarker + "file:".Length;
        int nextMarker = text.IndexOf("file:", entries, StringComparison.Ordinal);
        if (nextMarker < 0)
            return (-1, false);

        // Use only the first following list as a boundary. Metadata of other folders cannot become file entries or prove the first list complete.
        int nextHeader = text.AsSpan(entries, nextMarker - entries).LastIndexOf("dir:".AsSpan(), StringComparison.Ordinal);
        if (nextHeader < 0)
            return (nextMarker, false);

        int nextStart = entries + nextHeader;
        int firstHeader = text.LastIndexOf("dir:", firstMarker, StringComparison.Ordinal);
        bool repeats = firstHeader >= 0 && text.AsSpan(firstHeader, firstMarker - firstHeader)
            .SequenceEqual(text.AsSpan(nextStart, nextMarker - nextStart));
        const string prefix = "result:";
        int boundary = text.AsSpan(entries, nextStart - entries).EndsWith(prefix, StringComparison.Ordinal)
            ? nextStart - prefix.Length : nextStart;
        return (boundary, repeats);
    }

    private static bool IsEmptyDirectoryStatus(ReadOnlySpan<char> text)
    {
        if (text.IsEmpty)
            return false;

        const string status = "nodir-createdone";
        const string prefixed = "result:" + status;
        const string existingEmpty = "result:dir:file:";
        while (!text.IsEmpty)
        {
            if (text.StartsWith(existingEmpty, StringComparison.Ordinal))
                text = text[existingEmpty.Length..];
            else if (text.StartsWith(prefixed, StringComparison.Ordinal))
                text = text[prefixed.Length..];
            else if (text.StartsWith(status, StringComparison.Ordinal))
                text = text[status.Length..];
            else
                return false;
        }
        return true;
    }

    /// <summary>Plays a media file already stored on the display.</summary>
    public void PlayDeviceFile(string path)
    {
        byte[] arguments = EncodeDevicePath(path);
        byte command = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".h264" or ".264" or ".mp4" => 110,
            ".jpg" or ".jpeg" or ".png" or ".bmp" => 113,
            _ => throw new ArgumentException("Unsupported on-device media format.", nameof(path))
        };

        lock (videoGate)
        lock (gate)
        {
            StopPlayback();
            ShowDefaultClock(false);
            if (productId == 0x0123)
                ClearOverlayWithoutResponse(Native0123ClearOverlay.Value, CancellationToken.None);
            byte[] reply = ExchangeMatchingCommand(command, arguments, [], command == 110 ? 9 : 2, CancellationToken.None);
            if (!IsDeviceFilePlaybackAccepted(command, reply, () =>
                    ExchangeMatchingCommand(112, [], [], 9, CancellationToken.None)))
                throw new DeviceResponseException(DeviceResponseFailure.UnexpectedReply, "The display rejected the media file.", response: reply);
        }
    }

    internal static bool IsDeviceFilePlaybackAccepted(byte command, byte[] reply, Func<byte[]> readPlaybackState)
    {
        if (reply.Length == 0 || reply[0] != command)
            return false;

        int statusOffset = command == 110 ? 8 : 1;
        if (reply.Length > statusOffset && reply[statusOffset] == 200)
            return true;

        // Some firmware puts the 110 acknowledgement code at offset 1. Confirm playback with a separate read-only status query.
        if (command != 110 || reply.Length < 9 || reply[1] != 200 || reply[8] != 0)
            return false;

        byte[] state = readPlaybackState();
        return state.Length >= 9 && state[0] == 112 && state[8] != 0;
    }

    /// <summary>Converts a device file path into request arguments.</summary>
    internal static byte[] EncodeDevicePath(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (path[0] != '/' || path.Length > 484 || path.Any(c => c is < ' ' or > '~' or '\\')
            || path.Split('/').Any(part => part is "." or ".."))
            throw new ArgumentException("Expected an absolute ASCII display path of at most 484 bytes.", nameof(path));

        var arguments = new byte[8 + path.Length];
        BinaryPrimitives.WriteInt32BigEndian(arguments, path.Length);
        Encoding.ASCII.GetBytes(path, arguments.AsSpan(8));
        return arguments;
    }

    // Firmware may pad folder replies with NUL or return the file list repeatedly.
    // A reply that is all padding counts as no entries. An unrecognized non-empty reply is still an error.
    /// <summary>Parses file names from a folder reply, handling repeated or incomplete records.</summary>
    internal static IReadOnlyList<string> ParseDeviceFileList(string reply, bool isComplete = true)
    {
        const string marker = "file:";
        string text = reply.Replace("\0", "");
        if (text.Length == 0 || IsEmptyDirectoryStatus(text))
            return [];

        if (text.StartsWith("result:nodir-createfailed", StringComparison.Ordinal))
            throw new DeviceResponseException(DeviceResponseFailure.DirectoryCreationFailed,
                "The display could not create the requested directory.", response: Encoding.UTF8.GetBytes(reply));

        int start = text.IndexOf(marker, StringComparison.Ordinal);
        if (start < 0)
            throw new DeviceResponseException(DeviceResponseFailure.UnexpectedReply, "The display returned an unrecognized directory listing.");

        (int boundary, _) = FindNextDirectoryListing(text, start);
        int header = text.LastIndexOf("dir:", start, StringComparison.Ordinal);
        int headerLength = header < 0 ? 0 : start - header;
        start += marker.Length;
        if (boundary >= 0)
            text = text[..boundary];
        if (!isComplete)
        {
            if (headerLength > 0)
            {
                int repeatedHeader = text.AsSpan(start).IndexOf(text.AsSpan(header, headerLength), StringComparison.Ordinal);
                if (repeatedHeader >= 0)
                    text = text[..(start + repeatedHeader)];
            }
            // The last record may be split across several USB replies.
            int separator = text.LastIndexOf('/');
            if (separator < start)
                return [];
            text = text[..separator];
        }
        return text[start..].Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Where(name => name is not ("." or "..") && !name.Any(c => c == '\\' || char.IsControl(c)))
            .Distinct(StringComparer.Ordinal).ToArray();
    }

    /// <summary>Stops the device's local JPEG loop playback.</summary>
    public void StopImageLoop() => Command(114);

    /// <summary>Sets and enables the device clock from the host's local time, or turns the clock layer off.</summary>
    public void ShowDefaultClock(bool enabled)
    {
        if (!enabled)
        {
            Command(52);
            return;
        }

        WriteClock(1);
    }

    /// <summary>Syncs the firmware clock without enabling the clock layer.</summary>
    public void SynchronizeClock() => WriteClock(2);

    /// <summary>Writes the current host local time with the given operation mode.</summary>
    private void WriteClock(byte mode)
    {
        DateTime now = DateTime.Now;
        byte[] time = [(byte)(now.Year >> 8), (byte)now.Year, (byte)now.Month, (byte)now.Day,
            (byte)now.Hour, (byte)now.Minute, (byte)now.Second, mode];
        Exchange(51, [], arguments: time);
    }

    /// <summary>Runs an allow-listed diagnostic query and returns the device's raw reply.</summary>
    public byte[] ReadDiagnostic(byte command, bool raw = false)
    {
        if (!raw && command is (10 or 17 or 50 or 60 or 100 or 112 or 122 or 201))
            return Command(command);
        if (raw && command is (0x60 or 0x62))
            return ExchangeRawCommand(command);
        throw new ArgumentOutOfRangeException(nameof(command), "Unknown diagnostic command.");
    }

    /// <summary>Sets whether the device waits for video sync timing.</summary>
    public void SetVideoClockSync(bool enabled) => Command(49, enabled ? (byte)1 : (byte)0);

    /// <summary>Sets the device's video frame rate, 1 to 60.</summary>
    public void SetFrameRate(byte fps)
    {
        if (fps is < 1 or > 60)
            throw new ArgumentOutOfRangeException(nameof(fps));
        Command(15, fps);
    }

    /// <summary>Stops playing H.264 video stored on the device.</summary>
    public void StopLocalVideo() => Command(111);
    /// <summary>Sets Windows desktop mode on compatible devices; takes effect after the device restarts. This method only sends command 150.</summary>
    public void SwitchToDesktop() => Command(150);

    /// <summary>Streams Annex B H.264 video, pacing by the device queue state. This blocks and should run on a worker thread.</summary>
    /// <remarks>After cancelling during a read, retry with a new stream. The original stream may still have an unfinished operation.</remarks>
    public void PlayVideo(Stream h264, byte fps, bool loop = false, CancellationToken cancellation = default,
        Action? onStarted = null) => PlayVideo(h264, fps, loop, cancellation, onStarted, resetPlayback: true);

    /// <summary>Plays Annex B H.264 video. If the previous playback was already stopped and the first foreground frame sent, set resetPlayback to false.</summary>
    public void PlayVideo(Stream h264, byte fps, bool loop, CancellationToken cancellation,
        Action? onStarted, bool resetPlayback) =>
        PlayVideo(h264, fps, loop, cancellation, onStarted, resetPlayback, int.MaxValue);

    /// <summary>Sends H.264, letting live streams use smaller transfer blocks to reduce buffering latency.</summary>
    public void PlayVideo(Stream h264, byte fps, bool loop, CancellationToken cancellation,
        Action? onStarted, bool resetPlayback, int maximumBlockBytes, Action<TimeSpan>? onQueueWait = null,
        Action<int>? onBlockAcknowledged = null)
    {
        ArgumentNullException.ThrowIfNull(h264);
        if (!h264.CanRead || (loop && !h264.CanSeek))
            throw new ArgumentException("Expected a readable Annex B H.264 stream. Looping requires seeking.", nameof(h264));
        ArgumentOutOfRangeException.ThrowIfZero(fps);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(fps, (byte)60);
        ArgumentOutOfRangeException.ThrowIfLessThan(maximumBlockBytes, 4);
        cancellation.ThrowIfCancellationRequested();

        // Validate the input before changing the device playback state. A prefix consumed from a non-seekable stream must be put back in the first block.
        long start = 0;
        byte[]? prefix = null;
        if (h264.CanSeek)
            start = ValidateSeekableVideo(h264, cancellation);
        else
        {
            prefix = new byte[4];
            if (ReadVideoInput(h264, prefix, cancellation) != prefix.Length)
                throw new EndOfStreamException("The H.264 stream ended before its start code could be read.");
            ValidateAnnexBPrefix(prefix);
        }

        lock (videoGate)
        {
            cancellation.ThrowIfCancellationRequested();
            try
            {
                if (resetPlayback)
                {
                    Command(123);
                    Command(52);
                }
                Command(15, fps);
                // The firmware reports the block size; zero keeps the legacy firmware's default, then the caller's transfer limit applies.
                byte[] reply = ReadExpectedResponse(17, 12, cancellation);
                int blockSize = BinaryPrimitives.ReadInt32BigEndian(reply.AsSpan(8));
                if (blockSize == 0)
                    blockSize = 198 * 1024;
                if (blockSize < 0 || blockSize > 4 * 1024 * 1024)
                    throw new IOException($"Unexpected H.264 block size: {blockSize}.");

                var block = new byte[Math.Min(blockSize, maximumBlockBytes)];
                WaitForQueue(1, cancellation);
                if (prefix is not null)
                {
                    if (maximumBlockBytes != int.MaxValue)
                    {
                        SendLiveVideoBlocks(h264, prefix, block, cancellation, (data, finalBlock) =>
                        {
                            // Tell the caller playback started only once the device confirmed the first block; later blocks are throttled by the device buffer depth.
                            int queueDepth = ReadVideoBlockQueueDepth(Exchange(121, data.Span, finalBlock: finalBlock));
                            onBlockAcknowledged?.Invoke(queueDepth);
                            onStarted?.Invoke();
                            onStarted = null;
                            if (!finalBlock && queueDepth > 3)
                            {
                                long waitStarted = Stopwatch.GetTimestamp();
                                WaitForQueue(2, cancellation, 10);
                                onQueueWait?.Invoke(Stopwatch.GetElapsedTime(waitStarted));
                            }
                        });
                        return;
                    }

                    // Keep one look-ahead byte so the last block is marked correctly on non-seekable streams.
                    int size = prefix.Length;
                    if (block.Length < size)
                        throw new IOException("The H.264 block is too small for the stream prefix.");
                    prefix.AsSpan().CopyTo(block);
                    var lookahead = new byte[1];
                    while (true)
                    {
                        size += ReadVideoInput(h264, block.AsMemory(size), cancellation);
                        int next = size == block.Length
                            ? ReadVideoInput(h264, lookahead, cancellation)
                            : 0;
                        cancellation.ThrowIfCancellationRequested();
                        reply = Exchange(121, block.AsSpan(0, size), finalBlock: next == 0);
                        int queueDepth = ReadVideoBlockQueueDepth(reply);
                        onBlockAcknowledged?.Invoke(queueDepth);
                        onStarted?.Invoke();
                        onStarted = null;
                        if (next == 0)
                            break;
                        Delay(30, cancellation);
                        if (queueDepth > 3)
                        {
                            long waitStarted = Stopwatch.GetTimestamp();
                            WaitForQueue(2, cancellation);
                            onQueueWait?.Invoke(Stopwatch.GetElapsedTime(waitStarted));
                        }
                        block[0] = lookahead[0];
                        size = 1;
                    }
                    return;
                }
                do
                {
                    cancellation.ThrowIfCancellationRequested();
                    // Each round replays from the input's original position and reads the current length again to find the last block.
                    long remaining = RunVideoInputAsync(() =>
                    {
                        cancellation.ThrowIfCancellationRequested();
                        long length = h264.Length;
                        h264.Position = start;
                        return Task.FromResult(length - start);
                    }, cancellation);
                    if (remaining <= 0)
                        throw new EndOfStreamException("The H.264 stream no longer contains data at its starting position.");
                    while (remaining > 0)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        int size = (int)Math.Min(block.Length, remaining);
                        remaining -= RunVideoInputAsync(async () =>
                        {
                            await h264.ReadExactlyAsync(block.AsMemory(0, size), cancellation).ConfigureAwait(false);
                            return size;
                        }, cancellation);
                        cancellation.ThrowIfCancellationRequested();
                        bool finalBlock = remaining == 0;
                        reply = Exchange(121, block.AsSpan(0, size), finalBlock: finalBlock);
                        int queueDepth = ReadVideoBlockQueueDepth(reply);
                        onBlockAcknowledged?.Invoke(queueDepth);
                        onStarted?.Invoke();
                        onStarted = null;
                        Delay(30, cancellation);
                        if (queueDepth > 3)
                            WaitForQueue(2, cancellation);
                    }
                } while (loop);
            }
            catch (Exception failure)
            {
                try
                {
                    StopVideo();
                }
                catch (Exception stopFailure) when (stopFailure is IOException or Win32Exception)
                {
                    if (cancellation.IsCancellationRequested)
                        throw new PlaybackStopException(failure is OperationCanceledException
                            ? stopFailure : new AggregateException(stopFailure, failure));
                    throw new AggregateException(failure, stopFailure);
                }
                throw;
            }
        }
    }

    /// <summary>Validates the Annex B prefix of a seekable video stream and keeps the start position.</summary>
    internal static long ValidateSeekableVideo(Stream h264, CancellationToken cancellation) =>
        RunVideoInputAsync(async () =>
        {
            long start = h264.Position;
            byte[] prefix = new byte[4];
            try
            {
                await h264.ReadExactlyAsync(prefix, cancellation).ConfigureAwait(false);
                ValidateAnnexBPrefix(prefix);
                return start;
            }
            finally
            {
                h264.Position = start;
            }
        }, cancellation);

    // Custom streams may also block synchronously before ReadAsync is called. Cancelling only stops the wait; the background operation keeps the stream and buffer.
    private static T RunVideoInputAsync<T>(Func<Task<T>> operation, CancellationToken cancellation) =>
        WaitForVideoRead(Task.Run(operation, cancellation), cancellation);

    /// <summary>Checks that the input starts with a supported Annex B start code.</summary>
    private static void ValidateAnnexBPrefix(ReadOnlySpan<byte> prefix)
    {
        if (!prefix.StartsWith<byte>([0, 0, 1]) && !prefix.SequenceEqual<byte>([0, 0, 0, 1]))
            throw new InvalidDataException("Expected Annex B H.264 start codes.");
    }

    /// <summary>Reads video data, supporting cancellation of the wait on non-seekable input.</summary>
    private static int ReadVideoInput(Stream stream, Memory<byte> buffer, CancellationToken cancellation)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            cancellation.ThrowIfCancellationRequested();
            Memory<byte> remaining = buffer[total..];
            int count = RunVideoInputAsync(() => stream.ReadAsync(remaining, cancellation).AsTask(), cancellation);
            if (count == 0)
                break;
            total += count;
        }
        return total;
    }

    /// <summary>Waits for a video read to finish, tracking reads that have not ended when cancelled.</summary>
    private static T WaitForVideoRead<T>(Task<T> pending, CancellationToken cancellation)
    {
        try
        {
            return pending.WaitAsync(cancellation).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // Some Stream implementations may ignore cancellation. Until the read finishes, the buffer belongs to that read.
            _ = ObserveReadAsync(pending);
            throw;
        }
    }

    /// <summary>Observes a read still running after cancellation to receive its final exception.</summary>
    private static async Task ObserveReadAsync(Task read) =>
        await read.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

    /// <summary>Splits live video data by size and wait time and marks the last block.</summary>
    internal static void SendLiveVideoBlocks(Stream stream, ReadOnlySpan<byte> prefix, byte[] block,
        CancellationToken cancellation, Action<ReadOnlyMemory<byte>, bool> send)
    {
        if (block.Length < prefix.Length)
            throw new IOException("The H.264 block is too small for the stream prefix.");

        // The pending read uses its own buffer, so it can keep reading while data is sent on a timer.
        var incoming = new byte[Math.Min(block.Length, 16 * 1024)];
        prefix.CopyTo(block);
        int size = prefix.Length;
        bool first = true;
        int limit = Math.Min(block.Length, 4096);
        // The first block starts playback as soon as possible. Later about two frames may be merged to reduce the per-block wait for the USB reply.
        var startupWait = TimeSpan.FromMilliseconds(40);
        var playbackWait = TimeSpan.FromMilliseconds(100);
        long bufferedSince = Stopwatch.GetTimestamp();
        using var readLifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        CancellationToken readToken = readLifetime.Token;
        Task<int>? pending = null;
        try
        {
            while (true)
            {
                cancellation.ThrowIfCancellationRequested();
                if (pending is null)
                {
                    Memory<byte> destination = incoming.AsMemory(0, Math.Min(incoming.Length, limit + 1 - size));
                    pending = Task.Run(() => stream.ReadAsync(destination, readToken).AsTask(), readToken);
                }

                int read;
                if (!pending.IsCompleted && size > (first ? prefix.Length : 1))
                {
                    TimeSpan remaining = (first ? startupWait : playbackWait) - Stopwatch.GetElapsedTime(bufferedSince);
                    try
                    {
                        read = pending.WaitAsync(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero, cancellation)
                            .GetAwaiter().GetResult();
                    }
                    catch (TimeoutException) when (!pending.IsFaulted)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        // Keep one byte so a non-empty final block can still be sent when the next read hits EOF.
                        send(block.AsMemory(0, size - 1), false);
                        block[0] = block[size - 1];
                        size = 1;
                        first = false;
                        limit = block.Length;
                        continue;
                    }
                }
                else
                    read = pending.WaitAsync(cancellation).GetAwaiter().GetResult();
                pending = null;
                cancellation.ThrowIfCancellationRequested();
                if (read == 0)
                {
                    send(block.AsMemory(0, size), true);
                    return;
                }

                if (size == 1)
                    bufferedSince = Stopwatch.GetTimestamp();
                // Each read takes at most the block limit plus one byte. The extra byte starts the next block.
                int copied = Math.Min(read, limit - size);
                incoming.AsSpan(0, copied).CopyTo(block.AsSpan(size));
                size += copied;
                if (read > copied)
                {
                    send(block.AsMemory(0, size), false);
                    block[0] = incoming[copied];
                    size = 1;
                    first = false;
                    limit = block.Length;
                }
            }
        }
        finally
        {
            if (pending is not null)
            {
                readLifetime.Cancel();
                _ = ObserveReadAsync(pending);
            }
        }
    }

    /// <summary>Waits for the device's video queue to make room.</summary>
    private void WaitForQueue(int target, CancellationToken cancellation, int pollMilliseconds = 50)
    {
        var timeout = Stopwatch.StartNew();
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            if (ReadExpectedResponse(122, 9, cancellation)[8] <= target)
                return;
            if (timeout.Elapsed >= TimeSpan.FromSeconds(15))
                throw new TimeoutException("The display's H.264 queue did not drain.");
            Delay(pollMilliseconds, cancellation);
        }
    }

    /// <summary>Reads the queue depth at offset 8 of the H.264 block reply. The first byte of a firmware block reply is not checked as a command echo.</summary>
    internal static int ReadVideoBlockQueueDepth(byte[] response) => response.Length >= 9
        ? response[8]
        : throw new DeviceResponseException(DeviceResponseFailure.UnexpectedReply,
            $"The display returned a short H.264 block acknowledgement ({response.Length} bytes; expected at least 9).",
            response: response);

    /// <summary>Waits the given time, responding to cancellation.</summary>
    private static void Delay(int milliseconds, CancellationToken cancellation)
    {
        if (cancellation.WaitHandle.WaitOne(milliseconds))
            cancellation.ThrowIfCancellationRequested();
    }

    /// <summary>Queries firmware, voltage or storage information, validates it and returns the raw reply, retrying temporary read failures.</summary>
    /// <param name="command">Parameterless read-only command: firmware (10), voltage (50) or storage (100).</param>
    /// <returns>Raw reply bytes from the device that match the command.</returns>
    public byte[] ReadVerifiedQueryResponse(byte command) => ReadVerifiedQueryResponse(command, CancellationToken.None);

    /// <summary>Queries and validates a firmware, voltage or storage reply, checking for cancellation between requests.</summary>
    public byte[] ReadVerifiedQueryResponse(byte command, CancellationToken cancellation) => command switch
    {
        10 => ReadExpectedResponse(command, 40, cancellation, static data => data[8] != 0),
        50 => ReadExpectedResponse(command, 12, cancellation),
        100 => ReadExpectedResponse(command, 32, cancellation),
        _ => throw new ArgumentOutOfRangeException(nameof(command))
    };

    /// <summary>Sends a query and validates the reply's command and minimum length.</summary>
    private byte[] ReadExpectedResponse(byte command, int minimumLength, CancellationToken cancellation,
        Func<byte[], bool>? validate = null) => RetryVerifiedQuery(gate, command, minimumLength,
            () => Exchange(command, []), () => transport.TryResetOutputPipe(), cancellation, validate,
            () => transport.ReadResponse());

    /// <summary>Queries and validates the reply inside one lock, retrying or resetting the output pipe as needed.</summary>
    internal static byte[] RetryVerifiedQuery(Lock gate, byte command, int minimumLength, Func<byte[]> request,
        Action resetOutputPipe, CancellationToken cancellation, Func<byte[], bool>? validate = null,
        Func<byte[]>? readNextResponse = null)
    {
        byte[] reply = [];
        for (int attempt = 0; attempt < 3; attempt++)
        {
            cancellation.ThrowIfCancellationRequested();
            if (attempt > 0)
                Delay(100, cancellation);

            lock (gate)
            {
                cancellation.ThrowIfCancellationRequested();
                try
                {
                    reply = request();
                    // Commands such as stop playback may leave old replies, or a short packet with the same number may arrive first.
                    // Keep the session lock and keep reading, so resending the query does not pile up even more replies.
                    // Skip at most 20 old packets each time; without a matching reply, still report failure after the original three queries.
                    for (int skipped = 0; readNextResponse is not null && reply.Length > 0
                        && (reply[0] != command || reply.Length < minimumLength) && skipped < 20; skipped++)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        reply = readNextResponse();
                    }
                }
                catch (Exception ex) when (ex is IOException or Win32Exception { NativeErrorCode: 121 or 1460 })
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (attempt == 2)
                        throw;
                    // After a write timeout, recover the pipe before allowing other commands.
                    if (ex is Win32Exception)
                        resetOutputPipe();
                    continue;
                }
            }

            cancellation.ThrowIfCancellationRequested();
            if (reply.Length >= minimumLength && reply[0] == command && (validate is null || validate(reply)))
                return reply;
        }

        string lastResponse = reply.Length == 0 ? "no response bytes" : $"command {reply[0]}, {reply.Length} bytes";
        throw new DeviceResponseException(DeviceResponseFailure.UnexpectedReply,
            $"No matching response to command {command} after 3 attempts. Last response: {lastResponse}.", response: reply);
    }

    /// <summary>Sends one encrypted Win207 request and returns the raw bytes read from the IN endpoint.</summary>
    /// <param name="command">One-byte Win207 command ID, decimal or hexadecimal.</param>
    /// <param name="arguments">At most 492 bytes, copied from plaintext header offset 8. Callers must fill in the length and flags the protocol requires.</param>
    /// <param name="payload">Optional data appended after the 512-byte USB header.</param>
    /// <returns>The device's raw reply. See the command reference to interpret the status and fields.</returns>
    public byte[] ExchangeCommand(byte command, ReadOnlySpan<byte> arguments = default, ReadOnlySpan<byte> payload = default)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(arguments.Length, 492, nameof(arguments));
        return Exchange(command, payload, arguments: arguments, writePayloadLength: false);
    }

    /// <summary>Sends a command only once, skipping pending replies of other commands, without running the control operation again.</summary>
    /// <param name="command">Win207 command ID, matching the first byte of the reply.</param>
    /// <param name="arguments">Arguments written from request header offset 8.</param>
    /// <param name="payload">Data appended after the USB request header.</param>
    /// <param name="minimumLength">Minimum reply length in bytes.</param>
    /// <param name="cancellation">Cancellation token checked between reply reads.</param>
    /// <returns>Raw reply matching the command number and reaching the minimum length.</returns>
    public byte[] ExchangeMatchingCommand(byte command, byte[] arguments, byte[] payload,
        int minimumLength, CancellationToken cancellation = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(minimumLength, 1);
        lock (gate)
            return ReadMatchingReply(command, minimumLength, () => ExchangeCommand(command, arguments, payload),
                () => transport.ReadResponse(), cancellation);
    }

    internal static byte[] ReadMatchingReply(byte command, int minimumLength, Func<byte[]> send,
        Func<byte[]> readNext, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        return ReadMatchingReply(command, minimumLength, send(), readNext, cancellation);
    }

    private static byte[] ReadMatchingReply(byte command, int minimumLength, byte[] reply,
        Func<byte[]> readNext, CancellationToken cancellation)
    {
        for (int skipped = 0; ; skipped++)
        {
            cancellation.ThrowIfCancellationRequested();
            if (reply.Length >= minimumLength && reply.Length != 0 && reply[0] == command)
                return reply;
            if (skipped == 20)
                throw new DeviceResponseException(DeviceResponseFailure.UnexpectedReply,
                    $"No matching response for command {command}; skipped 20 stale packets.", response: reply);
            reply = readNext();
        }
    }

    /// <summary>Sends one unencrypted 64-byte request and returns the raw bytes read from the IN endpoint.</summary>
    /// <param name="command">Raw channel command byte, written at offset 0.</param>
    /// <param name="arguments">At most 63 bytes, written from offset 1; the remaining bytes are zero.</param>
    /// <returns>The device's raw reply.</returns>
    public byte[] ExchangeRawCommand(byte command, ReadOnlySpan<byte> arguments = default)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(arguments.Length, 63, nameof(arguments));
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            var request = new byte[64];
            request[0] = command;
            arguments.CopyTo(request.AsSpan(1));
            return transport.Exchange(request);
        }
    }

    /// <summary>Sends a device control command without media payload.</summary>
    private byte[] Command(byte command, byte value = 0, CancellationToken cancellation = default)
    {
        lock (gate)
        {
            cancellation.ThrowIfCancellationRequested();
            return Exchange(command, [], value);
        }
    }

    /// <summary>Assembles a protocol request and exchanges data with the device inside the session lock.</summary>
    private byte[] Exchange(byte command, ReadOnlySpan<byte> payload, byte value = 0, bool finalBlock = false,
        ReadOnlySpan<byte> arguments = default, bool writePayloadLength = true, bool discardReply = false,
        Action<TimeSpan, TimeSpan>? onTransfer = null, bool waitForResponse = true)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            int length = checked(HeaderSize + payload.Length);
            byte[] packet = ArrayPool<byte>.Shared.Rent(length);
            try
            {
                EncodePacketInto(packet.AsSpan(0, length), key,
                    unchecked((uint)Convert.ToInt64((DateTime.UtcNow - timestampEpoch).TotalMilliseconds)),
                    command, payload, value, finalBlock, arguments, writePayloadLength);
                if (waitForResponse)
                    return transport.Exchange(packet, length, discardReply, onTransfer);
                transport.Write(packet, length);
                return [];
            }
            finally
            {
                // Clear only the part used this time before returning the buffer.
                CryptographicOperations.ZeroMemory(packet.AsSpan(0, length));
                ArrayPool<byte>.Shared.Return(packet);
            }
        }
    }

    /// <summary>Allocates and builds a request packet with command header and payload.</summary>
    internal static byte[] EncodePacket(byte[] key, uint timestamp, byte command, ReadOnlySpan<byte> payload,
        byte value = 0, bool finalBlock = false, ReadOnlySpan<byte> arguments = default, bool writePayloadLength = true)
    {
        var packet = new byte[checked(HeaderSize + payload.Length)];
        EncodePacketInto(packet, key, timestamp, command, payload, value, finalBlock, arguments, writePayloadLength);
        return packet;
    }

    /// <summary>Writes the request packet into the caller's buffer.</summary>
    private static void EncodePacketInto(Span<byte> packet, byte[] key, uint timestamp, byte command,
        ReadOnlySpan<byte> payload, byte value, bool finalBlock, ReadOnlySpan<byte> arguments, bool writePayloadLength)
    {
        EncodeHeader(packet, key, timestamp, command, payload.Length, value, finalBlock, arguments, writePayloadLength);
        payload.CopyTo(packet[HeaderSize..]);
    }

    /// <summary>Fills and encrypts the Win207 request header.</summary>
    private static void EncodeHeader(Span<byte> packet, byte[] key, uint timestamp, byte command,
        int payloadLength, byte value, bool finalBlock, ReadOnlySpan<byte> arguments, bool writePayloadLength)
    {
        Span<byte> header = stackalloc byte[500];
        header.Clear();
        header[0] = command;
        header[2] = 0x1a;
        header[3] = 0x6d;
        BinaryPrimitives.WriteUInt32LittleEndian(header[4..], timestamp);
        if (payloadLength == 0)
            header[8] = value;
        else if (writePayloadLength)
            BinaryPrimitives.WriteInt32BigEndian(header[8..], payloadLength);
        header[12] = finalBlock ? (byte)1 : (byte)0;
        arguments.CopyTo(header[8..]);

        using var des = DES.Create();
        des.Key = key;
        des.EncryptCbc(header, key, packet[..HeaderSize], PaddingMode.PKCS7);
        packet[510] = 0xa1;
        packet[511] = 0x1a;
    }

    /// <summary>Releases the WinUSB session and clears the session's copy of the command key.</summary>
    public void Dispose()
    {
        lock (gate)
        {
            if (disposed)
                return;
            disposed = true;
            transport.Dispose();
            CryptographicOperations.ZeroMemory(key);
        }
    }
}
