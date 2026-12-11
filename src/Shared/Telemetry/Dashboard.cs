using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;

namespace TURZX.StarCitizen.Bridge;

/// <summary>
/// Draws the Star Citizen screen for the 3.5-inch display (320 x 480, portrait):
/// the upper two thirds show the ship (silhouette, shield ring, flight values), the lower third the pilot.
/// Landscape (480 x 320, turned 90°): ship on the left half, pilot on the right half.
/// Static parts are drawn the same way every time and values are rounded, so the runner's tile diff
/// only sends the few tiles whose numbers actually changed.
/// </summary>
internal sealed class Dashboard : IDisposable
{
    public const int Width = 320, Height = 480;
    private const int Split = 320;   // upper two thirds: ship, lower third: pilot

    // High contrast: the display usually runs at 10 % brightness, where dark greys disappear.
    private static readonly Color Back = Color.FromArgb(0, 0, 0);
    private static readonly Color Panel = Color.FromArgb(24, 38, 54);
    private static readonly Color Line = Color.FromArgb(70, 112, 140);
    private static readonly Color Frame = Color.FromArgb(110, 160, 190);   // bar and chip frames
    private static readonly Color Track = Color.FromArgb(34, 54, 76);     // empty part of a bar
    private static readonly Color Dim = Color.FromArgb(160, 188, 208);
    private static readonly Color Text = Color.FromArgb(255, 255, 255);
    private static readonly Color Accent = Color.FromArgb(90, 220, 255);
    private static readonly Color Good = Color.FromArgb(90, 245, 150);
    private static readonly Color Warn = Color.FromArgb(255, 196, 30);
    private static readonly Color Bad = Color.FromArgb(255, 85, 85);

    private readonly ShipImages ships;
    private readonly FontFamily family;
    private readonly Font small, label, value, big, title, chip;

    public Dashboard(string? shipsFolder)
    {
        ships = new ShipImages(shipsFolder);
        family = new[] { "Bahnschrift", "Segoe UI", "Arial" }
            .Select(TryFamily).FirstOrDefault(f => f is not null) ?? FontFamily.GenericSansSerif;
        small = new Font(family, 8.5f, FontStyle.Regular, GraphicsUnit.Point);
        chip = new Font(family, 9f, FontStyle.Bold, GraphicsUnit.Point);
        label = new Font(family, 9.5f, FontStyle.Regular, GraphicsUnit.Point);
        value = new Font(family, 12f, FontStyle.Bold, GraphicsUnit.Point);
        big = new Font(family, 20f, FontStyle.Bold, GraphicsUnit.Point);
        title = new Font(family, 13f, FontStyle.Bold, GraphicsUnit.Point);
    }

    private static FontFamily? TryFamily(string name)
    {
        try { return new FontFamily(name); } catch (ArgumentException) { return null; }
    }

    /// <summary>The ship last seen, so the upper part can still show it dimmed after leaving the seat.</summary>
    private Dictionary<string, object>? lastShip;

    /// <summary>Landscape screen (90°): 480 x 320, ship on the left half, pilot on the right half.</summary>
    public const int WideWidth = 480, WideHeight = 320, Half = 240;

    public Bitmap Render(IReadOnlyDictionary<string, object> v) => Render(v, landscape: false);

    public Bitmap Render(IReadOnlyDictionary<string, object> v, bool landscape)
    {
        var bmp = new Bitmap(landscape ? WideWidth : Width, landscape ? WideHeight : Height, PixelFormat.Format32bppArgb);
        bmp.SetResolution(96, 96);   // plain pixels: readers must not rescale by DPI
        using Graphics g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.Clear(Back);

        string state = Str(v, "state") ?? "offline";
        if (state == "ship") lastShip = new Dictionary<string, object>(v, StringComparer.OrdinalIgnoreCase);

        if (state is "offline" or "menu")
        {
            DrawOffline(g, state, Str(v, "idle_hint"), bmp.Width, bmp.Height);
            return bmp;
        }

        if (landscape)
        {
            if (state == "ship") DrawShipWide(g, v, dimmed: false);
            else if (lastShip is not null) DrawShipWide(g, lastShip, dimmed: true);
            else DrawNoShip(g, Half);
            using (var pen = new Pen(Line)) g.DrawLine(pen, Half, 0, Half, WideHeight);
            DrawPilotWide(g, v);
            return bmp;
        }

        if (state == "ship") DrawShip(g, v, dimmed: false);
        else if (lastShip is not null) DrawShip(g, lastShip, dimmed: true);
        else DrawNoShip(g, Width);

        DrawPilot(g, v);
        return bmp;
    }

    // ---------------------------------------------------------------- upper two thirds: ship

    private void DrawShip(Graphics g, IReadOnlyDictionary<string, object> v, bool dimmed)
    {
        // Header: ship name and master mode.
        Fill(g, Panel, 0, 0, Width, 30);
        string name = ShipName(Str(v, "ship") ?? Str(v, "ship_class") ?? "SHIP");
        DrawText(g, Fit(g, name.ToUpperInvariant(), title, 230), title, dimmed ? Dim : Text, 8, 5);
        string mode = Str(v, "mode") ?? (Bool(v, "cruise") == true ? "CRUISE" : "");
        if (mode.Length > 0) Badge(g, mode, 312, 7, mode == "SCM" ? Warn : Accent, alignRight: true);
        HLine(g, 30);

        // Centre: silhouette inside the shield ring, hull bar below.
        var box = new Rectangle(92, 42, 136, 168);
        double? shield = Frac(v, "shield");
        Color ring = dimmed ? Line : shield is null ? Line : shield < 0.25 ? Bad : shield < 0.6 ? Warn : Accent;
        using (var pen = new Pen(Color.FromArgb(60, ring), 2f)) g.DrawEllipse(pen, box);
        if (shield is { } s && !dimmed)
            using (var pen = new Pen(ring, 5f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                if (s > 0.005) g.DrawArc(pen, box, -90, (float)(360 * Math.Clamp(s, 0, 1)));

        Rectangle inner = Rectangle.Inflate(box, -22, -26);
        ships.Draw(g, inner, v, dimmed ? Dim : Accent, dimmed);
        if (dimmed) DrawCentered(g, "NICHT AN BORD", small, Dim, box.X + box.Width / 2, box.Bottom + 2);

        // Left column: flight instruments.
        Column(g, 6, 42, "SPEED", Num(v, "speed", "0"), "m/s", dimmed, large: true);
        Column(g, 6, 96, "ALT", Distance(v, "radar_alt") ?? Distance(v, "alt") ?? "-", "", dimmed);
        Column(g, 6, 140, "HDG", Num(v, "heading", "000"), "°", dimmed);
        Column(g, 6, 184, "G", Num(v, "g", "0.0"), "", dimmed);

        // Right column: fuel bars.
        VBar(g, 246, 46, "H2", Frac(v, "h2"), dimmed);
        VBar(g, 284, 46, "QT", Frac(v, "qt"), dimmed);

        // Shield and hull bars.
        HBar(g, 8, 232, 148, "SHIELD", Frac(v, "shield"), dimmed);
        HBar(g, 164, 232, 148, "HULL", Frac(v, "hull"), dimmed);

        // Status chips.
        int x = 8;
        x = Chip(g, x, 266, "GEAR " + (Str(v, "gear") ?? "-"), Str(v, "gear") == "DOWN" ? Good : Dim, dimmed);
        x = Chip(g, x, 266, "LIGHT", Bool(v, "lights") == true ? Accent : Dim, dimmed);
        x = Chip(g, x, 266, Bool(v, "coupled") == false ? "DECOUPL." : "COUPLED", Bool(v, "coupled") == false ? Warn : Dim, dimmed);
        x = Chip(g, x, 266, $"CM {Num(v, "decoys", "0")}/{Num(v, "noise", "0")}", Dim, dimmed);
        // The telemetry has no autopilot field; cruise control (IFCS cruise mode) is the closest.
        Chip(g, x, 266, "CRUISE", Bool(v, "cruise") == true ? Accent : Dim, dimmed);

        // Warning lights.
        // Warning lights: major (red, with "!") first, then minor ones in amber, like the cockpit shows them.
        string major = Str(v, "warnings_major") ?? "";
        string minor = Str(v, "warnings_minor") ?? (major.Length == 0 ? Str(v, "warnings") ?? "" : "");
        if (!dimmed && (major.Length > 0 || minor.Length > 0))
        {
            float wx = 8;
            if (major.Length > 0)
            {
                string text = Fit(g, "! " + major, value, 304);
                DrawText(g, text, value, Bad, wx, 292);
                wx += g.MeasureString(text, value).Width + 6;   // GDI+ drops a trailing space, so add the gap by hand
            }
            if (minor.Length > 0 && wx < 300)
                DrawText(g, Fit(g, minor, value, (int)(312 - wx)), value, Warn, wx, 292);
        }
        else
            DrawText(g, Str(v, "maker") is { Length: > 0 } maker ? Fit(g, maker.ToUpperInvariant(), small, 304) : "", small, Dim, 8, 296);
    }

    /// <summary>4.10 sends the entity name, e.g. GLSN_Shiv_927340982679: drop the maker code and the id -> "Shiv".</summary>
    internal static string ShipName(string raw)
    {
        var parts = raw.Split('_', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (parts.Count > 1 && parts[^1].All(char.IsDigit)) parts.RemoveAt(parts.Count - 1);
        if (parts.Count > 1 && parts[0].Length <= 4 && parts[0].All(char.IsUpper)) parts.RemoveAt(0);
        return parts.Count == 0 ? raw : string.Join(' ', parts);
    }

    private void DrawNoShip(Graphics g, int width)
    {
        Fill(g, Panel, 0, 0, width, 30);
        DrawText(g, "KEIN SCHIFF", title, Dim, 8, 5);
        HLine(g, 30, 0, width);
        DrawCentered(g, "zu Fuß unterwegs", label, Dim, width / 2, 150);
    }

    // ---------------------------------------------------------------- landscape: ship left, pilot right

    private void DrawShipWide(Graphics g, IReadOnlyDictionary<string, object> v, bool dimmed)
    {
        const int w = Half;
        Fill(g, Panel, 0, 0, w, 30);
        string name = ShipName(Str(v, "ship") ?? Str(v, "ship_class") ?? "SHIP");
        string mode = Str(v, "mode") ?? (Bool(v, "cruise") == true ? "CRUISE" : "");
        int badge = mode.Length > 0 ? (int)Math.Ceiling(g.MeasureString(mode, label).Width) + 14 : 0;
        DrawText(g, Fit(g, name.ToUpperInvariant(), title, w - 16 - badge), title, dimmed ? Dim : Text, 6, 5);
        if (mode.Length > 0) Badge(g, mode, w - 6, 7, mode == "SCM" ? Warn : Accent, alignRight: true);
        HLine(g, 30, 0, w);

        // Ship in the shield ring on the left, flight values beside it.
        var box = new Rectangle(6, 38, 104, 128);
        double? shield = Frac(v, "shield");
        Color ring = dimmed ? Line : shield is null ? Line : shield < 0.25 ? Bad : shield < 0.6 ? Warn : Accent;
        using (var pen = new Pen(Color.FromArgb(60, ring), 2f)) g.DrawEllipse(pen, box);
        if (shield is { } s && !dimmed)
            using (var pen = new Pen(ring, 5f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                if (s > 0.005) g.DrawArc(pen, box, -90, (float)(360 * Math.Clamp(s, 0, 1)));
        ships.Draw(g, Rectangle.Inflate(box, -17, -20), v, dimmed ? Dim : Accent, dimmed);
        if (dimmed) DrawCentered(g, "NICHT AN BORD", small, Dim, box.X + box.Width / 2, box.Bottom - 17);

        Column(g, 122, 36, "SPEED", Num(v, "speed", "0"), "m/s", dimmed, large: true);
        Column(g, 122, 84, "ALT", Distance(v, "radar_alt") ?? Distance(v, "alt") ?? "-", "", dimmed);
        Column(g, 122, 124, "HDG", Num(v, "heading", "000"), "°", dimmed, width: 50);
        Column(g, 182, 124, "G", Num(v, "g", "0.0"), "", dimmed, width: 52);

        HBar(g, 6, 172, 110, "H2", Frac(v, "h2"), dimmed);
        HBar(g, 124, 172, 110, "QT", Frac(v, "qt"), dimmed);
        HBar(g, 6, 204, 110, "SHIELD", Frac(v, "shield"), dimmed);
        HBar(g, 124, 204, 110, "HULL", Frac(v, "hull"), dimmed);

        int x = 6;
        x = Chip(g, x, 238, "GEAR " + (Str(v, "gear") ?? "-"), Str(v, "gear") == "DOWN" ? Good : Dim, dimmed);
        x = Chip(g, x, 238, "LIGHT", Bool(v, "lights") == true ? Accent : Dim, dimmed);
        Chip(g, x, 238, Bool(v, "coupled") == false ? "DECOUPL." : "COUPLED", Bool(v, "coupled") == false ? Warn : Dim, dimmed);
        x = Chip(g, 6, 262, $"CM {Num(v, "decoys", "0")}/{Num(v, "noise", "0")}", Dim, dimmed);
        Chip(g, x, 262, "CRUISE", Bool(v, "cruise") == true ? Accent : Dim, dimmed);

        string major = Str(v, "warnings_major") ?? "";
        string minor = Str(v, "warnings_minor") ?? (major.Length == 0 ? Str(v, "warnings") ?? "" : "");
        if (!dimmed && (major.Length > 0 || minor.Length > 0))
        {
            float wx = 6;
            if (major.Length > 0)
            {
                string text = Fit(g, "! " + major, value, w - 12);
                DrawText(g, text, value, Bad, wx, 290);
                wx += g.MeasureString(text, value).Width + 6;   // GDI+ drops a trailing space, so add the gap by hand
            }
            if (minor.Length > 0 && wx < w - 20)
                DrawText(g, Fit(g, minor, value, (int)(w - 6 - wx)), value, Warn, wx, 290);
        }
        else
            DrawText(g, Str(v, "maker") is { Length: > 0 } maker ? Fit(g, maker.ToUpperInvariant(), small, w - 12) : "", small, Dim, 6, 294);
    }

    private void DrawPilotWide(Graphics g, IReadOnlyDictionary<string, object> v)
    {
        const int x0 = Half + 8, right = WideWidth - 8, w = right - x0;
        Fill(g, Panel, Half + 1, 0, WideWidth - Half - 1, 30);
        HLine(g, 30, Half, WideWidth);
        string who = string.Join("  ", new[] { Str(v, "loco"), Str(v, "role") }.Where(s => s is { Length: > 0 } && s != "-"));
        DrawText(g, Fit(g, who.Length > 0 ? who : "PILOT", value, w), value, Text, x0, 6);

        if (v.TryGetValue("uec", out object? uec) && uec is long credits)
        {
            DrawText(g, "aUEC", small, Dim, x0, 38);
            DrawRight(g, credits.ToString("N0", CultureInfo.CurrentCulture), value, Warn, right, 36);
        }

        HBar(g, x0, 62, w, "HEALTH", Frac(v, "hp"), false);
        HBar(g, x0, 96, w, "O2", Frac(v, "o2"), false);
        HBar(g, x0, 130, w, "FOOD", Frac(v, "food"), false);
        HBar(g, x0, 164, w, "WATER", Frac(v, "water"), false);

        // Temperature, pulse and air large; the last event small below them.
        const int y = 200;
        string temp = v.TryGetValue("ext_temp", out object? t) && t is double d ? d.ToString("0", CultureInfo.CurrentCulture) + "°" : "-";
        DrawText(g, "TEMP", small, Dim, x0, y);
        DrawText(g, Fit(g, temp, big, 66), big, Text, x0, y + 12);
        DrawText(g, "PULS", small, Dim, x0 + 72, y);
        DrawText(g, Fit(g, Num(v, "heart", "0"), big, 66), big, Text, x0 + 72, y + 12);
        DrawText(g, "LUFT", small, Dim, x0 + 144, y);
        bool? air = Bool(v, "air");
        DrawText(g, Fit(g, air is null ? "-" : air.Value ? "OK" : "KEINE", big, w - 144), big, air == false ? Bad : Good, x0 + 144, y + 12);

        string? ev = Str(v, "event");
        if (ev is not null)
        {
            HLine(g, 262, Half, WideWidth);
            DrawCentered(g, Fit(g, ev, value, w), value, ev is "DEAD" or "DOWNED" ? Bad : Warn, (Half + WideWidth) / 2, 276);
        }
    }

    // ---------------------------------------------------------------- lower third: pilot

    private void DrawPilot(Graphics g, IReadOnlyDictionary<string, object> v)
    {
        Fill(g, Panel, 0, Split, Width, 26);
        HLine(g, Split);
        string who = string.Join("  ", new[] { Str(v, "loco"), Str(v, "role") }.Where(s => s is { Length: > 0 } && s != "-"));
        DrawText(g, who.Length > 0 ? who : "PILOT", value, Text, 8, Split + 4);
        if (v.TryGetValue("uec", out object? uec) && uec is long credits)
            DrawRight(g, credits.ToString("N0", CultureInfo.CurrentCulture) + " aUEC", value, Warn, 312, Split + 4);

        HBar(g, 8, Split + 34, 148, "HEALTH", Frac(v, "hp"), false);
        HBar(g, 164, Split + 34, 148, "O2", Frac(v, "o2"), false);
        HBar(g, 8, Split + 70, 148, "FOOD", Frac(v, "food"), false);
        HBar(g, 164, Split + 70, 148, "WATER", Frac(v, "water"), false);

        int y = Split + 108;
        string temp = v.TryGetValue("ext_temp", out object? t) && t is double d ? d.ToString("0", CultureInfo.CurrentCulture) + "°" : "-";
        DrawText(g, "TEMP", small, Dim, 8, y);
        DrawText(g, temp, value, Text, 8, y + 12);
        DrawText(g, "PULS", small, Dim, 80, y);
        DrawText(g, Num(v, "heart", "0"), value, Text, 80, y + 12);
        DrawText(g, "LUFT", small, Dim, 152, y);
        bool? air = Bool(v, "air");
        DrawText(g, air is null ? "-" : air.Value ? "OK" : "KEINE", value, air == false ? Bad : Good, 152, y + 12);
        string? ev = Str(v, "event");
        DrawRight(g, Fit(g, ev ?? "", value, 100), value, ev is "DEAD" or "DOWNED" ? Bad : Warn, 312, y + 12);
    }

    private void DrawOffline(Graphics g, string state, string? hint, int width, int height)
    {
        int cx = width / 2, cy = height / 2;
        using (var pen = new Pen(Frame, 2f)) g.DrawEllipse(pen, cx - 80, cy - 80, 160, 160);
        DrawCentered(g, "STAR CITIZEN", title, Text, cx, cy - 16);
        DrawCentered(g, state == "menu" ? "warte auf Spawn" : "offline", label, Accent, cx, cy + 8);
        // SC API idle timer: changes only at 15/10/5/3 min, so the display gets a new tile only then.
        if (hint is not null) DrawCentered(g, hint, label, Warn, cx, Math.Min(cy + 100, height - 24));
    }

    // ---------------------------------------------------------------- building blocks

    private void Column(Graphics g, int x, int y, string caption, string text, string unit, bool dimmed, bool large = false, int width = 80)
    {
        DrawText(g, caption, small, Dim, x, y);
        Font f = large ? big : value;
        string shown = Fit(g, text, f, width);
        DrawText(g, shown, f, dimmed ? Dim : Text, x, y + 12);
        // Unit right after the number, on its baseline, so it never crowds the next caption.
        if (unit.Length > 0)
            DrawText(g, unit, small, Dim, x + g.MeasureString(shown, f).Width - 4, unit == "°" ? y + 12 : y + (large ? 28 : 20));
    }

    private void VBar(Graphics g, int x, int y, string caption, double? fraction, bool dimmed)
    {
        const int w = 22, h = 150;
        DrawCentered(g, caption, small, Dim, x + w / 2, y);
        var frame = new Rectangle(x, y + 16, w, h);
        Fill(g, Track, frame.X, frame.Y, w, h);
        if (fraction is { } f)
        {
            int filled = (int)Math.Round(h * Math.Clamp(f, 0, 1));
            Fill(g, dimmed ? Dim : LevelColor(f), x, frame.Bottom - filled, w, filled);
        }
        using (var pen = new Pen(Frame)) g.DrawRectangle(pen, frame);
        DrawCentered(g, Percent(fraction), small, dimmed ? Dim : Text, x + w / 2, frame.Bottom + 3);
    }

    private void HBar(Graphics g, int x, int y, int w, string caption, double? fraction, bool dimmed)
    {
        DrawText(g, caption, small, Dim, x, y);
        DrawRight(g, Percent(fraction), small, dimmed ? Dim : Text, x + w, y);
        var frame = new Rectangle(x, y + 15, w, 10);
        Fill(g, Track, frame.X, frame.Y, w, frame.Height);
        if (fraction is { } f)
            Fill(g, dimmed ? Dim : LevelColor(f), x, frame.Y, (int)Math.Round(w * Math.Clamp(f, 0, 1)), frame.Height);
        using var pen = new Pen(Frame);
        g.DrawRectangle(pen, frame);
    }

    /// <summary>
    /// Status chip. Active (a colour other than Dim): filled in that colour with black bold text, readable at low
    /// backlight. Inactive: dark panel, light frame and near-white text. Not on board: all dimmed.
    /// </summary>
    private int Chip(Graphics g, int x, int y, string text, Color color, bool dimmed)
    {
        const int h = 20;
        bool active = !dimmed && color != Dim;
        int w = (int)Math.Ceiling(g.MeasureString(text, chip).Width) + 5;
        Fill(g, active ? color : dimmed ? Back : Panel, x, y, w, h);
        using (var pen = new Pen(active ? color : dimmed ? Line : Frame)) g.DrawRectangle(pen, x, y, w, h);
        DrawText(g, text, chip, active ? Back : dimmed ? Dim : ChipText, x + 2.5f, y + 3);
        return x + w + 3;
    }

    private static readonly Color ChipText = Color.FromArgb(225, 236, 245);

    private void Badge(Graphics g, string text, int x, int y, Color color, bool alignRight)
    {
        int w = (int)Math.Ceiling(g.MeasureString(text, label).Width) + 8;
        if (alignRight) x -= w;
        Fill(g, color, x, y, w, 17);
        DrawText(g, text, label, Back, x + 4, y + 1);
    }

    private static Color LevelColor(double f) => f < 0.25 ? Bad : f < 0.5 ? Warn : Good;

    private static void Fill(Graphics g, Color c, int x, int y, int w, int h)
    {
        if (w <= 0 || h <= 0) return;
        using var brush = new SolidBrush(c);
        g.FillRectangle(brush, x, y, w, h);
    }

    private static void HLine(Graphics g, int y) => HLine(g, y, 0, Width);

    private static void HLine(Graphics g, int y, int x0, int x1)
    {
        using var pen = new Pen(Line);
        g.DrawLine(pen, x0, y, x1, y);
    }

    private static void DrawText(Graphics g, string s, Font f, Color c, float x, float y)
    {
        using var brush = new SolidBrush(c);
        g.DrawString(s, f, brush, x, y);
    }

    private static void DrawRight(Graphics g, string s, Font f, Color c, float right, float y) =>
        DrawText(g, s, f, c, right - g.MeasureString(s, f).Width, y);

    private static void DrawCentered(Graphics g, string s, Font f, Color c, float centre, float y) =>
        DrawText(g, s, f, c, centre - g.MeasureString(s, f).Width / 2, y);

    private static string Fit(Graphics g, string s, Font f, float width)
    {
        if (g.MeasureString(s, f).Width <= width) return s;
        while (s.Length > 1 && g.MeasureString(s + "…", f).Width > width) s = s[..^1];
        return s.TrimEnd() + "…";
    }

    // ---------------------------------------------------------------- values

    private static string? Str(IReadOnlyDictionary<string, object> v, string key) =>
        v.TryGetValue(key, out object? o) && o is string s && s.Length > 0 ? s : null;

    private static bool? Bool(IReadOnlyDictionary<string, object> v, string key) =>
        v.TryGetValue(key, out object? o) && o is bool b ? b : null;

    private static string Num(IReadOnlyDictionary<string, object> v, string key, string format) =>
        v.TryGetValue(key, out object? o) ? o switch
        {
            double d => d.ToString(format, CultureInfo.CurrentCulture),
            long l => l.ToString(format, CultureInfo.CurrentCulture),
            _ => "-",
        } : "-";

    /// <summary>0-1 fraction; values above 1.5 are taken as 0-100 percent, since the game does not document its units.</summary>
    private static double? Frac(IReadOnlyDictionary<string, object> v, string key)
    {
        if (!v.TryGetValue(key, out object? o) || o is not double d || double.IsNaN(d)) return null;
        return Math.Clamp(d > 1.5 ? d / 100 : d, 0, 1);
    }

    private static string Percent(double? f) => f is { } x ? Math.Round(x * 100).ToString("0", CultureInfo.CurrentCulture) + "%" : "-";

    private static string? Distance(IReadOnlyDictionary<string, object> v, string key)
    {
        if (!v.TryGetValue(key, out object? o) || o is not double m) return null;
        return Math.Abs(m) >= 10000 ? (m / 1000).ToString("0", CultureInfo.CurrentCulture) + " km"
             : m.ToString("0", CultureInfo.CurrentCulture) + " m";
    }

    public void Dispose()
    {
        ships.Dispose();
        small.Dispose(); label.Dispose(); value.Dispose(); big.Dispose(); title.Dispose(); chip.Dispose();
    }
}
