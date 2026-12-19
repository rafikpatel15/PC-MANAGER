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
    // The fonts for one drawing scale, made once and reused for every frame at that scale.
    sealed class FontSet : IDisposable
    {
        public readonly float K;
        public readonly Font Tiny, Small, SmallBold, Body, Bold, Title, Big, Huge, Mdl;

        public FontSet(float k)
        {
            K = k;
            // Sized to read at a glance.
            Tiny = F("Segoe UI", 11.5f, FontStyle.Bold);
            Small = F("Segoe UI", 12f, FontStyle.Bold);
            SmallBold = F("Segoe UI", 12.5f, FontStyle.Bold);
            Body = F("Segoe UI", 13.5f, FontStyle.Bold);
            Bold = F("Segoe UI", 14f, FontStyle.Bold);
            Title = F("Segoe UI", 16f, FontStyle.Bold);
            Big = F("Segoe UI Semibold", 24f, FontStyle.Regular);
            Huge = F("Segoe UI Semibold", 36f, FontStyle.Regular);
            Mdl = F("Segoe MDL2 Assets", 13f, FontStyle.Regular);
        }

        Font F(string family, float px, FontStyle style) { return new Font(family, px * K, style, GraphicsUnit.Pixel); }

        public void Dispose()
        {
            foreach (var f in new[] { Tiny, Small, SmallBold, Body, Bold, Title, Big, Huge, Mdl }) f.Dispose();
        }
    }
}
