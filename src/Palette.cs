// PC Manager - colours shared by the faces, pop-outs and menus (they came from the Mini face,
// removed on 2026-12-26; its code went on 2026-12-28), and the weather badge drawn on the Full
// face's weather card.

using System.Drawing;

namespace PCManager
{
    static class Palette
    {
        public static readonly Color EdgeA = Color.FromArgb(0, 220, 255), EdgeB = Color.FromArgb(150, 100, 255), EdgeC = Color.FromArgb(255, 70, 190);
        public static readonly Color HeaderColor = Color.FromArgb(132, 86, 226);

        // The cards' own solid colours, each clearly its own: teal, violet, blue, pink. (The CPU card
        // turns amber and red when busy, so no card is red or orange.)
        public static readonly Color CpuCard = Color.FromArgb(0, 138, 118), DateCard = Color.FromArgb(116, 70, 210),
            WeatherCard = Color.FromArgb(28, 108, 214), NetCard = Color.FromArgb(204, 50, 126);
        public static readonly Color DateColor = DateCard;
        public static readonly Color ToolsCard = Color.FromArgb(62, 74, 150), MemoryCard = Color.FromArgb(160, 46, 84), DiskCard = Color.FromArgb(0, 112, 164),
            BatteryCard = Color.FromArgb(48, 134, 60), UptimeCard = Color.FromArgb(80, 66, 206), PingCard = Color.FromArgb(12, 124, 144), TimerCard = Color.FromArgb(170, 112, 4);
        // The neon design (the user picked it on 2026-12-29): every tile gets its own neon
        // border colour, and the inside is filled with a different colour. Edge, fill top,
        // fill bottom. Tiles cycle through these so neighbours never share a pair.
        public struct NeonPair
        {
            public Color Edge, FillTop, FillBottom;
            public NeonPair(int er, int eg, int eb, int fr, int fg, int fb, int br, int bg, int bb)
            {
                Edge = Color.FromArgb(er, eg, eb);
                FillTop = Color.FromArgb(fr, fg, fb);
                FillBottom = Color.FromArgb(br, bg, bb);
            }
        }

        public static readonly NeonPair[] NeonPairs =
        {
            new NeonPair( 34,255,136,   18,128,196,    6, 58, 94), // green edge, blue inside
            new NeonPair(255, 46,136,  139, 47,201,   61, 10, 99), // pink edge, purple inside
            new NeonPair(  0,213,255,   15,174,110,    4, 92, 56), // cyan edge, green inside
            new NeonPair(255,230,  0,  179, 18, 63,   94,  8, 34), // yellow edge, wine inside
            new NeonPair(178,107,255,  196,123, 18,  110, 66,  6), // purple edge, amber inside
            new NeonPair(255,138,  0,   22, 99,199,    8, 48, 94), // orange edge, navy inside
            new NeonPair(166,255,  0,  179, 18,143,   94,  8, 74), // lime edge, magenta inside
            new NeonPair(255, 59, 48,   14,138,168,    8, 74, 94), // red edge, teal inside
            new NeonPair( 59,130,255,  127,163, 18,   66, 94,  8), // blue edge, olive inside
            new NeonPair(  0,255,200,  184, 74, 18,   99, 36,  6), // teal edge, rust inside
            new NeonPair(255,  0,229,   18,168, 62,    8, 94, 32), // magenta edge, forest inside
            new NeonPair(255,196,  0,   61, 47,201,   26, 15, 99), // gold edge, indigo inside
        };

        public static NeonPair NeonAt(int i)
        {
            int n = NeonPairs.Length;
            return NeonPairs[((i % n) + n) % n];
        }

        // The widget cards' pairs: CPU green/blue, date pink/purple, weather yellow/wine,
        // network magenta/forest, and so on, each clearly its own.
        public static NeonPair NeonFor(CardKind k)
        {
            switch (k)
            {
                case CardKind.Cpu: return NeonPairs[0];
                case CardKind.Date: return NeonPairs[1];
                case CardKind.Weather: return NeonPairs[3];
                case CardKind.Net: return NeonPairs[10];
                case CardKind.Tools: return NeonPairs[8];
                case CardKind.Memory: return NeonPairs[6];
                case CardKind.Disk: return NeonPairs[2];
                case CardKind.Battery: return NeonPairs[9];
                case CardKind.Uptime: return NeonPairs[4];
                case CardKind.Ping: return NeonPairs[5];
                default: return NeonPairs[7];
            }
        }

        public static Color OwnColor(CardKind k)
        {
            switch (k)
            {
                case CardKind.Cpu: return CpuCard;
                case CardKind.Date: return DateCard;
                case CardKind.Weather: return WeatherCard;
                case CardKind.Net: return NetCard;
                case CardKind.Tools: return ToolsCard;
                case CardKind.Memory: return MemoryCard;
                case CardKind.Disk: return DiskCard;
                case CardKind.Battery: return BatteryCard;
                case CardKind.Uptime: return UptimeCard;
                case CardKind.Ping: return PingCard;
                default: return TimerCard;
            }
        }

        // A weather warning (red, or amber for a watch or heads-up) or rain on the way (blue): a small
        // white-ringed badge, as the Full face's weather card shows it.
        public static void WeatherBadge(Graphics g, RectangleF badge, WeatherNow w, float penWidth, float iconPx)
        {
            bool alert = w.Alerts.Count > 0;
            var bc = alert ? (w.Alerts[0].Level >= 2 ? Color.FromArgb(240, 50, 50) : Color.FromArgb(255, 160, 30)) : Color.FromArgb(20, 70, 160);
            using (var b = new SolidBrush(bc)) g.FillEllipse(b, badge);
            using (var pen = new Pen(Color.White, penWidth)) g.DrawEllipse(pen, badge);
            Gfx.Icon(g, alert ? "" : "" /* rain drops */, badge, Color.White, iconPx);
        }
    }
}
