using System;
using System.Drawing;
using System.Windows.Forms;

// Layout is written in logical pixels (as it looks at 100 % Windows scaling) and
// converted to device pixels here. Fonts are given in points and already follow
// the system DPI; without this, text grew at 125 %/150 % while the boxes around
// it kept their 100 % size, so labels were cut off and lines ran into each other.
// The process is system-DPI aware, so the factor is fixed for its lifetime.
internal static class UiScale
{
    private static float factor;

    internal static float Factor
    {
        get
        {
            if (factor <= 0)
            {
                try { using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) factor = g.DpiX / 96F; }
                catch { factor = 1; }
                if (factor < 1) factor = 1;
            }
            return factor;
        }
    }

    internal static int Px(int logical) { return (int)Math.Round(logical * Factor, MidpointRounding.AwayFromZero); }
    internal static float Px(float logical) { return logical * Factor; }
    internal static int Logical(int device) { return (int)Math.Round(device / Factor, MidpointRounding.AwayFromZero); }
    internal static Rectangle Rect(int x, int y, int width, int height) { return new Rectangle(Px(x), Px(y), Px(width), Px(height)); }
    internal static Point Pt(int x, int y) { return new Point(Px(x), Px(y)); }
    internal static Size Sz(int width, int height) { return new Size(Px(width), Px(height)); }
    internal static Padding Pad(int all) { return new Padding(Px(all)); }
    internal static Padding Pad(int left, int top, int right, int bottom) { return new Padding(Px(left), Px(top), Px(right), Px(bottom)); }
    // Hairlines stay one device pixel; strokes that carry meaning grow with the scale.
    internal static float Stroke(float logical) { return Math.Max(1F, logical * Factor); }
}
