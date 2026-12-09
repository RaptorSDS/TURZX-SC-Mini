namespace TURZX.WinUsbDisplay;

/// <summary>Classifies cases where no valid Win207 reply could be obtained.</summary>
public enum DeviceResponseFailure
{
    /// <summary>The input endpoint returned no data when the read completed or timed out.</summary>
    NoData,

    /// <summary>The reply does not match the verified query format.</summary>
    UnexpectedReply,

    /// <summary>The firmware reported that it cannot create the requested folder.</summary>
    DirectoryCreationFailed
}

/// <summary>A request did not receive the expected reply.</summary>
public sealed class DeviceResponseException : IOException
{
    /// <summary>Records the reply failure kind, the raw bytes and the underlying exception.</summary>
    internal DeviceResponseException(DeviceResponseFailure failure, string message, Exception? innerException = null,
        ReadOnlyMemory<byte> response = default)
        : base(message, innerException)
    {
        Failure = failure;
        Response = response;
    }

    /// <summary>Gets the reply bytes received last. Empty when there was no reply.</summary>
    public ReadOnlyMemory<byte> Response { get; }

    /// <summary>Gets the reply failure kind for programmatic checks.</summary>
    public DeviceResponseFailure Failure { get; }
}
