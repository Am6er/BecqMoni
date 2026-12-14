using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace BecquerelMonitor
{
    // Paint over the native control, leaving hit testing, capture, keyboard
    // input, accessibility and scroll notifications to the WinForms scroll bar.
    internal sealed class WaterfallScrollFace : Control
    {
        readonly ScrollBar bar;
        readonly bool vertical;
        WaterfallScrollPalette palette;
        int pointer = -1;
        bool dragging;

        internal WaterfallScrollFace(ScrollBar bar)
        {
            this.bar = bar;
            vertical = bar is VScrollBar;
            SetStyle(ControlStyles.Selectable, false);
            SetStyle(ControlStyles.Opaque | ControlStyles.ResizeRedraw, true);
            DoubleBuffered = true;
            Enabled = TabStop = false;
            Dock = DockStyle.Fill;
            // The native hover animation paints over this child after OnPaint.
            // Disable visual styles only for the two underlying scroll bars.
            bar.HandleCreated += (s, e) => SetWindowTheme(bar.Handle, "", "");
            bar.Controls.Add(this);
            bar.ValueChanged += (s, e) => Invalidate();
            bar.MouseMove += (s, e) => SetPointer(vertical ? e.Y : e.X);
            bar.MouseLeave += (s, e) => SetPointer(-1);
            bar.Scroll += (s, e) =>
            {
                dragging = e.Type == ScrollEventType.ThumbTrack;
                Invalidate();
            };
            bar.MouseCaptureChanged += (s, e) =>
            {
                if (!bar.Capture) dragging = false;
                Invalidate();
            };
        }

        internal void Apply(WaterfallScrollPalette colors)
        {
            palette = colors;
            Invalidate();
        }

        void SetPointer(int position)
        {
            if (pointer == position) return;
            pointer = position;
            Invalidate();
        }

        // OBJID_CLIENT for a standalone scroll bar. Windows supplies the actual
        // thumb and button extents, including its minimum thumb size and DPI.
        [StructLayout(LayoutKind.Sequential)]
        struct ScrollBarInfo
        {
            public int Size;
            public int Left, Top, Right, Bottom;
            public int Button, ThumbStart, ThumbEnd, Reserved;
            public int State, Previous, PageBefore, Thumb, PageAfter, Next;
        }

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern int SetWindowTheme(IntPtr handle, string subAppName, string subIdList);

        [DllImport("user32.dll")]
        static extern bool GetScrollBarInfo(IntPtr handle, int objectId, ref ScrollBarInfo info);

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            var p = palette;
            if (p == null) return;
            g.Clear(p.Track);
            var info = new ScrollBarInfo { Size = Marshal.SizeOf<ScrollBarInfo>() };
            if (!GetScrollBarInfo(bar.Handle, -4, ref info)) return;
            int length = vertical ? Height : Width, depth = vertical ? Width : Height;
            int button = Math.Min(length / 2, info.Button);
            if (depth < 3 || button < 1) return;
            Rectangle Box(int from, int to, int inset) => vertical
                ? new Rectangle(inset, from, depth - inset * 2, to - from)
                : new Rectangle(from, inset, to - from, depth - inset * 2);
            using (var outline = new Pen(p.Border))
                g.DrawRectangle(outline, 0, 0, Width - 1, Height - 1);
            for (int i = 0; i < 2; i++)
            {
                int mid = i == 0 ? button / 2 : length - button / 2 - 1;
                int dir = i == 0 ? -1 : 1;
                int radius = Math.Min(depth, button) / 4;
                Point At(int u, int v) => vertical ? new Point(depth / 2 + v, mid + dir * u)
                    : new Point(mid + dir * u, depth / 2 + v);
                bool hot = i == 0 ? pointer >= 0 && pointer < button : pointer >= length - button;
                using (var arrow = new SolidBrush(hot ? (bar.Capture ? p.Drag : p.Hover) : p.Arrow))
                    g.FillPolygon(arrow, new[] { At(radius, 0), At(-radius / 2, -radius), At(-radius / 2, radius) });
            }
            int start = Math.Max(button, info.ThumbStart);
            int end = Math.Min(length - button, info.ThumbEnd);
            if (end <= start) return;
            bool over = pointer >= start && pointer < end;
            var color = dragging || (over && bar.Capture) ? p.Drag : over ? p.Hover : p.Thumb;
            using (var thumb = new SolidBrush(color))
                g.FillRectangle(thumb, Box(start, end, 2));
            if (end - start >= 18 && depth >= 9)
            {
                using (var grip = new SolidBrush(p.Track))
                    for (int i = -3; i <= 3; i += 3)
                    {
                        int pos = (start + end) / 2 + i;
                        g.FillRectangle(grip, Box(pos, pos + 1, depth / 3));
                    }
            }
        }
    }
}
