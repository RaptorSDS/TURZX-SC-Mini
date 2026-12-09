namespace TURZX.WinUsbDisplay;

/// <summary>The host ended the video transfer, but the device stop command failed.</summary>
public sealed class PlaybackStopException : IOException
{
    internal PlaybackStopException(Exception stopFailure)
        : base("Video transmission ended, but the display did not confirm that playback stopped.", stopFailure)
    {
    }
}
