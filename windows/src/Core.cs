// Data model, localisation, settings and small helpers
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Web.Script.Serialization;

namespace ICloudSyncStatus
{
    // Values are stored in activity.tsv: only append
    enum Kind { Downloaded, AddedCloud, AddedLocal, Modified, Deleted, Renamed, FreedUp, RemovedNotOnServer, Synced, Uploaded, NameFixed }

    enum ErrKind { Other, OrphanParent, LostItem, Progress, PathTooLong, NameConflict }

    enum State { Ok, Syncing, Error, Stopped, Stale, Hidden, Checking }

    class Activity { public DateTime Time; public Kind Kind; public string Path; public string Detail; }

    class SyncError
    {
        public string Key, Name, Path, ReasonKey, ReasonArg;
        public DateTime LastSeen; public int Count; public bool IsFolder, FromScan;
        public ErrKind Kind; public string Group; public string LocalCopy, TrashCopy; public bool LocalSynced;
        public string Reason { get { return L.T(ReasonKey, ReasonArg); } }
    }

    class PendingItem
    {
        public string Path; public long Size; public bool Upload;
        public long Done = -1; public double Speed; public DateTime Since, Alive; // Done<0: progress unknown. Alive: last time any upload finished
        // Waiting for too long: half an hour, plus the time that a file of this size needs on a slow line (0.5 MB/s)
        public bool Stale(DateTime now) { return Upload && (now - (Alive > Since ? Alive : Since)).TotalSeconds > 1800 + Size / 500000.0; }
    }

    class Transfer
    {
        public int Count, Stale; public long Bytes, Remaining; public double Speed; // B/s, 0 = unknown
        public double EtaSeconds { get { return Speed > 1 ? Remaining / Speed : -1; } }
    }

    class NameIssue { public string Path; public bool IsDir; public string Fixed { get { return Util.Combine(Util.SafeParent(Path), Names.Compose(Util.SafeName(Path))); } } }

    class Snapshot
    {
        public int Version;
        public List<Activity> Activities = new List<Activity>();
        public List<SyncError> Errors = new List<SyncError>();
        public List<PendingItem> Pending = new List<PendingItem>();
        public List<NameIssue> NameIssues = new List<NameIssue>();
        public Transfer Down = new Transfer(), Up = new Transfer();
        public bool Running, RootExists, Scanning, Scanned, Looping;
        public long LocalBytes; public int LocalCount, CloudOnlyCount, IgnoredCount;
        public bool ErrorsHidden, StaleHidden, AutoFix; public string FixStatus;
        public double NetDown, NetUp; // whole PC, B/s
        public DateTime LastScan;

        public State State
        {
            get
            {
                if (!RootExists || !Running) return State.Stopped;
                if (FixStatus != null) return State.Syncing;
                if (!Scanned) return State.Checking;
                if (Errors.Count > 0 && !ErrorsHidden) return State.Error;
                if (Down.Count > 0 || Up.Count - Up.Stale > 0) return State.Syncing;
                if (Up.Stale > 0 && !StaleHidden) return State.Stale;
                if (Errors.Count > 0 || Up.Stale > 0) return State.Hidden; // warning dismissed, problem still there
                return State.Ok;
            }
        }
    }

    struct FileRec { public int Attr; public long Size; public long Mtime; public uint Cf; }

    // ───────────────────────────── Localisation (locales/*.json, embedded) ─────────────────────────────
    static class L
    {
        public static readonly string[] Codes = { "en", "ko", "ja", "zh-Hans", "zh-Hant", "es", "fr", "de", "pt-BR", "it" };
        static Dictionary<string, string> cur = new Dictionary<string, string>(), en = new Dictionary<string, string>();
        public static string Code = "en";
        public static CultureInfo Culture = CultureInfo.InvariantCulture;

        public static Dictionary<string, string> Load(string code)
        {
            Dictionary<string, string> d = new Dictionary<string, string>();
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(code + ".json"))
            {
                if (s == null) return d;
                using (StreamReader r = new StreamReader(s, Encoding.UTF8))
                    foreach (KeyValuePair<string, object> kv in (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(r.ReadToEnd()))
                        d[kv.Key] = (string)kv.Value;
            }
            return d;
        }

        public static string FromSystem(CultureInfo c)
        {
            string n = c.Name;
            if (n.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
                return n.IndexOf("Hant", StringComparison.OrdinalIgnoreCase) >= 0 || n.EndsWith("TW") || n.EndsWith("HK") || n.EndsWith("MO") ? "zh-Hant" : "zh-Hans";
            foreach (string k in Codes) if (k.Split('-')[0] == c.TwoLetterISOLanguageName) return k;
            return "en";
        }

        public static void Use(string code)
        {
            if (string.IsNullOrEmpty(code) || !Codes.Contains(code)) code = FromSystem(CultureInfo.CurrentUICulture);
            if (en.Count == 0) en = Load("en");
            cur = code == "en" ? en : Load(code);
            Code = code;
            string cn = code == "zh-Hans" ? "zh-CN" : code == "zh-Hant" ? "zh-TW" : code == "en" ? "en-US" : code == "pt-BR" ? code : code + "-" + (code == "ko" ? "KR" : code == "ja" ? "JP" : code.ToUpperInvariant());
            try
            {
                CultureInfo sys = CultureInfo.CurrentCulture;
                Culture = FromSystem(sys) == code ? sys : new CultureInfo(cn); // keep regional formats when they match
            }
            catch { Culture = CultureInfo.InvariantCulture; }
        }

        static string Raw(string key)
        {
            string v;
            if (cur.TryGetValue(key, out v) || en.TryGetValue(key, out v)) return v;
            return key;
        }
        public static string T(string key, params object[] a)
        {
            string v = Raw(key);
            if (a == null || a.Length == 0) return v;
            try { return string.Format(Culture, v, a); } catch (FormatException) { return v; }
        }
        // Count-dependent text: "<key>.one" is used for 1 when the language has it. {0} is the count.
        public static string N(string key, int n, params object[] more)
        {
            object[] a = new object[more.Length + 1];
            a[0] = n.ToString("N0", Culture); Array.Copy(more, 0, a, 1, more.Length);
            if (n == 1 && (cur.ContainsKey(key + ".one") || (!cur.ContainsKey(key) && en.ContainsKey(key + ".one")))) key += ".one";
            return T(key, a);
        }

        public static string FontName
        {
            get
            {
                switch (Code)
                {
                    case "ko": return "Malgun Gothic";
                    case "ja": return "Yu Gothic UI";
                    case "zh-Hans": return "Microsoft YaHei UI";
                    case "zh-Hant": return "Microsoft JhengHei UI";
                    default: return "Segoe UI";
                }
            }
        }
    }

    class Settings
    {
        readonly string path;
        readonly Dictionary<string, string> v = new Dictionary<string, string>();
        public Settings(string dir)
        {
            path = Path.Combine(dir, "settings.ini");
            try
            {
                if (File.Exists(path))
                    foreach (string l in File.ReadAllLines(path))
                    {
                        int i = l.IndexOf('=');
                        if (i > 0) v[l.Substring(0, i)] = l.Substring(i + 1);
                    }
            }
            catch { }
        }
        public string Get(string k) { lock (v) { string r; return v.TryGetValue(k, out r) ? r : null; } }
        public void Set(string k, string val)
        {
            lock (v) { v[k] = val; Util.WriteLines(path, v.Select(kv => kv.Key + "=" + kv.Value)); }
        }
    }

    static class Util
    {
        public const int PINNED = 0x80000, UNPINNED = 0x100000, RECALL = 0x400000, OFFLINE = 0x1000;
        public static bool CloudOnly(int a) { return (a & (RECALL | OFFLINE)) != 0; }
        // Pinned and unpinned at once means "excluded": iCloud has given up on the item, and nothing is on its way
        public static bool Pinned(int a) { return (a & (PINNED | UNPINNED)) == PINNED; }
        // Has content on this PC that iCloud has not confirmed yet
        public static bool UploadPending(FileRec r)
        {
            if (CloudOnly(r.Attr) || (r.Attr & 0x10) != 0) return false;
            return NotInSync(r);
        }
        // A path over the Windows limit is only a problem while iCloud has not synced the file
        public static bool TooLong(string path, FileRec r) { return path.Length >= 260 && (r.Cf == Cf.INVALID || NotInSync(r)); }
        public static bool NotInSync(FileRec r) { return r.Cf != Cf.INVALID && ((r.Cf & Cf.PLACEHOLDER) == 0 || (r.Cf & Cf.IN_SYNC) == 0); }

        public static string FormatSpeed(double bps) { return bps <= 0 ? "" : FormatSize((long)bps) + "/s"; }

        public static string FormatEta(double s)
        {
            if (s < 0) return "";
            if (s < 60) return L.T("eta.sec", Math.Max(1, (int)s));
            if (s < 3600) return L.T("eta.min", (int)Math.Ceiling(s / 60));
            if (s < 86400) return L.T("eta.hour", (int)(s / 3600), (int)(s % 3600 / 60));
            return L.T("eta.day");
        }

        public static string FormatSize(long b)
        {
            if (b >= 1L << 40) return (b / (double)(1L << 40)).ToString("0.0", L.Culture) + " TB";
            if (b >= 1L << 30) return (b / (double)(1L << 30)).ToString("0.0", L.Culture) + " GB";
            if (b >= 1L << 20) return (b / (double)(1L << 20)).ToString("0.0", L.Culture) + " MB";
            if (b >= 1L << 10) return (b / 1024.0).ToString("0", L.Culture) + " KB";
            return b + " B";
        }

        public static string RelTime(DateTime t) { return RelTime(t, DateTime.Now); }
        public static string RelTime(DateTime t, DateTime now)
        {
            TimeSpan d = now - t;
            if (d.TotalSeconds < 60) return L.T("time.now");
            if (d.TotalMinutes < 60) return L.T("time.min", (int)d.TotalMinutes);
            if (d.TotalHours < 24 && t.Date == now.Date) return L.T("time.hour", (int)d.TotalHours);
            if (t.Date == now.Date.AddDays(-1)) return L.T("time.yesterday", t.ToString("t", L.Culture));
            if (t.Year == now.Year) return t.ToString("m", L.Culture);
            return t.ToString("d", L.Culture);
        }

        public static string KindLabel(Kind k) { return L.T("kind." + char.ToLowerInvariant(k.ToString()[0]) + k.ToString().Substring(1)); }

        // Plain string handling: System.IO.Path throws on some names that exist on disk
        public static string SafeName(string path)
        {
            string p = path.TrimEnd('\\');
            int i = p.LastIndexOf('\\');
            return i >= 0 ? p.Substring(i + 1) : p;
        }
        public static string SafeParent(string path)
        {
            int i = path.TrimEnd('\\').LastIndexOf('\\');
            return i > 0 ? path.Substring(0, i) : path;
        }
        public static string Ext(string path)
        {
            string n = SafeName(path); int i = n.LastIndexOf('.');
            return i > 0 ? n.Substring(i) : "";
        }
        public static string Combine(string dir, string name) { return dir.TrimEnd('\\') + "\\" + name; }
        public static bool Same(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
        // True when path is dir itself or inside it ("C:\a" does not contain "C:\ab")
        public static bool Under(string path, string dir)
        {
            dir = dir.TrimEnd('\\');
            return path.StartsWith(dir, StringComparison.OrdinalIgnoreCase) && (path.Length == dir.Length || path[dir.Length] == '\\');
        }

        // Write to a temporary file first, so a crash never leaves a half-written file
        public static bool WriteLines(string path, IEnumerable<string> lines)
        {
            try
            {
                string tmp = path + ".new";
                // Written through to the disk before the rename: after a power failure the file is either old or new, never empty
                using (FileStream f = new FileStream(tmp, FileMode.Create, FileAccess.Write))
                {
                    byte[] b = new UTF8Encoding(false).GetBytes(string.Concat(lines.Select(l => l + "\r\n")));
                    f.Write(b, 0, b.Length); f.Flush(true);
                }
                if (File.Exists(path)) File.Replace(tmp, path, null); else File.Move(tmp, path);
                return true;
            }
            catch { return false; }
        }
    }
}
