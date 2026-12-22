// Theme, icons, menus and dialogs shared by all windows
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace ICloudSyncStatus
{
    class Theme
    {
        public Color Bg, Surface, Hover, Text, Sub, Accent, Sep, Green, Red, Orange, Blue, Gray, OnBadge, OnAccent;
        public bool Dark;
        public static string Mode = "system"; // system, light, dark

        static int Reg(string name, int def)
        {
            try { object v = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", name, def); return v is int ? (int)v : def; }
            catch { return def; }
        }
        public static bool AppsDark() { return Mode == "dark" || (Mode != "light" && Reg("AppsUseLightTheme", 1) == 0); }
        public static bool TaskbarDark() { return Reg("SystemUsesLightTheme", 0) != 1; } // tray icon follows the taskbar, not the app theme

        static Color C(int rgb) { return Color.FromArgb(255, Color.FromArgb(rgb)); }
        public static readonly Theme DarkTheme = new Theme
        {
            Dark = true, Bg = C(0x202020), Surface = C(0x2B2B2B), Hover = C(0x383838), Text = C(0xFFFFFF), Sub = C(0xC5C5C5), Accent = C(0x4CC2FF), Sep = C(0x3A3A3A),
            Green = C(0x6CCB5F), Red = C(0xFF99A4), Orange = C(0xFCC24C), Blue = C(0x4CC2FF), Gray = C(0x9A9A9A), OnBadge = C(0x202020), OnAccent = C(0x000000)
        };
        public static readonly Theme LightTheme = new Theme
        {
            Bg = C(0xF6F7F9), Surface = C(0xFFFFFF), Hover = C(0xE9ECF0), Text = C(0x1B1B1B), Sub = C(0x5C5C5C), Accent = C(0x005FB8), Sep = C(0xE1E4E8),
            Green = C(0x0F7B0F), Red = C(0xC42B1C), Orange = C(0x9D5D00), Blue = C(0x0067C0), Gray = C(0x7A7A7A), OnBadge = C(0xFFFFFF), OnAccent = C(0xFFFFFF)
        };
        public static Theme Current() { return AppsDark() ? DarkTheme : LightTheme; }

        public static void TitleBar(Form f) { try { int d = AppsDark() ? 1 : 0; Native.DwmSetWindowAttribute(f.Handle, 20, ref d, 4); } catch { } }
    }

    static class Glyph
    {
        public const string Cloud = "\uE753", Sync = "\uE895", Warning = "\uE7BA", Check = "\uE73E", Folder = "\uE8B7", Settings = "\uE713", Download = "\uE896",
            Upload = "\uE898", Delete = "\uE74D", Rename = "\uE8AC", Info = "\uE946", Close = "\uE711", Search = "\uE721", Globe = "\uE774", Refresh = "\uE72C";
        static string family;
        public static string Family
        {
            get
            {
                if (family == null)
                {
                    family = "Segoe MDL2 Assets";
                    try { using (InstalledFontCollection c = new InstalledFontCollection()) if (c.Families.Any(f => f.Name == "Segoe Fluent Icons")) family = "Segoe Fluent Icons"; } catch { }
                }
                return family;
            }
        }
    }

    static class Draw
    {
        public static GraphicsPath Round(Rectangle r, int rad)
        {
            GraphicsPath p = new GraphicsPath(); int d = Math.Max(1, Math.Min(rad * 2, Math.Min(r.Width, r.Height)));
            p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure(); return p;
        }
        public static void Fill(Graphics g, Rectangle r, int rad, Color c)
        {
            if (r.Width <= 0 || r.Height <= 0) return;
            using (GraphicsPath p = Round(r, rad)) using (Brush b = new SolidBrush(c)) g.FillPath(b, p);
        }
        public static void Border(Graphics g, Rectangle r, int rad, Color c) { using (GraphicsPath p = Round(r, rad)) using (Pen n = new Pen(c)) g.DrawPath(n, p); }
    }

    static class Icons
    {
        static readonly Dictionary<string, Bitmap> cache = new Dictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);

        public static Bitmap ForFile(string path, bool folder)
        {
            string key = folder ? "<dir>" : Util.Ext(path ?? "").ToLowerInvariant();
            if (key == "") key = "<none>";
            Bitmap b;
            if (cache.TryGetValue(key, out b)) return b;
            try
            {
                Native.SHFILEINFO info = new Native.SHFILEINFO();
                Native.SHGetFileInfo(folder ? "folder" : "x" + (key[0] == '<' ? "" : key), folder ? Native.FILE_ATTRIBUTE_DIRECTORY : Native.FILE_ATTRIBUTE_NORMAL, ref info,
                    (uint)Marshal.SizeOf(info), Native.SHGFI_ICON | Native.SHGFI_LARGEICON | Native.SHGFI_USEFILEATTRIBUTES);
                if (info.hIcon != IntPtr.Zero)
                {
                    using (Icon ic = Icon.FromHandle(info.hIcon)) b = ic.ToBitmap();
                    Native.DestroyIcon(info.hIcon);
                }
            }
            catch { }
            if (cache.Count > 300) cache.Clear();
            cache[key] = b;
            return b;
        }

        // Tray icon. frame turns the sync arrows while files move
        public static Icon Tray(State state, int size, bool darkBar, int frame)
        {
            using (Bitmap bmp = TrayBitmap(state, size, darkBar, frame))
            {
                IntPtr h = bmp.GetHicon();
                try { using (Icon tmp = Icon.FromHandle(h)) return (Icon)tmp.Clone(); }
                finally { Native.DestroyIcon(h); }
            }
        }

        public static Bitmap TrayBitmap(State state, int size, bool darkBar, int frame)
        {
            Color fg = darkBar ? Color.White : Color.FromArgb(0x20, 0x20, 0x20);
            if (state == State.Stopped) fg = Color.FromArgb(150, fg);
            Bitmap bmp = new Bitmap(size, size);
            using (Graphics g = Graphics.FromImage(bmp))
            using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                using (Font f = new Font(Glyph.Family, size * 0.92f, GraphicsUnit.Pixel)) using (Brush br = new SolidBrush(fg))
                    g.DrawString(Glyph.Cloud, f, br, new RectangleF(0, size * -0.02f, size, size), sf);
                if (state == State.Ok || state == State.Checking) return bmp;

                float r = size * 0.56f; RectangleF rc = new RectangleF(size - r, size - r, r - 0.5f, r - 0.5f);
                g.CompositingMode = CompositingMode.SourceCopy;
                using (Brush clear = new SolidBrush(Color.Transparent)) g.FillEllipse(clear, RectangleF.Inflate(rc, size / 16f, size / 16f));
                g.CompositingMode = CompositingMode.SourceOver;
                Color c = state == State.Error ? Color.FromArgb(0xE8, 0x11, 0x23) : state == State.Syncing ? Color.FromArgb(0x00, 0x78, 0xD4)
                    : state == State.Stale ? Color.FromArgb(0xD8, 0x7A, 0x00) : Color.FromArgb(0x80, 0x80, 0x80);
                using (Brush b = new SolidBrush(c)) g.FillEllipse(b, rc);
                float cx = rc.X + rc.Width / 2, cy = rc.Y + rc.Height / 2, lw = Math.Max(1.2f, size / 13f);
                using (Pen w = new Pen(Color.White, lw))
                {
                    if (state == State.Syncing)
                    {
                        g.TranslateTransform(cx, cy); g.RotateTransform(frame * 45);
                        float q = rc.Width * 0.27f;
                        using (AdjustableArrowCap cap = new AdjustableArrowCap(1.6f, 1.4f)) { w.CustomEndCap = cap; g.DrawArc(w, -q, -q, q * 2, q * 2, 20, 125); g.DrawArc(w, -q, -q, q * 2, q * 2, 200, 125); }
                        g.ResetTransform();
                    }
                    else if (state == State.Stopped) g.DrawLine(w, rc.X + rc.Width * 0.28f, cy, rc.Right - rc.Width * 0.28f, cy);
                    else { g.DrawLine(w, cx, rc.Y + rc.Height * 0.22f, cx, rc.Y + rc.Height * 0.58f); g.DrawLine(w, cx, rc.Y + rc.Height * 0.70f, cx, rc.Y + rc.Height * 0.82f); }
                }
            }
            return bmp;
        }
    }

    // ───────────────────────────── Menus ─────────────────────────────
    class MenuColors : ProfessionalColorTable
    {
        readonly Theme t;
        public MenuColors(Theme th) { t = th; UseSystemColors = false; }
        public override Color ToolStripDropDownBackground { get { return t.Surface; } }
        public override Color ImageMarginGradientBegin { get { return t.Surface; } }
        public override Color ImageMarginGradientMiddle { get { return t.Surface; } }
        public override Color ImageMarginGradientEnd { get { return t.Surface; } }
        public override Color MenuBorder { get { return t.Sep; } }
        public override Color MenuItemBorder { get { return t.Hover; } }
        public override Color MenuItemSelected { get { return t.Hover; } }
        public override Color MenuItemSelectedGradientBegin { get { return t.Hover; } }
        public override Color MenuItemSelectedGradientEnd { get { return t.Hover; } }
        public override Color SeparatorDark { get { return t.Sep; } }
        public override Color SeparatorLight { get { return t.Sep; } }
    }
    class MenuRenderer : ToolStripProfessionalRenderer
    {
        readonly Theme t;
        public MenuRenderer(Theme th) : base(new MenuColors(th)) { t = th; RoundedEdges = false; }
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e) { e.TextColor = e.Item.Enabled ? t.Text : t.Gray; base.OnRenderItemText(e); }
        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e) { e.ArrowColor = t.Sub; base.OnRenderArrow(e); }
        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            Rectangle r = e.ImageRectangle;
            using (Font f = new Font(Glyph.Family, Math.Max(8f, r.Height * 0.8f), GraphicsUnit.Pixel))
                TextRenderer.DrawText(e.Graphics, Glyph.Check, f, r, t.Accent, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
    }

    static class Menus
    {
        public static ContextMenuStrip New()
        {
            ContextMenuStrip m = new ContextMenuStrip(); Style(m);
            // Free it once the click handler has run
            m.Closed += delegate { System.Windows.Forms.Timer t = new System.Windows.Forms.Timer { Interval = 2000 }; t.Tick += delegate { t.Dispose(); m.Dispose(); }; t.Start(); };
            return m;
        }
        public static void Style(ContextMenuStrip m)
        {
            Theme t = Theme.Current();
            m.Renderer = new MenuRenderer(t); m.BackColor = t.Surface; m.ForeColor = t.Text;
            m.Font = new Font(L.FontName, 9f);
        }
        public static ToolStripMenuItem Add(ToolStrip m, string text, Action a)
        {
            ToolStripMenuItem i = new ToolStripMenuItem(text.Replace("&", "&&")); if (a != null) i.Click += delegate { a(); };
            m.Items.Add(i); return i;
        }
        public static void Sep(ToolStrip m) { if (m.Items.Count > 0 && !(m.Items[m.Items.Count - 1] is ToolStripSeparator)) m.Items.Add(new ToolStripSeparator()); }
    }

    // ───────────────────────────── Controls ─────────────────────────────
    class FlatBtn : Button
    {
        public bool Primary; bool over;
        public FlatBtn() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true); }
        protected override void OnMouseEnter(EventArgs e) { over = true; base.OnMouseEnter(e); Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { over = false; base.OnMouseLeave(e); Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            Theme t = Theme.Current(); Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias; g.Clear(Parent.BackColor);
            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            Color bg = Primary && Enabled ? (over ? ControlPaint.Light(t.Accent, 0.15f) : t.Accent) : over && Enabled ? t.Hover : t.Surface;
            Draw.Fill(g, r, 5, bg);
            if (!Primary || !Enabled) Draw.Border(g, r, 5, t.Sep);
            if (Focused && ShowFocusCues) Draw.Border(g, Rectangle.Inflate(r, -2, -2), 4, Primary ? t.OnAccent : t.Accent);
            TextRenderer.DrawText(g, Text, Font, r, !Enabled ? t.Gray : Primary ? t.OnAccent : t.Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }
        public static int WidthFor(string s, Font f) { return Math.Max((int)(f.Height * 4.6), TextRenderer.MeasureText(s, f).Width + f.Height * 2); }
    }

    // Text box whose hint stays readable in dark mode (the built-in one has a fixed dark grey)
    class HintBox : TextBox
    {
        public string Hint = "";
        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg != 0xF || TextLength > 0 || Hint == "") return;
            using (Graphics g = Graphics.FromHwnd(Handle)) TextRenderer.DrawText(g, Hint, Font, new Rectangle(0, 0, Width, Height), Theme.Current().Sub, BackColor, TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        }
        protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); if (TextLength == 0) Invalidate(); }
    }

    class Toggle : CheckBox
    {
        public Toggle() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true); AutoSize = false; Cursor = Cursors.Hand; }
        protected override void OnPaint(PaintEventArgs e)
        {
            Theme t = Theme.Current(); Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias; g.Clear(Parent.BackColor);
            Rectangle r = new Rectangle(1, 1, Width - 3, Height - 3);
            if (Checked) Draw.Fill(g, r, r.Height / 2, t.Accent); else Draw.Border(g, r, r.Height / 2, t.Gray);
            int d = r.Height - 8;
            using (Brush b = new SolidBrush(Checked ? t.OnAccent : t.Gray)) g.FillEllipse(b, Checked ? r.Right - d - 4 : r.X + 4, r.Y + 4, d, d);
            if (Focused && ShowFocusCues) Draw.Border(g, new Rectangle(0, 0, Width - 1, Height - 1), Height / 2, t.Text);
        }
    }

    // ───────────────────────────── Dialog ─────────────────────────────
    static class Dialog
    {
        public static void Info(string title, string text) { Show(title, text, L.T("ok"), null, null, null); }
        public static bool Ask(string title, string text, string yes) { return Show(title, text, yes, L.T("cancel"), null, null); }

        // check: optional checkbox {label}; its state comes back in on[0]
        public static bool Show(string title, string text, string yes, string no, string check, bool[] on)
        {
            using (Form f = Build(title, Names.Compose(text), yes, no, check, on, null)) return f.ShowDialog() == DialogResult.OK;
        }
        public static string Input(string title, string text, string initial)
        {
            TextBox box = new TextBox { Text = initial };
            using (Form f = Build(title, text, L.T("ok"), L.T("cancel"), null, null, box)) return f.ShowDialog() == DialogResult.OK ? box.Text : null;
        }

        public static Form Build(string title, string text, string yes, string no, string check, bool[] on, TextBox box)
        {
            Theme t = Theme.Current(); float s = Native.ScaleAt(Cursor.Position); Func<int, int> S = delegate (int v) { return (int)Math.Round(v * s); };
            Font body = new Font(L.FontName, 12.5f * s, GraphicsUnit.Pixel), head = new Font(L.FontName, 17f * s, FontStyle.Bold, GraphicsUnit.Pixel);
            Form f = new Form { Text = "iCloud Sync Status", FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = true, ShowIcon = false,
                TopMost = true, StartPosition = FormStartPosition.CenterScreen, BackColor = t.Surface, ForeColor = t.Text, Font = body, AutoScaleMode = AutoScaleMode.None, KeyPreview = true };
            f.HandleCreated += delegate { Theme.TitleBar(f); };
            f.Disposed += delegate { body.Dispose(); head.Dispose(); };
            int w = S(470), pad = S(24), y = S(20);
            Label h = new Label { Text = title, Font = head, AutoSize = false, UseMnemonic = false, Left = pad, Top = y, Width = w - pad * 2 };
            h.Height = TextRenderer.MeasureText(title, head, new Size(h.Width, 0), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height + S(4);
            f.Controls.Add(h); y = h.Bottom + S(8);

            int full = TextRenderer.MeasureText(text, body, new Size(w - pad * 2 - S(20), 0), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl).Height + S(6);
            int max = Math.Max(S(120), Screen.FromPoint(Cursor.Position).WorkingArea.Height - S(320)), hh = Math.Min(full, max);
            Panel p = new Panel { Left = pad, Top = y, Width = w - pad * 2 + S(8), Height = hh, AutoScroll = full > max };
            p.Controls.Add(new Label { Text = text, UseMnemonic = false, AutoSize = false, Width = w - pad * 2 - S(12), Height = full, ForeColor = t.Dark ? t.Sub : t.Text });
            f.Controls.Add(p); y = p.Bottom + S(10);

            if (box != null)
            {
                box.Font = body; box.BorderStyle = BorderStyle.FixedSingle; box.BackColor = t.Bg; box.ForeColor = t.Text; box.SetBounds(pad, y, w - pad * 2, S(26));
                f.Controls.Add(box); y = box.Bottom + S(10); f.Shown += delegate { box.Focus(); box.SelectAll(); };
            }
            if (check != null)
            {
                Toggle c = new Toggle { Checked = on[0], Left = pad, Top = y + S(2), Width = S(42), Height = S(22), AccessibleName = check };
                c.CheckedChanged += delegate { on[0] = c.Checked; };
                Label cl = new Label { Text = check, UseMnemonic = false, AutoSize = false, Left = c.Right + S(8), Top = y, Width = w - pad * 2 - S(52), TextAlign = ContentAlignment.MiddleLeft };
                cl.Height = Math.Max(S(26), TextRenderer.MeasureText(check, body, new Size(cl.Width - S(8), 0), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height + S(4));
                cl.Click += delegate { c.Checked = !c.Checked; };
                f.Controls.Add(c); f.Controls.Add(cl); y = cl.Bottom + S(10);
            }
            int bh = S(34), x = w - pad;
            FlatBtn ok = new FlatBtn { Text = yes, Primary = true, DialogResult = DialogResult.OK, Font = body, Height = bh, Width = FlatBtn.WidthFor(yes, body), Top = y + S(6) };
            FlatBtn cn = null;
            if (no != null) { cn = new FlatBtn { Text = no, DialogResult = DialogResult.Cancel, Font = body, Height = bh, Width = FlatBtn.WidthFor(no, body), Top = y + S(6) }; cn.Left = x - cn.Width; x = cn.Left - S(8); }
            ok.Left = x - ok.Width;
            f.Controls.Add(ok); if (cn != null) f.Controls.Add(cn);
            f.AcceptButton = ok; if (cn != null) f.CancelButton = cn; else f.CancelButton = ok;
            f.ClientSize = new Size(w, ok.Bottom + S(20));
            f.Shown += delegate { Native.SetForegroundWindow(f.Handle); if (box == null) ok.Focus(); };
            return f;
        }
    }

    // ───────────────────────────── Shell ─────────────────────────────
    static class Shell
    {
        public const string DriveUrl = "https://www.icloud.com/iclouddrive/", HomeUrl = "https://github.com/hamsterb0t/iCloudSyncStatus";

        static void Run(string file, string args)
        {
            try { using (Process p = Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = args == "" })) { } } catch { }
        }
        public static void Open(string p) { Run(p, ""); }
        public static void Reveal(string p)
        {
            if (File.Exists(p) || Directory.Exists(p)) { Run("explorer.exe", "/select,\"" + p + "\""); return; }
            string d = Util.SafeParent(p);
            while (!Directory.Exists(d) && d.Length > 3) d = Util.SafeParent(d);
            Run("explorer.exe", "\"" + d + "\"");
        }
        public static void StartICloudDrive() { Run("explorer.exe", "shell:AppsFolder\\AppleInc.iCloud_nzyj5cx40ttqa!iCloudDrive"); }
        public static void OpenICloudApp() { Run("explorer.exe", "shell:AppsFolder\\AppleInc.iCloud_nzyj5cx40ttqa!iCloud"); }
        public static void OpenLogs()
        {
            try
            {
                string pk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages");
                string d = Directory.GetDirectories(pk, "AppleInc.iCloud_*").FirstOrDefault();
                if (d != null) Open(Path.Combine(d, "LocalCache\\Local\\Logs"));
            }
            catch { }
        }
        // The attribute asks iCloud to download or free up the file. It often leaves the second one undone, so that is done here
        public static void SetPinned(string p, bool keep)
        {
            try
            {
                ProcessStartInfo i = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "attrib.exe"), (keep ? "+P -U" : "-P +U") + " \"" + p + "\"") { CreateNoWindow = true, UseShellExecute = false };
                ThreadPool.QueueUserWorkItem(delegate { try { using (Process x = Process.Start(i)) x.WaitForExit(5000); if (!keep) Cf.FreeUp(p); } catch { } });
            }
            catch { }
        }
        public static void Copy(string s) { try { Clipboard.SetDataObject(s, true, 5, 100); } catch { } } // another program may hold the clipboard
    }
}
