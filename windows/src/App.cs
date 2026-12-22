// Tray icon, start-up and command line
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Versioning;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("iCloud Sync Status")]
[assembly: AssemblyProduct("iCloud Sync Status")]
[assembly: AssemblyCompany("hamsterb0t")]
[assembly: AssemblyCopyright("MIT License")]
[assembly: AssemblyVersion(ICloudSyncStatus.Program.Version + ".0")]
[assembly: AssemblyFileVersion(ICloudSyncStatus.Program.Version + ".0")]
[assembly: TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")] // turns on long path support

namespace ICloudSyncStatus
{
    static class Startup
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", Name = "iCloudSyncStatus";
        public static bool IsEnabled() { try { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey)) return k != null && k.GetValue(Name) != null; } catch { return false; } }
        public static void Set(bool on)
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
                    if (on) k.SetValue(Name, "\"" + Application.ExecutablePath + "\" --startup"); else k.DeleteValue(Name, false);
            }
            catch { }
        }

        // Windows 11 hides new tray icons: show ours once, afterwards the user decides
        public static bool PromoteTrayIcon()
        {
            try
            {
                using (RegistryKey root = Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings"))
                {
                    if (root == null) return false;
                    foreach (string sub in root.GetSubKeyNames())
                        using (RegistryKey k = root.OpenSubKey(sub, true))
                        {
                            string exe = k == null ? null : k.GetValue("ExecutablePath") as string;
                            if (exe == null || !Util.Same(exe, Application.ExecutablePath)) continue;
                            k.SetValue("IsPromoted", 1, RegistryValueKind.DWord); return true;
                        }
                }
            }
            catch { }
            return false;
        }
    }

    class TrayApp : ApplicationContext
    {
        readonly Engine engine; readonly Settings settings; readonly Flyout flyout; readonly bool custom;
        readonly NotifyIcon tray = new NotifyIcon();
        readonly System.Windows.Forms.Timer ui = new System.Windows.Forms.Timer { Interval = 1000 }, spin = new System.Windows.Forms.Timer { Interval = 180 };
        readonly RegisteredWaitHandle showWait;
        SettingsForm form;
        State lastState = (State)(-1); int lastVersion = -1, frame; bool lastBarDark, lastAppDark;
        DateTime lastRel = DateTime.Now; Icon icon;

        public TrayApp(EventWaitHandle show, Engine e, Settings st, bool customFolders, bool pin)
        {
            engine = e; settings = st; custom = customFolders;
            flyout = new Flyout(engine, settings) { Pinned = pin }; IntPtr force = flyout.Handle; // handle needed for Invoke
            flyout.ExitRequested += Quit; flyout.SettingsRequested += ShowSettings;
            flyout.Message += delegate (string t, string x) { Balloon(t, x, ToolTipIcon.Info, 0, true); };
            flyout.RestartDone += delegate (bool ok) { Balloon(L.T("menu.restart"), L.T(ok ? "restart.ok" : "restart.fail"), ok ? ToolTipIcon.Info : ToolTipIcon.Warning, -1, true); };

            lastBarDark = Theme.TaskbarDark(); lastAppDark = Theme.AppsDark();
            tray.Text = "iCloud Drive"; UpdateIcon(State.Checking); tray.Visible = true;
            tray.BalloonTipClicked += delegate { ShowFlyout(); flyout.SetTab(balloonTab); };
            tray.MouseClick += delegate (object o, MouseEventArgs m)
            {
                if (m.Button != MouseButtons.Left) return;
                if (flyout.Visible) flyout.HideFlyout(); else if (!flyout.JustHidden) ShowFlyout();
            };
            tray.MouseDoubleClick += delegate (object o, MouseEventArgs m) { if (m.Button == MouseButtons.Left) { flyout.HideFlyout(); Shell.Open(engine.Root); } };
            BuildMenu();

            engine.AutoFixNames = settings.Get("fixNames") == "1";
            engine.Start();
            if (engine.Recovered > 0) Balloon(L.T("repair.recovered.title"), L.N("repair.recovered.text", engine.Recovered), ToolTipIcon.Info, 0, true);
            if (settings.Get("dismissMigrated") == null) { engine.MigrateIgnoredToDismissed(); settings.Set("dismissMigrated", "1"); }
            if (!custom)
            {
                if (settings.Get("autostartInit") == null) { Startup.Set(true); settings.Set("autostartInit", "1"); }
                else if (Startup.IsEnabled()) Startup.Set(true); // the exe may have moved
                PromoteLater();
            }
            ui.Tick += delegate { UiTick(); }; ui.Start();
            spin.Tick += delegate { frame++; UpdateIcon(State.Syncing); };
            showWait = ThreadPool.RegisterWaitForSingleObject(show, delegate { try { flyout.BeginInvoke((MethodInvoker)ShowFlyout); } catch (InvalidOperationException) { } }, null, -1, false);
        }

        void PromoteLater()
        {
            if (settings.Get("trayPromoted") != null) return;
            int tries = 0; System.Windows.Forms.Timer t = new System.Windows.Forms.Timer { Interval = 6000 };
            t.Tick += delegate { bool ok = Startup.PromoteTrayIcon(); if (ok) settings.Set("trayPromoted", "1"); if (ok || ++tries > 10) t.Dispose(); };
            t.Start();
        }

        void BuildMenu()
        {
            ContextMenuStrip old = tray.ContextMenuStrip, m = new ContextMenuStrip(); Menus.Style(m);
            Menus.Add(m, L.T("menu.show"), ShowFlyout).Font = new Font(m.Font, FontStyle.Bold);
            Menus.Add(m, L.T("menu.folder"), delegate { Shell.Open(engine.Root); });
            Menus.Add(m, L.T("menu.web"), delegate { Shell.Open(Shell.DriveUrl); });
            Menus.Sep(m);
            Menus.Add(m, L.T("menu.rescan"), engine.RequestRescan);
            Menus.Add(m, L.T("menu.restart"), flyout.RestartICloud);
            Menus.Add(m, L.T("menu.settings"), ShowSettings);
            Menus.Sep(m);
            Menus.Add(m, L.T("menu.quit"), Quit);
            tray.ContextMenuStrip = m;
            if (old != null) old.Dispose();
        }

        void ShowFlyout() { Snapshot s = engine.GetSnapshot(); lastVersion = s.Version; flyout.SetSnapshot(s); flyout.ShowAt(); }
        public void ShowSettings()
        {
            if (form == null || form.IsDisposed) { form = new SettingsForm(engine, settings, flyout, custom); form.Restyled += delegate { BuildMenu(); lastVersion = -1; }; }
            form.Show(); form.Activate(); Native.SetForegroundWindow(form.Handle);
        }

        void UiTick()
        {
            bool rel = (DateTime.Now - lastRel).TotalSeconds > 30, bar = Theme.TaskbarDark(), dark = Theme.AppsDark();
            if (dark != lastAppDark) { lastAppDark = dark; flyout.Restyle(); BuildMenu(); if (form != null && !form.IsDisposed) form.Rescale(Native.ScaleAt(form.Location)); }
            if (engine.Version == lastVersion && !rel && bar == lastBarDark) return;
            Snapshot s = engine.GetSnapshot(); lastVersion = s.Version; if (rel) lastRel = DateTime.Now;
            Notify(s);
            State st = s.State;
            if (st != lastState || bar != lastBarDark) { lastBarDark = bar; lastState = st; UpdateIcon(st); spin.Enabled = st == State.Syncing; }
            string text = "iCloud Drive\n" + Flyout.Title(s);
            if (st == State.Syncing && s.Down.Speed > 0) text += "\n↓ " + Util.FormatSpeed(s.Down.Speed);
            tray.Text = text.Length > 63 ? text.Substring(0, 62) + "…" : text; // Windows limit
            if (flyout.Visible) flyout.SetSnapshot(s);
        }

        // ── notifications
        readonly HashSet<string> known = new HashSet<string>(); readonly DateTime started = DateTime.Now;
        DateTime lastErr = DateTime.MinValue; int balloonTab = -1, downPeak, upPeak; bool namesTold;

        void Balloon(string title, string text, ToolTipIcon i, int tab, bool force)
        {
            if (!force && settings.Get("notify") == "0") return;
            balloonTab = tab; try { tray.ShowBalloonTip(5000, title, text, i); } catch { }
        }
        void Notify(Snapshot s)
        {
            if (!s.Scanned) return;
            DateTime now = DateTime.Now; bool warm = (now - started).TotalSeconds > 90; int fresh = 0; // nothing about what was there before the start
            foreach (SyncError e in s.Errors) if (known.Add(e.Key)) fresh++;
            if (warm && fresh > 0 && (now - lastErr).TotalMinutes >= 10) { lastErr = now; Balloon(L.N("st.errors", fresh), L.T("note.errors"), ToolTipIcon.Warning, 2, false); }
            if (!namesTold && s.NameIssues.Count > 0 && !engine.AutoFixNames && settings.Get("fixNames") == null)
            { namesTold = true; settings.Set("fixNames", "0"); Balloon(L.T("names.title"), L.N("names.banner", s.NameIssues.Count), ToolTipIcon.Info, 0, false); }

            int down = s.Down.Count, up = s.Up.Count - s.Up.Stale;
            if (warm && downPeak > 0 && down == 0) Balloon(L.T("note.down"), L.N("note.down.text", downPeak), ToolTipIcon.Info, 0, false);
            if (warm && upPeak > 0 && up == 0 && s.Up.Stale == 0) Balloon(L.T("note.up"), L.N("note.up.text", upPeak), ToolTipIcon.Info, 0, false);
            downPeak = down == 0 ? 0 : Math.Max(downPeak, down); upPeak = up == 0 ? 0 : Math.Max(upPeak, up);
        }

        void UpdateIcon(State st) { Icon old = icon; icon = Icons.Tray(st, SystemInformation.SmallIconSize.Width, lastBarDark, frame); tray.Icon = icon; if (old != null) old.Dispose(); }

        void Quit()
        {
            if (flyout.Busy) { Dialog.Info(L.T("menu.quit"), L.T("quit.busy")); return; } // files may be outside iCloud Drive right now
            showWait.Unregister(null); ui.Stop(); spin.Stop(); engine.Stop();
            tray.Visible = false; tray.Dispose(); ExitThread();
        }
    }

    static class Program
    {
        public const string Version = "2.0.0";

        static string Opt(string[] a, string name) { int i = Array.IndexOf(a, name); return i >= 0 && i + 1 < a.Length ? a[i + 1] : null; }

        [STAThread]
        static void Main(string[] args)
        {
            Cf.Expose();
            Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
            // --root and --data run a separate copy on other folders, --pin keeps its window open (for testing)
            string root = Opt(args, "--root"), data = Opt(args, "--data"); bool demo = args.Contains("--demo"), custom = root != null || data != null || demo;
            if (demo && data == null) data = Path.Combine(Path.GetTempPath(), "iCloudSyncStatus-demo");
            Engine engine = new Engine(demo ? Demo.Root : root, data); Settings st = new Settings(engine.DataDir);
            Theme.Mode = Opt(args, "--theme") ?? st.Get("theme") ?? "system"; L.Use(Opt(args, "--lang") ?? st.Get("lang"));
            if (Opt(args, "--render") != null) { Demo.Render(Opt(args, "--render"), engine, st, float.Parse(Opt(args, "--scale") ?? "2", System.Globalization.CultureInfo.InvariantCulture)); return; }
            Application.ThreadException += delegate (object o, ThreadExceptionEventArgs e) { Log(engine, e.Exception); };
            AppDomain.CurrentDomain.UnhandledException += delegate (object o, UnhandledExceptionEventArgs e) { Log(engine, e.ExceptionObject as Exception); };

            string id = custom ? "." + engine.DataDir.ToLowerInvariant().GetHashCode().ToString("x") : ""; bool created;
            using (Mutex mtx = new Mutex(true, @"Local\iCloudSyncStatus.Single" + id, out created))
            using (EventWaitHandle show = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\iCloudSyncStatus.Show" + id))
            {
                bool quiet = args.Contains("--startup") || args.Contains("--background");
                if (!created) { if (!quiet) show.Set(); return; } // already running: open its window
                TrayApp app = new TrayApp(show, engine, st, custom, args.Contains("--pin"));
                if (args.Contains("--settings")) app.ShowSettings();
                else if (!quiet) { System.Windows.Forms.Timer t = new System.Windows.Forms.Timer { Interval = 800 }; t.Tick += delegate { t.Dispose(); show.Set(); }; t.Start(); }
                Application.Run(app);
                GC.KeepAlive(mtx);
            }
        }

        static void Log(Engine e, Exception x)
        {
            try { File.AppendAllText(Path.Combine(e.DataDir, "error.log"), DateTime.Now.ToString("s") + " " + Version + " " + x + Environment.NewLine); } catch { }
        }
    }

    // Invented files for the README pictures: no real names, no iCloud needed
    static class Demo
    {
        public const string Root = @"C:\Users\Me\iCloudDrive";
        public static Snapshot Make(string scene)
        {
            DateTime n = DateTime.Now; bool ko = L.Code == "ko";
            Snapshot s = new Snapshot { Running = true, RootExists = true, Scanned = true, LastScan = n, LocalCount = 12480, LocalBytes = 91L << 30, CloudOnlyCount = 3106 };
            string docs = ko ? "문서" : "Documents", pics = ko ? "사진" : "Photos", work = ko ? "업무" : "Work";
            Action<double, Kind, string> A = delegate (double min, Kind k, string p) { s.Activities.Add(new Activity { Time = n.AddMinutes(-min), Kind = k, Path = Root + "\\" + p }); };
            A(0.2, Kind.Uploaded, work + (ko ? "\\2026 4분기 보고서.docx" : "\\Q4 report.docx"));
            A(1, Kind.NameFixed, docs + (ko ? "\\회의록 정리.pdf" : "\\Résumé 2026.pdf"));
            A(3, Kind.Downloaded, pics + (ko ? "\\제주도 여행.mov" : "\\Iceland trip.mov"));
            A(12, Kind.AddedCloud, pics + "\\IMG_2041.heic");
            A(26, Kind.Modified, docs + (ko ? "\\가계부.xlsx" : "\\Budget.xlsx"));
            A(47, Kind.FreedUp, docs + (ko ? "\\발표 자료 원본.pptx" : "\\Keynote draft.pptx"));
            A(95, Kind.AddedLocal, work + (ko ? "\\로고 시안.png" : "\\Logo drafts.png"));
            A(170, Kind.Deleted, docs + (ko ? "\\임시 메모.txt" : "\\Old notes.txt"));
            if (scene == "activity") return s;
            if (scene == "pending")
            {
                s.Pending.Add(new PendingItem { Path = Root + "\\" + pics + (ko ? "\\가족 모임 4K.mov" : "\\Family dinner 4K.mov"), Size = 1840L << 20, Done = 1230L << 20, Speed = 24.6 * (1 << 20) });
                s.Pending.Add(new PendingItem { Path = Root + "\\" + work + (ko ? "\\디자인 원본.zip" : "\\Design sources.zip"), Size = 412L << 20, Done = 96L << 20, Speed = 8.1 * (1 << 20) });
                s.Pending.Add(new PendingItem { Path = Root + "\\" + docs + (ko ? "\\스캔 모음.pdf" : "\\Scans.pdf"), Size = 58L << 20 });
                s.Pending.Add(new PendingItem { Path = Root + "\\" + work + (ko ? "\\계약서 최종.pdf" : "\\Contract final.pdf"), Size = 7L << 20, Upload = true, Since = n.AddMinutes(-2) });
                s.Pending.Add(new PendingItem { Path = Root + "\\" + docs + (ko ? "\\강의 녹음.m4a" : "\\Lecture recording.m4a"), Size = 84L << 20, Upload = true, Since = n.AddMinutes(-4) });
                foreach (PendingItem p in s.Pending) { Transfer t = p.Upload ? s.Up : s.Down; t.Count++; t.Bytes += p.Size; t.Remaining += p.Size - Math.Max(0, p.Done); }
                s.Down.Speed = 32.7 * (1 << 20); s.Up.Speed = 3.2 * (1 << 20); s.NetDown = 33.9 * (1 << 20); s.NetUp = 4.1 * (1 << 20);
                return s;
            }
            if (scene == "names") { for (int i = 0; i < 14; i++) s.NameIssues.Add(new NameIssue { Path = Root + "\\" + docs + "\\" + "회의록 " + i }); return s; }
            Action<string, ErrKind, string, string> E = delegate (string p, ErrKind k, string r, string arg) { s.Errors.Add(new SyncError { Key = p, Name = Util.SafeName(p), Path = k == ErrKind.OrphanParent ? null : Root + "\\" + p, Kind = k, ReasonKey = r, ReasonArg = arg, LastSeen = n.AddMinutes(-2), FromScan = k != ErrKind.OrphanParent }); };
            E(ko ? "실험 노트.pages" : "Lab notes.pages", ErrKind.OrphanParent, "err.orphan", null);
            E(ko ? "졸업 앨범.zip" : "Yearbook.zip", ErrKind.OrphanParent, "err.orphan", null);
            E(work + (ko ? "\\아주 긴 이름의 프로젝트 자료.pdf" : "\\Project file with a very long name.pdf"), ErrKind.PathTooLong, "err.tooLong", "274");
            E(docs + (ko ? "\\회의록.pdf" : "\\Meeting.pdf"), ErrKind.NameConflict, "name.taken", null);
            return s;
        }

        // --render <folder> [--demo] [--theme light|dark] [--lang ko] [--scale 2]
        public static void Render(string dir, Engine e, Settings st, float scale)
        {
            Directory.CreateDirectory(dir);
            string tag = "-" + (Theme.AppsDark() ? "dark" : "light") + "-" + L.Code; Flyout f = null;
            string[] scenes = { "activity", "pending", "problems", "names" };
            for (int i = 0; i < scenes.Length; i++)
            {
                if (f != null) f.Dispose(); // a new window each time, so an old picture can never be taken
                f = new Flyout(e, st) { Pinned = true, Quiet = true, TopMost = false }; f.SetScale(scale); f.Restyle(); f.SetTab(i == 3 ? 0 : i); f.SetSnapshot(Make(scenes[i]));
                f.StartPosition = FormStartPosition.Manual; f.Location = new Point(-6000, 0); f.Show(); f.SetScale(scale);
                Shot(f, Path.Combine(dir, scenes[i] + tag + ".png"));
            }
            using (SettingsForm s = new SettingsForm(e, st, f, true)) { s.Quiet = true; s.Rescale(scale); s.StartPosition = FormStartPosition.Manual; s.Location = new Point(-6000, 0); s.Show(); Shot(s, Path.Combine(dir, "settings" + tag + ".png")); }
        }
        static void Shot(Form f, string file)
        {
            // Windows hands out an empty picture at first: wait until a complete one arrives
            for (int i = 0; i < 100; i++)
            {
                f.Refresh(); Application.DoEvents(); Thread.Sleep(50);
                if (i < 12) continue;
                using (Bitmap b = new Bitmap(f.Width, f.Height)) using (MemoryStream m = new MemoryStream())
                {
                    using (Graphics g = Graphics.FromImage(b)) { IntPtr h = g.GetHdc(); Native.PrintWindow(f.Handle, h, 2); g.ReleaseHdc(h); }
                    b.Save(m, ImageFormat.Png);
                    if (m.Length < 20000) continue; // still empty
                    File.WriteAllBytes(file, m.ToArray()); return;
                }
            }
            throw new Exception("no picture: " + file);
        }
    }
}
