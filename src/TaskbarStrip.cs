// PC Manager - the taskbar strip: CPU and memory over download and upload, drawn inside the Windows
// taskbar just left of the tray (Settings > Mini, "Show in the taskbar"). Windows 11 has no taskbar
// toolbars any more, so this is a see-through child window of Shell_TrayWnd; it follows the taskbar
// (moves, size, light or dark) and puts itself back after Explorer restarts. Left click shows or hides
// the widget, right click opens the widget's menu. The user allowed this one-line view as the single
// exception to "no compact one-line mode".

using System;
using System.Drawing;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace PCManager
{
    sealed class TaskbarStrip : LayeredWindow
    {
        IntPtr tray;
        bool hot, light;
        int lightCheck;
        Size size;
        Point at;

        public TaskbarStrip(MonitorApp app) : base(app) { }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Attach();
        }

        // Puts the window inside the taskbar as a child (a popup would fall behind it on each click).
        bool Attach()
        {
            tray = FindWindow("Shell_TrayWnd", null);
            if (tray == IntPtr.Zero) return false;
            int style = GetWindowLong(Handle, -16);
            SetWindowLong(Handle, -16, (style & ~unchecked((int)0x80000000)) | 0x40000000); // not WS_POPUP, WS_CHILD
            SetParent(Handle, tray);
            return true;
        }

        // Called with each reading (once a second) while the strip is on.
        public override void Render()
        {
            if (!IsHandleCreated) return;
            if (tray == IntPtr.Zero || !IsWindow(tray) || GetParent(Handle) != tray)
            {
                if (!Attach()) return; // no taskbar right now (Explorer restarting): try again next second
            }
            RECT tr, nr;
            if (!GetWindowRect(tray, out tr)) return;
            IntPtr notify = FindWindowEx(tray, IntPtr.Zero, "TrayNotifyWnd", null);
            int right = notify != IntPtr.Zero && GetWindowRect(notify, out nr) ? nr.Left : tr.Right - 300;
            int h = tr.Bottom - tr.Top;
            if (h <= 0 || h > 200) return; // a taskbar on the left or right side: not drawn
            float k = GetDpiForWindow(tray) / 96f;
            if (k <= 0) k = 1;
            if (lightCheck++ % 10 == 0) light = TaskbarIsLight();

            var d = app.Data;
            string cpu = d.CpuNow.ToString("0") + "%", ram = double.IsNaN(d.RamNow) ? "-" : d.RamNow.ToString("0") + "%";
            string down = Fmt.Rate(d.Net.Down), up = Fmt.Rate(d.Net.Up);
            using (var label = new Font("Segoe UI", 7.5f * k, FontStyle.Bold, GraphicsUnit.Point))
            using (var value = new Font("Segoe UI Semibold", 8.5f * k, FontStyle.Regular, GraphicsUnit.Point))
            {
                // Fixed column widths (the widest reading), so the strip doesn't jump as numbers change.
                int col1 = (int)(74 * k), col2 = (int)(92 * k), pad = (int)(8 * k);
                int w = pad + col1 + col2 + pad;
                size = new Size(w, h);
                at = new Point(right - tr.Left - w - (int)(40 * k), 0); // room for the ^ (hidden icons) button, which sits just left of the tray
                var bmp = Surface(size);
                using (var g = Graphics.FromImage(bmp))
                {
                    g.Clear(Color.Transparent);
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    // Nearly clear everywhere, so clicks anywhere on the strip reach it; a soft plate on hover.
                    Gfx.FillRounded(g, new RectangleF(1, 4 * k, w - 2, h - 8 * k), 5 * k,
                        hot ? (light ? Color.FromArgb(28, 0, 0, 0) : Color.FromArgb(28, 255, 255, 255)) : Color.FromArgb(1, 0, 0, 0));
                    Color ink = light ? Color.FromArgb(20, 20, 24) : Color.White;
                    Color cCpu = light ? Color.FromArgb(0, 120, 150) : Color.FromArgb(80, 220, 255);
                    Color cRam = light ? Color.FromArgb(130, 60, 190) : Color.FromArgb(200, 150, 255);
                    Color cDown = light ? Color.FromArgb(0, 130, 80) : Color.FromArgb(90, 230, 150);
                    Color cUp = light ? Color.FromArgb(190, 110, 0) : Color.FromArgb(255, 190, 80);
                    float rowH = h / 2f;
                    Row(g, "CPU", cpu, cCpu, ink, label, value, pad, rowH * 0, rowH, col1, k);
                    Row(g, "RAM", ram, cRam, ink, label, value, pad, rowH * 1, rowH, col1, k);
                    Row(g, "↓", down, cDown, ink, label, value, pad + col1, rowH * 0, rowH, col2, k);
                    Row(g, "↑", up, cUp, ink, label, value, pad + col1, rowH * 1, rowH, col2, k);
                }
            }
            Push(size, at, 255);
        }

        static void Row(Graphics g, string name, string text, Color nameColor, Color ink, Font label, Font value, float x, float top, float rowH, float colW, float k)
        {
            float nameW = name.Length > 1 ? Math.Max(g.MeasureString("CPU", label).Width, g.MeasureString("RAM", label).Width) + 2 * k : 14 * k;
            float y = top + (rowH - value.GetHeight(g)) / 2 + (top == 0 ? 3 * k : -3 * k); // the two rows lean to the middle
            using (var nb = new SolidBrush(nameColor)) g.DrawString(name, label, nb, x, y + (value.GetHeight(g) - label.GetHeight(g)) / 2);
            using (var vb = new SolidBrush(ink)) g.DrawString(text, value, vb, x + nameW, y);
        }

        static bool TaskbarIsLight()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                    return key != null && key.GetValue("SystemUsesLightTheme") is int && (int)key.GetValue("SystemUsesLightTheme") == 1;
            }
            catch (Exception ex) { Log.Error(ex); return false; }
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hot = true; Render(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hot = false; Render(); }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Left) app.ToggleWidget();
            else if (e.Button == MouseButtons.Right) app.ShowMenu();
        }

        [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string cls, string name);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string name);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] static extern IntPtr SetParent(IntPtr child, IntPtr parent);
        [DllImport("user32.dll")] static extern IntPtr GetParent(IntPtr h);
        [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int index);
        [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int index, int value);
        [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr h);
    }
}
