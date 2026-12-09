using System.ComponentModel;

namespace TURZX.WinUsbDisplay;

/// <summary>Windows sharing or access error while opening a display device.</summary>
public enum DisplayOpenFailure
{
    /// <summary>The display device is used by another session, or Windows reports a sharing violation.</summary>
    InUse,
    /// <summary>Windows denied access to the device interface.</summary>
    AccessDenied
}

/// <summary>Reports the specific reason opening a display device session failed.</summary>
public sealed class DisplayOpenException : Win32Exception
{
    /// <summary>Gets the reason the display device could not be opened.</summary>
    public DisplayOpenFailure Failure { get; }

    /// <summary>Links a Windows open error to the SDK's error classification.</summary>
    private DisplayOpenException(Win32Exception error, DisplayOpenFailure failure)
        : base(error.NativeErrorCode, error.Message) => Failure = failure;

    /// <summary>Turns sharing violations and access denials into exceptions callers can recognize.</summary>
    internal static Win32Exception Classify(Win32Exception error) => error.NativeErrorCode switch
    {
        32 => new DisplayOpenException(error, DisplayOpenFailure.InUse),
        5 => new DisplayOpenException(error, DisplayOpenFailure.AccessDenied),
        _ => error
    };
}
