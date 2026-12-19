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
    // ----------------------------------------------------------------- faces --
    // What the widget's two faces (Mini, the card row; Full, the tall column) share: their scale,
    // the meter's partial redraw, sticking to the screen's edges while dragged, and the wheel
    // anywhere on them (the Windows volume, 2% a notch; with Ctrl, the face's size). Only one face
    // shows at a time (MonitorApp.Face).
    abstract class FaceWindow : LayeredWindow
    {
        protected FaceWindow(MonitorApp app) : base(app) { }

        // The face's drawing scale (the display scaling times its own size) and its size in pixels.
        public abstract float K { get; }
        public abstract Size PixelSize { get; }
        // Redraws only the LED meter (and any other part that moves with the sound).
        public abstract void RenderMeter();
        // Works out again what the mouse is over after what's under it changed.
        public abstract void RecheckHover();
        // A tall face: the pop-outs open beside it, not above it.
        public virtual bool Tall { get { return false; } }

        // Ctrl + wheel resizes the face; the wheel anywhere else on it turns the Windows volume in
        // 2% steps a notch (a fine wheel's smaller steps add up to whole notches).
        int wheelRest;
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if ((ModifierKeys & Keys.Control) != 0)
            {
                int n = e.Delta / 120;
                if (n == 0) n = Math.Sign(e.Delta);
                app.Resize(app.FaceSize + n * 0.05f);
                app.EndResize();
                return;
            }
            var a = app.Data.Audio;
            if (!a.Available) return;
            // Turning the other way starts afresh (a half notch left over doesn't swallow it).
            if (Math.Sign(e.Delta) != Math.Sign(wheelRest)) wheelRest = 0;
            wheelRest += e.Delta;
            int notches = wheelRest / 120;
            if (notches == 0) return;
            wheelRest -= notches * 120;
            app.SetVolume(a.Volume + notches * 0.02f);
        }

        // While dragging, the face sticks to the screen edges as it nears them, and the open
        // drawer follows it.
        Point grab;
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x231 /* WM_ENTERSIZEMOVE */)
            {
                var c = Cursor.Position;
                grab = new Point(c.X - Left, c.Y - Top);
            }
            if (m.Msg == 0x216 /* WM_MOVING */ && m.LParam != IntPtr.Zero)
            {
                var r = (MOVERECT)Marshal.PtrToStructure(m.LParam, typeof(MOVERECT));
                var c = Cursor.Position;
                var at = app.SnapPos(new Point(c.X - grab.X, c.Y - grab.Y), new Size(r.Right - r.Left, r.Bottom - r.Top));
                r.Right += at.X - r.Left;
                r.Bottom += at.Y - r.Top;
                r.Left = at.X;
                r.Top = at.Y;
                Marshal.StructureToPtr(r, m.LParam, false);
            }
            base.WndProc(ref m);
        }

        [StructLayout(LayoutKind.Sequential)] struct MOVERECT { public int Left, Top, Right, Bottom; }

        protected override void OnLocationChanged(EventArgs e)
        {
            base.OnLocationChanged(e);
            if (Visible) app.MainMoved();
        }
    }
}
