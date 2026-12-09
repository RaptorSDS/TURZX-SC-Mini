using System.Drawing;
using System.Drawing.Drawing2D;

namespace TURZX.StarCitizen.Bridge;

/// <summary>
/// Picks the picture for the current ship. A PNG in the ships folder wins: it is looked up by class name
/// (e.g. AEGS_Gladius.png, then AEGS.png for every Aegis ship) or by ship name. Otherwise a simple
/// top-down silhouette is drawn for the kind of ship, guessed from its name.
/// </summary>
internal sealed class ShipImages(string? folder) : IDisposable
{
    private readonly Dictionary<string, Bitmap?> cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly (Dictionary<string, ShipKind> Classes, Dictionary<string, ShipKind> Names) table = LoadTable(folder);

    public void Draw(Graphics g, Rectangle box, IReadOnlyDictionary<string, object> v, Color color, bool dimmed = false)
    {
        string className = Get(v, "ship_class");
        string name = Get(v, "ship");
        if (FindPicture(className, name) is { } picture)
        {
            DrawPicture(g, picture, box, dimmed);
            return;
        }
        ShipKind kind = Lookup(className, name) ?? Kind(className + " " + name, Get(v, "vehicle_type"));
        if (KindPicture(kind) is { } kindPicture)
        {
            DrawPicture(g, kindPicture, box, dimmed);
            return;
        }
        DrawOutline(g, Silhouette(kind), box, color);
    }

    /// <summary>
    /// ship-kinds.json (tools/update-ship-kinds.ps1): every ship of the game by class name and display name.
    /// The class is tried whole, then without trailing parts (AEGS_Gladius_Pirate -> AEGS_Gladius), then the name.
    /// </summary>
    private ShipKind? Lookup(string className, string name)
    {
        string c = className;
        while (c.Length > 0)
        {
            if (table.Classes.TryGetValue(c, out ShipKind k)) return k;
            int cut = c.LastIndexOf('_');
            if (cut <= 0) break;
            c = c[..cut];
        }
        return name.Length > 0 && table.Names.TryGetValue(name, out ShipKind byName) ? byName : null;
    }

    private static (Dictionary<string, ShipKind>, Dictionary<string, ShipKind>) LoadTable(string? folder)
    {
        var classes = new Dictionary<string, ShipKind>(StringComparer.OrdinalIgnoreCase);
        var names = new Dictionary<string, ShipKind>(StringComparer.OrdinalIgnoreCase);
        string file = string.IsNullOrEmpty(folder) ? "" : Path.Combine(folder, "ship-kinds.json");
        if (!File.Exists(file)) return (classes, names);
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(file));
            void Read(string section, Dictionary<string, ShipKind> into)
            {
                if (!doc.RootElement.TryGetProperty(section, out var items)) return;
                foreach (var item in items.EnumerateObject())
                    if (Enum.TryParse(item.Value.GetString(), ignoreCase: true, out ShipKind kind))
                        into[item.Name] = kind;
            }
            Read("classes", classes);
            Read("names", names);
        }
        catch (Exception e) when (e is IOException or System.Text.Json.JsonException or InvalidOperationException)
        {
            Console.Error.WriteLine($"ship-kinds.json not read: {e.Message}");
        }
        return (classes, names);
    }

    /// <summary>The generated picture for a kind of ship (_fighter.png ... _ground.png, see --make-ship-art), or null.</summary>
    private Bitmap? KindPicture(ShipKind kind)
    {
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return null;
        string key = "_" + kind.ToString().ToLowerInvariant();
        if (cache.TryGetValue(key, out Bitmap? hit)) return hit;
        Bitmap? loaded = null;
        string path = Path.Combine(folder, key + ".png");
        if (File.Exists(path))
        {
            try
            {
                using var file = new Bitmap(path);
                loaded = new Bitmap(file);   // copy, so the file is not kept locked
            }
            catch (ArgumentException) { }
        }
        cache[key] = loaded;
        return loaded;
    }

    private static string Get(IReadOnlyDictionary<string, object> v, string key) =>
        v.TryGetValue(key, out object? o) && o is string s ? s : "";

    private Bitmap? FindPicture(string className, string name)
    {
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return null;
        var candidates = new List<string>();
        string[] parts = className.Split('_', StringSplitOptions.RemoveEmptyEntries);
        for (int n = parts.Length; n > 0; n--) candidates.Add(string.Join('_', parts.Take(n)));
        if (name.Length > 0) candidates.Insert(Math.Min(1, candidates.Count), name);

        foreach (string candidate in candidates)
        {
            if (cache.TryGetValue(candidate, out Bitmap? hit)) { if (hit is not null) return hit; continue; }
            Bitmap? loaded = null;
            foreach (string ext in new[] { ".png", ".jpg", ".bmp" })
            {
                string path = Path.Combine(folder, Sanitize(candidate) + ext);
                if (!File.Exists(path)) continue;
                try
                {
                    using var file = new Bitmap(path);
                    loaded = new Bitmap(file);   // copy, so the file is not kept locked
                }
                catch (ArgumentException) { }
                break;
            }
            cache[candidate] = loaded;
            if (loaded is not null) return loaded;
        }
        return null;
    }

    private static string Sanitize(string s) =>
        string.Concat(s.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim();

    private static void DrawPicture(Graphics g, Bitmap picture, Rectangle box, bool dimmed)
    {
        float scale = Math.Min((float)box.Width / picture.Width, (float)box.Height / picture.Height);
        float w = picture.Width * scale, h = picture.Height * scale;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        var dest = Rectangle.Round(new RectangleF(box.X + (box.Width - w) / 2, box.Y + (box.Height - h) / 2, w, h));
        if (!dimmed)
        {
            g.DrawImage(picture, dest);
            return;
        }
        // Not on board: grey and faded, like the drawn silhouette.
        using var attributes = new System.Drawing.Imaging.ImageAttributes();
        attributes.SetColorMatrix(new System.Drawing.Imaging.ColorMatrix(
        [
            [0.3f, 0.3f, 0.3f, 0, 0],
            [0.5f, 0.5f, 0.5f, 0, 0],
            [0.2f, 0.2f, 0.2f, 0, 0],
            [0, 0, 0, 0.7f, 0],   // still visible at low display brightness
            [0, 0, 0, 0, 1],
        ]));
        g.DrawImage(picture, dest, 0, 0, picture.Width, picture.Height, GraphicsUnit.Pixel, attributes);
    }

    private static void DrawOutline(Graphics g, PointF[] unit, Rectangle box, Color color)
    {
        float scale = Math.Min(box.Width, box.Height) / 2f;
        float cx = box.X + box.Width / 2f, cy = box.Y + box.Height / 2f;
        PointF[] points = unit.Select(p => new PointF(cx + p.X * scale, cy + p.Y * scale)).ToArray();
        using var path = new GraphicsPath();
        path.AddPolygon(points);
        using (var fill = new SolidBrush(Color.FromArgb(70, color))) g.FillPath(fill, path);
        using (var pen = new Pen(color, 2f) { LineJoin = LineJoin.Round }) g.DrawPath(pen, path);
        // Cockpit glass.
        using var glass = new SolidBrush(color);
        g.FillEllipse(glass, cx - scale * 0.08f, cy - scale * 0.62f, scale * 0.16f, scale * 0.26f);
    }

    private enum ShipKind { Fighter, Heavy, Starter, Freighter, Large, Ground, Mining, Salvage, Bomber, Dropship, Bike, Hull, Xian, Vanduul, Capital, Medical, Explorer, Tank }

    // First match wins, so the more specific kinds come first.
    private static readonly (ShipKind Kind, string[] Words)[] Keywords =
    [
        (ShipKind.Bike, ["nox", "dragonfly", "pulse", "x1", "hoverbike"]),
        (ShipKind.Tank, ["nova", "storm", "ballista", "centurion", "cyclone_aa", "cyclone_mt", "cyclone_tr", "mdc"]),
        (ShipKind.Ground, ["cyclone", "ursa", "rover", "ptv", "mule", "spartan", "lynx", "roc", "tumbril", "greycat", "stv", "csv", "hovercar"]),
        (ShipKind.Hull, ["hull_a", "hull_b", "hull_c", "hull_d", "hull_e", "hull a", "hull b", "hull c", "hull d", "hull e"]),
        (ShipKind.Xian, ["khartu", "santok", "san'tok", "syulen", "railen", "aopoa", "xian", "xian_", "xi'an", "hyun"]),
        (ShipKind.Vanduul, ["vanduul", "glaive", "blade", "scythe"]),
        (ShipKind.Mining, ["prospector", "mole", "arrastra", "golem", "orion"]),
        (ShipKind.Salvage, ["vulture", "reclaimer", "fortune", "salvation"]),
        (ShipKind.Bomber, ["eclipse", "retaliator", "harbinger", "gladiator", "liberator_bomber"]),
        (ShipKind.Medical, ["apollo", "cutlass_red", "terrapin_medic", "c8r", "medivac"]),
        (ShipKind.Dropship, ["valkyrie", "redeemer", "prowler", "cutlass_steel", "hoplite"]),
        (ShipKind.Capital, ["idris", "javelin", "polaris", "liberator", "kraken", "bengal"]),
        (ShipKind.Explorer, ["600i", "890", "400i", "300i", "carrack", "85x", "phoenix", "aquila", "corsair", "rambler"]),
        (ShipKind.Large, ["hammerhead", "900", "endeavor", "pioneer", "galaxy", "perseus", "nautilus", "ironclad", "e1000"]),
        (ShipKind.Freighter, ["freelancer", "caterpillar", "constellation", "c2", "m2", "a2", "hercules", "raft", "cutlass", "starfarer", "mercury", "msr", "zeus", "spirit", "c1", "mpuv", "argo", "srv", "nomad", "cutter", "starlancer", "hermes", "intrepid", "expanse"]),
        (ShipKind.Starter, ["aurora", "mustang", "100i", "125a", "135c", "pisces", "avenger", "titan", "reliant"]),
        (ShipKind.Heavy, ["vanguard", "hornet", "f7c", "f8", "lightning", "scorpius", "hurricane", "ares", "warlock", "buccaneer", "sabre", "defender", "banu", "vulcan", "guardian", "paladin", "asgard", "terrapin", "hawk"]),
        (ShipKind.Fighter, ["gladius", "arrow", "talon", "khartu-al", "mantis", "peregrine", "comet", "p52", "p72", "merlin", "archimedes", "fury", "razor"]),
    ];

    private static ShipKind Kind(string text, string vehicleType)
    {
        string t = text.ToLowerInvariant();
        ShipKind found = ShipKind.Fighter;
        foreach ((ShipKind kind, string[] words) in Keywords)
            if (words.Any(w => t.Contains(w))) { found = kind; break; }
        // A ground vehicle is a bike, a tank or a car, whatever its name suggests otherwise.
        if (vehicleType.Equals("Ground", StringComparison.OrdinalIgnoreCase) && found is not (ShipKind.Bike or ShipKind.Tank)) return ShipKind.Ground;
        return found;
    }

    // Right half of each outline, nose first (y = -1), tail last (x = 0); mirrored for the left half.
    private static PointF[] Silhouette(ShipKind kind) => Mirror(kind switch
    {
        ShipKind.Starter => [new(0, -0.85f), new(0.18f, -0.6f), new(0.28f, -0.1f), new(0.62f, 0.15f), new(0.66f, 0.45f), new(0.3f, 0.5f), new(0.26f, 0.85f), new(0, 0.85f)],
        ShipKind.Heavy => [new(0, -1f), new(0.14f, -0.7f), new(0.22f, -0.25f), new(0.55f, -0.05f), new(0.95f, 0.3f), new(0.95f, 0.55f), new(0.45f, 0.5f), new(0.32f, 0.95f), new(0, 0.9f)],
        ShipKind.Freighter => [new(0, -1f), new(0.22f, -0.88f), new(0.3f, -0.5f), new(0.3f, 0.1f), new(0.62f, 0.15f), new(0.62f, 0.85f), new(0.3f, 0.85f), new(0.24f, 1f), new(0, 1f)],
        ShipKind.Large => [new(0, -1f), new(0.12f, -0.9f), new(0.2f, -0.4f), new(0.42f, -0.1f), new(0.42f, 0.55f), new(0.62f, 0.7f), new(0.62f, 0.98f), new(0, 0.98f)],
        ShipKind.Ground => [new(0, -0.8f), new(0.5f, -0.8f), new(0.62f, -0.6f), new(0.62f, -0.3f), new(0.5f, -0.25f), new(0.5f, 0.25f), new(0.62f, 0.3f), new(0.62f, 0.7f), new(0.5f, 0.85f), new(0, 0.85f)],
        _ => [new(0, -1f), new(0.12f, -0.6f), new(0.16f, -0.15f), new(0.82f, 0.25f), new(0.88f, 0.45f), new(0.22f, 0.42f), new(0.28f, 0.85f), new(0.12f, 0.95f), new(0, 0.9f)],
    });

    private static PointF[] Mirror(PointF[] right)
    {
        var left = right.Skip(1).Take(right.Length - 2).Reverse().Select(p => new PointF(-p.X, p.Y));
        return right.Concat(left).ToArray();
    }

    public void Dispose()
    {
        foreach (Bitmap? b in cache.Values) b?.Dispose();
        cache.Clear();
    }
}
