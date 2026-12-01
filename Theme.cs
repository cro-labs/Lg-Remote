using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace LgRemote
{
    /// <summary>Follows the Windows theme (light/dark) and accent color.</summary>
    static class Theme
    {
        public static bool IsDark;
        public static Color Back, Surface, Fore, Muted, Input, Accent, Border, Neutral;

        public static void Load()
        {
            IsDark = false;
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                    IsDark = k?.GetValue("AppsUseLightTheme") is int v && v == 0;
            }
            catch { }

            if (IsDark)
            {
                Back = Color.FromArgb(32, 32, 32);
                Surface = Color.FromArgb(45, 45, 45);
                Fore = Color.FromArgb(235, 235, 235);
                Muted = Color.FromArgb(165, 165, 165);
                Input = Color.FromArgb(52, 52, 52);
                Border = Color.FromArgb(62, 62, 62);
                Neutral = Color.FromArgb(62, 62, 62);
            }
            else
            {
                Back = Color.FromArgb(243, 243, 243);
                Surface = Color.White;
                Fore = Color.FromArgb(25, 25, 25);
                Muted = Color.DimGray;
                Input = Color.White;
                Border = Color.FromArgb(222, 222, 222);
                Neutral = Color.FromArgb(232, 232, 232);
            }

            Accent = Color.FromArgb(25, 118, 210);
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM"))
                    if (k?.GetValue("AccentColor") is int abgr)
                    {
                        var c = Color.FromArgb(abgr & 0xFF, (abgr >> 8) & 0xFF, (abgr >> 16) & 0xFF);
                        // white text on the button must stay readable
                        double lum = (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255;
                        if (lum > 0.6) c = ControlPaint.Dark(c, 0.3f);
                        Accent = c;
                    }
            }
            catch { }
        }

        public static string Signature => $"{IsDark}{Accent.ToArgb()}";

        // ---------- applying to controls ----------

        enum Role { Normal, Muted, Keep, AccentButton, FixedButton, NeutralButton, Input, Panel, Card }
        static readonly Dictionary<Control, Role> roles = new Dictionary<Control, Role>();
        static Color designAccent = Color.Empty, designMuted = Color.DimGray;

        public static void Apply(Control root)
        {
            if (designAccent.IsEmpty) designAccent = Accent;
            Walk(root);
            if (root is Form f) SetDarkTitleBar(f);
        }

        static Role RoleOf(Control c)
        {
            if (roles.TryGetValue(c, out var r)) return r;
            switch (c)
            {
                case Button b when b.Tag as string == "tab": r = Role.Keep; break;
                case Button b: r = b.BackColor == designAccent ? Role.AccentButton : b.BackColor == MainForm.Dark ? Role.NeutralButton : Role.FixedButton; break;
                case Card _: r = Role.Card; break;
                case TextBox _: case ComboBox _: r = Role.Input; break;
                case Label l when l.Parent is Card: r = Role.Normal; break;
                case Label l: r = l.ForeColor == designMuted || l.ForeColor == Color.DimGray ? Role.Muted : l.ForeColor == SystemColors.ControlText || l.ForeColor == Color.Black ? Role.Normal : Role.Keep; break;
                case CheckBox _: r = Role.Normal; break;
                case Panel _: case GroupBox _: case TrackBar _: r = Role.Panel; break;
                default: r = Role.Normal; break;
            }
            roles[c] = r;
            return r;
        }

        static void Walk(Control c, bool inCard = false)
        {
            switch (RoleOf(c))
            {
                case Role.AccentButton: c.BackColor = Accent; c.ForeColor = Color.White; break;
                case Role.NeutralButton: c.BackColor = Neutral; c.ForeColor = Fore; break;
                case Role.Card: c.BackColor = Back; c.ForeColor = Fore; c.Invalidate(); inCard = true; break;
                case Role.Input:
                    c.BackColor = Input; c.ForeColor = Fore;
                    if (c is ComboBox cb) cb.FlatStyle = IsDark ? FlatStyle.Flat : FlatStyle.Standard;
                    if (c is TextBox tb) tb.BorderStyle = IsDark ? BorderStyle.FixedSingle : BorderStyle.Fixed3D;
                    break;
                case Role.Muted: c.ForeColor = Muted; break;
                case Role.Normal: c.ForeColor = Fore; if (!(c is Label) && !(c is CheckBox)) c.BackColor = inCard ? Surface : Back; break;
                case Role.Panel: c.BackColor = inCard ? Surface : Back; c.ForeColor = Fore; break;
            }
            if (c is Control && RoleOf(c) == Role.Input && !IsDark && inCard) c.BackColor = Color.FromArgb(248, 248, 248);
            foreach (Control ch in c.Controls) Walk(ch, inCard);
        }

        // dark title bar (Windows 10 20H1+ / 11)
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int val, int size);

        public static void SetDarkTitleBar(Form f)
        {
            if (!f.IsHandleCreated) return;
            int v = IsDark ? 1 : 0;
            try
            {
                if (DwmSetWindowAttribute(f.Handle, 20, ref v, 4) != 0) DwmSetWindowAttribute(f.Handle, 19, ref v, 4);
            }
            catch { }
        }

        public static void StyleMenu(ToolStrip m)
        {
            m.BackColor = Surface;
            m.ForeColor = Fore;
            m.Renderer = new ToolStripProfessionalRenderer(new MenuColors());
        }

        class MenuColors : ProfessionalColorTable
        {
            public override Color ToolStripDropDownBackground => Surface;
            public override Color ImageMarginGradientBegin => Surface;
            public override Color ImageMarginGradientMiddle => Surface;
            public override Color ImageMarginGradientEnd => Surface;
            public override Color MenuBorder => Border;
            public override Color MenuItemBorder => Accent;
            public override Color MenuItemSelected => IsDark ? Color.FromArgb(65, 65, 65) : Color.FromArgb(225, 235, 250);
            public override Color SeparatorDark => Border;
            public override Color SeparatorLight => Border;
        }
    }
}
