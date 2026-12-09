using System.Drawing;
using System.Drawing.Drawing2D;

namespace TURZX.StarCitizen.Mini;

/// <summary>
/// Screen saver for the offline screen: once Star Citizen has been closed (or logged out to the menu) for
/// <see cref="IdleAfter"/>, 4-5 small stars appear just outside the ring at random angles and drift slowly
/// outwards for <see cref="Lifetime"/>, reaching the edge of the screen; then the next 4-5 take their place.
/// Positions are relative to the screen centre, so portrait and landscape show the same stars.
/// </summary>
internal sealed class StarField
{
    internal static readonly TimeSpan IdleAfter = TimeSpan.FromMinutes(15);
    internal static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan Fade = TimeSpan.FromSeconds(10);
    /// <summary>Ring of the offline screen (Dashboard.DrawOffline: 160 px across).</summary>
    private const float RingRadius = 80;

    private readonly Random random = new();
    private readonly List<Star> stars = [];
    private DateTime? idleSince;
    private DateTime bornAt;

    private readonly record struct Star(double Angle, float Size, float Start, Color Color);

    /// <summary>Called once a second with the game state; true while the stars are to be drawn.</summary>
    internal bool Tick(string state, DateTime now)
    {
        if (state is "ship" or "foot")
        {
            idleSince = null;
            stars.Clear();
            return false;
        }
        idleSince ??= now;
        if (now - idleSince.Value < IdleAfter)
            return false;
        if (stars.Count == 0 || now - bornAt >= Lifetime)
            NewStars(now);
        return true;
    }

    private void NewStars(DateTime now)
    {
        stars.Clear();
        bornAt = now;
        int count = random.Next(4, 6);
        double first = random.NextDouble() * Math.PI * 2;
        for (int i = 0; i < count; i++)
        {
            // Spread round the ring, with some jitter, so two stars never start on top of each other.
            double angle = first + i * Math.PI * 2 / count + (random.NextDouble() - 0.5) * Math.PI / count;
            float size = random.Next(5, 11);
            Color color = random.Next(3) switch
            {
                0 => Color.FromArgb(255, 255, 255),
                1 => Color.FromArgb(170, 225, 255),
                _ => Color.FromArgb(255, 236, 170),
            };
            stars.Add(new Star(angle, size, RingRadius + 12 + random.Next(0, 16), color));
        }
    }

    /// <summary>Draws the current stars onto a rendered offline screen (any size, centred on the ring).</summary>
    internal void Draw(Bitmap screen, DateTime now)
    {
        if (stars.Count == 0)
            return;
        double t = Math.Clamp((now - bornAt) / Lifetime, 0, 1);
        double fade = Math.Min(Math.Min((now - bornAt) / Fade, (bornAt + Lifetime - now) / Fade), 1);
        float cx = screen.Width / 2f, cy = screen.Height / 2f;

        using Graphics g = Graphics.FromImage(screen);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        foreach (Star star in stars)
        {
            double dx = Math.Cos(star.Angle), dy = Math.Sin(star.Angle);
            // Distance from the centre to the screen edge in this direction, plus the star itself: it just leaves at the end.
            double edge = Math.Min(Math.Abs(dx) < 1e-6 ? double.MaxValue : cx / Math.Abs(dx),
                                   Math.Abs(dy) < 1e-6 ? double.MaxValue : cy / Math.Abs(dy)) + star.Size;
            double r = star.Start + (edge - star.Start) * t;
            // Whole pixels: the display then gets a new tile only when the star really moved.
            float x = (float)Math.Round(cx + dx * r), y = (float)Math.Round(cy + dy * r);
            DrawStar(g, x, y, star.Size, Color.FromArgb((int)(255 * Math.Clamp(fade, 0, 1)), star.Color));
        }
    }

    /// <summary>A small four-pointed sparkle with a round core.</summary>
    private static void DrawStar(Graphics g, float x, float y, float size, Color color)
    {
        float r = size / 2, w = Math.Max(1f, size / 6);
        PointF[] points =
        [
            new(x, y - r), new(x + w, y - w), new(x + r, y), new(x + w, y + w),
            new(x, y + r), new(x - w, y + w), new(x - r, y), new(x - w, y - w),
        ];
        using var brush = new SolidBrush(color);
        g.FillPolygon(brush, points);
        g.FillEllipse(brush, x - w * 1.2f, y - w * 1.2f, w * 2.4f, w * 2.4f);
    }
}
