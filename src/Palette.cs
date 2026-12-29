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
