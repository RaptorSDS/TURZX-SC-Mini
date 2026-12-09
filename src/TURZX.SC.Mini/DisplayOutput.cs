using System.Drawing;
using TURZX.NativeTheme.Runner;
using TURZX.WinUsbDisplay.Studio.NativeTheme;

namespace TURZX.StarCitizen.Mini;

/// <summary>
/// Feeds one display on its own thread: opens the port, sends the whole screen once (about 30 s on a Turzx),
/// then only the tiles that changed. When the port is missing or busy it tries again every few seconds,
/// so a display plugged in later starts by itself.
/// </summary>
internal sealed class DisplayOutput : IDisposable
{
    private static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(5);

    private readonly string name;
    private readonly Lock gate = new();
    private readonly AutoResetEvent signal = new(false);
    private readonly Thread thread;
    private DisplaySlot slot;
    private Bitmap? pending;
    private bool restart, brightnessChanged, stopping;

    internal string Status { get; private set; } = "Aus";
    internal event Action? StatusChanged;

    internal DisplayOutput(string name, DisplaySlot slot)
    {
        this.name = name;
        this.slot = slot.Copy();
        thread = new Thread(Run) { IsBackground = true, Name = name };
        thread.Start();
    }

    /// <summary>New port, protocol or orientation: close and open again with these settings.</summary>
    internal void Apply(DisplaySlot settings)
    {
        lock (gate)
        {
            slot = settings.Copy();
            restart = true;
            pending?.Dispose();   // may still be in the old orientation
            pending = null;
        }
        signal.Set();
    }

    /// <summary>Only the backlight: changed on the open port, nothing resent.</summary>
    internal void SetBrightness(int percent)
    {
        lock (gate) { slot.Brightness = percent; brightnessChanged = true; }
        signal.Set();
    }

    /// <summary>Whether this display wants the landscape screen (480 x 320).</summary>
    internal bool Landscape
    {
        get { lock (gate) return slot.Landscape; }
    }

    /// <summary>The newest screen; the display takes a copy when it is ready for it.</summary>
    internal void Show(Bitmap frame)
    {
        var copy = new Bitmap(frame);
        lock (gate)
        {
            if (slot.Landscape != frame.Width > frame.Height)
            {
                copy.Dispose();   // rendered before the orientation changed
                return;
            }
            pending?.Dispose();
            pending = copy;
        }
        signal.Set();
    }

    private Bitmap? TakePending()
    {
        lock (gate)
        {
            Bitmap? frame = pending;
            pending = null;
            return frame;
        }
    }

    private void Run()
    {
        while (true)
        {
            DisplaySlot current;
            lock (gate)
            {
                if (stopping) return;
                current = slot.Copy();
                restart = brightnessChanged = false;
            }
            if (current.Port.Length == 0)
            {
                SetStatus("Aus");
                signal.WaitOne();
                continue;
            }
            Play(current);
            lock (gate)
                if (stopping) return;
            if (!restart)
                signal.WaitOne(RetryAfter);
        }
    }

    private void Play(DisplaySlot settings)
    {
        (NativeThemeProtocol protocol, string? problem) = settings.Resolve();
        if (problem is not null)
        {
            SetStatus($"Fehler: {problem}");
            return;
        }
        string label = WinUsbScaledSession.IsUsbPort(settings.Port)
            ? WinUsbScaledSession.Label(settings.Port)
            : $"{settings.Port} {PortIdentity.Name(protocol)}";
        Bitmap? shown = null;
        try
        {
            // Wait for the first screen, so there is something to send right after the start sequence.
            while ((shown = TakePending()) is null)
            {
                signal.WaitOne(500);
                lock (gate)
                    if (stopping || restart) return;
            }
            SetStatus($"verbinde {label}…");
            using INativeThemeDisplaySession session = NativeThemeDisplaySession.Open(protocol, settings.Port);
            session.Start(shown.Width > shown.Height, settings.Invert, shown.Width, shown.Height, settings.BrightnessByte);
            SetStatus($"sende Bild an {label}…");
            session.SendFrame(shown);
            SetStatus($"läuft ({label})");

            while (true)
            {
                signal.WaitOne(1000);
                bool newBrightness;
                int brightness;
                lock (gate)
                {
                    if (stopping || restart) break;
                    newBrightness = brightnessChanged;
                    brightnessChanged = false;
                    brightness = slot.Brightness;
                }
                if (newBrightness)
                    session.SetBrightness((byte)(Math.Clamp(brightness, 0, 100) * 255 / 100));
                if (TakePending() is not { } next)
                    continue;
                if (next.Size != shown.Size)
                {
                    // Orientation changed under way: open again with the new size.
                    next.Dispose();
                    lock (gate) restart = true;
                    break;
                }
                IReadOnlyList<Rectangle> changed = NativeThemeFrameDiff.FindRegions(shown, next);
                if (session.SendsWholeFrames)
                {
                    if (changed.Count > 0)
                        session.SendFrame(next);   // USB display: whole frame, scaled up
                }
                else
                    foreach (Rectangle region in changed)
                        session.SendRegion(next, region);
                shown.Dispose();
                shown = next;
            }
        }
        catch (UnauthorizedAccessException)
        {
            SetStatus($"Fehler: {settings.Port} ist belegt (Runner oder UsbMonitor offen?)");
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or ArgumentException
            or TimeoutException or InvalidDataException or NotSupportedException or System.ComponentModel.Win32Exception)
        {
            SetStatus($"Fehler {settings.Port}: {error.Message}");
        }
        finally
        {
            shown?.Dispose();
        }
    }

    private void SetStatus(string status)
    {
        if (status == Status) return;
        Status = status;
        StatusChanged?.Invoke();
    }

    public void Dispose()
    {
        lock (gate) stopping = true;
        signal.Set();
        thread.Join(TimeSpan.FromSeconds(3));
        lock (gate)
        {
            pending?.Dispose();
            pending = null;
        }
    }

    public override string ToString() => $"{name}: {Status}";
}
