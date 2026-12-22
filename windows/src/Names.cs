// Repairs file names whose Hangul (or accents) arrive split into separate letters from macOS.
// Rule: never touch an item that is still syncing, open, or whose repaired name is already taken.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace ICloudSyncStatus
{
    static class Names
    {
        static bool Joins(char c)
        {
            if ((c >= '\u1160' && c <= '\u11FF') || (c >= '\uD7B0' && c <= '\uD7FB')) return true; // vowel / final jamo
            return c >= '\u0300' && char.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark;
        }

        // Joins split letters only. Full NFC would also replace look-alike characters (such as
        // compatibility Hanja) with different ones, so each cluster is accepted only if it got shorter.
        public static string Compose(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            StringBuilder o = null;
            int i = 0, copied = 0;
            while (i < s.Length)
            {
                int start = i;
                i += char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]) ? 2 : 1;
                int bas = i;
                while (i < s.Length && Joins(s[i])) i++;
                if (i == bas) continue;
                string seg = s.Substring(start, i - start), c;
                try { c = seg.Normalize(NormalizationForm.FormC); } catch (ArgumentException) { continue; }
                if (c.Length >= seg.Length) continue;
                if (o == null) o = new StringBuilder(s.Length);
                o.Append(s, copied, start - copied).Append(c);
                copied = i;
            }
            if (o == null) return s;
            return o.Append(s, copied, s.Length - copied).ToString();
        }
        public static bool Broken(string name) { return !string.Equals(Compose(name), name, StringComparison.Ordinal); }

        static readonly string[] Packages = { ".app", ".bundle", ".framework", ".pages", ".numbers", ".key", ".rtfd", ".photoslibrary", ".band", ".logicx",
            ".fcpbundle", ".imovielibrary", ".xcodeproj", ".xcworkspace", ".playground", ".scriv", ".sparsebundle", ".dtbase2", ".ulysses", ".oo3", ".graffle" };

        // Contents of app packages and hidden folders refer to each other by exact name: leave them alone
        public static bool Protected(string path, string root)
        {
            string rel = path.Length > root.Length ? path.Substring(root.Length).TrimStart('\\') : "";
            string[] seg = rel.Split('\\');
            for (int i = 0; i < seg.Length; i++)
            {
                if (seg[i].StartsWith(".") || Util.Same(seg[i], "node_modules")) return true;
                if (i < seg.Length - 1 && Packages.Any(p => seg[i].EndsWith(p, StringComparison.OrdinalIgnoreCase))) return true;
            }
            return false;
        }

        public static bool IsPackage(string name) { return Packages.Any(p => name.EndsWith(p, StringComparison.OrdinalIgnoreCase)); }

        // Files before the folders that contain them
        public static IEnumerable<NameIssue> Order(IEnumerable<NameIssue> l)
        {
            return l.OrderByDescending(x => x.Path.Count(c => c == '\\')).ThenBy(x => x.IsDir).ThenBy(x => x.Path, StringComparer.Ordinal);
        }

        // For folders outside iCloud Drive (USB sticks, unzipped archives). Returns {fixed, skipped}
        public static int[] FixFolder(string root)
        {
            List<NameIssue> found = new List<NameIssue>();
            Stack<string> st = new Stack<string>(); st.Push(root.TrimEnd('\\'));
            while (st.Count > 0)
            {
                string d = st.Pop();
                Cf.List(d, delegate (Cf.WFD w)
                {
                    string full = Util.Combine(d, w.Name);
                    if (Protected(full, root)) return;
                    bool dir = (w.Attr & 0x10) != 0;
                    if (dir && !Engine.IsLink(w)) st.Push(full);
                    if (Broken(w.Name)) found.Add(new NameIssue { Path = full, IsDir = dir });
                });
            }
            int ok = 0, no = 0;
            foreach (NameIssue n in Order(found)) { if (Native.RenameExclusive(n.Path, n.Fixed) == 0) ok++; else no++; }
            return new[] { ok, no };
        }
    }

    partial class Engine
    {
        class Fix { public DateTime Run; public string From, To; }
        readonly Dictionary<string, bool> nameIssues = new Dictionary<string, bool>(StringComparer.Ordinal); // path → is folder
        readonly Dictionary<string, string> nameBlocked = new Dictionary<string, string>(StringComparer.Ordinal); // path → reason key
        readonly List<Fix> nameHistory = new List<Fix>();
        DateTime nextNameFix = DateTime.MinValue;
        volatile bool namesBusy, stopping;
        volatile bool autoFix;
        public bool AutoFixNames { get { return autoFix; } set { autoFix = value; lock (gate) { nextNameFix = DateTime.MinValue; version++; } } }
        public bool NamesBusy { get { return namesBusy; } }
        internal bool AssumeRunning = false; // tests only: there is no iCloud on a temporary folder
        public int NameSettleSeconds = 10, NameConfirmSeconds = 60, NameStuckSeconds = 60;
        readonly Dictionary<string, DateTime> nameSeen = new Dictionary<string, DateTime>(StringComparer.Ordinal); // since when a split name has been here

        string NameHistoryFile { get { return Path.Combine(DataDir, "names.tsv"); } }

        void LoadNameHistory()
        {
            try
            {
                if (!File.Exists(NameHistoryFile)) return;
                foreach (string l in File.ReadAllLines(NameHistoryFile, Encoding.UTF8))
                {
                    string[] p = l.Split('\t'); long t;
                    if (p.Length == 3 && long.TryParse(p[0], out t)) nameHistory.Add(new Fix { Run = new DateTime(t), From = p[1], To = p[2] });
                }
            }
            catch { }
        }
        void SaveNameHistory()
        {
            List<string> l;
            lock (gate)
            {
                if (nameHistory.Count > 5000) nameHistory.RemoveRange(0, nameHistory.Count - 5000);
                l = nameHistory.Select(f => f.Run.Ticks + "\t" + f.From + "\t" + f.To).ToList();
            }
            Util.WriteLines(NameHistoryFile, l);
        }

        void NoteName(string path, bool isDir)
        {
            if (Names.Broken(Util.SafeName(path)) && !Names.Protected(path, Root)) lock (gate) { if (!nameIssues.ContainsKey(path)) { nameIssues[path] = isDir; nameSeen[path] = DateTime.Now; version++; } }
        }

        void NameTick(DateTime now)
        {
            if (!autoFix || namesBusy || now < nextNameFix) return;
            lock (gate) { if (!scanned || !(running || AssumeRunning) || fixStatus != null || nameIssues.Count == 0 || nameIssues.Keys.All(k => nameBlocked.ContainsKey(k))) return; }
            nextNameFix = now.AddSeconds(30);
            FixNames(null);
        }

        // Repairs all known names in the background. done(fixed, waiting, blocked)
        public bool FixNames(Action<int, int, int> done)
        {
            lock (gate) { if (namesBusy) return false; namesBusy = true; }
            Thread t = new Thread(delegate ()
            {
                int[] r = { 0, 0, 0 };
                try { r = RunNameFix(); } catch { }
                finally { namesBusy = false; lock (gate) { version++; } }
                if (done != null) done(r[0], r[1], r[2]);
            });
            t.IsBackground = true; t.Start();
            return true;
        }

        enum NameCheck { Go, Wait, Blocked, Gone, WithFolder }

        // iCloud for Windows looks for every item under its joined name. It does not find a file or folder that is stored with
        // split letters, so it can neither upload it nor mark it as done: waiting for iCloud would take forever, and the
        // repair is what gets it moving. Only for items that have been lying still for a while
        bool NameStuck(string path, FileRec r, bool isDir)
        {
            DateTime seen; DateTime now = DateTime.Now;
            if (!nameSeen.TryGetValue(path, out seen)) { nameSeen[path] = now; return NameStuckSeconds == 0; }
            if ((now - seen).TotalSeconds < NameStuckSeconds) return false;
            return isDir || Math.Abs((DateTime.UtcNow.Ticks - r.Mtime) / TimeSpan.TicksPerSecond) >= NameStuckSeconds;
        }

        bool Began(string from, string to) { lock (gate) return nameHistory.Any(f => f.From == from && f.To == to && (DateTime.Now - f.Run).TotalHours < 24); }

        NameCheck CheckName(NameIssue n, DateTime run, out string reason, out bool stuck)
        {
            reason = null; stuck = false;
            FileRec r, x; bool d;
            if (!Cf.Stat(n.Path, out r, out d) || d != n.IsDir) return NameCheck.Gone;
            // Inside a folder that is stuck because of its own name: moves together with it
            for (string p = Util.SafeParent(n.Path); p.Length > Root.Length && Util.Under(p, Root); p = Util.SafeParent(p))
            { FileRec q; bool pd; if (Names.Broken(Util.SafeName(p)) && Cf.Stat(p, out q, out pd) && Util.NotInSync(q)) return NameCheck.WithFolder; }
            string target = n.Fixed;
            // Two folders are never merged: iCloud mixes up their contents. Only a move that this app began goes on
            if (Cf.Stat(target, out x, out d) && !(n.IsDir && d && Util.NotInSync(r) && Began(n.Path, target))) { reason = "name.taken"; return NameCheck.Blocked; }
            lock (gate)
            {
                // iCloud put the split name back twice: stop, so that the two sides never fight over it
                if (nameHistory.Count(f => f.From == n.Path && f.To == target && (run - f.Run).TotalDays < 7) >= 2) { reason = "name.returns"; return NameCheck.Blocked; }
                if (Util.NotInSync(r)) { if (!NameStuck(n.Path, r, n.IsDir)) return NameCheck.Wait; stuck = true; }
                Track t;
                if (downTrack.TryGetValue(n.Path, out t) && t.Speed > 0) return NameCheck.Wait;
                if (!n.IsDir && (DateTime.UtcNow.Ticks - r.Mtime) / TimeSpan.TicksPerSecond < NameSettleSeconds && r.Mtime <= DateTime.UtcNow.Ticks) return NameCheck.Wait;
                if (n.IsDir)
                {
                    // Nothing inside can be uploaded either, but a file that was saved just now is left in peace
                    foreach (KeyValuePair<string, FileRec> kv in files)
                        if (Util.UploadPending(kv.Value) && Util.Under(kv.Key, n.Path)) { if (!NameStuck(n.Path, r, true) || Math.Abs((DateTime.UtcNow.Ticks - kv.Value.Mtime) / TimeSpan.TicksPerSecond) < NameStuckSeconds) return NameCheck.Wait; stuck = true; }
                    if (!stuck) foreach (string k in nameIssues.Keys) if (k != n.Path && Util.Under(k, n.Path) && !nameBlocked.ContainsKey(k)) return NameCheck.Wait; // inside first
                }
            }
            return NameCheck.Go;
        }

        int[] RunNameFix()
        {
            DateTime run = DateTime.Now;
            int ok = 0, wait = 0, blocked = 0;
            List<NameIssue> list;
            lock (gate) { list = Names.Order(nameIssues.Select(kv => new NameIssue { Path = kv.Key, IsDir = kv.Value })).ToList(); }
            for (int i = 0; i < list.Count; i++)
            {
                if (stopping || fixStatus != null || !(running || AssumeRunning)) { wait += list.Count - i; break; }
                NameIssue n = list[i]; string reason; bool stuck;
                NameCheck c = CheckName(n, run, out reason, out stuck);
                if (c == NameCheck.WithFolder) continue;
                if (c == NameCheck.Gone) { lock (gate) { nameIssues.Remove(n.Path); nameBlocked.Remove(n.Path); version++; } continue; }
                if (c == NameCheck.Blocked) { blocked++; lock (gate) { nameBlocked[n.Path] = reason; version++; } continue; }
                lock (gate) nameBlocked.Remove(n.Path);
                if (c == NameCheck.Wait) { wait++; continue; }

                string target = n.Fixed;
                if (stuck && n.IsDir) { int moved = FixStuckFolder(n.Path, target, run); if (moved > 0) ok += moved; else if (moved < 0) blocked++; else wait++; continue; }
                // Recorded before the rename, so the loop guard also holds if the app is closed right here
                Fix f = new Fix { Run = run, From = n.Path, To = target };
                lock (gate) nameHistory.Add(f);
                SaveNameHistory();
                int err = Native.RenameExclusive(n.Path, target);
                if (err != 0)
                {
                    lock (gate) nameHistory.Remove(f);
                    SaveNameHistory();
                    if (err == 183 || err == 80) { blocked++; lock (gate) { nameBlocked[n.Path] = "name.taken"; version++; } }
                    else wait++; // open in another program, no permission right now: try again later
                    continue;
                }
                ok++;
                lock (gate)
                {
                    nameIssues.Remove(n.Path);
                    if (n.IsDir)
                    {
                        foreach (string k in files.Keys.Where(k => Util.Under(k, n.Path)).ToList()) { FileRec r = files[k]; files.Remove(k); files[target + k.Substring(n.Path.Length)] = r; }
                        foreach (string k in nameIssues.Keys.Where(k => Util.Under(k, n.Path)).ToList()) { bool d = nameIssues[k]; nameIssues.Remove(k); nameBlocked.Remove(k); nameIssues[target + k.Substring(n.Path.Length)] = d; }
                    }
                    else { FileRec r; if (files.TryGetValue(n.Path, out r)) { files.Remove(n.Path); files[target] = r; } }
                    nameFixedPaths[target] = run;
                    statsDirty = true; version++;
                }
                AddActivity(Kind.NameFixed, target, null, DateTime.Now);

                // One at a time: wait until iCloud has taken this rename before starting the next
                // (what iCloud could not take before has no place in that queue: its upload only begins now)
                if (stuck) continue;
                if (!Confirm(target)) { nextNameFix = DateTime.Now.AddMinutes(10); wait += list.Count - i - 1; break; }
            }
            return new[] { ok, wait, blocked };
        }

        // Renaming a folder that iCloud lost track of makes it a new folder, and iCloud then refuses the files inside, which
        // still belong to the old one. Moved one by one into a folder with the joined name they are taken at once.
        // Returns the number of repaired names, 0: try again later, -1: a file of the same name is in the way
        readonly List<KeyValuePair<string, DateTime>> moving = new List<KeyValuePair<string, DateTime>>();
        int FixStuckFolder(string from, string to, DateTime run)
        {
            lock (gate) { moving.RemoveAll(m => m.Value < DateTime.Now); foreach (string p in new[] { from, to }) moving.Add(new KeyValuePair<string, DateTime>(p, DateTime.Now.AddMinutes(1))); }
            Fix f = Exists(to) ? null : new Fix { Run = run, From = from, To = to };
            if (f != null) { lock (gate) nameHistory.Add(f); SaveNameHistory(); }
            List<KeyValuePair<string, string>> moved = new List<KeyValuePair<string, string>>(); bool taken = false, all;
            try { all = MoveInto(from, to, moved, ref taken); } catch (Exception) { all = false; }
            lock (gate)
            {
                foreach (KeyValuePair<string, string> m in moved)
                {
                    FileRec r; if (files.TryGetValue(m.Key, out r)) { files.Remove(m.Key); files[m.Value] = r; }
                    nameFixedPaths[m.Value] = run; nameIssues.Remove(m.Key); nameBlocked.Remove(m.Key);
                }
                if (all) foreach (string k in nameIssues.Keys.Where(k => Util.Under(k, from)).ToList()) { nameIssues.Remove(k); nameBlocked.Remove(k); }
                else { if (f != null && moved.Count == 0 && !Exists(to)) nameHistory.Remove(f); /* otherwise it goes on later */ if (taken) nameBlocked[from] = "name.taken"; }
                statsDirty = true; version++;
            }
            if (!all && f != null) SaveNameHistory();
            RequestRescan(2);
            if (!all) return taken ? -1 : 0;
            AddActivity(Kind.NameFixed, to, null, DateTime.Now);
            return 1 + moved.Count(m => Names.Broken(Util.SafeName(m.Key)));
        }

        bool MoveInto(string from, string to, List<KeyValuePair<string, string>> moved, ref bool taken)
        {
            List<Cf.WFD> l = new List<Cf.WFD>(); bool all = true;
            if (Exists(to) && !IsDir(to)) { taken = true; return false; }
            if (!Cf.List(from, delegate (Cf.WFD w) { l.Add(w); })) return false;
            Directory.CreateDirectory(Native.Lp(to));
            foreach (Cf.WFD w in l)
            {
                if (stopping) return false;
                bool hidden = w.Name.StartsWith("."), dir = (w.Attr & 0x10) != 0;
                string f = Util.Combine(from, w.Name), t = Util.Combine(to, hidden ? w.Name : Names.Compose(w.Name));
                if (dir && !hidden && !IsLink(w) && !Names.IsPackage(w.Name)) { if (!MoveInto(f, t, moved, ref taken)) all = false; continue; }
                int err = Native.RenameExclusive(f, t); // never overwrites; an open file stays where it is until later
                if (err == 0) moved.Add(new KeyValuePair<string, string>(f, t)); else { all = false; if (err == 183 || err == 80) taken = true; }
            }
            if (all) Directory.Delete(Native.Lp(from)); // only works on an empty folder
            return all;
        }

        bool Confirm(string path)
        {
            DateTime until = DateTime.Now.AddSeconds(NameConfirmSeconds);
            int good = 0;
            while (DateTime.Now < until && !stopping)
            {
                Thread.Sleep(400);
                FileRec r; bool d;
                if (!Cf.Stat(path, out r, out d)) return false; // moved or taken back meanwhile
                good = Util.NotInSync(r) ? 0 : good + 1;
                if (good >= 3) return true;
            }
            return false;
        }

        public int UndoableNames { get { lock (gate) { if (nameHistory.Count == 0) return 0; DateTime r = nameHistory[nameHistory.Count - 1].Run; return nameHistory.Count(f => f.Run == r); } } }

        // Puts the names of the last run back (newest first). Returns how many
        public int UndoNames()
        {
            List<Fix> l;
            lock (gate)
            {
                if (namesBusy || fixStatus != null || nameHistory.Count == 0) return 0;
                namesBusy = true;
                DateTime r = nameHistory[nameHistory.Count - 1].Run;
                l = nameHistory.Where(f => f.Run == r).Reverse().ToList();
            }
            autoFix = false;
            int n = 0;
            try
            {
                List<Fix> kept = new List<Fix>(); // stay in the history, so that they can be tried again
                foreach (Fix f in l)
                {
                    FileRec r; bool d;
                    if (stopping || fixStatus != null) break;
                    bool there = Cf.Stat(f.To, out r, out d);
                    if (there ? Util.NotInSync(r) || Native.RenameExclusive(f.To, f.From) != 0 : kept.Any(k => Util.Under(f.To, k.From))) { kept.Add(f); continue; }
                    lock (gate) nameHistory.Remove(f);
                    if (!there) continue; // deleted or moved meanwhile
                    n++;
                    if (!Confirm(f.From)) break; // iCloud is behind: the rest can follow later
                }
            }
            finally { namesBusy = false; SaveNameHistory(); lock (gate) version++; RequestRescan(); }
            return n;
        }
    }
}
