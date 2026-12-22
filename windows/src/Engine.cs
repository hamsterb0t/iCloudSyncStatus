// Watches the iCloud Drive folder and the iCloud log, and builds snapshots for the UI
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace ICloudSyncStatus
{
    class QueuedEvent { public string Path, OldPath; public WatcherChangeTypes Type; public int Tick; }

    partial class Engine
    {
        public readonly string Root;
        public readonly string DataDir;
        readonly object gate = new object();

        Dictionary<string, FileRec> files = new Dictionary<string, FileRec>(StringComparer.OrdinalIgnoreCase);
        readonly List<Activity> activities = new List<Activity>();
        readonly Dictionary<string, SyncError> logErrors = new Dictionary<string, SyncError>(StringComparer.OrdinalIgnoreCase);
        List<SyncError> scanErrors = new List<SyncError>();
        readonly Dictionary<string, QueuedEvent> queue = new Dictionary<string, QueuedEvent>(StringComparer.OrdinalIgnoreCase);

        FileSystemWatcher watcher;
        System.Threading.Timer timer;
        int ticking;
        volatile bool scanning;
        readonly HashSet<string> touched = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // changed while a scan was running
        bool scanned;
        DateTime lastScan = DateTime.MinValue, nextScan = DateTime.MinValue, rescanAt = DateTime.MaxValue;
        bool running;
        int version = 1;
        bool statsDirty = true, activitiesDirty;
        DateTime lastSave = DateTime.Now, lastLogTail = DateTime.MinValue, lastProcCheck = DateTime.MinValue;

        // cached stats
        List<PendingItem> pending = new List<PendingItem>();
        long localBytes; int localCount, cloudOnlyCount;
        readonly Dictionary<string, DateTime> nameFixedPaths = new Dictionary<string, DateTime>(StringComparer.Ordinal); // our own renames
        readonly Dictionary<string, FileRec> beforeDelete = new Dictionary<string, FileRec>(StringComparer.OrdinalIgnoreCase);

        // transfers
        class Track { public long Last; public DateTime LastChange; public double Speed; }
        readonly Dictionary<string, Track> downTrack = new Dictionary<string, Track>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, DateTime> hot = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, DateTime> upSince = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        readonly List<KeyValuePair<DateTime, long>> downSamples = new List<KeyValuePair<DateTime, long>>();
        readonly List<KeyValuePair<DateTime, long>> upDone = new List<KeyValuePair<DateTime, long>>();
        DateTime lastUpDone = DateTime.MinValue; // any upload
        DateTime lastUpPoll = DateTime.MinValue, upActiveSince = DateTime.MinValue;

        // ignored and dismissed problems
        readonly HashSet<string> ignored = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> dismissed = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // warning hidden with ×
        Dictionary<string, List<string>> trashIndex; // name → files of that name in .Trash
        string fixStatus;
        public volatile bool UiVisible;
        public string FixStatus { get { return fixStatus; } set { lock (gate) { fixStatus = value; version++; } } }
        readonly Dictionary<string, string> itemParent = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, string> nameIndex;

        // log tail
        string logPath; long logOffset; bool skipPartial;
        // iCloud does not always use three letters: "Tues Dec 22 2026", "Thurs Sept 3 2026"
        static readonly Regex LineRx = new Regex(@"^\[\d+ @ \w+ (\w{3})\w* +(\d+ \d{4} \d{2}:\d{2}:\d{2})\.\d+\]\t\d+\t(\w+)\t(\S+)\t(.*)$", RegexOptions.Compiled);

        public Engine() : this(null, null) { }
        public Engine(string root, string dataDir)
        {
            // Long paths are passed on with \\?\, and Windows then no longer resolves ".." or a relative path
            Root = Path.GetFullPath(root ?? FindRoot()).TrimEnd('\\');
            DataDir = Path.GetFullPath(dataDir ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "iCloudSyncStatus"));
            try { Directory.CreateDirectory(DataDir); } catch { }
        }

        // Folder that iCloud registered with Windows for this user, or the default location
        static string FindRoot()
        {
            try
            {
                string sid = System.Security.Principal.WindowsIdentity.GetCurrent().User.Value;
                using (RegistryKey m = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\SyncRootManager"))
                    foreach (string n in m.GetSubKeyNames())
                    {
                        if (!n.StartsWith("iCloudDrive!" + sid, StringComparison.OrdinalIgnoreCase)) continue;
                        using (RegistryKey k = m.OpenSubKey(n + @"\UserSyncRoots"))
                        {
                            string p = k == null ? null : k.GetValue(sid) as string;
                            if (!string.IsNullOrEmpty(p) && Directory.Exists(p)) return p;
                        }
                    }
            }
            catch { }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "iCloudDrive");
        }

        public void Start()
        {
            LoadActivities();
            LoadIgnored();
            LoadNameHistory();
            try { if (File.Exists(DismissFile)) foreach (string l in File.ReadAllLines(DismissFile, Encoding.UTF8)) if (l.Length > 0) dismissed.Add(l); } catch { }
            Recovered = RecoverStaging();
            StartWatcher();
            nextScan = DateTime.Now;
            timer = new System.Threading.Timer(delegate { Tick(); }, null, 300, 1000);
        }

        public void Stop()
        {
            stopping = true;
            try { if (timer != null) timer.Dispose(); } catch { }
            try { if (watcher != null) watcher.Dispose(); } catch { }
            SaveActivities();
        }

        public void RequestRescan() { lock (gate) { rescanAt = DateTime.Now; } }
        void RequestRescan(int seconds) { lock (gate) { DateTime t = DateTime.Now.AddSeconds(seconds); if (t < rescanAt) rescanAt = t; } }

        // ── ignore rules
        internal static bool IsLink(Cf.WFD w) { return (w.Attr & 0x400) != 0 && (w.Res0 & 0x20000000) != 0; } // junction or symlink

        // Same rule for scan, watcher and log, so that lists never flip between them
        internal bool Ignored(string path)
        {
            if (string.IsNullOrEmpty(path) || path.Length <= Root.Length || !Util.Under(path, Root)) return true;
            if (path.IndexOf("\\.", Root.Length, StringComparison.Ordinal) >= 0 && Util.SafeParent(path).IndexOf("\\.", Root.Length, StringComparison.Ordinal) >= 0) return true; // inside a hidden folder (.Trash, .git)
            string n = Util.SafeName(path);
            if (Util.Same(n, "desktop.ini") || Util.Same(n, ".DS_Store") || Util.Same(n, "thumbs.db") || Util.Same(n, "Icon\r")) return true;
            return n.StartsWith("~$") || n.StartsWith(".~") || n.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase);
        }

        // ── watcher
        void StartWatcher()
        {
            try
            {
                if (watcher != null || !Directory.Exists(Root)) return;
                watcher = new FileSystemWatcher(Root);
                watcher.IncludeSubdirectories = true;
                watcher.InternalBufferSize = 64 * 1024;
                watcher.NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Attributes | NotifyFilters.LastWrite | NotifyFilters.Size;
                watcher.Created += delegate (object s, FileSystemEventArgs e) { Enqueue(e.FullPath, null, e.ChangeType); };
                watcher.Changed += delegate (object s, FileSystemEventArgs e) { Enqueue(e.FullPath, null, e.ChangeType); };
                watcher.Deleted += delegate (object s, FileSystemEventArgs e) { Enqueue(e.FullPath, null, e.ChangeType); };
                watcher.Renamed += delegate (object s, RenamedEventArgs e) { Enqueue(e.FullPath, e.OldFullPath, WatcherChangeTypes.Renamed); };
                watcher.Error += delegate
                {
                    // Buffer overflow keeps the watcher alive; anything else needs a new one
                    if (!Directory.Exists(Root)) { FileSystemWatcher w = watcher; watcher = null; try { w.Dispose(); } catch { } }
                    RequestRescan(5);
                };
                watcher.EnableRaisingEvents = true;
            }
            catch { watcher = null; }
        }

        void Enqueue(string path, string oldPath, WatcherChangeTypes t)
        {
            if (Ignored(path) && (oldPath == null || Ignored(oldPath))) return;
            lock (gate)
            {
                QueuedEvent ev;
                if (queue.TryGetValue(path, out ev))
                {
                    // never downgrade Created/Renamed to Changed
                    if (t == WatcherChangeTypes.Deleted || t == WatcherChangeTypes.Renamed || ev.Type == WatcherChangeTypes.Changed) ev.Type = t;
                    if (oldPath != null) ev.OldPath = oldPath;
                    ev.Tick = Environment.TickCount;
                }
                else queue[path] = new QueuedEvent { Path = path, OldPath = oldPath, Type = t, Tick = Environment.TickCount };
            }
        }

        // ── main tick (thread pool)
        void Tick()
        {
            if (Interlocked.Exchange(ref ticking, 1) == 1) return;
            try
            {
                DateTime now = DateTime.Now;
                if (watcher == null) { StartWatcher(); if (watcher != null && scanned) RequestRescan(); }
                ProcessQueue();
                if ((now - lastLogTail).TotalSeconds >= 2) { lastLogTail = now; try { TailLog(); } catch { } }
                if ((now - lastProcCheck).TotalSeconds >= 5)
                {
                    lastProcCheck = now;
                    bool r = false;
                    try { r = ICloudPids().Count > 0; } catch { }
                    lock (gate) { if (r != running) { running = r; version++; } }
                }
                bool doScan;
                lock (gate) { doScan = !scanning && (now >= nextScan || now >= rescanAt); }
                if (doScan)
                {
                    scanning = true;
                    lock (gate) { rescanAt = DateTime.MaxValue; touched.Clear(); version++; } // requests from now on stay valid
                    Thread th = new Thread(Scan);
                    th.IsBackground = true; th.Priority = ThreadPriority.BelowNormal;
                    th.Start();
                }
                try { PollDownloads(); } catch { }
                try { PollNetwork(now); } catch { }
                try { NameTick(now); } catch { }
                if (now >= nextRecover && fixStatus == null) { nextRecover = now.AddMinutes(5); int back = RecoverStaging(); if (back > 0) RequestRescan(); }
                if ((now - lastUpPoll).TotalSeconds >= 4) { lastUpPoll = now; try { PollUploads(); } catch { } }
                if (activitiesDirty && (now - lastSave).TotalSeconds > 15) { lastSave = now; SaveActivities(); }
            }
            catch { }
            finally { Interlocked.Exchange(ref ticking, 0); }
        }

        void ProcessQueue()
        {
            List<QueuedEvent> ready = new List<QueuedEvent>();
            lock (gate)
            {
                int nowTick = Environment.TickCount;
                foreach (QueuedEvent ev in queue.Values) if (nowTick - ev.Tick > 1500) ready.Add(ev);
                foreach (QueuedEvent ev in ready) queue.Remove(ev.Path);
            }
            foreach (QueuedEvent ev in ready)
            {
                try { HandleEvent(ev); } catch { }
            }
        }

        void HandleEvent(QueuedEvent ev)
        {
            string path = ev.Path;
            if (scanning) lock (gate) { touched.Add(path); if (ev.OldPath != null) touched.Add(ev.OldPath); }
            bool renamed = ev.Type == WatcherChangeTypes.Renamed && ev.OldPath != null;
            FileRec oldRec = new FileRec(); bool hadOld = false;
            if (renamed)
            {
                lock (gate)
                {
                    hadOld = files.TryGetValue(ev.OldPath, out oldRec);
                    if (hadOld && Ignored(path)) beforeDelete[ev.OldPath] = oldRec; // moved aside while a program saves
                    if (files.Remove(ev.OldPath)) statsDirty = true;
                    nameIssues.Remove(ev.OldPath); nameBlocked.Remove(ev.OldPath);
                    upSince.Remove(ev.OldPath); downTrack.Remove(ev.OldPath);
                    if (HasChildren(ev.OldPath)) { RemoveChildren(ev.OldPath); }
                }
            }
            FileRec rec; bool isDir;
            bool exists = Cf.Stat(path, out rec, out isDir);
            if (exists && isDir)
            {
                NoteName(path, true);
                if (renamed || ev.Type == WatcherChangeTypes.Created) RequestRescan(3); // a folder moved in raises no events for its files
                return;
            }
            if (Ignored(path)) return;
            if (exists)
            {
                FileRec prev; bool had;
                lock (gate)
                {
                    had = files.TryGetValue(path, out prev);
                    if (!had && beforeDelete.TryGetValue(path, out prev)) had = true; // saved by "write new file, swap in"
                    beforeDelete.Remove(path);
                    files[path] = rec; statsDirty = true; version++;
                    if (Util.UploadPending(rec)) { if (!upSince.ContainsKey(path)) upSince[path] = DateTime.Now; }
                    else if (had && Util.UploadPending(prev)) { upSince.Remove(path); lastUpDone = DateTime.Now; upDone.Add(new KeyValuePair<DateTime, long>(DateTime.Now, rec.Size)); }
                    if (Util.CloudOnly(rec.Attr)) hot[path] = DateTime.Now; // may be downloading because it was opened
                    else if (had && Util.CloudOnly(prev.Attr)) Landed(path, rec.Size);
                }
                NoteName(path, false);
                if (had && Util.UploadPending(prev) && !Util.UploadPending(rec) && ev.Type != WatcherChangeTypes.Renamed)
                {
                    AddActivity(Kind.Uploaded, path, null, DateTime.Now);
                    return;
                }
                if (renamed && !Ignored(ev.OldPath))
                {
                    lock (gate) { if (nameFixedPaths.Remove(path)) return; } // already listed as a repaired name
                    AddActivity(Kind.Renamed, path, Util.SafeName(ev.OldPath), DateTime.Now);
                    return;
                }
                if (had)
                {
                    bool pc = Util.CloudOnly(prev.Attr), nc = Util.CloudOnly(rec.Attr);
                    if (pc && !nc) AddActivity(Kind.Downloaded, path, null, DateTime.Now);
                    else if (!pc && nc) AddActivity(Kind.FreedUp, path, null, DateTime.Now);
                    // (after an upload iCloud adjusts the file time a little: that is no edit)
                    else if (!nc && rec.Size > 0 && rec.Mtime != prev.Mtime && (Util.UploadPending(rec) || rec.Size != prev.Size || Math.Abs(rec.Mtime - prev.Mtime) > 2 * TimeSpan.TicksPerSecond)) AddActivity(Kind.Modified, path, null, DateTime.Now);
                }
                else
                {
                    AddActivity(Util.CloudOnly(rec.Attr) ? Kind.AddedCloud : Kind.AddedLocal, path, null, DateTime.Now);
                }
            }
            else
            {
                bool had, wasDir;
                lock (gate)
                {
                    FileRec gone;
                    if (files.TryGetValue(path, out gone)) { if (beforeDelete.Count > 500) beforeDelete.Clear(); beforeDelete[path] = gone; }
                    had = files.Remove(path);
                    nameIssues.Remove(path); nameBlocked.Remove(path);
                    upSince.Remove(path); downTrack.Remove(path); hot.Remove(path);
                    wasDir = !had && HasChildren(path);
                    if (wasDir) RemoveChildren(path);
                    if (had || wasDir) { statsDirty = true; version++; }
                }
                if (had && ev.Type != WatcherChangeTypes.Renamed) AddActivity(Kind.Deleted, path, null, DateTime.Now);
                if (wasDir) RequestRescan(3);
            }
        }

        // Counts the rest of a download that finished between two polls (call inside the lock)
        void Landed(string path, long size)
        {
            Track t; long before = downTrack.TryGetValue(path, out t) ? Math.Max(0, t.Last) : 0;
            if (size > before) downSamples.Add(new KeyValuePair<DateTime, long>(DateTime.Now, size - before));
            downTrack.Remove(path); hot.Remove(path);
        }

        bool HasChildren(string dir)
        {
            string p = dir.TrimEnd('\\') + "\\";
            foreach (string k in files.Keys) if (k.StartsWith(p, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
        void RemoveChildren(string dir)
        {
            string p = dir.TrimEnd('\\') + "\\";
            List<string> rm = files.Keys.Where(k => k.StartsWith(p, StringComparison.OrdinalIgnoreCase)).ToList();
            foreach (string k in rm) files.Remove(k);
            statsDirty = true;
        }

        void AddActivity(Kind kind, string path, string detail, DateTime time)
        {
            if (Ignored(path)) return;
            lock (gate)
            {
                if ((kind == Kind.Deleted || kind == Kind.AddedLocal || kind == Kind.AddedCloud || kind == Kind.Renamed) && moving.Any(m => time < m.Value && Util.Under(path, m.Key))) return; // our own moves
                // one line per file and minute: the newest wins
                for (int i = 0; i < Math.Min(activities.Count, 40); i++)
                {
                    Activity a = activities[i];
                    if (string.Equals(a.Path, path, StringComparison.OrdinalIgnoreCase) && Math.Abs((a.Time - time).TotalSeconds) < 60)
                    {
                        if (a.Kind == Kind.Downloaded && kind == Kind.AddedCloud) return; // "downloaded" says more
                        activities.RemoveAt(i); break;
                    }
                }
                int idx = 0;
                while (idx < activities.Count && activities[idx].Time > time) idx++;
                activities.Insert(idx, new Activity { Time = time, Kind = kind, Path = path, Detail = detail });
                if (activities.Count > 300) activities.RemoveRange(300, activities.Count - 300);
                activitiesDirty = true; version++;
            }
        }

        // ── full scan (background thread)
        void Scan()
        {
            try
            {
                Dictionary<string, FileRec> nf = new Dictionary<string, FileRec>(StringComparer.OrdinalIgnoreCase);
                List<SyncError> errs = new List<SyncError>();
                Dictionary<string, bool> broken = new Dictionary<string, bool>(StringComparer.Ordinal);
                List<string> unread = new List<string>();
                if (Directory.Exists(Root))
                {
                    Stack<string> st = new Stack<string>();
                    st.Push(Root);
                    while (st.Count > 0)
                    {
                        string d = st.Pop();
                        try
                        {
                            bool whole = Cf.List(d, delegate (Cf.WFD w)
                            {
                                string full = d + "\\" + w.Name;
                                bool isDir = (w.Attr & 0x10) != 0;
                                if (Names.Broken(w.Name) && !Names.Protected(full, Root)) broken[full] = isDir;
                                if (isDir)
                                {
                                    if (!w.Name.StartsWith(".") && !IsLink(w)) st.Push(full);
                                    return;
                                }
                                if (Ignored(full)) return;
                                nf[full] = Cf.Rec(ref w);
                                if (Util.TooLong(full, nf[full]))
                                {
                                    errs.Add(new SyncError
                                    {
                                        Key = full, Name = w.Name, Path = full, FromScan = true, LastSeen = DateTime.Now, Count = 1, Kind = ErrKind.PathTooLong,
                                        ReasonKey = "err.tooLong", ReasonArg = full.Length.ToString()
                                    });
                                }
                            });
                            if (!whole) unread.Add(d);
                        }
                        catch { unread.Add(d); }
                    }
                }

                Dictionary<string, List<string>> trash = ReadTrash();
                List<string> free = new List<string>(); // the name that was in the way is gone
                lock (gate) free.AddRange(nameBlocked.Where(kv => kv.Value == "name.taken").Select(kv => kv.Key));
                free.RemoveAll(k => { string t = new NameIssue { Path = k }.Fixed; return Exists(t) && !Began(k, t); }); // a folder that is half moved is always tried again

                lock (gate)
                {
                    // Folders that could not be read keep what was known, instead of looking deleted
                    if (unread.Count > 0)
                        foreach (KeyValuePair<string, FileRec> kv in files) if (!nf.ContainsKey(kv.Key) && unread.Any(u => Util.Under(kv.Key, u))) nf[kv.Key] = kv.Value;
                    // What the watcher saw during the scan is newer than what the scan read
                    if (touched.Count > 0)
                    {
                        foreach (string p in touched) { FileRec cur; if (files.TryGetValue(p, out cur)) nf[p] = cur; else nf.Remove(p); }
                        touched.Clear(); DateTime soon = DateTime.Now.AddSeconds(15); if (soon < rescanAt) rescanAt = soon;
                    }
                    if (scanned)
                    {
                        // changes the watcher missed
                        int added = 0;
                        foreach (KeyValuePair<string, FileRec> kv in nf)
                        {
                            if (added > 100) break;
                            FileRec old;
                            if (files.TryGetValue(kv.Key, out old))
                            {
                                if (Util.CloudOnly(old.Attr) && !Util.CloudOnly(kv.Value.Attr)) { PendingAdd(Kind.Downloaded, kv.Key); added++; }
                            }
                            else { PendingAdd(Util.CloudOnly(kv.Value.Attr) ? Kind.AddedCloud : Kind.AddedLocal, kv.Key); added++; }
                        }
                    }
                    bool first = !scanned;
                    foreach (KeyValuePair<string, FileRec> kv in nf)
                    {
                        if (!Util.UploadPending(kv.Value) || upSince.ContainsKey(kv.Key)) continue;
                        DateTime m = first ? Cf.Changed(kv.Key) : DateTime.MinValue; // not the date of the file: it can be older than its stay here
                        upSince[kv.Key] = m > DateTime.MinValue && m < DateTime.Now ? m : DateTime.Now;
                    }
                    files = nf;
                    foreach (string k in nameSeen.Keys.ToList()) if (!broken.ContainsKey(k)) nameSeen.Remove(k);
                    foreach (string k in broken.Keys) if (!nameSeen.ContainsKey(k)) nameSeen[k] = DateTime.Now;
                    nameIssues.Clear(); foreach (KeyValuePair<string, bool> kv in broken) nameIssues[kv.Key] = kv.Value;
                    foreach (string k in nameBlocked.Keys.ToList()) if (!broken.ContainsKey(k) || free.Contains(k)) nameBlocked.Remove(k);
                    foreach (string k in nameFixedPaths.Where(kv => (DateTime.Now - kv.Value).TotalMinutes > 10).Select(kv => kv.Key).ToList()) nameFixedPaths.Remove(k);
                    foreach (string k in upSince.Keys.ToList()) { FileRec u; if (!nf.TryGetValue(k, out u) || !Util.UploadPending(u)) upSince.Remove(k); }
                    beforeDelete.Clear();
                    nameIndex = null; trashIndex = trash;
                    scanErrors = errs;
                    scanned = true;
                    lastScan = DateTime.Now;
                    nextScan = lastScan.AddMinutes(5);
                    statsDirty = true; version++;
                }
                FlushPendingAdds();

                // first run: fill the list with recently changed files
                bool empty; lock (gate) { empty = activities.Count == 0; }
                if (empty)
                {
                    List<KeyValuePair<string, FileRec>> recent;
                    lock (gate)
                    {
                        recent = files.Where(kv => !Util.CloudOnly(kv.Value.Attr) && !Util.UploadPending(kv.Value)).OrderByDescending(kv => kv.Value.Mtime).Take(30).ToList();
                    }
                    foreach (KeyValuePair<string, FileRec> kv in recent)
                        AddActivity(Kind.Synced, kv.Key, null, new DateTime(kv.Value.Mtime, DateTimeKind.Utc).ToLocalTime());
                }
            }
            catch { }
            finally { scanning = false; lock (gate) { version++; } }
        }

        readonly List<KeyValuePair<Kind, string>> pendingAdds = new List<KeyValuePair<Kind, string>>();
        void PendingAdd(Kind k, string p) { pendingAdds.Add(new KeyValuePair<Kind, string>(k, p)); }
        void FlushPendingAdds()
        {
            List<KeyValuePair<Kind, string>> l;
            lock (gate) { l = pendingAdds.ToList(); pendingAdds.Clear(); }
            foreach (KeyValuePair<Kind, string> kv in l) AddActivity(kv.Key, kv.Value, null, DateTime.Now);
        }

        // ── downloads: compare the bytes on disk every second
        int pollFrom;

        // iCloud collects a download in its own folder, as <item id>.bin, and fills the file in one go at the end
        public string StagingDir;
        readonly Dictionary<string, string> itemIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); // path → item id
        Dictionary<string, long> ReadStaging()
        {
            Dictionary<string, long> r = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (StagingDir == null) { string l = FindLogDir(); StagingDir = l == null ? "" : Path.Combine(Util.SafeParent(l), "Apple Inc\\iCloudDriveAppData\\Staging"); }
                if (StagingDir.Length == 0 || !Directory.Exists(StagingDir)) return r;
                foreach (string f in Directory.GetFiles(StagingDir))
                {
                    string n = Util.SafeName(f); if (n.Length < 36) continue;
                    try { r[n.Substring(0, 36)] = new FileInfo(f).Length; } catch { } // asked per file: the folder listing lags behind
                }
            }
            catch { }
            return r;
        }
        string ItemIdOf(string path)
        {
            string id; lock (gate) if (itemIds.TryGetValue(path, out id)) return id;
            id = Cf.ItemId(path); if (id != null) lock (gate) { if (itemIds.Count > 20000) itemIds.Clear(); itemIds[path] = id; }
            return id;
        }

        void PollDownloads()
        {
            DateTime now = DateTime.Now;
            List<string> cand = new List<string>();
            bool any; lock (gate) { RecomputeStats(); any = hot.Count > 0 || pending.Any(p => !p.Upload); }
            Dictionary<string, long> staged = any ? ReadStaging() : new Dictionary<string, long>();
            lock (gate)
            {
                RecomputeStats();
                // iCloud downloads in its own order: active files every second, the others in turns
                HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (KeyValuePair<string, Track> kv in downTrack) if (kv.Value.Speed > 0 && seen.Add(kv.Key)) cand.Add(kv.Key);
                List<PendingItem> dl = pending.Where(p => !p.Upload).ToList();
                if (staged.Count > 0) foreach (KeyValuePair<string, string> kv in itemIds) if (staged.ContainsKey(kv.Value) && files.ContainsKey(kv.Key) && seen.Add(kv.Key)) cand.Add(kv.Key);
                for (int i = 0; i < Math.Min(dl.Count, 150); i++) { string q = dl[(pollFrom + i) % dl.Count].Path; if (seen.Add(q)) cand.Add(q); }
                pollFrom = dl.Count <= 150 ? 0 : (pollFrom + 150) % dl.Count;
                foreach (string k in hot.Where(kv => (now - kv.Value).TotalMinutes > 3).Select(kv => kv.Key).ToList()) hot.Remove(k);
                foreach (string k in hot.Keys) if (seen.Add(k)) cand.Add(k);
                HashSet<string> want = new HashSet<string>(dl.Select(p => p.Path), StringComparer.OrdinalIgnoreCase);
                foreach (string k in downTrack.Keys.ToList()) if (!seen.Contains(k) && !want.Contains(k)) downTrack.Remove(k);
                downSamples.RemoveAll(s => (now - s.Key).TotalSeconds > 6);
            }
            foreach (string p in cand)
            {
                FileRec cur; bool isDir;
                if (!Cf.Stat(p, out cur, out isDir) || isDir) { lock (gate) { downTrack.Remove(p); hot.Remove(p); } continue; }
                bool cloud = Util.CloudOnly(cur.Attr); long od = cloud ? Cf.OnDisk(p) : cur.Size, part;
                if (cloud && staged.Count > 0) { string id = ItemIdOf(p); if (id != null && staged.TryGetValue(id, out part)) od = Math.Max(od, Math.Min(part, cur.Size)); }
                lock (gate)
                {
                    Track t;
                    bool had = downTrack.TryGetValue(p, out t);
                    if (!had) { t = new Track { Last = od, LastChange = now }; if (od > 0 || Util.Pinned(cur.Attr)) downTrack[p] = t; }
                    else if (od > t.Last)
                    {
                        long delta = od - t.Last;
                        double secs = Math.Max(0.5, (now - t.LastChange).TotalSeconds);
                        double inst = delta / secs;
                        // A file that iCloud hands over in one piece has no speed of its own; it only counts for the total
                        t.Speed = cloud && t.Last <= 0 && od >= cur.Size ? 0 : t.Speed <= 0 ? inst : t.Speed * 0.6 + inst * 0.4;
                        t.Last = od; t.LastChange = now;
                        downSamples.Add(new KeyValuePair<DateTime, long>(now, delta));
                        version++;
                    }
                    else if (od < t.Last && cloud && (now - t.LastChange).TotalSeconds < 15) { } // complete, and being moved into place
                    else if (od < t.Last) { t.Last = od; t.LastChange = now; t.Speed = 0; } // freed up or replaced meanwhile
                    else if ((now - t.LastChange).TotalSeconds > 8 && t.Speed > 0) { t.Speed = 0; version++; }

                    if (!Util.CloudOnly(cur.Attr))
                    {
                        // complete
                        downTrack.Remove(p); hot.Remove(p);
                        FileRec old;
                        if (files.TryGetValue(p, out old) && Util.CloudOnly(old.Attr)) { files[p] = cur; if (scanning) touched.Add(p); statsDirty = true; version++; }
                    }
                }
            }
        }

        // ── uploads: a file is done when Windows reports it IN_SYNC
        void PollUploads()
        {
            List<string> cand;
            lock (gate)
            {
                RecomputeStats();
                cand = pending.Where(p => p.Upload).Select(p => p.Path).Take(400).ToList();
                upDone.RemoveAll(s => (DateTime.Now - s.Key).TotalMinutes > 3);
                if (cand.Count == 0) upActiveSince = DateTime.MinValue;
                else if (upActiveSince == DateTime.MinValue) upActiveSince = DateTime.Now;
            }
            List<string> finished = new List<string>();
            foreach (string p in cand)
            {
                FileRec cur; bool isDir;
                if (!Cf.Stat(p, out cur, out isDir) || isDir) continue;
                if (Util.UploadPending(cur)) continue;
                lock (gate)
                {
                    files[p] = cur; if (scanning) touched.Add(p); statsDirty = true; version++;
                    upSince.Remove(p); lastUpDone = DateTime.Now;
                    upDone.Add(new KeyValuePair<DateTime, long>(DateTime.Now, cur.Size));
                }
                finished.Add(p);
            }
            foreach (string p in finished) AddActivity(Kind.Uploaded, p, null, DateTime.Now);
        }

        void RecomputeStats()
        {
            if (!statsDirty) return;
            List<PendingItem> pl = new List<PendingItem>();
            long lb = 0; int lc = 0, cc = 0;
            foreach (KeyValuePair<string, FileRec> kv in files)
            {
                bool co = Util.CloudOnly(kv.Value.Attr);
                if (co)
                {
                    cc++;
                    if (Util.Pinned(kv.Value.Attr)) { pl.Add(new PendingItem { Path = kv.Key, Size = kv.Value.Size }); }
                }
                else
                {
                    lc++; lb += kv.Value.Size;
                    if (Util.UploadPending(kv.Value))
                    {
                        DateTime since;
                        if (!upSince.TryGetValue(kv.Key, out since)) { since = DateTime.Now; upSince[kv.Key] = since; }
                        pl.Add(new PendingItem { Path = kv.Key, Size = kv.Value.Size, Upload = true, Since = since });
                    }
                }
            }
            pl.Sort((a, b) => string.Compare(a.Path, b.Path, StringComparison.CurrentCultureIgnoreCase));
            pending = pl; localBytes = lb; localCount = lc; cloudOnlyCount = cc;
            statsDirty = false;
        }

        // ── ignore / dismiss
        string IgnoreFile { get { return Path.Combine(DataDir, "ignored.txt"); } }
        void LoadIgnored()
        {
            try { if (File.Exists(IgnoreFile)) foreach (string l in File.ReadAllLines(IgnoreFile, Encoding.UTF8)) if (l.Length > 0) ignored.Add(l); }
            catch { }
        }
        void SaveIgnored()
        {
            try { List<string> l; lock (gate) { l = ignored.ToList(); } Util.WriteLines(IgnoreFile, l); } catch { }
        }
        public void Ignore(IEnumerable<string> keys)
        {
            lock (gate) { foreach (string k in keys) if (!string.IsNullOrEmpty(k)) ignored.Add(k); version++; }
            SaveIgnored();
        }
        public void ClearIgnored()
        {
            lock (gate) { ignored.Clear(); version++; }
            SaveIgnored();
        }
        public static string UploadKey(string path) { return "up:" + path; }

        // × hides the warning card only: the problem stays listed, and a new one shows the card again
        string DismissFile { get { return Path.Combine(DataDir, "dismissed.txt"); } }
        public void Dismiss(IEnumerable<string> keys)
        {
            List<string> l;
            lock (gate) { if (dismissed.Count > 5000) dismissed.Clear(); foreach (string k in keys) dismissed.Add(k); version++; l = dismissed.ToList(); }
            try { Util.WriteLines(DismissFile, l); } catch { }
        }

        // one-time migration: version 1.0 stored × as "ignore"
        public void MigrateIgnoredToDismissed()
        {
            lock (gate) { foreach (string k in ignored) if (!k.StartsWith("group:")) dismissed.Add(k); ignored.Clear(); version++; }
            SaveIgnored();
            Dismiss(new string[0]);
        }

        // files iCloud moved to .Trash because "not on the server": (path in trash, original path)
        public List<KeyValuePair<string, string>> TrashedByICloud()
        {
            List<KeyValuePair<string, string>> r = new List<KeyValuePair<string, string>>();
            lock (gate)
            {
                HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                Dictionary<string, List<string>> want = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase); // name → original paths
                foreach (Activity a in activities)
                {
                    if (a.Kind != Kind.RemovedNotOnServer || (DateTime.Now - a.Time).TotalDays > 30 || File.Exists(Native.Lp(a.Path))) continue;
                    List<string> w; string n = Util.SafeName(a.Path);
                    if (!want.TryGetValue(n, out w)) want[n] = w = new List<string>();
                    if (seen.Add(a.Path)) w.Add(a.Path);
                }
                foreach (KeyValuePair<string, List<string>> kv in want)
                {
                    List<string> have; if (trashIndex == null || !trashIndex.TryGetValue(kv.Key, out have)) continue;
                    // Only the name is known. If several files share it, nobody can tell which belongs where: they go to "Recovered files"
                    if (have.Count == 1 && kv.Value.Count == 1) r.Add(new KeyValuePair<string, string>(have[0], kv.Value[0]));
                    else foreach (string t in have) r.Add(new KeyValuePair<string, string>(t, null));
                }
            }
            return r;
        }

        string FindInTrash(string name)
        {
            List<string> l;
            return trashIndex != null && trashIndex.TryGetValue(name, out l) ? l[0] : null;
        }
        // Part of the scan, because the trash can be large
        Dictionary<string, List<string>> ReadTrash()
        {
            Dictionary<string, List<string>> ix = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            try
            {
                string t = Path.Combine(Root, ".Trash");
                if (Directory.Exists(t))
                    foreach (string f in FilesUnder(t))
                    {
                        FileRec r; bool d; List<string> l; string n = Util.SafeName(f);
                        if (!Cf.Stat(f, out r, out d) || Util.CloudOnly(r.Attr)) continue;
                        if (!ix.TryGetValue(n, out l)) ix[n] = l = new List<string>();
                        l.Add(f);
                    }
            }
            catch { }
            return ix;
        }
        bool IsIgnored(SyncError e)
        {
            return ignored.Contains(e.Key) || (e.Group != null && ignored.Contains("group:" + e.Group));
        }

        // a file of the same name elsewhere on this PC
        string FindLocalCopy(string name)
        {
            if (nameIndex == null)
            {
                nameIndex = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (string k in files.Keys) { string n = Util.SafeName(k); if (!nameIndex.ContainsKey(n)) nameIndex[n] = k; }
            }
            string p;
            return nameIndex.TryGetValue(name, out p) ? p : null;
        }

        // ── iCloud log tail
        string FindLogDir()
        {
            try
            {
                string pk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages");
                foreach (string d in Directory.GetDirectories(pk, "AppleInc.iCloud_*"))
                {
                    string l = Path.Combine(d, "LocalCache\\Local\\Logs");
                    if (Directory.Exists(l)) return l;
                }
            }
            catch { }
            return null;
        }

        void TailLog()
        {
            string dir = FindLogDir();
            if (dir == null) return;
            FileInfo newest = new DirectoryInfo(dir).GetFiles("iCloudDrive.*.log").OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault();
            if (newest == null) return;
            long len = newest.Length;
            if (logPath == null)
            {
                List<string> olds = new DirectoryInfo(dir).GetFiles("iCloudDrive.*.log").Where(f => (DateTime.Now - f.LastWriteTime).TotalDays < 30).OrderByDescending(f => f.LastWriteTimeUtc).Select(f => f.FullName).ToList();
                Thread th = new Thread(delegate () { try { ReadOldLogs(olds); } catch { } });
                th.IsBackground = true; th.Priority = ThreadPriority.Lowest; th.Start();
            }
            if (!string.Equals(newest.FullName, logPath, StringComparison.OrdinalIgnoreCase))
            {
                logPath = newest.FullName;
                logOffset = Math.Max(0, len - 4L * 1024 * 1024);
                skipPartial = logOffset > 0;
            }
            if (len < logOffset) { logOffset = 0; skipPartial = false; }
            if (len - logOffset > 16L * 1024 * 1024) { logOffset = len - 4L * 1024 * 1024; skipPartial = true; }
            if (len == logOffset) { if ((DateTime.Now - rateAt).TotalSeconds > 10) { busySince = DateTime.MinValue; lock (gate) if (looping) { looping = false; version++; } } return; }

            byte[] buf;
            using (FileStream fs = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                fs.Seek(logOffset, SeekOrigin.Begin);
                int want = (int)(len - logOffset);
                buf = new byte[want];
                int got = 0;
                while (got < want) { int r = fs.Read(buf, got, want - got); if (r <= 0) break; got += r; }
                if (got < want) Array.Resize(ref buf, got);
            }
            int last = Array.LastIndexOf(buf, (byte)'\n');
            if (last < 0) return;
            string text = Encoding.UTF8.GetString(buf, 0, last + 1);
            logOffset += last + 1;
            string[] lines = text.Split('\n');
            int failuresBefore = applyFailures;
            int start = 0;
            if (skipPartial) { start = 1; skipPartial = false; }
            for (int i = start; i < lines.Length; i++)
            {
                string line = lines[i].TrimEnd('\r');
                if (line.Length > 0) ParseLogLine(line);
            }
            NoteRate(applyFailures - failuresBefore, lines.Length);
        }

        // iCloud sometimes retries items it can never apply without pausing. That uses a CPU core and holds up
        // real uploads, so it is worth telling the user. Threshold: 20 failures a second for a minute
        int applyFailures; DateTime rateAt = DateTime.MinValue, busySince = DateTime.MinValue; bool looping;
        void NoteRate(int failures, int lines)
        {
            DateTime now = DateTime.Now;
            double secs = (now - rateAt).TotalSeconds; bool first = rateAt == DateTime.MinValue;
            rateAt = now;
            if (first || secs > 30) return;
            if (failures / Math.Max(1, secs) < 20) busySince = DateTime.MinValue;
            else if (busySince == DateTime.MinValue) busySince = now;
            bool l = busySince != DateTime.MinValue && (now - busySince).TotalSeconds > 60;
            lock (gate) if (l != looping) { looping = l; version++; }
        }

        // Looks for files iCloud removed from this PC while the app was not running. The logs can be many gigabytes,
        // so logs.tsv remembers how far each one has been read
        internal void ReadOldLogs(List<string> logs)
        {
            string memo = Path.Combine(DataDir, "logs.tsv"); Dictionary<string, long> done = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            try { foreach (string l in File.ReadAllLines(memo, Encoding.UTF8)) { string[] p = l.Split('\t'); long n; if (p.Length == 2 && long.TryParse(p[1], out n) && logs.Contains(p[0])) done[p[0]] = n; } } catch (IOException) { }
            foreach (string log in logs)
            {
                try
                {
                    using (FileStream fs = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20))
                    {
                        long from, end = fs.Length;
                        if (!done.TryGetValue(log, out from) || from > end) from = 0;
                        if (from == end) continue;
                        fs.Seek(from, SeekOrigin.Begin);
                        using (StreamReader sr = new StreamReader(fs, Encoding.UTF8, false, 1 << 16))
                        {
                            string line;
                            while ((line = sr.ReadLine()) != null)
                            {
                                if (stopping) return;
                                if (line.IndexOf("is not on the server. Deleting from disk", StringComparison.Ordinal) >= 0) ParseLogLine(line);
                            }
                        }
                        done[log] = end;
                    }
                    Util.WriteLines(memo, done.Select(kv => kv.Key + "\t" + kv.Value));
                }
                catch (IOException) { } // being rotated by iCloud
            }
        }

        static string Field(string msg, string key)
        {
            int i = msg.IndexOf(key, StringComparison.Ordinal);
            if (i < 0) return null;
            i += key.Length;
            int j = msg.IndexOf(", ", i, StringComparison.Ordinal);
            return j < 0 ? msg.Substring(i) : msg.Substring(i, j - i);
        }
        static string Quoted(string msg)
        {
            int i = msg.IndexOf('\'');
            if (i < 0) return null;
            int j = msg.IndexOf('\'', i + 1);
            return j < 0 ? null : msg.Substring(i + 1, j - i - 1);
        }

        internal void ParseLogLine(string line)
        {
            if (line.IndexOf("::ApplyChangesSchedule\t", StringComparison.Ordinal) >= 0) { applyFailures++; return; } // repeats another line
            Match m = LineRx.Match(line);
            if (!m.Success) return;
            DateTime time;
            string ts = m.Groups[1].Value + " " + m.Groups[2].Value;
            if (!DateTime.TryParseExact(ts, "MMM d yyyy HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out time)) return;
            string level = m.Groups[3].Value, func = m.Groups[4].Value, msg = m.Groups[5].Value;

            if (level == "ERROR")
            {
                string name = null, path = null, reason = null, arg = null, item = null, group = null; bool folder = false;
                ErrKind kind = ErrKind.Other;
                if (func.EndsWith("GetLocalParentPathOfItem"))
                {
                    // parent record is missing/deleted for parentID P (of ITEM:ITEM).
                    Match pm = Regex.Match(msg, @"parentID ([0-9A-Fa-f-]+) \(of ([0-9A-Fa-f-]+)");
                    if (pm.Success) lock (gate) { if (itemParent.Count > 20000) itemParent.Clear(); itemParent[pm.Groups[2].Value] = pm.Groups[1].Value; }
                    return;
                }
                if (func.EndsWith("GetLocalPathOfItem") && msg.StartsWith("Can't find dir"))
                {
                    name = Field(msg, "localname=");
                    item = Field(msg, "item ID=");
                    folder = msg.Contains("type=folder");
                    kind = ErrKind.OrphanParent;
                    if (item != null) lock (gate) { itemParent.TryGetValue(item, out group); }
                    reason = "err.orphan";
                }
                else if (func.Contains("ReconcileLostItems") && msg.Contains("Path not found"))
                {
                    int k = msg.LastIndexOf(". Name ", StringComparison.Ordinal);
                    if (k >= 0) name = msg.Substring(k + 7).Trim();
                    kind = ErrKind.LostItem;
                    reason = "err.lost";
                }
                else if (func.StartsWith("CloudFilesProgressTracker"))
                {
                    path = Quoted(msg);
                    kind = ErrKind.Progress;
                    reason = "err.progress";
                }
                else if (func.Contains("PathRecovery"))
                {
                    return; // repeats another line
                }
                else
                {
                    path = Quoted(msg);
                    if (path == null) return;
                    arg = msg.Length > 120 ? msg.Substring(0, 120) + "…" : msg;
                    reason = "err.other";
                }
                if (path != null)
                {
                    if (Ignored(path)) return;
                    name = Util.SafeName(path);
                }
                if (string.IsNullOrEmpty(name)) return;
                string key = path ?? (item != null ? "item:" + item : "name:" + name);
                lock (gate)
                {
                    SyncError e;
                    if (!logErrors.TryGetValue(key, out e))
                    {
                        e = new SyncError { Key = key, Name = name, Path = path };
                        logErrors[key] = e;
                    }
                    if (time > e.LastSeen) e.LastSeen = time;
                    e.Count++; e.ReasonKey = reason; e.ReasonArg = arg; e.IsFolder = folder; e.Kind = kind;
                    if (group != null) e.Group = group;
                    version++;
                }
            }
            else if (level == "WARN")
            {
                if (func.EndsWith("MoveItemToTrash"))
                {
                    // iCloud has put the item away: its error is over
                    Match tm = Regex.Match(msg, @"item ([0-9A-Fa-f-]{36})");
                    if (tm.Success) lock (gate) { SyncError e; if (logErrors.TryGetValue("item:" + tm.Groups[1].Value, out e) && time >= e.LastSeen) { logErrors.Remove(e.Key); version++; } }
                    return;
                }
                if (msg.Contains("is not on the server. Deleting from disk"))
                {
                    string p = Quoted(msg);
                    if (p != null) AddActivity(Kind.RemovedNotOnServer, p, null, time);
                }
                else if (func.EndsWith("ApplyChangesForRename") && msg.StartsWith("Renamed "))
                {
                    int k = msg.IndexOf(" to ", StringComparison.Ordinal);
                    if (k > 0)
                    {
                        string from = msg.Substring(8, k - 8), to = msg.Substring(k + 4).Trim();
                        if (!string.Equals(from, to, StringComparison.OrdinalIgnoreCase) && !Ignored(to))
                            AddActivity(Kind.Renamed, to, Util.SafeName(from), time);
                    }
                }
            }
        }

        // ── persistence
        string ActivityFile { get { return Path.Combine(DataDir, "activity.tsv"); } }

        void LoadActivities()
        {
            try
            {
                if (!File.Exists(ActivityFile)) return;
                foreach (string l in File.ReadAllLines(ActivityFile, Encoding.UTF8))
                {
                    string[] p = l.Split('\t');
                    if (p.Length < 4) continue;
                    long t; int k;
                    if (!long.TryParse(p[0], out t) || !int.TryParse(p[1], out k)) continue;
                    activities.Add(new Activity { Time = new DateTime(t), Kind = (Kind)k, Path = p[2], Detail = p[3].Length == 0 ? null : p[3] });
                }
                activities.Sort((a, b) => b.Time.CompareTo(a.Time));
            }
            catch { }
        }

        void SaveActivities()
        {
            try
            {
                List<string> lines;
                lock (gate)
                {
                    lines = activities.Take(300).Select(a => a.Time.Ticks + "\t" + (int)a.Kind + "\t" + a.Path + "\t" + (a.Detail ?? "")).ToList();
                    activitiesDirty = false;
                }
                Util.WriteLines(ActivityFile, lines);
            }
            catch { }
        }

        public void ClearActivities()
        {
            lock (gate) { activities.Clear(); activitiesDirty = true; version++; }
            SaveActivities();
        }

        // ── snapshot for UI
        public int Version { get { lock (gate) { return version; } } }

        public Snapshot GetSnapshot()
        {
            lock (gate)
            {
                RecomputeStats();
                DateTime now = DateTime.Now;
                Snapshot s = new Snapshot();
                s.Version = version;
                s.Activities = activities.Take(200).ToList();
                DateTime cutoff = now.AddMinutes(-10);
                List<SyncError> le = logErrors.Values.Where(e => e.LastSeen >= cutoff).OrderByDescending(e => e.LastSeen).ToList();
                // forget old errors
                foreach (string k in logErrors.Where(kv => kv.Value.LastSeen < now.AddHours(-1)).Select(kv => kv.Key).ToList()) logErrors.Remove(k);
                List<SyncError> all = scanErrors.Concat(le).ToList();
                foreach (KeyValuePair<string, string> kv in nameBlocked)
                    all.Add(new SyncError { Key = "name:" + kv.Key, Name = Util.SafeName(kv.Key), Path = kv.Key, FromScan = true, Kind = ErrKind.NameConflict, ReasonKey = kv.Value, LastSeen = now, Count = 1 });
                foreach (SyncError e in all)
                {
                    if (e.Group == null && e.Key.StartsWith("item:")) { string g; if (itemParent.TryGetValue(e.Key.Substring(5), out g)) e.Group = g; }
                    if ((e.Kind == ErrKind.OrphanParent || e.Kind == ErrKind.LostItem) && e.Path == null && e.Name != null)
                    {
                        if (e.LocalCopy == null) e.LocalCopy = FindLocalCopy(e.Name);
                        FileRec lr;
                        e.LocalSynced = e.LocalCopy != null && files.TryGetValue(e.LocalCopy, out lr) && !Util.UploadPending(lr);
                        e.TrashCopy = e.LocalCopy == null ? FindInTrash(e.Name) : null;
                    }
                }
                s.Errors = all.Where(e => !IsIgnored(e)).ToList();
                s.IgnoredCount = all.Count - s.Errors.Count + pending.Count(p => p.Upload && ignored.Contains(UploadKey(p.Path)));

                // pending, active items first
                List<PendingItem> pl = new List<PendingItem>();
                foreach (PendingItem p0 in pending)
                {
                    if (p0.Upload && ignored.Contains(UploadKey(p0.Path))) continue;
                    PendingItem p = new PendingItem { Path = p0.Path, Size = p0.Size, Upload = p0.Upload, Since = p0.Since, Alive = lastUpDone };
                    Track t;
                    if (!p.Upload && downTrack.TryGetValue(p.Path, out t)) { p.Done = Math.Min(t.Last, p.Size); p.Speed = t.Speed; }
                    pl.Add(p);
                }
                HashSet<string> listed = new HashSet<string>(pl.Select(p => p.Path), StringComparer.OrdinalIgnoreCase);
                foreach (KeyValuePair<string, Track> kv in downTrack)
                {
                    // being downloaded because it was opened
                    FileRec r;
                    if (kv.Value.Speed <= 0 || listed.Contains(kv.Key) || !files.TryGetValue(kv.Key, out r)) continue;
                    pl.Add(new PendingItem { Path = kv.Key, Size = r.Size, Done = Math.Min(kv.Value.Last, r.Size), Speed = kv.Value.Speed });
                }
                s.Pending = pl.OrderByDescending(p => p.Speed > 0).ThenBy(p => p.Upload).ToList();

                foreach (PendingItem p in s.Pending)
                {
                    Transfer t = p.Upload ? s.Up : s.Down;
                    t.Count++; t.Bytes += p.Size; if (p.Stale(now)) t.Stale++; t.Remaining += p.Upload ? p.Size : p.Size - Math.Max(0, p.Done);
                }
                long dsum = downSamples.Where(x => (now - x.Key).TotalSeconds <= 5).Sum(x => x.Value);
                s.Down.Speed = dsum / 5.0;
                if (s.Up.Count > 0 && upActiveSince != DateTime.MinValue)
                {
                    long usum = upDone.Sum(x => x.Value);
                    double span = Math.Min(180, (now - upActiveSince).TotalSeconds);
                    // One tiny file says nothing about the large ones that are still waiting
                    if (usum > 0 && span > 5 && usum * 50 >= s.Up.Remaining) s.Up.Speed = usum / span;
                }
                s.ErrorsHidden = s.Errors.Count > 0 && s.Errors.All(e => dismissed.Contains(e.Key));
                List<PendingItem> stale = s.Pending.Where(p => p.Stale(now)).ToList();
                s.StaleHidden = stale.Count > 0 && stale.All(p => dismissed.Contains(UploadKey(p.Path)));
                s.FixStatus = fixStatus; s.AutoFix = autoFix; s.NetDown = netDown; s.NetUp = netUp;
                s.NameIssues = nameIssues.Where(kv => !nameBlocked.ContainsKey(kv.Key)).Select(kv => new NameIssue { Path = kv.Key, IsDir = kv.Value }).OrderBy(x => x.Path).ToList();
                s.Running = running; s.RootExists = Directory.Exists(Root);
                s.Scanning = scanning; s.Scanned = scanned; s.LastScan = lastScan;
                s.LocalBytes = localBytes; s.LocalCount = localCount; s.CloudOnlyCount = cloudOnlyCount; s.Looping = looping && running;
                return s;
            }
        }
    }
}
