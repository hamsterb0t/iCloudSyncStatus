// Repairs that move files, iCloud Drive restart and network speed
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Text;
using System.Threading;

namespace ICloudSyncStatus
{
    partial class Engine
    {
        public int Recovered;          // items put back at start after an interrupted repair
        public int ReuploadWait = 20;  // seconds

        // Outermost folder that iCloud has not taken yet, or the file itself: the unit that is uploaded again
        public List<string> StuckRoots(IEnumerable<string> paths)
        {
            HashSet<string> roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string f in paths)
            {
                string root = f, d = Util.SafeParent(f);
                while (d.Length > Root.Length && Util.Under(d, Root))
                {
                    FileRec r; bool isDir;
                    if (Cf.Stat(d, out r, out isDir) && isDir && Util.NotInSync(r)) root = d;
                    d = Util.SafeParent(d);
                }
                roots.Add(root);
            }
            return roots.Where(r => !roots.Any(o => o != r && Util.Under(r, o))).OrderBy(r => r).ToList();
        }

        static bool Exists(string p) { FileRec r; bool d; return Cf.Stat(p, out r, out d); }
        static bool IsDir(string p) { FileRec r; bool d; return Cf.Stat(p, out r, out d) && d; }

        internal static string Unique(string path)
        {
            if (!Exists(path)) return path;
            string ext = IsDir(path) ? "" : Util.Ext(path), name = Util.SafeName(path);
            string bn = name.Substring(0, name.Length - ext.Length), dir = Util.SafeParent(path);
            for (int i = 1; ; i++)
            {
                string c = Util.Combine(dir, bn + " (" + L.T("repair.recovered") + (i > 1 ? " " + i : "") + ")" + ext);
                if (!Exists(c)) return c;
            }
        }

        // Every file below dir. Throws if a folder cannot be read: a partial list must not pass for a full backup
        static IEnumerable<string> FilesUnder(string dir)
        {
            List<string> r = new List<string>();
            Stack<string> st = new Stack<string>(); st.Push(dir);
            while (st.Count > 0)
            {
                string d = st.Pop();
                if (!Cf.List(d, delegate (Cf.WFD w)
                {
                    string f = Util.Combine(d, w.Name);
                    if ((w.Attr & 0x10) == 0) r.Add(f); else if (!IsLink(w)) st.Push(f);
                })) throw new IOException(d);
            }
            return r;
        }

        static void Move(string from, string to)
        {
            Directory.CreateDirectory(Native.Lp(Util.SafeParent(to)));
            if (!Native.Limit(60, delegate { if (IsDir(from)) Directory.Move(Native.Full(from), Native.Full(to)); else File.Move(Native.Full(from), Native.Full(to)); })) throw new IOException(L.T("repair.noAnswer"));
        }

        // Moving must be a rename, never a copy: staging has to be on the volume of iCloud Drive
        string StagingRoot
        {
            get
            {
                if (Util.Same(Path.GetPathRoot(DataDir), Path.GetPathRoot(Root))) return Path.Combine(DataDir, "staging");
                return Path.Combine(Path.GetPathRoot(Root), "iCloudSyncStatus-staging");
            }
        }

        // journal.tsv lists original path and staged path of everything that is outside iCloud Drive right now
        static bool WriteJournal(string dir, List<KeyValuePair<string, string>> l)
        {
            try { Directory.CreateDirectory(dir); } catch { return false; }
            return Util.WriteLines(Path.Combine(dir, "journal.tsv"), l.Select(kv => kv.Key + "\t" + kv.Value));
        }

        readonly object stagingLock = new object(); // held while files are outside iCloud Drive
        DateTime nextRecover = DateTime.MinValue;

        // Puts back what an interrupted repair (power loss, crash, a locked file) left in staging
        internal int RecoverStaging()
        {
            if (!Monitor.TryEnter(stagingLock)) return 0;
            int n = 0;
            try
            {
                if (!Directory.Exists(StagingRoot) || !Directory.Exists(Root)) return 0;
                foreach (string s in Directory.GetDirectories(StagingRoot))
                {
                    if (!System.Text.RegularExpressions.Regex.IsMatch(Util.SafeName(s), @"^\d{8}-\d{6}$")) continue; // not ours
                    string j = Path.Combine(s, "journal.tsv");
                    bool all = true;
                    foreach (string l in File.Exists(j) ? File.ReadAllLines(j, Encoding.UTF8) : new string[0])
                    {
                        string[] p = l.Split('\t');
                        if (p.Length != 2 || !Exists(p[1])) continue;
                        try { Move(p[1], Unique(p[0])); n++; } catch { all = false; }
                    }
                    // Whatever the journal does not know: the folders in staging repeat the original paths
                    if (all) all = PutBack(s, Root, ref n);
                    if (all) { try { File.Delete(j); File.Delete(j + ".new"); } catch { } RemoveEmpty(s); }
                }
            }
            catch { }
            finally { Monitor.Exit(stagingLock); }
            return n;
        }

        static bool PutBack(string from, string to, ref int n)
        {
            bool all = true; List<KeyValuePair<string, bool>> l = new List<KeyValuePair<string, bool>>();
            if (!Cf.List(from, delegate (Cf.WFD w) { l.Add(new KeyValuePair<string, bool>(w.Name, (w.Attr & 0x10) != 0)); })) return false;
            foreach (KeyValuePair<string, bool> e in l)
            {
                string f = Util.Combine(from, e.Key), t = Util.Combine(to, e.Key);
                if (e.Key == "journal.tsv" || e.Key == "journal.tsv.new") continue;
                if (e.Value && IsDir(t)) { if (!PutBack(f, t, ref n)) all = false; continue; }
                if (e.Value && !FilesUnder(f).Any()) continue; // an empty container
                try { Move(f, Unique(t)); n++; } catch { all = false; }
            }
            return all;
        }

        // Deletes folders only while they are empty
        static void RemoveEmpty(string dir)
        {
            try
            {
                foreach (string d in Directory.GetDirectories(dir)) RemoveEmpty(d);
                if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
            }
            catch { }
        }

        string Backup(string root, string backup, ref int count)
        {
            IEnumerable<string> list;
            try { list = IsDir(root) ? FilesUnder(root) : new[] { root }; }
            catch (Exception ex) { return ex.Message; }
            // Copies need the full size, and cloud-only files are downloaded as well
            long need = 0; List<string> made = new List<string>();
            foreach (string f in list) { FileRec r; bool d; if (Cf.Stat(f, out r, out d) && !d) need += Util.CloudOnly(r.Attr) ? r.Size * 2 : r.Size; }
            try { if (new DriveInfo(Path.GetPathRoot(DataDir)).AvailableFreeSpace < need + (1L << 30)) return L.T("repair.noSpace", Util.FormatSize(need + (1L << 30))); } catch { }
            string why = BackupFiles(list, backup, made);
            if (why == null) { count += made.Count; return null; }
            foreach (string m in made) { try { File.Delete(Native.Lp(m)); } catch { } } // half a backup only takes up space; the originals were not touched
            RemoveEmpty(backup);
            return why;
        }

        string BackupFiles(IEnumerable<string> list, string backup, List<string> made)
        {
            foreach (string f in list)
            {
                FileRec r; bool d;
                if (!Cf.Stat(f, out r, out d) || d) continue;
                string name = Util.SafeName(f);
                if (Util.CloudOnly(r.Attr))
                {
                    // A cloud-only file loses its content when moved out: fetch it first
                    FixStatus = L.T("repair.fetching", name);
                    try { using (FileStream fs = new FileStream(Native.Lp(f), FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) { byte[] b = new byte[1 << 16]; while (fs.Read(b, 0, b.Length) > 0) { } } } catch { }
                    if (!Cf.Stat(f, out r, out d) || Util.CloudOnly(r.Attr)) return L.T("repair.notOnServer", name);
                }
                try
                {
                    FixStatus = L.T("repair.backingUp", name);
                    string dest = Util.Combine(backup, f.Substring(Root.Length).TrimStart('\\'));
                    Directory.CreateDirectory(Native.Lp(Util.SafeParent(dest)));
                    made.Add(dest); File.Copy(Native.Full(f), Native.Full(dest), true);
                    if (new FileInfo(Native.Lp(dest)).Length != new FileInfo(Native.Lp(f)).Length) return L.T("repair.backupFailed", name, "size");
                }
                catch (Exception ex) { return L.T("repair.backupFailed", name, ex.Message.Trim()); }
            }
            return null;
        }

        // Back up, move out of iCloud Drive, wait, move back in: iCloud then uploads the items as new ones
        public string Reupload(List<string> roots)
        {
            // A name repair that is still running would change paths underneath
            for (int i = 0; namesBusy && i < 900 && !stopping; i++) Thread.Sleep(100);
            lock (stagingLock) return ReuploadLocked(roots);
        }

        string ReuploadLocked(List<string> roots)
        {
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            string backup = Path.Combine(DataDir, "backup", stamp), staging = Path.Combine(StagingRoot, stamp);
            List<KeyValuePair<string, string>> moved = new List<KeyValuePair<string, string>>();
            List<string> notes = new List<string>(), left = new List<string>();
            int backedUp = 0, back = 0;
            try
            {
                foreach (string root in roots)
                {
                    if (stopping) break;
                    string name = Util.SafeName(root), why = Backup(root, backup, ref backedUp);
                    if (why != null) { notes.Add(L.T("repair.untouched", name, why)); continue; }
                    FixStatus = L.T("repair.movingOut", name);
                    string st = Util.Combine(staging, root.Substring(Root.Length).TrimStart('\\'));
                    KeyValuePair<string, string> entry = new KeyValuePair<string, string>(root, st);
                    moved.Add(entry);
                    if (!WriteJournal(staging, moved)) { moved.Remove(entry); notes.Add(L.T("repair.untouched", name, staging)); continue; }
                    try { Move(root, st); }
                    catch (Exception ex) { if (!Exists(st)) moved.Remove(entry); notes.Add(L.T("repair.untouched", name, ex.Message)); }
                }
                for (int i = ReuploadWait; i > 0 && moved.Count > 0 && !stopping; i--) { FixStatus = L.T("repair.waiting", i); Thread.Sleep(1000); }
            }
            catch (Exception ex) { notes.Add(ex.Message); }
            finally
            {
                // Always runs, whatever happened above: nothing may stay outside iCloud Drive
                foreach (KeyValuePair<string, string> kv in moved)
                {
                    string name = Util.SafeName(kv.Key);
                    FixStatus = L.T("repair.movingIn", name);
                    for (int attempt = 0; ; attempt++)
                    {
                        try
                        {
                            // Back under the joined name: iCloud cannot upload a split one
                            string want = Util.Combine(Util.SafeParent(kv.Key), Names.Compose(Util.SafeName(kv.Key))), dest = Unique(want);
                            Move(kv.Value, dest); back++;
                            lock (gate) { foreach (string k in upSince.Keys.Where(k => Util.Under(k, kv.Key)).ToList()) upSince[k] = DateTime.Now; }
                            if (!Util.Same(dest, want)) notes.Add(L.T("repair.renamed", name, Util.SafeName(dest)));
                            break;
                        }
                        catch (Exception ex)
                        {
                            if (attempt < 4) { Thread.Sleep(500); continue; }
                            left.Add(L.T("repair.leftAt", name, kv.Value, ex.Message)); nextRecover = DateTime.Now.AddMinutes(1); break; // tried again later
                        }
                    }
                }
                if (back == moved.Count) { try { File.Delete(Path.Combine(staging, "journal.tsv")); } catch { } RemoveEmpty(staging); }
                FixStatus = null; RequestRescan(2);
            }
            string msg = back > 0 ? L.N("repair.done", back) : L.T("repair.nothing");
            if (left.Count > 0) msg += "\n\n" + string.Join("\n", left); // never shortened
            if (backedUp > 0) msg += "\n\n" + L.N("repair.backup", backedUp, backup);
            if (notes.Count > 0) msg += "\n\n" + string.Join("\n", notes.Take(10));
            return msg;
        }

        // (path in trash, target or null for a "Recovered files" folder)
        public string RestoreFromTrash(List<KeyValuePair<string, string>> items)
        {
            string dir = Util.Combine(Root, L.T("repair.folder"));
            int ok = 0, toRecovered = 0; List<string> notes = new List<string>();
            foreach (KeyValuePair<string, string> it in items)
            {
                try
                {
                    FixStatus = L.T("repair.restoring", Util.SafeName(it.Key));
                    Move(it.Key, Unique(it.Value ?? Util.Combine(dir, Util.SafeName(it.Key)))); ok++;
                    if (it.Value == null) toRecovered++;
                }
                catch (Exception ex) { notes.Add(Util.SafeName(it.Key) + ": " + ex.Message); }
            }
            lock (gate) { trashIndex = null; }
            RequestRescan(2);
            string msg = L.N("repair.restored", ok);
            if (toRecovered > 0) msg += " " + L.N("repair.restoredTo", toRecovered, L.T("repair.folder"));
            if (notes.Count > 0) msg += "\n\n" + string.Join("\n", notes.Take(10));
            return msg;
        }

        // ── iCloud Drive process
        static HashSet<int> ICloudPids()
        {
            HashSet<int> r = new HashSet<int>(); int me = Process.GetCurrentProcess().SessionId;
            foreach (Process p in Process.GetProcessesByName("iCloudDrive")) { try { if (p.SessionId == me) r.Add(p.Id); } catch { } finally { p.Dispose(); } }
            return r;
        }

        // Blocks for up to a minute: call it in the background
        public static bool RestartICloudDrive()
        {
            try
            {
                HashSet<int> old = ICloudPids();
                foreach (int id in old) { try { using (Process p = Process.GetProcessById(id)) { p.Kill(); p.WaitForExit(8000); } } catch { } }
                for (int i = 0; i < 50; i++)
                {
                    Thread.Sleep(1000);
                    if (ICloudPids().Any(id => !old.Contains(id))) return true;
                    if (i == 2) Shell.StartICloudDrive(); // does not come back by itself while the iCloud app is open
                    if (i == 19) Shell.OpenICloudApp();
                }
            }
            catch { }
            return false;
        }

        // ── network speed of the whole PC. iCloud for Windows does not publish upload progress, so this is the
        // only live measurement of an upload; the UI labels it as network speed, not as iCloud speed
        long netIn = -1, netOut; DateTime netAt; double netDown, netUp; int netIndex = -1;
        void PollNetwork(DateTime now)
        {
            bool want; lock (gate) want = UiVisible || pending.Count > 0;
            if (!want) { netIn = -1; netDown = netUp = 0; return; }
            int idx = Native.InternetInterface();
            foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                IPv4InterfaceProperties p = null;
                try { p = ni.GetIPProperties().GetIPv4Properties(); } catch (NetworkInformationException) { }
                if (p == null || p.Index != idx) continue;
                IPInterfaceStatistics s = ni.GetIPStatistics();
                double secs = (now - netAt).TotalSeconds;
                if (netIn >= 0 && idx == netIndex && secs > 0.3 && s.BytesReceived >= netIn && s.BytesSent >= netOut)
                {
                    double d = (s.BytesReceived - netIn) / secs, u = (s.BytesSent - netOut) / secs;
                    lock (gate) { netDown = netDown * 0.4 + d * 0.6; netUp = netUp * 0.4 + u * 0.6; if (UiVisible) version++; }
                }
                netIn = s.BytesReceived; netOut = s.BytesSent; netAt = now; netIndex = idx;
                return;
            }
            netIn = -1; netDown = netUp = 0;
        }
    }
}
