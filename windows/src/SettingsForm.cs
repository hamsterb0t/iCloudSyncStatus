using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace ICloudSyncStatus
{
    class SettingsForm : Form
    {
        public static readonly string[] LangNames = { "English", "한국어", "日本語", "简体中文", "繁體中文", "Español", "Français", "Deutsch", "Português (Brasil)", "Italiano" };
        readonly Engine engine; readonly Settings st; readonly Flyout flyout; readonly bool demo;
        public event Action Restyled;
        float s; Font body, bold, head, small; string fontKey;
        FlatBtn fixNow, undo; Label found;
        readonly System.Windows.Forms.Timer refresh = new System.Windows.Forms.Timer { Interval = 1500 };

        public SettingsForm(Engine e, Settings settings, Flyout f, bool demoMode)
        {
            engine = e; st = settings; flyout = f; demo = demoMode;
            FormBorderStyle = FormBorderStyle.FixedSingle; MaximizeBox = false; MinimizeBox = false; StartPosition = FormStartPosition.CenterScreen; AutoScaleMode = AutoScaleMode.None; KeyPreview = true;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            s = Native.ScaleAt(Cursor.Position);
            Build();
            refresh.Tick += delegate { Live(); }; refresh.Start();
            Disposed += delegate { refresh.Dispose(); foreach (Font x in new[] { body, bold, head, small }) x.Dispose(); };
        }
        internal bool Quiet; protected override bool ShowWithoutActivation { get { return Quiet; } }
        public void Rescale(float v) { s = v; Build(); }
        int S(int v) { return (int)Math.Round(v * s); }
        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Theme.TitleBar(this); }
        protected override bool ProcessCmdKey(ref Message m, Keys k) { if (k == Keys.Escape) { Close(); return true; } return base.ProcessCmdKey(ref m, k); }

        void Build()
        {
            Theme t = Theme.Current();
            SuspendLayout();
            foreach (Control c in Controls.Cast<Control>().ToList()) c.Dispose();
            string key = L.FontName + s;
            if (key != fontKey) // a form ignores a new font that equals its old one, so only a replaced font may be disposed
            {
                fontKey = key; Font[] old = { body, bold, head, small };
                body = new Font(L.FontName, 13f * s, GraphicsUnit.Pixel); bold = new Font(L.FontName, 13f * s, FontStyle.Bold, GraphicsUnit.Pixel);
                head = new Font(L.FontName, 14.5f * s, FontStyle.Bold, GraphicsUnit.Pixel); small = new Font(L.FontName, 11.5f * s, GraphicsUnit.Pixel);
                Font = body;
                foreach (Font f in old) if (f != null) f.Dispose();
            }
            BackColor = t.Bg; ForeColor = t.Text; Text = L.T("menu.settings") + " — iCloud Sync Status";
            if (IsHandleCreated) Theme.TitleBar(this);
            int y = S(14);

            y = Section(L.T("set.general"), y);
            int li = Math.Max(0, Array.IndexOf(L.Codes, st.Get("lang") ?? ""));
            bool sysLang = string.IsNullOrEmpty(st.Get("lang"));
            y = Row(L.T("set.language"), null, Choice(sysLang ? L.T("set.system") : LangNames[li], delegate (ContextMenuStrip m)
            {
                Menus.Add(m, L.T("set.system"), delegate { SetLang(""); }).Checked = sysLang; Menus.Sep(m);
                for (int i = 0; i < L.Codes.Length; i++) { string code = L.Codes[i]; Menus.Add(m, LangNames[i], delegate { SetLang(code); }).Checked = !sysLang && code == st.Get("lang"); }
            }), y);
            string[] modes = { "system", "light", "dark" };
            y = Row(L.T("set.theme"), null, Choice(L.T("set." + Theme.Mode), delegate (ContextMenuStrip m)
            {
                foreach (string q in modes) { string mode = q; Menus.Add(m, L.T("set." + mode), delegate { st.Set("theme", mode); Theme.Mode = mode; Apply(); }).Checked = Theme.Mode == mode; }
            }), y);
            y = Row(L.T("set.startup"), null, Switch(L.T("set.startup"), !demo && Startup.IsEnabled(), delegate (bool on) { if (!demo) Startup.Set(on); }), y);
            y = Row(L.T("set.notify"), L.T("set.notify.sub"), Switch(L.T("set.notify"), st.Get("notify") != "0", delegate (bool on) { st.Set("notify", on ? "1" : "0"); }), y);

            y = Section(L.T("names.title"), y + S(8));
            y = Row(L.T("names.auto"), L.T("names.auto.sub"), Switch(L.T("names.auto"), engine.AutoFixNames, delegate (bool on) { st.Set("fixNames", on ? "1" : "0"); engine.AutoFixNames = on; Live(); }), y);
            fixNow = Btn(L.T("names.fix"), delegate { flyout.AskFixNames(); });
            y = Row(" ", null, fixNow, y); found = (Label)Controls[Controls.Count - 2];
            y = Row(L.T("names.other"), L.T("names.other.sub"), Btn(L.T("choose"), OtherFolder), y);
            undo = Btn(L.T("names.undo.btn"), delegate
            {
                if (!Dialog.Ask(L.T("names.undo"), L.N("names.undo.ask", engine.UndoableNames), L.T("names.undo.btn"))) return;
                st.Set("fixNames", "0"); engine.AutoFixNames = false; Build();
                Thread w = new Thread(delegate () // one at a time, like the repair
                {
                    int n = engine.UndoNames();
                    try { flyout.BeginInvoke((MethodInvoker)delegate { Dialog.Info(L.T("names.undo"), L.N("names.undone", n)); }); } catch (InvalidOperationException) { }
                });
                w.IsBackground = true; w.Start();
            });
            y = Row(L.T("names.undo"), null, undo, y);

            y = Section(L.T("set.data"), y + S(8));
            y = Row(L.T("set.backup"), L.T("set.backup.sub"), Btn(L.T("menu.open"), delegate { string b = Path.Combine(engine.DataDir, "backup"); try { Directory.CreateDirectory(b); } catch { } Shell.Open(b); }), y);
            y = Row("iCloud Sync Status " + Program.Version, L.T("set.unofficial"), Btn("GitHub", delegate { Shell.Open(Shell.HomeUrl); }), y);
            ClientSize = new Size(S(500), y + S(14));
            Live();
            ResumeLayout();
        }

        // Rows are plain controls, so they work with the keyboard and screen readers
        int Section(string text, int y)
        {
            Controls.Add(new Label { Text = text, Font = head, UseMnemonic = false, AutoSize = false, Left = S(20), Top = y, Width = S(460), Height = S(28), TextAlign = ContentAlignment.MiddleLeft, ForeColor = Theme.Current().Accent });
            return y + S(32);
        }
        int Row(string title, string sub, Control c, int y)
        {
            int w = S(460) - c.Width - S(16);
            int h1 = TextRenderer.MeasureText(title, body, new Size(w, 0), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height + S(2), h2 = 0;
            if (sub != null)
            {
                h2 = TextRenderer.MeasureText(sub, small, new Size(w - S(6), 0), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height + S(2);
                Controls.Add(new Label { Text = sub, Font = small, UseMnemonic = false, AutoSize = false, Left = S(20), Top = y + S(6) + h1, Width = w, Height = h2, ForeColor = Theme.Current().Sub });
            }
            int h = Math.Max(S(42), h1 + h2 + S(12));
            Controls.Add(new Label { Text = title, UseMnemonic = false, AutoSize = false, Left = S(20), Top = sub == null ? y + (h - h1) / 2 : y + S(6), Width = w, Height = h1 });
            c.Left = S(480) - c.Width; c.Top = y + (h - c.Height) / 2;
            Controls.Add(c);
            return y + h;
        }
        FlatBtn Btn(string text, Action a) { FlatBtn b = new FlatBtn { Text = text, Font = body, Height = S(32), Width = FlatBtn.WidthFor(text, body) }; b.Click += delegate { a(); }; return b; }
        FlatBtn Choice(string text, Action<ContextMenuStrip> fill)
        {
            FlatBtn b = null;
            b = Btn(text + "  ▾", delegate { ContextMenuStrip m = Menus.New(); fill(m); m.Show(b, new Point(b.Width, b.Height), ToolStripDropDownDirection.BelowLeft); });
            return b;
        }
        Toggle Switch(string name, bool on, Action<bool> a) { Toggle t = new Toggle { Checked = on, Width = S(46), Height = S(24), AccessibleName = name }; t.CheckedChanged += delegate { a(t.Checked); }; return t; }

        void Apply() { flyout.Restyle(); if (Restyled != null) Restyled(); BeginInvoke((MethodInvoker)Build); }
        void SetLang(string code) { st.Set("lang", code); L.Use(code); Apply(); }

        void Live()
        {
            if (found == null || found.IsDisposed) return;
            int n = engine.GetSnapshot().NameIssues.Count;
            string t = engine.NamesBusy ? L.T("fixing") : n == 0 ? L.T("names.none") : L.N("names.banner", n);
            if (found.Text != t) found.Text = t;
            fixNow.Enabled = n > 0 && !engine.NamesBusy; undo.Enabled = engine.UndoableNames > 0 && !engine.NamesBusy && !flyout.Busy;
        }

        void OtherFolder()
        {
            using (FolderBrowserDialog d = new FolderBrowserDialog { Description = L.T("names.other.sub"), ShowNewFolderButton = false })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                string p = d.SelectedPath;
                if (Util.Under(p, engine.Root)) { flyout.AskFixNames(); return; } // iCloud Drive has its own, sync-aware path
                if (Util.Under(engine.Root, p) || p.Length <= 3 || Util.Under(p, Environment.GetFolderPath(Environment.SpecialFolder.Windows)) || Util.Under(p, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)))
                { Dialog.Info(L.T("names.other"), L.T("names.other.no")); return; }
                if (!Dialog.Ask(L.T("names.other"), p + "\n\n" + L.T("names.other.ask"), L.T("names.fix"))) return;
                Thread t = new Thread(delegate ()
                {
                    int[] r = Names.FixFolder(p);
                    string msg = L.N("names.done", r[0]) + (r[1] > 0 ? " " + L.N("names.blocked", r[1]) : "");
                    try { flyout.BeginInvoke((MethodInvoker)delegate { Dialog.Info(L.T("names.other"), msg); }); } catch (InvalidOperationException) { }
                });
                t.Start();
            }
        }
    }
}
