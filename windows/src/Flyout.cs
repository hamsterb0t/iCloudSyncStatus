// The window that opens from the tray icon
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace ICloudSyncStatus
{
    class Flyout : Form
    {
        readonly Engine engine;
        readonly Settings settings;
        Snapshot snap = new Snapshot();
        Theme th = Theme.Current();
        float sc;
        int tab, scroll, sel = -1; // tab: 0 activity, 1 pending, 2 problems
        string hover = "", tipText = "";
        int hiddenAt; bool wasHidden;
        readonly ToolTip tip = new ToolTip { ShowAlways = true };
        Font fTitle, fBody, fBold, fSmall, fStatus, fIcon, fIconSm, fIconMd, fIconBig;
        readonly List<KeyValuePair<string, Rectangle>> hits = new List<KeyValuePair<string, Rectangle>>(); // last added is on top
        Rectangle listRect; int searchY;
        const int Wd = 392, Ht = 660, RowH = 60, FooterH = 52, InfoH = 26, BarH = 36;
        readonly HintBox search = new HintBox();
        List<Activity> acts = new List<Activity>();
        List<PendingItem> pend = new List<PendingItem>();
        List<SyncError> errs = new List<SyncError>();
        volatile bool restarting, busy;

        internal bool Pinned; // stays open while pictures are taken
        public event Action ExitRequested, SettingsRequested;
        public event Action<bool> RestartDone;
        public event Action<string, string> Message; // title, text

        public Flyout(Engine e, Settings st)
        {
            engine = e; settings = st;
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual; TopMost = true; KeyPreview = true;
            AutoScaleMode = AutoScaleMode.None; Text = "iCloud Sync Status"; AccessibleName = Text;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            search.BorderStyle = BorderStyle.None;
            search.TextChanged += delegate { scroll = 0; sel = -1; ApplyFilter(); Invalidate(); };
            search.GotFocus += delegate { Invalidate(); }; search.LostFocus += delegate { Invalidate(); };
            Controls.Add(search);
            Deactivate += delegate { HideFlyout(); };
            SetScale(Native.ScaleAt(Cursor.Position));
            Restyle();
        }

        string fontKey;
        void Cue() { search.Hint = search.AccessibleName = L.T("search"); search.Invalidate(); }

        public void SetScale(float s)
        {
            if (s == sc && fBody != null) return;
            sc = s; MakeFonts();
        }
        // A control ignores a new font that equals its old one, so the old one may only be disposed when it really was replaced
        void MakeFonts()
        {
            string key = L.FontName + sc;
            if (key == fontKey) return;
            fontKey = key;
            Font[] old = { fTitle, fBody, fBold, fSmall, fStatus, fIcon, fIconSm, fIconMd, fIconBig };
            Func<float, FontStyle, Font> F = delegate (float px, FontStyle b) { return new Font(L.FontName, px * sc, b, GraphicsUnit.Pixel); };
            Func<float, Font> I = delegate (float px) { return new Font(Glyph.Family, px * sc, GraphicsUnit.Pixel); };
            fTitle = F(15.5f, FontStyle.Bold); fStatus = F(14, FontStyle.Bold); fBold = F(12.7f, FontStyle.Bold); fBody = F(12.2f, FontStyle.Regular); fSmall = F(11.4f, FontStyle.Regular);
            fIcon = I(15); fIconSm = I(9); fIconMd = I(12); fIconBig = I(30);
            search.Font = fBody;
            foreach (Font f in old) if (f != null) f.Dispose();
            Size = new Size(S(Wd), S(Ht));
        }

        // Theme or language changed
        public void Restyle()
        {
            th = Theme.Current(); BackColor = th.Bg; search.BackColor = th.Surface; search.ForeColor = th.Text;
            MakeFonts(); Cue();
            if (IsHandleCreated) Theme.TitleBar(this);
            Invalidate();
        }

        int S(float v) { return (int)Math.Round(v * sc); }

        internal bool Quiet; protected override bool ShowWithoutActivation { get { return Quiet; } } // pictures: never take the keyboard
        protected override CreateParams CreateParams { get { CreateParams cp = base.CreateParams; cp.ClassStyle |= 0x20000; cp.ExStyle |= Quiet ? 0x8000080 : 0x80; return cp; } } // shadow, tool window (and never active)
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try { int pref = 2; Native.DwmSetWindowAttribute(Handle, 33, ref pref, 4); } catch { } // rounded corners
            Theme.TitleBar(this);
        }

        // ── show / hide
        public bool JustHidden { get { return wasHidden && unchecked(Environment.TickCount - hiddenAt) < 300; } } // the click on the tray icon already closed it
        public void HideFlyout()
        {
            if (!Visible || Pinned) return;
            Hide(); engine.UiVisible = false; hiddenAt = Environment.TickCount; wasHidden = true; tip.Hide(this);
        }
        public void ShowAt()
        {
            Point c = Cursor.Position; Screen scr = Screen.FromPoint(c);
            SetScale(Native.ScaleAt(c)); Restyle();
            if (search.Text.Length > 0) search.Text = "";
            Rectangle wa = scr.WorkingArea, b = scr.Bounds; int m = S(12);
            Height = Math.Min(S(Ht), wa.Height - m * 2);
            int x = wa.Left > b.Left ? wa.Left + m : wa.Right - Width - m, y = wa.Top > b.Top ? wa.Top + m : wa.Bottom - Height - m;
            Location = new Point(x, y);
            scroll = 0; sel = -1; engine.UiVisible = true;
            Show(); Activate(); Native.SetForegroundWindow(Handle); ActiveControl = null;
        }
        public void SetTab(int t) { if (t < 0) return; tab = t; scroll = 0; sel = -1; Invalidate(); }
        public void SetSnapshot(Snapshot s) { snap = s; ApplyFilter(); Invalidate(); }
        public void SetSearch(string s) { search.Text = s; }

        void ApplyFilter()
        {
            string q = Names.Compose(search.Text.Trim());
            if (q.Length == 0) { acts = snap.Activities; pend = snap.Pending; errs = snap.Errors; return; }
            Func<string, bool> m = delegate (string x) { return x != null && L.Culture.CompareInfo.IndexOf(Names.Compose(x), q, System.Globalization.CompareOptions.IgnoreCase) >= 0; };
            acts = snap.Activities.Where(a => m(Util.SafeName(a.Path)) || m(Rel(a.Path))).ToList();
            pend = snap.Pending.Where(p => m(Util.SafeName(p.Path)) || m(Rel(p.Path))).ToList();
            errs = snap.Errors.Where(e => m(e.Name) || m(e.Path) || m(e.Reason)).ToList();
        }

        // ── painting
        const TextFormatFlags Line = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;
        // Windows draws split letters as unreadable fragments; the banner says which names are split
        void Txt(Graphics g, string s, Font f, Rectangle r, Color c, TextFormatFlags extra) { TextRenderer.DrawText(g, Names.Compose(s), f, r, c, Line | extra); }
        void Ico(Graphics g, string glyph, Font f, Rectangle r, Color c)
        {
            TextRenderer.DrawText(g, glyph, f, r, c, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
        int Wide(Graphics g, string s, Font f) { return TextRenderer.MeasureText(g, s, f, new Size(2000, 100), TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width; }
        void Hit(string id, Rectangle r) { hits.Add(new KeyValuePair<string, Rectangle>(id, r)); }
        void HoverBox(Graphics g, string id, Rectangle r) { Hit(id, r); if (hover == id) Draw.Fill(g, r, S(5), th.Hover); }
        // Text button that ends at x=right; returns its left edge
        int LinkButton(Graphics g, string id, string text, int right, int y, int h)
        {
            int w = Wide(g, text, fBody) + S(18); Rectangle r = new Rectangle(right - w, y, w, h);
            HoverBox(g, id, r); Txt(g, text, fBody, r, th.Accent, TextFormatFlags.HorizontalCenter);
            return r.X;
        }

        Color StateColor(State s)
        {
            return s == State.Ok ? th.Green : s == State.Syncing || s == State.Checking ? th.Blue : s == State.Error ? th.Red : s == State.Stale ? th.Orange : th.Gray;
        }
        bool HasBar { get { return (tab == 2 && snap.Errors.Count > 0) || (tab == 1 && snap.Pending.Count > 0); } }
        bool HasBanner { get { return snap.Looping || (snap.NameIssues.Count > 0 && !snap.AutoFix && snap.Running); } }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            hits.Clear();
            int W = ClientSize.Width, H = ClientSize.Height;
            g.Clear(th.Bg);

            int y = S(132);
            Rectangle banner = Rectangle.Empty;
            if (HasBanner) { banner = new Rectangle(S(12), S(128), W - S(24), S(38)); y = banner.Bottom + S(6); }
            int tabY = y; searchY = tabY + S(44);
            Rectangle want = new Rectangle(S(46), searchY + (S(34) - search.Height) / 2, W - S(94), search.Height);
            if (search.Bounds != want) search.Bounds = want;
            int top = searchY + S(40), bar = top;
            if (HasBar) top += S(BarH) + 1;
            int infoY = H - S(FooterH) - S(InfoH);
            listRect = new Rectangle(0, top, W, Math.Max(S(RowH), infoY - top));
            ClampScroll();

            // The list goes first; the areas above and below then cover rows that are scrolled halfway out
            g.SetClip(listRect); DrawList(g, W); g.ResetClip();
            using (Brush b = new SolidBrush(th.Bg)) { g.FillRectangle(b, 0, 0, W, top); g.FillRectangle(b, 0, infoY, W, H - infoY); }

            // header
            Ico(g, Glyph.Cloud, fIcon, new Rectangle(S(16), S(10), S(24), S(36)), th.Accent);
            Txt(g, "iCloud Drive", fTitle, new Rectangle(S(42), S(10), S(200), S(36)), th.Text, 0);
            Rectangle bRe = new Rectangle(W - S(88), S(10), S(36), S(36)), bGear = new Rectangle(W - S(48), S(10), S(36), S(36));
            HoverBox(g, "rescan", bRe); Ico(g, Glyph.Refresh, fIcon, bRe, snap.Scanning ? th.Gray : th.Text);
            HoverBox(g, "gear", bGear); Ico(g, Glyph.Settings, fIcon, bGear, th.Text);

            DrawStatus(g, W);
            if (HasBanner) DrawBanner(g, banner);

            // tabs
            string[] names = { L.T("tab.activity"), L.T("tab.pending"), L.T("tab.problems") }; int[] counts = { 0, snap.Pending.Count, snap.Errors.Count };
            int tx = S(12);
            for (int i = 0; i < 3; i++)
            {
                string cnt = counts[i] > 999 ? "999+" : counts[i].ToString(); bool on = i == tab;
                int nw = Wide(g, names[i], fBold), cw = counts[i] > 0 ? Wide(g, cnt, fSmall) + S(12) : 0;
                Rectangle r = new Rectangle(tx, tabY, nw + S(20) + (cw > 0 ? cw + S(4) : 0), S(32));
                HoverBox(g, "tab" + i, r);
                Txt(g, names[i], on ? fBold : fBody, new Rectangle(r.X, r.Y, nw + S(20), r.Height), on ? th.Text : th.Sub, TextFormatFlags.HorizontalCenter);
                if (cw > 0)
                {
                    Rectangle cr = new Rectangle(r.Right - cw - S(8), r.Y + S(7), cw, S(18));
                    Draw.Fill(g, cr, S(9), i == 2 ? th.Red : th.Hover);
                    Txt(g, cnt, fSmall, cr, i == 2 ? th.OnBadge : th.Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding);
                }
                if (on) Draw.Fill(g, new Rectangle(r.X + r.Width / 2 - S(10), r.Bottom - S(2), S(20), S(3)), S(1), th.Accent);
                tx = r.Right + S(2);
            }
            using (Pen pn = new Pen(th.Sep)) g.DrawLine(pn, 0, tabY + S(36), W, tabY + S(36));

            // search
            Rectangle sb = new Rectangle(S(14), searchY, W - S(28), S(34));
            Draw.Fill(g, sb, S(6), th.Surface); Draw.Border(g, sb, S(6), search.Focused ? th.Accent : th.Sep);
            Ico(g, Glyph.Search, fIconMd, new Rectangle(sb.X + S(6), sb.Y, S(24), sb.Height), th.Sub);
            if (search.Text.Length > 0) { Rectangle bc = new Rectangle(sb.Right - S(32), sb.Y + S(3), S(28), S(28)); HoverBox(g, "clearsearch", bc); Ico(g, Glyph.Close, fIconMd, bc, th.Sub); }

            if (HasBar)
            {
                int left = W - S(10); string t;
                if (tab == 2)
                {
                    left = LinkButton(g, "more", L.T("more") + " ▾", left, bar + S(2), S(32));
                    left = LinkButton(g, "fixall", Busy ? L.T("fixing") : L.T("fixAll"), left - S(2), bar + S(2), S(32));
                    t = errs.Count != snap.Errors.Count ? L.N("search.results", errs.Count) : L.N("problems.count", snap.Errors.Count);
                }
                else
                {
                    if (snap.Up.Stale > 0) left = LinkButton(g, "reup", Busy ? L.T("fixing") : L.T("reupload"), left, bar + S(2), S(32));
                    t = TransferLine();
                }
                Txt(g, t, fSmall, new Rectangle(S(16), bar, left - S(18), S(BarH)), th.Sub, 0);
                using (Pen pn = new Pen(th.Sep)) g.DrawLine(pn, S(12), bar + S(BarH), W - S(12), bar + S(BarH));
            }

            // info line: totals on the left, network speed of the PC on the right
            using (Pen pn = new Pen(th.Sep)) g.DrawLine(pn, 0, infoY, W, infoY);
            Rectangle inf = new Rectangle(S(14), infoY + 1, W - S(28), S(InfoH) - 1);
            string net = snap.NetDown + snap.NetUp > 1024 ? "↓ " + Util.FormatSize((long)snap.NetDown) + "/s  ↑ " + Util.FormatSize((long)snap.NetUp) + "/s" : "";
            int netW = net == "" ? 0 : Wide(g, net, fSmall) + S(8);
            if (net != "") { Rectangle nr = new Rectangle(inf.Right - netW, inf.Y, netW, inf.Height); Hit("net", nr); Txt(g, net, fSmall, nr, th.Sub, TextFormatFlags.Right); }
            string foot = !snap.Scanned ? (snap.Scanning ? L.T("scan.running") : "") : L.T("totals", snap.LocalCount.ToString("N0", L.Culture), Util.FormatSize(snap.LocalBytes), snap.CloudOnlyCount.ToString("N0", L.Culture));
            int footW = inf.Width - netW - S(6), part = foot.IndexOf("  ", StringComparison.Ordinal);
            if (part > 0 && Wide(g, foot, fSmall) + S(8) > footW) foot = foot.Substring(0, part); // no room: only what is on this PC
            Txt(g, foot, fSmall, new Rectangle(inf.X, inf.Y, footW, inf.Height), th.Sub, 0);

            // footer buttons
            int fy = H - S(FooterH); using (Pen pn = new Pen(th.Sep)) g.DrawLine(pn, 0, fy, W, fy);
            string[] ids = { "folder", "web", "settings" }, gl = { Glyph.Folder, Glyph.Globe, Glyph.Settings }, lb = { L.T("foot.folder"), L.T("foot.web"), L.T("foot.settings") };
            for (int i = 0; i < 3; i++)
            {
                Rectangle r = new Rectangle(S(6) + i * (W - S(12)) / 3, fy + S(3), (W - S(12)) / 3, S(FooterH) - S(6));
                HoverBox(g, ids[i], r);
                Ico(g, gl[i], fIcon, new Rectangle(r.X, r.Y + S(4), r.Width, S(20)), th.Text);
                Txt(g, lb[i], fSmall, new Rectangle(r.X, r.Y + S(25), r.Width, S(18)), th.Sub, TextFormatFlags.HorizontalCenter);
            }
            using (Pen pn = new Pen(th.Sep)) g.DrawRectangle(pn, 0, 0, W - 1, H - 1);
        }

        void DrawStatus(Graphics g, int W)
        {
            State st = snap.State; bool x = st == State.Error || st == State.Stale;
            Rectangle card = new Rectangle(S(12), S(52), W - S(24), S(70)), bx = new Rectangle(card.Right - S(34), card.Y + S(6), S(28), S(28));
            Hit("status", card);
            Draw.Fill(g, card, S(8), hover == "status" && st != State.Ok && st != State.Stopped ? th.Hover : th.Surface); Draw.Border(g, card, S(8), th.Sep);
            if (x) { HoverBox(g, "dismiss", bx); Ico(g, Glyph.Close, fIconMd, bx, th.Sub); }
            string gl = st == State.Ok ? Glyph.Check : st == State.Syncing || st == State.Checking ? Glyph.Sync : st == State.Error || st == State.Stale ? Glyph.Warning : st == State.Hidden ? Glyph.Info : Glyph.Cloud;
            Rectangle circ = new Rectangle(card.X + S(14), card.Y + S(17), S(36), S(36));
            using (Brush b = new SolidBrush(StateColor(st))) g.FillEllipse(b, circ);
            Ico(g, gl, fIcon, circ, th.OnBadge);
            string title, sub; StatusText(out title, out sub);
            Txt(g, title, fStatus, new Rectangle(card.X + S(60), card.Y + S(13), card.Width - S(68) - (x ? S(28) : 0), S(24)), th.Text, 0);
            Txt(g, sub, fSmall, new Rectangle(card.X + S(60), card.Y + S(37), card.Width - S(68), S(20)), th.Sub, 0);
        }

        void DrawBanner(Graphics g, Rectangle r)
        {
            string text = snap.Looping ? L.T("loop.banner") : L.N("names.banner", snap.NameIssues.Count), act = snap.Looping ? L.T("restart.short") : engine.NamesBusy ? L.T("fixing") : L.T("names.fix");
            Draw.Fill(g, r, S(8), th.Surface); Draw.Border(g, r, S(8), snap.Looping ? th.Orange : th.Accent);
            Hit("bannerinfo", r);
            int left = LinkButton(g, "banner", act, r.Right - S(4), r.Y + S(4), r.Height - S(8));
            Ico(g, snap.Looping ? Glyph.Warning : Glyph.Rename, fIconMd, new Rectangle(r.X + S(8), r.Y, S(24), r.Height), snap.Looping ? th.Orange : th.Accent);
            Txt(g, text, fSmall, new Rectangle(r.X + S(34), r.Y, left - r.X - S(36), r.Height), th.Text, 0);
        }

        static string Part(Transfer t, string arrow, bool brief)
        {
            if (t.Count == 0) return null;
            string s = arrow + " " + t.Count.ToString("N0", L.Culture) + " · " + Util.FormatSize(t.Remaining);
            if (t.Stale > 0) s += " (" + L.N("stalled", t.Stale) + ")";
            if (t.Speed > 0) s += " · " + (arrow == "↑" ? L.T("speed.avg", Util.FormatSpeed(t.Speed)) : Util.FormatSpeed(t.Speed));
            string eta = Util.FormatEta(t.EtaSeconds);
            return eta.Length > 0 && !brief ? s + " · " + eta : s;
        }
        string TransferLine()
        {
            bool both = snap.Down.Count > 0 && snap.Up.Count > 0; string d = Part(snap.Down, "↓", both), u = Part(snap.Up, "↑", both);
            return d != null && u != null ? d + "   " + u : d ?? u ?? "";
        }

        public static string Title(Snapshot s)
        {
            switch (s.State)
            {
                case State.Stopped: return s.RootExists ? L.T("st.notRunning") : L.T("st.noFolder");
                case State.Checking: return L.T("st.checking");
                case State.Error: return L.N("st.errors", s.Errors.Count);
                case State.Stale: return L.N("st.stale", s.Up.Stale);
                case State.Hidden: return L.T("st.hidden");
                case State.Syncing:
                    if (s.FixStatus != null) return L.T("st.fixing");
                    int up = s.Up.Count - s.Up.Stale;
                    if (s.Down.Count > 0 && up > 0) return L.T("st.both", s.Down.Count, up);
                    return s.Down.Count > 0 ? L.N("st.down", s.Down.Count) : L.N("st.up", up);
                default: return L.T("st.ok");
            }
        }

        void StatusText(out string title, out string sub)
        {
            title = Title(snap);
            switch (snap.State)
            {
                case State.Stopped:
                    if (snap.RootExists && restarting) { title = L.T("restart.busy"); sub = L.T("wait"); }
                    else sub = snap.RootExists ? L.T("st.notRunning.sub") : L.T("st.noFolder.sub");
                    break;
                case State.Checking: sub = L.T("wait"); break;
                case State.Error: sub = snap.Down.Count + snap.Up.Count > 0 ? TransferLine() : L.T("st.errors.sub"); break;
                case State.Stale: sub = L.T("st.stale.sub"); break;
                case State.Hidden: sub = L.T("st.hidden.sub"); break;
                case State.Syncing:
                    if (snap.FixStatus != null) { sub = snap.FixStatus; break; }
                    Transfer d = snap.Down, u = snap.Up;
                    sub = L.T("left.size", Util.FormatSize(d.Remaining + u.Remaining));
                    Transfer main = d.Count > 0 ? d : u;
                    if (main.Speed > 0) sub += " · " + (main == u ? L.T("speed.avg", Util.FormatSpeed(main.Speed)) : Util.FormatSpeed(main.Speed));
                    if (main.Speed > 0) sub += " · " + L.T("left.time", Util.FormatEta(main.EtaSeconds));
                    break;
                default: sub = L.T("st.ok.sub", snap.LastScan == DateTime.MinValue ? "-" : snap.LastScan.ToString("t", L.Culture)); break;
            }
        }

        int ItemCount { get { return tab == 0 ? acts.Count : tab == 1 ? pend.Count : errs.Count; } }
        void ClampScroll() { scroll = Math.Max(0, Math.Min(scroll, ItemCount * S(RowH) + S(8) - listRect.Height)); }

        string Rel(string path)
        {
            if (path == null) return "";
            string parent = Util.SafeParent(path);
            return parent.Length <= engine.Root.Length ? "iCloud Drive" : parent.Substring(engine.Root.Length).TrimStart('\\');
        }

        void DrawList(Graphics g, int W)
        {
            int n = ItemCount;
            if (n == 0)
            {
                bool q = search.Text.Trim().Length > 0;
                string msg = q ? L.T("empty.search") : L.T(tab == 0 ? "empty.activity" : tab == 1 ? "empty.pending" : "empty.problems");
                Rectangle ir = new Rectangle(0, listRect.Y + listRect.Height / 2 - S(52), W, S(46));
                Ico(g, q ? Glyph.Search : tab == 2 ? Glyph.Check : tab == 1 ? Glyph.Sync : Glyph.Cloud, fIconBig, ir, th.Gray);
                Txt(g, msg, fBody, new Rectangle(0, ir.Bottom + S(6), W, S(24)), th.Sub, TextFormatFlags.HorizontalCenter);
                if (tab != 0 && !q && snap.IgnoredCount > 0) Txt(g, L.N("ignored.count", snap.IgnoredCount), fSmall, new Rectangle(0, ir.Bottom + S(28), W, S(22)), th.Sub, TextFormatFlags.HorizontalCenter);
                return;
            }
            int rh = S(RowH); DateTime now = DateTime.Now;
            for (int i = Math.Max(0, scroll / rh); i < n; i++)
            {
                int y = listRect.Y + S(4) + i * rh - scroll;
                if (y > listRect.Bottom) break;
                Rectangle row = new Rectangle(S(6), y, W - S(12), rh); string id = "row" + i;
                Hit(id, Rectangle.Intersect(row, listRect));
                if (hover == id || sel == i) Draw.Fill(g, row, S(6), th.Hover);

                string path, name, line2, right = "", badge; Color bc; bool folder = false, bad = false; double progress = -1;
                if (tab == 0)
                {
                    Activity a = acts[i]; path = a.Path; name = Util.SafeName(a.Path);
                    line2 = (a.Kind == Kind.Renamed && a.Detail != null ? L.T("kind.renamedFrom", a.Detail) : Util.KindLabel(a.Kind)) + " · " + Rel(a.Path);
                    right = Util.RelTime(a.Time);
                    switch (a.Kind)
                    {
                        case Kind.Deleted: badge = Glyph.Delete; bc = th.Gray; break;
                        case Kind.RemovedNotOnServer: badge = Glyph.Warning; bc = th.Orange; break;
                        case Kind.AddedCloud: case Kind.FreedUp: badge = Glyph.Cloud; bc = th.Blue; break;
                        case Kind.Renamed: case Kind.NameFixed: badge = Glyph.Rename; bc = th.Blue; break;
                        case Kind.AddedLocal: case Kind.Modified: badge = Glyph.Upload; bc = th.Blue; break;
                        case Kind.Downloaded: badge = Glyph.Download; bc = th.Green; break;
                        default: badge = Glyph.Check; bc = th.Green; break;
                    }
                }
                else if (tab == 1)
                {
                    PendingItem p = pend[i]; path = p.Path; name = Util.SafeName(p.Path); badge = p.Upload ? Glyph.Upload : Glyph.Download; bc = th.Blue;
                    if (p.Upload)
                    {
                        bool stale = p.Stale(now); if (stale) bc = th.Orange;
                        line2 = (stale ? L.T("up.stale", Util.RelTime(p.Since)) : L.T("up.waiting")) + " · " + Util.FormatSize(p.Size) + " · " + Rel(p.Path);
                    }
                    else if (p.Done > 0 && p.Size > 0)
                    {
                        progress = Math.Min(1.0, p.Done / (double)p.Size);
                        right = (int)(progress * 100) + "%" + (p.Speed > 0 ? " · " + Util.FormatSpeed(p.Speed) : "");
                        line2 = Util.FormatSize(p.Done) + " / " + Util.FormatSize(p.Size) + " · " + (p.Speed > 0 ? L.T("left.time", Util.FormatEta((p.Size - p.Done) / p.Speed)) : Rel(p.Path));
                    }
                    else line2 = L.T("down.waiting") + " · " + Util.FormatSize(p.Size) + " · " + Rel(p.Path);
                }
                else
                {
                    SyncError er = errs[i]; path = er.Path; name = er.Name; folder = er.IsFolder; bad = true;
                    line2 = er.Reason + (er.Path != null ? " · " + Rel(er.Path) : er.LocalCopy != null ? " · " + L.T("err.elsewhere") : "");
                    right = er.FromScan ? "" : Util.RelTime(er.LastSeen); badge = "!"; bc = th.Red;
                }

                Rectangle icr = new Rectangle(S(18), y + (rh - S(32)) / 2, S(32), S(32));
                Bitmap bmp = Icons.ForFile(path ?? name, folder); if (bmp != null) g.DrawImage(bmp, icr);
                Rectangle br = new Rectangle(icr.Right - S(12), icr.Bottom - S(12), S(17), S(17));
                using (Brush b = new SolidBrush(hover == id || sel == i ? th.Hover : th.Bg)) g.FillEllipse(b, Rectangle.Inflate(br, S(2), S(2)));
                using (Brush b = new SolidBrush(bc)) g.FillEllipse(b, br);
                Ico(g, badge, badge == "!" ? fBold : fIconSm, br, th.OnBadge);

                int tx = S(62), rw = 0;
                if (right.Length > 0) { rw = Wide(g, right, fSmall) + S(8); Txt(g, right, fSmall, new Rectangle(W - S(16) - rw, y + S(9), rw, S(22)), progress >= 0 ? th.Accent : th.Sub, TextFormatFlags.Right); }
                Txt(g, name, fBold, new Rectangle(tx, y + S(9), W - tx - S(20) - rw, S(22)), th.Text, 0);
                Txt(g, line2, fSmall, new Rectangle(tx, y + S(31), W - tx - S(18), S(20)), bad ? th.Red : th.Sub, 0);
                if (progress >= 0)
                {
                    Rectangle track = new Rectangle(tx + S(3), y + rh - S(7), W - tx - S(22), S(4));
                    Draw.Fill(g, track, S(2), th.Sep); Draw.Fill(g, new Rectangle(track.X, track.Y, Math.Max(S(4), (int)(track.Width * progress)), track.Height), S(2), th.Accent);
                }
            }
            int content = n * rh + S(8);
            if (content > listRect.Height)
            {
                int trackH = listRect.Height - S(8), thumb = Math.Max(S(24), (int)((long)trackH * listRect.Height / content));
                int ty = listRect.Y + S(4) + (int)((long)(trackH - thumb) * scroll / Math.Max(1, content - listRect.Height));
                Draw.Fill(g, new Rectangle(W - S(7), ty, S(4), thumb), S(2), Color.FromArgb(130, th.Sub));
            }
        }

        // ── input
        string HitTest(Point pt) { for (int i = hits.Count - 1; i >= 0; i--) if (hits[i].Value.Contains(pt)) return hits[i].Key; return ""; }
        Rectangle Area(string id) { foreach (KeyValuePair<string, Rectangle> kv in hits) if (kv.Key == id) return kv.Value; return new Rectangle(ClientSize.Width - S(48), S(10), S(36), S(36)); }
        static int RowOf(string h) { return h.StartsWith("row") ? int.Parse(h.Substring(3)) : -1; }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            string h = HitTest(e.Location); if (h == hover) return;
            hover = h; sel = -1;
            Cursor = h == "" || h == "net" || h == "bannerinfo" || (h == "status" && (snap.State == State.Ok || snap.State == State.Stopped || snap.State == State.Checking)) ? Cursors.Default : Cursors.Hand;
            Invalidate();
            string t = ""; int i = RowOf(h);
            if (i >= 0 && tab == 2 && i < errs.Count)
            {
                SyncError er = errs[i]; t = er.Name + "\n" + er.Reason;
                t += "\n" + (er.Path ?? (er.LocalCopy != null ? L.T("err.elsewhere") + ":\n" + er.LocalCopy : L.T("err.noPlace"))) + "\n\n" + L.T("err.tip");
            }
            else if (i >= 0) t = RowPath(i) ?? "";
            else if (h == "net") t = L.T("net.tip");
            else if (h == "bannerinfo" || h == "banner") t = snap.Looping ? L.T("loop.tip") : L.T("names.tip");
            else if (h == "rescan") t = snap.Scanning ? L.T("scan.running") : L.T("menu.rescan");
            else if (h == "gear") t = L.T("menu.title");
            else if (h == "dismiss") t = L.T("dismiss.tip");
            else if (h == "fixall") t = L.T("fixAll.tip");
            else if (h == "reup") t = L.T("reupload.tip");
            if (t != tipText) { tipText = t; tip.SetToolTip(this, t.Length > 0 ? Names.Compose(t) : null); }
        }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = ""; Invalidate(); }
        protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); scroll -= e.Delta * S(RowH) / 120; ClampScroll(); hover = ""; Invalidate(); }

        protected override bool ProcessCmdKey(ref System.Windows.Forms.Message m, Keys k)
        {
            if (k == Keys.Escape) { if (search.Text.Length > 0) search.Text = ""; else HideFlyout(); return true; }
            if (k == (Keys.Control | Keys.Tab) || k == Keys.Tab) { SetTab((tab + 1) % 3); return true; }
            if (k == (Keys.Shift | Keys.Tab)) { SetTab((tab + 2) % 3); return true; }
            if (k == (Keys.Control | Keys.F)) { search.Focus(); return true; }
            int step = k == Keys.Down ? 1 : k == Keys.Up ? -1 : k == Keys.PageDown ? 6 : k == Keys.PageUp ? -6 : 0;
            if (step != 0 && ItemCount > 0)
            {
                sel = Math.Max(0, Math.Min(ItemCount - 1, sel < 0 ? (step > 0 ? 0 : 0) : sel + step)); hover = "";
                int y = sel * S(RowH); if (y < scroll) scroll = y; if (y + S(RowH) + S(8) > scroll + listRect.Height) scroll = y + S(RowH) + S(8) - listRect.Height;
                Invalidate(); return true;
            }
            if (k == Keys.Enter && sel >= 0 && sel < ItemCount) { OpenRow(sel, Center(sel)); return true; }
            if (k == Keys.Apps && sel >= 0 && sel < ItemCount) { ShowRowMenu(sel, Center(sel)); return true; }
            if (k == Keys.F5) { engine.RequestRescan(); return true; }
            return base.ProcessCmdKey(ref m, k);
        }
        Point Center(int i) { return new Point(Width / 2, listRect.Y + S(34) + i * S(RowH) - scroll); }
        protected override void OnKeyPress(KeyPressEventArgs e)
        {
            // Typing anywhere starts a search
            if (!search.Focused && !char.IsControl(e.KeyChar)) { search.Focus(); search.Text += e.KeyChar; search.SelectionStart = search.Text.Length; e.Handled = true; }
            base.OnKeyPress(e);
        }

        string RowPath(int i)
        {
            if (tab == 0 && i < acts.Count) return acts[i].Path;
            if (tab == 1 && i < pend.Count) return pend[i].Path;
            if (tab == 2 && i < errs.Count) return errs[i].Path ?? errs[i].LocalCopy;
            return null;
        }
        void OpenRow(int i, Point at)
        {
            string p = RowPath(i);
            if (p == null) { if (tab == 2) ShowRowMenu(i, at); return; }
            if (tab != 2 && File.Exists(p)) Shell.Open(p); else Shell.Reveal(p);
            HideFlyout();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            string h = HitTest(e.Location); int i = RowOf(h);
            if (e.Button == MouseButtons.Right) { if (i >= 0) ShowRowMenu(i, e.Location); return; }
            if (e.Button != MouseButtons.Left) return;
            if (i >= 0) { OpenRow(i, e.Location); return; }
            if (h.StartsWith("tab")) { SetTab(int.Parse(h.Substring(3))); return; }
            switch (h)
            {
                case "folder": Shell.Open(engine.Root); HideFlyout(); break;
                case "web": Shell.Open(Shell.DriveUrl); HideFlyout(); break;
                case "settings": HideFlyout(); if (SettingsRequested != null) SettingsRequested(); break;
                case "gear": ShowGearMenu(Area("gear")); break;
                case "rescan": engine.RequestRescan(); break;
                case "clearsearch": search.Text = ""; break;
                case "dismiss": DismissWarning(); break;
                case "fixall": FixAll(true); break;
                case "reup": FixAll(false); break;
                case "more": ShowFixMenu(Area("more")); break;
                case "banner": if (snap.Looping) RestartICloud(); else AskFixNames(); break;
                case "status":
                    State st = snap.State;
                    if (st == State.Error) SetTab(2);
                    else if (st == State.Syncing) SetTab(1);
                    else if (st == State.Stale) { SetTab(1); FixAll(false); }
                    else if (st == State.Hidden) SetTab(snap.Errors.Count > 0 ? 2 : 1);
                    break;
            }
        }

        void Refresh2() { SetSnapshot(engine.GetSnapshot()); }
        void IgnoreErrors(IEnumerable<SyncError> list) { engine.Ignore(list.Select(x => x.Key).ToList()); Refresh2(); }
        void DismissWarning()
        {
            DateTime now = DateTime.Now;
            if (snap.State == State.Error) engine.Dismiss(snap.Errors.Select(x => x.Key).ToList());
            else engine.Dismiss(snap.Pending.Where(p => p.Stale(now)).Select(p => Engine.UploadKey(p.Path)).ToList());
            Refresh2();
        }

        // ── file names
        public void AskFixNames()
        {
            if (engine.NamesBusy) return;
            Snapshot s = engine.GetSnapshot(); HideFlyout();
            if (s.NameIssues.Count == 0) { Dialog.Info(L.T("names.title"), L.T("names.none")); return; }
            string list = string.Join("\n", s.NameIssues.Take(8).Select(n => "  • " + Util.SafeName(n.Fixed)));
            if (s.NameIssues.Count > 8) list += "\n  … +" + (s.NameIssues.Count - 8).ToString("N0", L.Culture);
            bool[] auto = { true };
            if (!Dialog.Show(L.T("names.title"), L.N("names.ask", s.NameIssues.Count) + "\n\n" + list + "\n\n" + L.T("names.safety"), L.T("names.fix"), L.T("cancel"), L.T("names.auto"), auto)) return;
            settings.Set("fixNames", auto[0] ? "1" : "0"); engine.AutoFixNames = auto[0];
            engine.FixNames(delegate (int ok, int wait, int blocked)
            {
                string t = L.N("names.done", ok);
                if (wait > 0) t += " " + L.N(engine.AutoFixNames ? "names.waitAuto" : "names.wait", wait);
                if (blocked > 0) t += " " + L.N("names.blocked", blocked);
                Post(delegate { if (Message != null) Message(L.T("names.title"), t); });
            });
        }
        void Post(Action a) { try { BeginInvoke(a); } catch (InvalidOperationException) { } }

        // ── repairs
        public bool Busy { get { return busy || restarting || engine.FixStatus != null; } }

        static string FixLabel(SyncError e)
        {
            if (e.Kind == ErrKind.PathTooLong) return L.T("fix.shorten");
            if (e.Kind == ErrKind.NameConflict) return L.T("menu.reveal");
            if (e.LocalCopy != null) return e.LocalSynced ? L.T("fix.markDone") : L.T("fix.reupload");
            return e.TrashCopy != null ? L.T("fix.restore") : L.T("menu.restart");
        }
        void FixOne(SyncError e)
        {
            if (e.Kind == ErrKind.PathTooLong) RenameFile(e.Path);
            else if (e.Kind == ErrKind.NameConflict) Shell.Reveal(e.Path);
            else if (e.LocalCopy != null && !e.LocalSynced) ReuploadPaths(new[] { e.LocalCopy });
            else if (e.LocalCopy != null) IgnoreErrors(new[] { e });
            else if (e.TrashCopy != null) RunFix(new List<string>(), new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>(e.TrashCopy, null) }, false);
            else RestartICloud();
        }

        string Bullets(IList<string> paths)
        {
            string s = string.Join("\n", paths.Take(8).Select(r => "  • " + r.Substring(engine.Root.Length).TrimStart('\\')));
            return paths.Count > 8 ? s + "\n  … +" + (paths.Count - 8) : s;
        }
        void ReuploadPaths(IEnumerable<string> paths)
        {
            List<string> roots = engine.StuckRoots(paths); if (roots.Count == 0) return;
            HideFlyout();
            if (Dialog.Ask(L.T("reupload"), Bullets(roots) + "\n\n" + L.T("reupload.how") + "\n\n" + L.T("reupload.server"), L.T("reupload"))) RunFix(roots, new List<KeyValuePair<string, string>>(), false);
        }

        // includeErrors=false: stalled uploads only
        void FixAll(bool includeErrors)
        {
            if (Busy) return;
            DateTime now = DateTime.Now;
            List<string> stale = snap.Pending.Where(p => p.Stale(now)).Select(p => p.Path).ToList();
            List<SyncError> el = includeErrors ? snap.Errors.ToList() : new List<SyncError>();
            stale.AddRange(el.Where(e => e.LocalCopy != null && !e.LocalSynced).Select(e => e.LocalCopy));
            List<KeyValuePair<string, string>> trash = includeErrors ? engine.TrashedByICloud() : new List<KeyValuePair<string, string>>();
            List<string> orig = trash.Where(x => x.Value != null).Select(x => x.Value).ToList(); int restoreOrig = orig.Count;
            HashSet<string> have = new HashSet<string>(trash.Select(x => x.Key), StringComparer.OrdinalIgnoreCase);
            foreach (SyncError e in el) if (e.LocalCopy == null && e.TrashCopy != null && have.Add(e.TrashCopy)) trash.Add(new KeyValuePair<string, string>(e.TrashCopy, null));
            List<string> roots = engine.StuckRoots(stale);
            // A restored file goes back into its folder; if that folder never reached iCloud, upload it again as a whole
            foreach (KeyValuePair<string, string> kv in trash)
                if (kv.Value != null && !roots.Any(r => Util.Under(kv.Value, r)))
                    roots.AddRange(engine.StuckRoots(new[] { kv.Value }).Where(r => !Util.Same(r, kv.Value) && !roots.Contains(r)));
            // A file of the same name elsewhere may be the same file or not: only the user can tell
            int same = el.Count(e => e.LocalCopy != null && e.LocalSynced), long_ = el.Count(e => e.Kind == ErrKind.PathTooLong || e.Kind == ErrKind.NameConflict), manual = same + long_;
            int others = el.Count(e => e.LocalCopy == null && e.TrashCopy == null) - long_;

            List<string> lines = new List<string>();
            if (restoreOrig > 0) lines.Add("• " + L.N("plan.restore", restoreOrig) + "\n" + Bullets(orig));
            if (roots.Count > 0) lines.Add("• " + L.N("plan.reupload", roots.Count) + "\n" + Bullets(roots));
            if (trash.Count > restoreOrig) lines.Add("• " + L.N("plan.recover", trash.Count - restoreOrig, L.T("repair.folder")) + "\n" + Bullets(trash.Where(x => x.Value == null).Select(x => x.Key).ToList()));
            if (others > 0) lines.Add("• " + L.N("plan.restart", others));
            HideFlyout();
            string note = manual > 0 ? "\n\n" + L.N("plan.manual", manual) : "";
            if (lines.Count == 0) { Dialog.Info(L.T("fixAll"), L.T("plan.nothing") + note); return; }
            if (!Dialog.Ask(L.T("fixAll"), string.Join("\n\n", lines) + (roots.Count > 0 ? "\n\n" + L.T("reupload.server") : "") + note, L.T("fixAll"))) return;
            if (roots.Count + trash.Count > 0 || others > 0) RunFix(roots, trash, others > 0); else Refresh2();
        }

        void RunFix(List<string> roots, List<KeyValuePair<string, string>> trash, bool restart)
        {
            if (busy) return;
            busy = true; Invalidate();
            // Foreground thread: the process stays alive until every moved item is back in iCloud Drive
            Thread t = new Thread(delegate ()
            {
                List<string> results = new List<string>();
                try
                {
                    if (trash.Count > 0) results.Add(engine.RestoreFromTrash(trash));
                    if (roots.Count > 0) results.Add(engine.Reupload(roots));
                    if (restart) { engine.FixStatus = L.T("restart.busy"); results.Add(L.T(Engine.RestartICloudDrive() ? "restart.ok" : "restart.fail")); }
                }
                catch (Exception ex) { results.Add(ex.Message); }
                finally { busy = false; engine.FixStatus = null; engine.RequestRescan(); }
                Post(delegate { Invalidate(); if (results.Count > 0) Dialog.Info(L.T("fix.result"), string.Join("\n\n", results)); });
            });
            t.IsBackground = false; t.Start();
        }

        public void RestartICloud()
        {
            if (Busy) return;
            HideFlyout();
            if (!Dialog.Ask(L.T("menu.restart"), L.T("restart.ask"), L.T("restart.short"))) return;
            restarting = true; Invalidate();
            Thread t = new Thread(delegate ()
            {
                bool ok = Engine.RestartICloudDrive(); restarting = false; engine.RequestRescan();
                Post(delegate { Invalidate(); if (RestartDone != null) RestartDone(ok); });
            });
            t.IsBackground = true; t.Start();
        }

        void Explain(ErrKind kind, List<SyncError> list)
        {
            HideFlyout();
            if (kind == ErrKind.OrphanParent || kind == ErrKind.LostItem)
            {
                int local = list.Count(x => x.LocalCopy != null);
                if (Dialog.Ask(L.T("why.title"), L.T("why.orphan") + (local > 0 ? "\n\n" + L.N("why.local", local) : ""), L.T("menu.web"))) Shell.Open(Shell.DriveUrl);
            }
            else if (kind == ErrKind.PathTooLong) Dialog.Info(L.T("why.title"), L.T("why.long"));
            else if (kind == ErrKind.NameConflict) Dialog.Info(L.T("why.title"), list[0].Reason + "\n\n" + L.T("why.name"));
            else Dialog.Info(L.T("why.title"), L.T("why.other"));
        }

        void RenameFile(string path)
        {
            if (Busy) return; // the file may be on its way right now
            FileRec r; bool d; if (path == null || !Cf.Stat(path, out r, out d)) return;
            HideFlyout();
            string dir = Util.SafeParent(path), ext = Util.Ext(path), cur = Util.SafeName(path); cur = cur.Substring(0, cur.Length - ext.Length);
            int max = 259 - dir.Length - 1 - ext.Length;
            if (max < 1) { Dialog.Info(L.T("shorten.title"), L.T("shorten.folder")); Shell.Reveal(dir); return; }
            string nn = Dialog.Input(L.T("shorten.title"), L.T("shorten.ask", max, ext), cur.Length > max ? cur.Substring(0, max) : cur);
            if (nn == null) return;
            nn = nn.Trim().TrimEnd('.');
            if (nn.Length == 0 || nn.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) { Dialog.Info(L.T("shorten.title"), L.T("shorten.bad")); return; }
            int err = Native.RenameExclusive(path, Util.Combine(dir, nn + ext));
            engine.RequestRescan();
            if (err != 0) Dialog.Info(L.T("shorten.title"), Native.ErrorText(err));
        }

        // ── menus
        void ShowRowMenu(int i, Point at)
        {
            string p = RowPath(i); ContextMenuStrip m = Menus.New();
            if (tab == 2 && i < errs.Count)
            {
                SyncError er = errs[i];
                ToolStripMenuItem fx = Menus.Add(m, FixLabel(er), delegate { FixOne(er); }); fx.Font = new Font(m.Font, FontStyle.Bold); fx.Enabled = !Busy;
                Menus.Add(m, L.T("menu.why"), delegate { Explain(er.Kind, new List<SyncError> { er }); });
                Menus.Sep(m);
                Menus.Add(m, L.T("menu.ignore"), delegate { IgnoreErrors(new[] { er }); });
                if (er.Group != null) Menus.Add(m, L.N("menu.ignoreGroup", snap.Errors.Count(x => x.Group == er.Group)), delegate { engine.Ignore(new[] { "group:" + er.Group }); Refresh2(); });
                Menus.Sep(m);
                if (p != null) Menus.Add(m, L.T("menu.reveal"), delegate { Shell.Reveal(p); });
                Menus.Add(m, L.T("menu.copyError"), delegate { Shell.Copy(er.Name + " — " + er.Reason + (p != null ? "\r\n" + p : "")); });
            }
            else if (p != null)
            {
                bool up = tab == 1 && i < pend.Count && pend[i].Upload; FileRec r; bool d;
                if (up) { ToolStripMenuItem ru = Menus.Add(m, L.T("reupload"), delegate { ReuploadPaths(new[] { p }); }); ru.Font = new Font(m.Font, FontStyle.Bold); ru.Enabled = !Busy; Menus.Sep(m); }
                if (Cf.Stat(p, out r, out d))
                {
                    Menus.Add(m, L.T("menu.open"), delegate { Shell.Open(p); HideFlyout(); });
                    Menus.Add(m, L.T("menu.reveal"), delegate { Shell.Reveal(p); });
                    Menus.Sep(m);
                    ToolStripMenuItem keep = Menus.Add(m, L.T("menu.keep"), delegate { Shell.SetPinned(p, true); }); keep.Checked = Util.Pinned(r.Attr);
                    // Freeing up a file that is not uploaded yet would lose it
                    ToolStripMenuItem free = Menus.Add(m, L.T("menu.free"), delegate { Shell.SetPinned(p, false); }); free.Enabled = !Util.CloudOnly(r.Attr) && !Util.NotInSync(r);
                    Menus.Sep(m);
                }
                else Menus.Add(m, L.T("menu.reveal"), delegate { Shell.Reveal(p); });
                if (up) Menus.Add(m, L.T("menu.hideUpload"), delegate { engine.Ignore(new[] { Engine.UploadKey(p) }); Refresh2(); });
                Menus.Add(m, L.T("menu.copyPath"), delegate { Shell.Copy(p); });
            }
            if (m.Items.Count > 0) m.Show(this, at);
        }

        void ShowFixMenu(Rectangle r)
        {
            List<SyncError> all = snap.Errors.ToList(), orphan = all.Where(x => x.Kind == ErrKind.OrphanParent || x.Kind == ErrKind.LostItem).ToList(), local = orphan.Where(x => x.LocalCopy != null).ToList();
            ContextMenuStrip m = Menus.New();
            if (orphan.Count > 0)
            {
                Menus.Add(m, L.N("menu.whyOrphan", orphan.Count), delegate { Explain(ErrKind.OrphanParent, orphan); });
                if (local.Count > 0) Menus.Add(m, L.N("menu.ignoreLocal", local.Count), delegate { IgnoreErrors(local); });
                Menus.Sep(m);
            }
            Menus.Add(m, L.T("menu.restart"), RestartICloud).Enabled = !Busy;
            Menus.Add(m, L.T("menu.ignoreAll"), delegate { IgnoreErrors(all); });
            m.Show(this, new Point(r.Right, r.Bottom), ToolStripDropDownDirection.BelowLeft);
        }

        void ShowGearMenu(Rectangle r)
        {
            ContextMenuStrip m = Menus.New();
            Menus.Add(m, L.T("menu.settings"), delegate { HideFlyout(); if (SettingsRequested != null) SettingsRequested(); });
            Menus.Add(m, L.T("menu.icloud"), delegate { Shell.OpenICloudApp(); HideFlyout(); });
            Menus.Sep(m);
            Menus.Add(m, L.T("names.menu"), AskFixNames).Enabled = !engine.NamesBusy;
            Menus.Add(m, L.T("menu.restart"), RestartICloud).Enabled = !Busy;
            Menus.Sep(m);
            Menus.Add(m, L.T("menu.clearActivity"), delegate { engine.ClearActivities(); Refresh2(); });
            if (snap.IgnoredCount > 0) Menus.Add(m, L.N("menu.showIgnored", snap.IgnoredCount), delegate { engine.ClearIgnored(); Refresh2(); });
            Menus.Add(m, L.T("menu.logs"), delegate { Shell.OpenLogs(); HideFlyout(); });
            Menus.Sep(m);
            Menus.Add(m, L.T("menu.quit"), delegate { if (ExitRequested != null) ExitRequested(); });
            m.Show(this, new Point(r.Right, r.Bottom), ToolStripDropDownDirection.BelowLeft);
        }
    }
}
