using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace PCManager
{
    // ------------------------------------------------------- layered window --
    // A borderless, per-pixel-alpha window that stays out of the taskbar and Alt+Tab and never
    // takes the focus (so a key-combination button reaches the window you were using). Subclasses
    // draw into Surface() and hand it to Windows with Push().
    abstract class LayeredWindow : Form
    {
        protected readonly MonitorApp app;
        public bool AllowClose;
        Bitmap surface;
        IntPtr dib, dibDC, dibOld;

        protected LayeredWindow(MonitorApp app)
        {
            this.app = app;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Text = AppInfo.Name;
        }

        public abstract void Render();

        // The pixels last pushed, for --snapshot.
        public Bitmap Snapshot() { return surface == null ? null : (Bitmap)surface.Clone(new Rectangle(Point.Empty, surface.Size), PixelFormat.Format32bppArgb); }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x80000 | 0x80 | 0x08000000; // WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE
                return cp;
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x21 /* WM_MOUSEACTIVATE */) { m.Result = (IntPtr)3 /* MA_NOACTIVATE */; return; }
            base.WndProc(ref m);
        }

        // Raises an always-on-top window back above the others on top, without taking the focus.
        public void KeepOnTop()
        {
            if (TopMost && Visible && IsHandleCreated)
                SetWindowPos(Handle, new IntPtr(-1) /* HWND_TOPMOST */, 0, 0, 0, 0, 0x1 | 0x2 | 0x10 | 0x200 /* NOSIZE NOMOVE NOACTIVATE NOOWNERZORDER */);
        }

        // The window's pixels: a DIB section that GDI+ draws into directly, already premultiplied as
        // UpdateLayeredWindow wants, so no frame needs copying or converting. Remade when the size changes.
        protected Bitmap Surface(Size size)
        {
            if (surface != null && surface.Size == size) return surface;
            FreeSurface();
            var bi = new BITMAPINFOHEADER { biSize = 40, biWidth = size.Width, biHeight = -size.Height /* top-down */, biPlanes = 1, biBitCount = 32 };
            IntPtr screen = GetDC(IntPtr.Zero), bits;
            dib = CreateDIBSection(screen, ref bi, 0 /* DIB_RGB_COLORS */, out bits, IntPtr.Zero, 0);
            dibDC = CreateCompatibleDC(screen);
            ReleaseDC(IntPtr.Zero, screen);
            dibOld = SelectObject(dibDC, dib);
            surface = new Bitmap(size.Width, size.Height, size.Width * 4, PixelFormat.Format32bppPArgb, bits);
            return surface;
        }

        void FreeSurface()
        {
            if (surface == null) return;
            surface.Dispose();
            surface = null;
            SelectObject(dibDC, dibOld);
            DeleteObject(dib);
            DeleteDC(dibDC);
            dib = dibDC = dibOld = IntPtr.Zero;
        }

        // Hands the surface (with its alpha) to Windows as the window's whole appearance; at moves it
        // there in the same step (no flicker when growing from the top or left), alpha fades it.
        // src picks which part of the surface shows when size is smaller than it (a pop-out sliding out).
        protected void Push(Size size, Point? at = null, int alpha = -1, Point src = default(Point))
        {
            if (surface == null || !IsHandleCreated) return;
            IntPtr screen = GetDC(IntPtr.Zero);
            try
            {
                var sz = new SIZE { cx = size.Width, cy = size.Height };
                var from = new POINT { x = src.X, y = src.Y };
                if (alpha < 0) alpha = app.Settings.OpacityPercent * 255 / 100;
                var blend = new BLENDFUNCTION { BlendOp = 0, SourceConstantAlpha = (byte)alpha, AlphaFormat = 1 /* AC_SRC_ALPHA */ };
                if (at != null)
                {
                    var pos = new POINT { x = at.Value.X, y = at.Value.Y };
                    UpdateLayeredWindow(Handle, screen, ref pos, ref sz, dibDC, ref from, 0, ref blend, 2 /* ULW_ALPHA */);
                }
                else UpdateLayeredWindowKeep(Handle, screen, IntPtr.Zero, ref sz, dibDC, ref from, 0, ref blend, 2);
            }
            finally
            {
                ReleaseDC(IntPtr.Zero, screen);
            }
            // UpdateLayeredWindow moves and sizes the window without WinForms hearing of it, so Bounds,
            // Location and Size would keep the old values (and the pop-outs, KeepOnScreen and the saved
            // place would use them): read back where Windows has it.
            if (at != null || size != Size) SyncBounds();
        }

        void SyncBounds()
        {
            RECT r;
            if (!GetWindowRect(Handle, out r)) return;
            var b = Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
            if (b != Bounds) UpdateBounds(b.X, b.Y, b.Width, b.Height);
        }

        [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out RECT r);

        // Hands Windows only the part of the surface that changed (the rest of the window stays as
        // last pushed): far less copying for a small animated part. Falls back to a whole push.
        // How many partial pushes Windows refused (each fell back to a whole push); for PCM_BENCH.
        public static int AreaFallbacks;

        protected void PushArea(Size size, Rectangle dirty)
        {
            if (surface == null || !IsHandleCreated) return;
            dirty.Intersect(new Rectangle(Point.Empty, size));
            int alpha = app.Settings.OpacityPercent * 255 / 100;
            // SIZE (8 bytes), the source POINT (8), BLENDFUNCTION (4) and the dirty RECT (16).
            IntPtr mem = Marshal.AllocHGlobal(36);
            try
            {
                Marshal.WriteInt32(mem, 0, size.Width);
                Marshal.WriteInt32(mem, 4, size.Height);
                Marshal.WriteInt32(mem, 8, 0);
                Marshal.WriteInt32(mem, 12, 0);
                Marshal.WriteInt32(mem, 16, (alpha << 16) | (1 << 24)); // AC_SRC_OVER, 0, alpha, AC_SRC_ALPHA
                Marshal.WriteInt32(mem, 20, dirty.Left);
                Marshal.WriteInt32(mem, 24, dirty.Top);
                Marshal.WriteInt32(mem, 28, dirty.Right);
                Marshal.WriteInt32(mem, 32, dirty.Bottom);
                var info = new ULWINFO
                {
                    cbSize = Marshal.SizeOf(typeof(ULWINFO)),
                    psize = mem,
                    hdcSrc = dibDC,
                    pptSrc = mem + 8,
                    pblend = mem + 16,
                    dwFlags = 2 /* ULW_ALPHA */,
                    prcDirty = mem + 20,
                };
                if (!UpdateLayeredWindowIndirect(Handle, ref info)) { AreaFallbacks++; Push(size); }
            }
            finally { Marshal.FreeHGlobal(mem); }
        }

        [StructLayout(LayoutKind.Sequential)]
        struct ULWINFO
        {
            public int cbSize;
            public IntPtr hdcDst, pptDst, psize, hdcSrc, pptSrc;
            public int crKey;
            public IntPtr pblend;
            public int dwFlags;
            public IntPtr prcDirty;
        }
        [DllImport("user32.dll", SetLastError = true)] static extern bool UpdateLayeredWindowIndirect(IntPtr hwnd, ref ULWINFO info);

        // Lets Windows run the drag as if the title bar were grabbed; returns when released.
        protected void DragWindow()
        {
            ReleaseCapture();
            SendMessage(Handle, 0xA1 /* WM_NCLBUTTONDOWN */, (IntPtr)2 /* HTCAPTION */, IntPtr.Zero);
        }

        protected override void Dispose(bool disposing)
        {
            FreeSurface();
            base.Dispose(disposing);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // Alt+F4 would otherwise destroy it behind the app's back.
            if (!AllowClose && e.CloseReason == CloseReason.UserClosing) e.Cancel = true;
            base.OnFormClosing(e);
        }

        [StructLayout(LayoutKind.Sequential)] struct POINT { public int x, y; }
        [StructLayout(LayoutKind.Sequential)] struct SIZE { public int cx, cy; }
        [StructLayout(LayoutKind.Sequential, Pack = 1)] struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }
        [StructLayout(LayoutKind.Sequential)]
        struct BITMAPINFOHEADER
        {
            public int biSize, biWidth, biHeight;
            public short biPlanes, biBitCount;
            public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
        }

        [DllImport("user32.dll", SetLastError = true)]
        static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize,
            IntPtr hdcSrc, ref POINT pptSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);
        [DllImport("user32.dll", SetLastError = true, EntryPoint = "UpdateLayeredWindow")]
        static extern bool UpdateLayeredWindowKeep(IntPtr hwnd, IntPtr hdcDst, IntPtr pptDst, ref SIZE psize,
            IntPtr hdcSrc, ref POINT pptSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);
        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hWnd);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr hDC);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr hdc);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObject);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr hObject);
        [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER bmi, uint usage, out IntPtr bits, IntPtr section, uint offset);
        [DllImport("user32.dll")] static extern bool ReleaseCapture();
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    }
}
