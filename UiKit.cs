using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;
using System.Windows.Forms;

namespace LgRemote
{
    /// <summary>Icons from the Segoe Fluent Icons (Win 11) / Segoe MDL2 Assets (Win 10) font.</summary>
    static class Icons
    {
        public static readonly string FontName;
        static Icons()
        {
            try
            {
                var fams = new InstalledFontCollection().Families.Select(f => f.Name).ToList();
                FontName = new[] { "Segoe Fluent Icons", "Segoe MDL2 Assets" }.FirstOrDefault(fams.Contains);
            }
            catch { }
        }
        public static bool Available => FontName != null;

        public const string Power = "", Tv = "", Minus = "", Plus = "", Volume = "", Mute = "",
            Up = "", Down = "", Left = "", Right = "", Back = "", Home = "", Settings = "",
            Close = "", Play = "", Pause = "", Rewind = "", Forward = "", Search = "",
            Link = "", Send = "", Save = "", Undo = "", Refresh = "", Picture = "", Input = "";
    }

    static class Gfx
    {
        public static GraphicsPath Round(RectangleF r, float radius)
        {
            var p = new GraphicsPath();
            float d = radius * 2;
            if (d > r.Height) d = r.Height;
            if (d > r.Width) d = r.Width;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static Color Mix(Color a, Color b, float t) =>
            Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
    }

    /// <summary>Rounded button with an icon, hover and pressed states.</summary>
    class RoundButton : Button
    {
        public string Glyph;
        public float Radius = 8;
        public float GlyphSize = 0;   // 0 = from the font
        bool hover, down;

        public RoundButton()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            Cursor = Cursors.Hand;
            TabStop = false;
            ForeColor = Color.White;
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { down = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            var parentBack = Parent?.BackColor ?? Theme.Back;
            g.Clear(parentBack);
            g.SmoothingMode = SmoothingMode.AntiAlias;

            var bg = BackColor;
            bool darkBg = bg.GetBrightness() < 0.5f;
            if (!Enabled) bg = Gfx.Mix(bg, parentBack, 0.45f);
            else if (down) bg = darkBg ? ControlPaint.Light(bg, 0.05f) : ControlPaint.Dark(bg, 0.08f);
            else if (hover) bg = darkBg ? ControlPaint.Light(bg, 0.25f) : ControlPaint.Dark(bg, 0.04f);

            using (var path = Gfx.Round(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), Radius))
            using (var br = new SolidBrush(bg))
                g.FillPath(br, path);

            var fore = Enabled ? ForeColor : Gfx.Mix(ForeColor, bg, 0.4f);
            var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
            bool hasGlyph = Icons.Available && !string.IsNullOrEmpty(Glyph);
            bool hasText = !string.IsNullOrEmpty(Text);

            if (!hasGlyph)
            {
                TextRenderer.DrawText(g, Text, Font, ClientRectangle, fore, flags | TextFormatFlags.HorizontalCenter);
                return;
            }
            using (var iconFont = new Font(Icons.FontName, GlyphSize > 0 ? GlyphSize : Font.Size * (hasText ? 1.05f : 1.35f)))
            {
                var gs = TextRenderer.MeasureText(g, Glyph, iconFont, Size.Empty, flags);
                var ts = hasText ? TextRenderer.MeasureText(g, Text, Font, Size.Empty, flags) : Size.Empty;
                int gap = hasText ? (int)(Font.Size * 0.7f) : 0;
                int total = gs.Width + gap + ts.Width;
                int x = Math.Max(4, (Width - total) / 2);
                TextRenderer.DrawText(g, Glyph, iconFont, new Rectangle(x, 0, gs.Width, Height), fore, flags);
                if (hasText) TextRenderer.DrawText(g, Text, Font, new Rectangle(x + gs.Width + gap, 0, ts.Width + 2, Height), fore, flags);
            }
        }
    }

    /// <summary>Rounded “card” with a title – replacement for GroupBox.</summary>
    class Card : Panel
    {
        public string Title;
        public string TitleGlyph;

        public Card(string title, string glyph = null)
        {
            Title = title;
            TitleGlyph = glyph;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Margin = new Padding(0, 0, 0, 10);
        }

        protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); UpdatePadding(); }
        protected override void OnCreateControl() { base.OnCreateControl(); UpdatePadding(); }

        void UpdatePadding()
        {
            int top = string.IsNullOrEmpty(Title) ? 12 : (int)(Font.Height * 1.9f);
            Padding = new Padding(14, top, 14, 12);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent?.BackColor ?? Theme.Back);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = Gfx.Round(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 10))
            {
                using (var br = new SolidBrush(Theme.Surface)) g.FillPath(br, path);
                using (var pen = new Pen(Theme.Border)) g.DrawPath(pen, path);
            }
            if (string.IsNullOrEmpty(Title)) return;
            int x = 14;
            using (var bold = new Font(Font, FontStyle.Bold))
            {
                var flags = TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
                int y = (int)(Font.Height * 0.55f);
                if (Icons.Available && TitleGlyph != null)
                    using (var f = new Font(Icons.FontName, Font.Size))
                    {
                        TextRenderer.DrawText(g, TitleGlyph, f, new Point(x, y + 2), Theme.Accent, flags);
                        x += TextRenderer.MeasureText(TitleGlyph, f).Width + 2;
                    }
                TextRenderer.DrawText(g, Title, bold, new Point(x, y), Theme.Fore, flags);
            }
        }

        /// <summary>card with a single content control (FlowLayoutPanel / TableLayoutPanel)</summary>
        public static Card Wrap(string title, Control content, string glyph = null, int minWidth = 0)
        {
            var c = new Card(title, glyph);
            if (minWidth > 0) c.MinimumSize = new Size(minWidth, 0);
            content.Dock = DockStyle.Fill;
            c.Controls.Add(content);
            return c;
        }
    }
}
