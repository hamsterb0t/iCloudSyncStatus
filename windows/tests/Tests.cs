// Runs against real folders. The sync tests register a temporary folder as a Windows cloud sync root, so
// placeholders and their IN_SYNC state are the real thing. iCloud itself is never touched.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32.SafeHandles;

namespace ICloudSyncStatus
{
    static class Cloud // minimal cloud provider for the tests
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct Reg { public uint Size; public string Name, Version; public IntPtr RootId; public uint RootLen; public IntPtr FileId; public uint FileLen; public Guid Provider; }
        [StructLayout(LayoutKind.Sequential)]
        struct Pol { public uint Size; public ushort HydP, HydM, PopP, PopM; public uint InSync, HardLink, Mgmt; }
        [StructLayout(LayoutKind.Sequential)] struct Cb { public int Type; public IntPtr Fn; }
        [DllImport("cldapi.dll", CharSet = CharSet.Unicode)] static extern int CfRegisterSyncRoot(string p, ref Reg r, ref Pol q, int f);
        [DllImport("cldapi.dll", CharSet = CharSet.Unicode)] static extern int CfUnregisterSyncRoot(string p);
        [DllImport("cldapi.dll", CharSet = CharSet.Unicode)] static extern int CfConnectSyncRoot(string p, Cb[] t, IntPtr c, int f, out long key);
        [DllImport("cldapi.dll")] static extern int CfDisconnectSyncRoot(long key);
        [DllImport("cldapi.dll")] static extern int CfConvertToPlaceholder(SafeFileHandle h, byte[] id, uint len, int flags, IntPtr usn, IntPtr ov);
        [DllImport("cldapi.dll")] static extern int CfSetInSyncState(SafeFileHandle h, int state, int flags, IntPtr usn);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern SafeFileHandle CreateFileW(string p, uint a, uint s, IntPtr x, uint d, uint f, IntPtr t);
        static long key;
        static SafeFileHandle Open(string p) { return CreateFileW(p, 0xC0000000, 7, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero); }
        static void Ok(int hr, string what) { if (hr != 0) throw new Exception(what + " 0x" + hr.ToString("x")); }
        public static void Register(string root)
        {
            Reg r = new Reg { Name = "SyncStatusTest", Version = "1", Provider = Guid.NewGuid() }; r.Size = (uint)Marshal.SizeOf(r);
            Pol q = new Pol { HydP = 2, PopP = 3 }; q.Size = (uint)Marshal.SizeOf(q);
            Ok(CfRegisterSyncRoot(root, ref r, ref q, 0), "register");
            Ok(CfConnectSyncRoot(root, new[] { new Cb { Type = -1 } }, IntPtr.Zero, 0, out key), "connect");
        }
        // Windows clears IN_SYNC when a placeholder is renamed. Like iCloud, confirm it a moment later
        public static volatile bool Confirming; static Thread worker;
        public static void Provide(string root)
        {
            Confirming = true;
            worker = new Thread(delegate ()
            {
                while (true)
                {
                    Thread.Sleep(150); if (!Confirming) continue;
                    Stack<string> st = new Stack<string>(); st.Push(root);
                    while (st.Count > 0)
                    {
                        string d = st.Pop();
                        Cf.List(d, delegate (Cf.WFD w)
                        {
                            string f = d + "\\" + w.Name; if ((w.Attr & 0x10) != 0) st.Push(f);
                            FileRec x = Cf.Rec(ref w); if ((x.Cf & Cf.PLACEHOLDER) != 0 && (x.Cf & Cf.IN_SYNC) == 0) using (SafeFileHandle h = Open(f)) if (!h.IsInvalid) CfSetInSyncState(h, 1, 0, IntPtr.Zero);
                        });
                    }
                }
            }) { IsBackground = true };
            worker.Start();
        }
        public static void Unregister(string root) { if (worker != null) worker.Abort(); CfDisconnectSyncRoot(key); CfUnregisterSyncRoot(root); }
        // Content only in the cloud, with an identity like the one iCloud uses
        public static void CloudOnly(string p, string id)
        {
            byte[] b = Encoding.ASCII.GetBytes("O\n$" + id + "\x12\x13com.apple.CloudDocs");
            using (SafeFileHandle h = Open(p)) Ok(CfConvertToPlaceholder(h, b, (uint)b.Length, 3, IntPtr.Zero, IntPtr.Zero), "cloud only " + p);
        }
        public static void Uploaded(string p)
        {
            using (SafeFileHandle h = Open(p)) { int hr = CfConvertToPlaceholder(h, Encoding.UTF8.GetBytes(p), 8, 1, IntPtr.Zero, IntPtr.Zero); if (hr != 0) Ok(CfSetInSyncState(h, 1, 0, IntPtr.Zero), "in sync " + p); }
        }
    }

    static class Tests
    {
        static int failed, passed; static string tmp;
        static void Is(bool ok, string what) { if (ok) passed++; else { failed++; Console.WriteLine("  FAIL " + what); } }
        static void Eq<T>(T got, T want, string what) { Is(Equals(got, want), what + ": got <" + Esc(got) + "> want <" + Esc(want) + ">"); }
        static string Esc(object o) { return Regex.Replace(o + "", @"[^\x20-\x7e]", m => "\\u" + ((int)m.Value[0]).ToString("x4")); }
        static string D(string s) { return s.Normalize(NormalizationForm.FormD); }
        static bool Until(Func<bool> f, double secs) { DateTime t = DateTime.Now.AddSeconds(secs); while (DateTime.Now < t) { if (f()) return true; Thread.Sleep(50); } return f(); }
        static string Dir(string n) { string p = Path.Combine(tmp, n); Directory.CreateDirectory(p); return p; }
        static string Put(string p, string text) { Directory.CreateDirectory(Native.Lp(Util.SafeParent(p))); File.WriteAllText(Native.Lp(p), text); return p; }
        static string[] Ls(string d) { return Directory.GetFileSystemEntries(d).Select(Util.SafeName).OrderBy(x => x, StringComparer.Ordinal).ToArray(); }
        static Engine Eng(string root, string data) { return new Engine(root, Dir(data) + "\\..\\" + data) { AssumeRunning = true, NameSettleSeconds = 0, NameStuckSeconds = 3600, NameConfirmSeconds = 4, ReuploadWait = 1 }; }
        static Snapshot Scan(Engine e) { e.RequestRescan(); DateTime t = DateTime.Now; Until(delegate { Snapshot s = e.GetSnapshot(); return s.Scanned && s.LastScan > t; }, 10); return e.GetSnapshot(); }
        static int[] Fix(Engine e) { int[] r = null; Until(() => !e.NamesBusy, 10); e.FixNames(delegate (int a, int b, int c) { r = new[] { a, b, c }; }); Until(() => r != null, 40); return r ?? new[] { -1, -1, -1 }; }

        static int Main(string[] a)
        {
            Cf.Expose(); L.Use("en"); tmp = Path.Combine(Path.GetTempPath(), "iCloudSyncStatus-tests-" + Process.GetCurrentProcess().Id); Directory.CreateDirectory(tmp);
            foreach (KeyValuePair<string, Action> t in new Dictionary<string, Action> {
                { "compose", Compose }, { "locales", Locales }, { "util", Utils }, { "rename", Rename }, { "log", Log }, { "folder", OtherFolder },
                { "watch", Watch }, { "names", NamesInCloud }, { "reupload", Reupload }, { "recover", Recover }, { "trash", Trash }, { "race", Race }, { "hang", Hang }, { "download", Download }, { "ui", Ui } })
            {
                if (a.Length > 0 && !a.Contains(t.Key)) continue;
                Stopwatch w = Stopwatch.StartNew(); int f0 = failed;
                try { t.Value(); } catch (Exception ex) { failed++; Console.WriteLine("  FAIL " + t.Key + " threw " + ex); }
                Console.WriteLine((failed == f0 ? "ok   " : "FAIL ") + t.Key + " " + w.ElapsedMilliseconds + " ms");
            }
            try { Directory.Delete(@"\\?\" + tmp, true); } catch { }
            Console.WriteLine(passed + " checks passed, " + failed + " failed");
            return failed == 0 ? 0 : 1;
        }

        static void Compose()
        {
            foreach (string s in new[] { "한글 파일명.txt", "각닭값 뷁 쐛.hwp", "Résumé Ünïcode.pdf", "ガギグゲゴ パピプ.png", "Tiếng Việt.doc" }) { Eq(Names.Compose(D(s)), s, "joins"); Is(Names.Broken(D(s)), "broken"); Is(!Names.Broken(s), "fine"); }
            Eq(Names.Compose("a" + D("가") + "b" + D("힣") + "."), "a가b힣.", "mixed");
            Eq(Names.Compose("가\u11a8"), "각", "half joined");
            // must stay as they are: compatibility Hanja, single jamo, old Hangul, Kelvin sign, lone surrogate, emoji
            foreach (string s in new[] { "\uF90A\uFA0C.txt", "ㅋㅋㅋ ㅎ.txt", "\u1112\u119E.txt", "\u212A.txt", "x\uD800y", "👨‍👩‍👧 ❤️.png", "", "plain.txt", "\u0915\u093C.txt", "\u0301" })
                if (s != "\u0915\u093C.txt") Eq(Names.Compose(s), s, "unchanged"); else Is(Names.Compose(s).Length <= s.Length, "devanagari");
            string root = @"C:\r";
            Is(Names.Protected(@"C:\r\.git\x", root) && Names.Protected(@"C:\r\a.pages\Data\x", root) && Names.Protected(@"C:\r\p\node_modules\x", root), "protected");
            Is(!Names.Protected(@"C:\r\a.pages", root) && !Names.Protected(@"C:\r\d\a.txt", root), "not protected");
            Random rnd = new Random(1); // every syllable, and random strings are stable after one pass
            for (int c = 0xAC00; c <= 0xD7A3; c += 7) if (Names.Compose(D(((char)c).ToString())) != ((char)c).ToString()) { Is(false, "syllable " + c); break; }
            for (int i = 0; i < 20000; i++)
            {
                char[] x = new char[8]; for (int j = 0; j < 8; j++) x[j] = "a.가\u1112\u1161\u11ab\u0301\u3099か\uF90Aé"[rnd.Next(11)];
                string s = new string(x), o = Names.Compose(s); if (Names.Compose(o) != o || o.Normalize(NormalizationForm.FormD) != s.Normalize(NormalizationForm.FormD)) { Is(false, "stable " + Esc(s)); break; }
            }
        }

        static void Locales()
        {
            Dictionary<string, string> en = L.Load("en"); Is(en.Count > 200, "english loaded"); Eq(SettingsForm.LangNames.Length, L.Codes.Length, "names");
            Func<string, string> ph = s => string.Join("", Regex.Matches(s, @"\{\d\}").Cast<Match>().Select(m => m.Value).Distinct().OrderBy(x => x));
            foreach (string c in L.Codes)
            {
                Dictionary<string, string> d = L.Load(c);
                foreach (string k in en.Keys)
                {
                    string v; bool one = k.EndsWith(".one");
                    if (!d.TryGetValue(k, out v)) { if (!one) Is(false, c + " lacks " + k); continue; }
                    Is(v.Trim().Length > 0, c + " empty " + k); Eq(ph(v), ph(en[k]), c + " placeholders " + k);
                    try { string.Format(v, 1, 2, 3); } catch (FormatException) { Is(false, c + " format " + k); }
                }
                foreach (string k in d.Keys) Is(en.ContainsKey(k), c + " unknown " + k);
                L.Use(c); Eq(L.Code, c, "code"); foreach (Kind k in Enum.GetValues(typeof(Kind))) Is(!Util.KindLabel(k).StartsWith("kind."), c + " kind " + k);
            }
            L.Use("en"); Eq(L.N("st.down", 1), "Downloading 1 file", "singular"); Eq(L.N("st.down", 1200), "Downloading 1,200 files", "plural");
            Eq(L.FromSystem(new CultureInfo("zh-TW")), "zh-Hant", "tw"); Eq(L.FromSystem(new CultureInfo("zh-CN")), "zh-Hans", "cn"); Eq(L.FromSystem(new CultureInfo("pt-PT")), "pt-BR", "pt"); Eq(L.FromSystem(new CultureInfo("ru-RU")), "en", "ru");
        }

        static void Utils()
        {
            Is(Util.Under(@"C:\a\b", @"C:\a") && Util.Under(@"C:\a", @"C:\a\") && !Util.Under(@"C:\ab", @"C:\a"), "under");
            Eq(Util.Ext(@"C:\a.b\file"), "", "ext"); Eq(Util.Ext(@"C:\x\.gitignore"), "", "dotfile"); Eq(Util.SafeName(@"C:\x\y\"), "y", "name");
            Eq(Util.FormatSize(1536L << 20), "1.5 GB", "size"); Eq(Util.FormatEta(3700), "about 1 h 1 min", "eta");
            DateTime n = new DateTime(2026, 3, 1, 0, 30, 0); Eq(Util.RelTime(n.AddMinutes(-50), n), "50 min ago", "min"); Is(Util.RelTime(n.AddHours(-3), n).StartsWith("Yesterday"), "yesterday");
            Snapshot s = new Snapshot { RootExists = true, Running = true }; Eq(s.State, State.Checking, "never 'up to date' before the first scan"); s.Scanned = true; Eq(s.State, State.Ok, "ok");
            string f = Path.Combine(Dir("util"), "x.txt"); Util.WriteLines(f, new[] { "1" }); Util.WriteLines(f, new[] { "2" }); Eq(File.ReadAllText(f).Trim(), "2", "replace"); Eq(Ls(tmp + @"\util").Length, 1, "no leftovers");
        }

        static void Rename()
        {
            string d = Dir("rename"), a = Put(d + "\\a.txt", "A"), b = Put(d + "\\b.txt", "B");
            Is(Native.RenameExclusive(a, b) != 0, "refuses to overwrite"); Eq(File.ReadAllText(b), "B", "target intact"); Eq(File.ReadAllText(a), "A", "source intact");
            using (File.Open(a, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) Eq(Native.RenameExclusive(a, d + "\\c.txt"), 32, "refuses open files");
            Eq(Native.RenameExclusive(a, d + "\\c.txt"), 0, "renames"); Eq(File.ReadAllText(d + "\\c.txt"), "A", "content");
            string deep = d; while (deep.Length < 300) deep += "\\" + new string('d', 40);
            string lp = Put(deep + "\\" + D("긴 경로") + ".txt", "L"); Eq(Native.RenameExclusive(lp, deep + "\\긴 경로.txt"), 0, "long path"); Is(File.Exists(Native.Lp(deep + "\\긴 경로.txt")), "long exists");
            Engine e = Eng(d, "data-rename"); e.Start(); Snapshot s = Scan(e); Eq(s.Errors.Count(x => x.Kind == ErrKind.PathTooLong), 1, "long file found below long folders"); e.Stop();
            string l260 = new string('x', 260); FileRec done = new FileRec { Cf = Cf.PLACEHOLDER | Cf.IN_SYNC }, wait = new FileRec { Cf = Cf.PLACEHOLDER }, unknown = new FileRec { Cf = Cf.INVALID };
            Is(!Util.TooLong(l260, done), "a synced long path is no problem"); Is(Util.TooLong(l260, wait), "an unsynced long path is"); Is(Util.TooLong(l260, unknown), "unknown state is reported"); Is(!Util.TooLong(l260.Substring(1), wait), "259 characters are fine");
        }

        static void Log()
        {
            string r = Dir("log"); Engine e = Eng(r, "data-log"); string t = DateTime.Now.ToString("ddd MMM d yyyy HH:mm:ss", CultureInfo.InvariantCulture), h = "[1 @ " + t + ".123]\t9\tERROR\tBRC::LocalContainer::";
            e.ParseLogLine(h + "GetLocalParentPathOfItem\tparent record is missing/deleted for parentID AAAA-01 (of BBBB-02:BBBB-02).");
            for (int i = 0; i < 3; i++) e.ParseLogLine(h + "GetLocalPathOfItem\tCan't find dir for item ID=BBBB-02, localname=노트.pdf, filename=노트.pdf, type=file");
            e.ParseLogLine(h + "ApplyChangesSchedule\tApply failed for item BBBB-02, rank 1"); e.ParseLogLine("garbage"); e.ParseLogLine("");
            e.ParseLogLine("[1 @ " + t + ".1]\t9\tWARN\tX::Y\t'" + r + "\\gone.txt' is not on the server. Deleting from disk");
            Snapshot s = e.GetSnapshot(); Eq(s.Errors.Count, 1, "one error"); Eq(s.Errors[0].Name, "노트.pdf", "name"); Eq(s.Errors[0].Count, 3, "count"); Eq(s.Errors[0].Group, "AAAA-01", "group"); Eq(s.Activities.Count, 1, "removed file");
            e.Dismiss(new[] { s.Errors[0].Key }); Is(e.GetSnapshot().ErrorsHidden, "dismissed"); e.Ignore(new[] { "group:AAAA-01" }); Eq(e.GetSnapshot().Errors.Count, 0, "ignored"); Eq(e.GetSnapshot().IgnoredCount, 1, "ignored count");
            string now = DateTime.Now.ToString("d yyyy HH:mm:ss", CultureInfo.InvariantCulture), mon = DateTime.Now.ToString("MMM", CultureInfo.InvariantCulture); int k = 0;
            foreach (string day in new[] { "Mon", "Tues", "Wed", "Weds", "Thur", "Thurs", "Fri", "Sat", "Sun" })
                foreach (string mm in new[] { mon, mon + "x", mon + " " }) e.ParseLogLine("[1 @ " + day + " " + mm + " " + now + ".1]\t9\tERROR\tBRC::LocalContainer::GetLocalPathOfItem\tCan't find dir for item ID=D" + k++ + ", localname=d.pdf, type=file");
            Eq(e.GetSnapshot().Errors.Count, k, "every way to write a day and month"); e.Ignore(Enumerable.Range(0, k).Select(q => "item:D" + q));
            const string gone = "0C9C0590-86B2-4E5B-8758-160085FA7784"; int errs = e.GetSnapshot().Errors.Count; e.ParseLogLine(h + "GetLocalPathOfItem\tCan't find dir for item ID=" + gone + ", localname=g.pdf, filename=g.pdf, type=doc"); Eq(e.GetSnapshot().Errors.Count, errs + 1, "one more error");
            e.ParseLogLine("[1 @ " + t + ".9]\t9\tWARN\tBRC::ContainerScheduler::MoveItemToTrash\tCouldn't get relative path of item " + gone + ". Putting under root in trash"); Eq(e.GetSnapshot().Errors.Count, errs, "over once iCloud has put it away");
            // old logs are read once, and later only what was added
            string log = Put(tmp + "\\old.log", "[1 @ " + t + ".1]\t9\tWARN\tX::Y\t'" + r + "\\one.txt' is not on the server. Deleting from disk\n"); List<string> logs = new List<string> { log };
            e.ReadOldLogs(logs); Eq(e.GetSnapshot().Activities.Count, 2, "old log read"); e.ClearActivities(); e.ReadOldLogs(logs); Eq(e.GetSnapshot().Activities.Count, 0, "not read twice");
            File.AppendAllText(log, "[1 @ " + t + ".1]\t9\tWARN\tX::Y\t'" + r + "\\two.txt' is not on the server. Deleting from disk\n"); e.ReadOldLogs(logs); Eq(e.GetSnapshot().Activities.Count, 1, "addition read");
            e.ClearIgnored(); Eq(e.GetSnapshot().Errors.Count, k + 1, "back");
        }

        static void OtherFolder()
        {
            string d = Dir("other"); Put(d + "\\" + D("폴더") + "\\" + D("안쪽") + "\\" + D("파일.txt"), "1"); Put(d + "\\" + D("중복.txt"), "split"); Put(d + "\\중복.txt", "joined"); Put(d + "\\x.pages\\" + D("데이터"), "p");
            int[] r = Names.FixFolder(d); Eq(r[0], 3, "fixed"); Eq(r[1], 1, "taken"); Is(File.Exists(d + "\\폴더\\안쪽\\파일.txt"), "nested");
            Eq(File.ReadAllText(d + "\\중복.txt"), "joined", "never overwritten"); Eq(File.ReadAllText(d + "\\" + D("중복.txt")), "split", "other copy kept"); Is(File.Exists(d + "\\x.pages\\" + D("데이터")), "package untouched");
        }

        static void Watch()
        {
            string r = Dir("watch"); Put(r + "\\old.txt", "1"); Put(r + "\\doc.docx", "1"); Put(r + "\\.git\\x", "1"); Engine e = Eng(r, "data-watch"); e.Start(); Snapshot s = Scan(e); Eq(s.LocalCount, 2, "hidden folders not counted");
            Func<Kind, string, bool> has = (k, n) => e.GetSnapshot().Activities.Any(x => x.Kind == k && Util.SafeName(x.Path) == n);
            Put(r + "\\new.txt", "1"); File.Move(r + "\\old.txt", r + "\\renamed.txt"); Put(r + "\\.git\\y", "1");
            // how Office saves: write a temporary file, move the old one away, move the new one in
            Put(r + "\\~WRD1.tmp", "22"); File.Move(r + "\\doc.docx", r + "\\~WRL2.tmp"); File.Move(r + "\\~WRD1.tmp", r + "\\doc.docx"); File.Delete(r + "\\~WRL2.tmp");
            string outside = Dir("outside"); Put(outside + "\\sub\\inner.txt", "1"); Directory.Move(outside + "\\sub", r + "\\sub");
            Is(Until(() => has(Kind.AddedLocal, "new.txt"), 8), "added"); Is(Until(() => has(Kind.Renamed, "renamed.txt"), 4), "renamed"); Is(Until(() => has(Kind.Modified, "doc.docx"), 4), "saving is an edit"); Is(Until(() => has(Kind.AddedLocal, "inner.txt"), 9), "folder moved in");
            File.Delete(r + "\\new.txt"); Is(Until(() => has(Kind.Deleted, "new.txt"), 6), "deleted");
            Is(!e.GetSnapshot().Activities.Any(x => x.Path.Contains("\\.git\\") || x.Path.EndsWith(".tmp")), "no noise"); int count = e.GetSnapshot().LocalCount; Eq(Scan(e).LocalCount, count, "events and scan agree"); e.Stop();
        }

        static void Hang()
        {
            using (System.IO.Pipes.AnonymousPipeServerStream p = new System.IO.Pipes.AnonymousPipeServerStream(System.IO.Pipes.PipeDirection.In))
            using (System.IO.Pipes.AnonymousPipeClientStream c = new System.IO.Pipes.AnonymousPipeClientStream(System.IO.Pipes.PipeDirection.Out, p.ClientSafePipeHandle))
            {
                DateTime t = DateTime.Now; Is(!Native.Limit(1, delegate { p.Read(new byte[1], 0, 1); }), "a call that hangs is given up"); Is((DateTime.Now - t).TotalSeconds < 5, "in time");
                c.WriteByte(7); byte[] b = new byte[1]; Is(Native.Limit(1, delegate { p.Read(b, 0, 1); }) && b[0] == 7, "a normal call works");
                bool threw = false; try { Native.Limit(1, delegate { throw new IOException("x"); }); } catch (IOException) { threw = true; } Is(threw, "other errors get through");
            }
        }

        static void Download()
        {
            string r = Dir("down"), st = Dir("down-staging"), id = "D4F489DB-3CE8-48D0-8F44-9C16F5A7830E", f = Put(r + "\\big.bin", new string('x', 4000000)); Cloud.Register(r);
            try
            {
                Cloud.CloudOnly(f, id); Eq(Cf.ItemId(f), id, "item id"); Shell.SetPinned(f, true); Thread.Sleep(500);
                Is(Util.Pinned(0x480020) && !Util.Pinned(0x580020), "excluded files are not on their way");
                string old = Put(r + "\\old.txt", "made long ago, moved here now"); File.SetCreationTimeUtc(old, DateTime.UtcNow.AddHours(-5)); File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddHours(-5));
                Engine e = Eng(r, "data-down"); e.StagingDir = st; e.Start(); Snapshot s = Scan(e); PendingItem o = s.Pending.FirstOrDefault(x => x.Upload); Is(o != null && (DateTime.Now - o.Since).TotalMinutes < 2, "waiting since it came here, not since it was made"); Eq(s.Down.Count, 1, "waiting for its download");
                using (FileStream w = new FileStream(st + "\\" + id + ".bin", FileMode.Create, FileAccess.Write, FileShare.Read | FileShare.Delete))
                    for (int i = 0; i < 6; i++) { w.Write(new byte[500000], 0, 500000); w.Flush(); Thread.Sleep(1000); s = e.GetSnapshot(); }
                PendingItem p = s.Pending.First(x => !x.Upload); Is(p.Done >= 2000000 && p.Done <= 3000000, "bytes so far: " + p.Done); Is(p.Speed > 200000 && p.Speed < 900000, "speed: " + p.Speed); Is(s.Down.Speed > 200000, "total speed"); e.Stop();
            }
            finally { Cloud.Unregister(r); }
        }

        static void NamesInCloud()
        {
            string r = Dir("cloud"); Cloud.Register(r); Cloud.Provide(r);
            try
            {
                string dir = r + "\\" + D("폴더"), f1 = Put(dir + "\\" + D("하나.txt"), "one"), f2 = Put(r + "\\" + D("둘.txt"), "two"), f3 = Put(r + "\\" + D("셋.txt"), "three"), f3b = Put(r + "\\셋.txt", "other"), f4 = Put(r + "\\" + D("열림.txt"), "open");
                foreach (string p in new[] { dir, f1, f3, f3b, f4 }) Cloud.Uploaded(p); // f2 has not been uploaded yet
                Engine e = Eng(r, "data-cloud"); e.Start(); Snapshot s = Scan(e); Eq(s.NameIssues.Count, 5, "found"); Eq(s.Up.Count, 1, "one upload pending");
                Thread.Sleep(2500); Is(Ls(r).Contains(Util.SafeName(f3)), "nothing happens while automatic repair is off");
                using (File.Open(f4, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    int[] x = Fix(e); Eq(x[0], 2, "file and its folder"); Eq(x[1], 2, "uploading and open files wait"); Eq(x[2], 1, "taken name is left");
                }
                Eq(File.ReadAllText(r + "\\폴더\\하나.txt"), "one", "content"); Is(File.Exists(f2) && File.Exists(f3) && File.Exists(f4), "others untouched"); Eq(File.ReadAllText(f3b), "other", "no overwrite");
                s = e.GetSnapshot(); Eq(s.Errors.Count(x => x.Kind == ErrKind.NameConflict), 1, "conflict is listed"); Is(s.Activities.Any(x => x.Kind == Kind.NameFixed), "activity"); Thread.Sleep(2500);
                Is(!e.GetSnapshot().Activities.Any(x => x.Kind == Kind.Renamed || x.Kind == Kind.Deleted), "own renames are not reported twice");
                Cloud.Uploaded(f2); Scan(e); e.AutoFixNames = true; Is(Until(() => File.Exists(r + "\\둘.txt") && !File.Exists(f2) && File.Exists(r + "\\열림.txt"), 12), "automatic repair after the upload"); e.AutoFixNames = false; Until(() => !e.NamesBusy, 10);

                // the other side restores the split name: tried twice, then left alone, also after a restart
                string t = r + "\\둘.txt"; File.Move(t, f2); Scan(e); Eq(Fix(e)[0], 1, "second try"); File.Move(t, f2); Scan(e); int[] y = Fix(e); Eq(y[0], 0, "no endless renaming"); Is(File.Exists(f2), "left alone"); e.Stop();
                e = Eng(r, "data-cloud"); e.Start(); Scan(e); Eq(Fix(e)[0], 0, "guard survives a restart"); Eq(e.GetSnapshot().Errors.Count(x => x.ReasonKey == "name.returns"), 1, "reported"); e.Stop();

                // iCloud does not confirm a rename: stop after the first one
                string q1 = Put(r + "\\" + D("가.txt"), "1"), q2 = Put(r + "\\" + D("나.txt"), "2"); Cloud.Uploaded(q1); Cloud.Uploaded(q2); Cloud.Confirming = false; e = Eng(r, "data-cloud2"); e.Start(); Scan(e); int[] z = null; e.FixNames(delegate (int a, int b, int c) { z = new[] { a, b, c }; });
                Until(() => z != null, 15); Eq(z == null ? -1 : z[0], 1, "stops while iCloud is behind"); string g = new[] { r + "\\가.txt", r + "\\나.txt" }.First(File.Exists);
                Cloud.Uploaded(g); Scan(e); Eq(e.UndoNames(), 1, "undo"); Is(File.Exists(q1) && File.Exists(q2), "undone"); e.Stop();

                // iCloud cannot upload split names: what lies still is repaired without waiting for it
                Cloud.Confirming = false; string sd = r + "\\" + D("멈춘 폴더"), sf = Put(sd + "\\" + D("멈춘.txt"), "never uploaded"); File.SetLastWriteTimeUtc(sf, DateTime.UtcNow.AddHours(-1));
                e = Eng(r, "data-cloud4"); e.Start(); Scan(e); Fix(e); Is(File.Exists(sf), "waits at first"); e.NameStuckSeconds = 1; Thread.Sleep(1200);
                using (File.Open(sf, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) { Fix(e); Is(File.Exists(sf), "not while it is open"); }
                int[] done = Fix(e); Is(done[0] >= 2, "file and folder repaired: " + string.Join(",", done)); Eq(File.ReadAllText(r + "\\멈춘 폴더\\멈춘.txt"), "never uploaded", "content of the stuck file");
                // a folder with the joined name that somebody else made: nothing is mixed
                string w1 = r + "\\" + D("쌍둥이"), w2 = r + "\\쌍둥이"; Put(w1 + "\\" + D("가.txt"), "split"); Put(w2 + "\\나.txt", "other"); Scan(e); Fix(e);
                Is(File.Exists(w1 + "\\" + D("가.txt")) && Ls(w2).Length == 1, "two folders are not merged"); Is(e.GetSnapshot().Errors.Any(x => x.Kind == ErrKind.NameConflict && x.Path == w1), "both names: conflict is shown");
                Directory.Delete(w1, true); Directory.Delete(w2, true);
                // a stuck folder with a file in use: the rest moves, and the file follows later
                string t1 = r + "\\" + D("둥이"), t2 = r + "\\둥이", held = Put(t1 + "\\" + D("가.txt"), "split"); Put(t1 + "\\sub\\" + D("나.txt"), "deep"); Put(t1 + "\\a.pages\\" + D("속.txt"), "package");
                foreach (string x in Directory.GetFiles(t1, "*", SearchOption.AllDirectories)) File.SetLastWriteTimeUtc(x, DateTime.UtcNow.AddHours(-1)); Scan(e);
                using (File.Open(held, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) { Fix(e); Thread.Sleep(1200); Fix(e); Eq(File.ReadAllText(t2 + "\\sub\\나.txt"), "deep", "the rest is moved"); Is(File.Exists(t2 + "\\a.pages\\" + D("속.txt")), "package moved as it is"); }
                Eq(File.ReadAllText(held), "split", "file in use: stays"); Put(t2 + "\\가.txt", "other"); Scan(e); Fix(e); Eq(File.ReadAllText(held), "split", "file in the way: stays"); Eq(File.ReadAllText(t2 + "\\가.txt"), "other", "never overwritten");
                Is(e.GetSnapshot().Errors.Any(x => x.Kind == ErrKind.NameConflict && x.Path == t1), "conflict is shown"); File.Delete(t2 + "\\가.txt"); Scan(e); Fix(e); Eq(File.ReadAllText(t2 + "\\가.txt"), "split", "completed after the conflict is gone"); Is(!Ls(r).Contains(D("둥이")), "old folder removed");
                Is(!e.GetSnapshot().Activities.Any(x => x.Kind == Kind.Deleted && x.Path.StartsWith(t1)), "moves are not reported as deleted");
                string fresh = Put(r + "\\" + D("새것.txt"), "new"); e.NameStuckSeconds = 30; Scan(e); Fix(e); Is(File.Exists(fresh), "a new file is left in peace"); File.Delete(fresh); e.Stop();

                // undo while the folder is in use: nothing is forgotten, and a second try completes it
                Cloud.Confirming = true; string pack = r + "\\" + D("묶음"), b1 = Put(pack + "\\" + D("안.txt"), "in"); Cloud.Uploaded(pack); Cloud.Uploaded(b1);
                e = Eng(r, "data-cloud3"); e.Start(); Scan(e); Until(() => Fix(e)[0] == 0, 20); Is(File.Exists(r + "\\묶음\\안.txt"), "folder and file repaired"); int all = e.UndoableNames; Is(all >= 1, "undoable");
                using (File.Open(r + "\\묶음\\안.txt", FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) { e.UndoNames(); Is(e.UndoableNames >= 1, "still undoable"); }
                Until(() => { Thread.Sleep(300); e.UndoNames(); return e.UndoableNames == 0; }, 20); Is(File.Exists(b1), "undone at the second try"); e.Stop();
            }
            finally { Cloud.Unregister(r); }
        }

        static void Reupload()
        {
            string r = Dir("re"), a = Put(r + "\\A\\sub\\1.txt", "1"), b = Put(r + "\\B\\2.txt", "2"), c = Put(r + "\\c.txt", "3"); Engine e = Eng(r, "data-re"); string data = e.DataDir;
            Eq(string.Join("|", e.StuckRoots(new[] { a, b, c })), r + "\\A|" + r + "\\B|" + r + "\\c.txt", "outermost folders");
            using (File.Open(b, FileMode.Open, FileAccess.Read, FileShare.None)) // cannot be backed up
            {
                string m = e.Reupload(new List<string> { r + "\\A", r + "\\B", c }); Is(m.Contains("2 items are back"), "message " + m);
            }
            Is(File.ReadAllText(a) == "1" && File.ReadAllText(b) == "2" && File.ReadAllText(c) == "3", "everything is back in place"); Eq(Ls(r).Length, 3, "no duplicates");
            Eq(Directory.GetFiles(data + "\\backup", "*", SearchOption.AllDirectories).Length, 2, "backups"); Is(!Directory.Exists(data + "\\staging") || Directory.GetFileSystemEntries(data + "\\staging").Length == 0, "staging empty");
            // a path that only gets too long in the staging folder
            string deep = r + "\\" + new string('d', Math.Max(1, 205 - r.Length)); Put(deep + "\\1.txt", "long"); Is(e.Reupload(new List<string> { deep }).Contains("1 item is back"), "long path"); Eq(File.ReadAllText(deep + "\\1.txt"), "long", "long path content");
            // a new file takes the place while the original is out
            Thread t = new Thread(delegate () { e.Reupload(new List<string> { c }); }); t.Start(); Until(() => !File.Exists(c), 5); Put(c, "new"); t.Join(); Eq(File.ReadAllText(c), "new", "new file kept"); Eq(File.ReadAllText(r + "\\c (recovered).txt"), "3", "original kept next to it");
        }

        // Changing the theme, language or scale must never leave a control with a disposed font
        static void Ui()
        {
            string r = Dir("ui"); Exception bad = null;
            Thread t = new Thread(delegate ()
            {
                try
                {
                    Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
                    Settings st = new Settings(Dir("data-ui")); Engine e = Eng(r, "data-ui");
                    using (Flyout f = new Flyout(e, st)) using (SettingsForm s = new SettingsForm(e, st, f, true))
                    {
                        f.Restyle(); Usable(f); Usable(s);
                        foreach (float scale in new[] { 1f, 1f, 1.5f, 1.5f, 1f })
                            foreach (string lang in new[] { "en", "ko", "ko", "ja" }) { L.Use(lang); f.SetScale(scale); f.Restyle(); s.Rescale(scale); Usable(f); Usable(s); }
                    }
                }
                catch (Exception x) { bad = x; }
                finally { L.Use("en"); }
            });
            t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join(); Is(bad == null, "restyling: " + bad);
        }
        static void Usable(Control c) { c.Font.ToHfont(); foreach (Control k in c.Controls) Usable(k); }

        static void Trash()
        {
            // two files with the same name are in the trash: the app must not guess which belongs where
            string r = Dir("trash"), data = Dir("data-trash"); Put(r + "\\.Trash\\x\\notes.txt", "A"); Put(r + "\\.Trash\\y\\notes.txt", "B"); Put(r + "\\.Trash\\only.txt", "C");
            File.WriteAllLines(data + "\\activity.tsv", new[] { "A\\notes.txt", "B\\notes.txt", "A\\only.txt" }.Select(p => DateTime.Now.Ticks + "\t" + (int)Kind.RemovedNotOnServer + "\t" + r + "\\" + p + "\t"));
            Engine e = Eng(r, "data-trash"); e.Start(); Scan(e); List<KeyValuePair<string, string>> l = e.TrashedByICloud();
            Eq(l.Count, 3, "all found"); Eq(string.Join("|", l.Where(x => x.Value != null).Select(x => Util.SafeName(x.Key))), "only.txt", "only the clear one goes back to its place");
            e.RestoreFromTrash(l); Eq(File.ReadAllText(r + "\\A\\only.txt"), "C", "restored"); Is(!File.Exists(r + "\\A\\notes.txt") && !File.Exists(r + "\\B\\notes.txt"), "no guess"); Eq(Directory.GetFiles(r + "\\" + L.T("repair.folder")).Length, 2, "both kept"); e.Stop();
        }

        static void Race()
        {
            string r = Dir("race"); for (int i = 0; i < 1500; i++) Put(r + "\\d" + i % 50 + "\\" + i + ".txt", "x");
            Engine e = Eng(r, "data-race"); e.Start(); Scan(e); int extra = 0; DateTime end = DateTime.Now.AddSeconds(5);
            while (DateTime.Now < end) { Put(r + "\\d" + extra % 50 + "\\new" + extra + ".txt", "y"); if (extra % 5 == 0) File.Delete(r + "\\d" + extra % 50 + "\\" + extra + ".txt"); extra++; e.RequestRescan(); Thread.Sleep(10); }
            int want = Directory.GetFiles(r, "*", SearchOption.AllDirectories).Length; Is(Until(() => e.GetSnapshot().LocalCount == want, 5), "nothing lost while scanning: " + e.GetSnapshot().LocalCount + " of " + want); e.Stop();
        }

        static void Recover()
        {
            // power loss in the middle of "upload again"
            string r = Dir("rec"), data = Dir("data-rec"), st = data + "\\staging\\20260101-000000"; Put(st + "\\A\\1.txt", "1"); Put(st + "\\2.txt", "2"); Put(r + "\\2.txt", "newer");
            Util.WriteLines(st + "\\journal.tsv", new[] { r + "\\A\t" + st + "\\A", r + "\\2.txt\t" + st + "\\2.txt", r + "\\3.txt\t" + st + "\\3.txt" }); Put(data + "\\staging\\other\\keep.txt", "k");
            Engine e = Eng(r, "data-rec"); e.Start(); Eq(e.Recovered, 2, "put back"); Eq(File.ReadAllText(r + "\\A\\1.txt"), "1", "folder"); Eq(File.ReadAllText(r + "\\2.txt"), "newer", "newer kept"); Eq(File.ReadAllText(r + "\\2 (recovered).txt"), "2", "older next to it");
            Is(!Directory.Exists(st), "cleaned up");
            // the same, but the journal did not reach the disk
            string s2 = data + "\\staging\\20260102-000000"; Put(s2 + "\\B\\sub\\4.txt", "4"); Put(s2 + "\\A\\1.txt", "older"); File.WriteAllBytes(s2 + "\\journal.tsv", new byte[64]); Eq(e.RecoverStaging(), 2, "found without the journal");
            Eq(File.ReadAllText(r + "\\B\\sub\\4.txt"), "4", "folder without journal"); Eq(File.ReadAllText(r + "\\A\\1.txt"), "1", "existing file kept"); Eq(File.ReadAllText(r + "\\A\\1 (recovered).txt"), "older", "other version next to it"); Is(!Directory.Exists(s2), "cleaned up too"); Is(File.Exists(data + "\\staging\\other\\keep.txt"), "unknown files are not deleted"); e.Stop();
        }
    }
}
