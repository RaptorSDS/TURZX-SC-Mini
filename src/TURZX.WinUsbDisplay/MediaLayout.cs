namespace TURZX.WinUsbDisplay;

/// <summary>Describes the scale and position of media on the device canvas.</summary>
/// <param name="Fill">When true, fills the canvas proportionally and crops; when false, scales proportionally to fit inside.</param>
/// <param name="OffsetX">Horizontal offset in device pixels; positive moves right.</param>
/// <param name="OffsetY">Vertical offset in device pixels; positive moves down.</param>
public sealed record MediaLayout(bool Fill = false, int OffsetX = 0, int OffsetY = 0)
{
    /// <summary>Gets the default proportional centred layout without offset.</summary>
    public static MediaLayout Default { get; } = new();

    /// <summary>Scale relative to the fitted or filled size, from 25% to 400%.</summary>
    public int ZoomPercent { get; init; } = 100;

    /// <summary>Gets the scale factor around the canvas centre, clamped to the valid range.</summary>
    public double ZoomFactor => Math.Clamp(ZoomPercent, 25, 400) / 100d;

    /// <summary>Whether the layout is the default proportional centred layout without offset or extra scale.</summary>
    public bool IsDefault => !Fill && OffsetX == 0 && OffsetY == 0 && ZoomFactor == 1;
}
