// Win32 / Cloud Files API access
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace ICloudSyncStatus
{
    static class Native
    {
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr h);
        [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr dc, uint flags);
        [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int val, int size);
        [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(Point p, uint flags);
        [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr mon, int type, out uint x, out uint y);
        [DllImport("iphlpapi.dll")] static extern int GetBestInterface(uint addr, out uint index);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct SHFILEINFO
        {
            public IntPtr hIcon; public int iIcon; public uint dwAttributes;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
        }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr SHGetFileInfo(string path, uint attr, ref SHFILEINFO psfi, uint cb, uint flags);
        public const uint SHGFI_ICON = 0x100, SHGFI_LARGEICON = 0x0, SHGFI_USEFILEATTRIBUTES = 0x10;
        public const uint FILE_ATTRIBUTE_NORMAL = 0x80, FILE_ATTRIBUTE_DIRECTORY = 0x10;

        public static float ScaleAt(Point p)
        {
            try { uint x, y; if (GetDpiForMonitor(MonitorFromPoint(p, 2), 0, out x, out y) == 0 && x > 0) return x / 96f; } catch { }
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) return g.DpiX / 96f;
        }

        // Interface that carries internet traffic (routing table lookup only, nothing is sent)
        public static int InternetInterface()
        {
            try { uint i; if (GetBestInterface(0x01010101, out i) == 0) return (int)i; } catch { }
            return -1;
        }

        // Paths of 240+ characters need the \\?\ form, whatever the LongPathsEnabled policy says
        // For calls that take two paths: .NET compares their roots, so both must have the same form
        public static string Full(string p) { return p.StartsWith(@"\\") ? p : @"\\?\" + p; }
        public static string Lp(string p)
        {
            if (p == null || p.Length < 240 || p.StartsWith(@"\\")) return p;
            return @"\\?\" + p;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFileW(string p, uint acc, uint share, IntPtr sa, uint disp, uint flags, IntPtr t);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetFileInformationByHandle(SafeFileHandle h, int cls, IntPtr buf, int size);

        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
        [DllImport("kernel32.dll")] static extern IntPtr OpenThread(uint access, bool inherit, uint id);
        [DllImport("kernel32.dll")] static extern bool CancelSynchronousIo(IntPtr thread);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

        // Windows asks iCloud before it moves an item. While iCloud is busy with its own errors it does not answer, and the
        // call hangs for minutes. Gives up earlier; the item then stays where it is. Returns false in that case
        public static bool Limit(int seconds, Action io)
        {
            object lk = new object(); bool over = false, cancelled = false; IntPtr th = OpenThread(1 /* TERMINATE, needed to cancel */, false, GetCurrentThreadId());
            using (new System.Threading.Timer(delegate { lock (lk) if (!over && CancelSynchronousIo(th)) cancelled = true; }, null, seconds * 1000, 1000))
            {
                try { io(); return true; }
                catch (Exception) { lock (lk) if (cancelled) return false; throw; }
                finally { lock (lk) { over = true; if (th != IntPtr.Zero) CloseHandle(th); } }
            }
        }

        // Rename without ever replacing an existing item, and only if nobody has it open.
        // Cloud-only files are not downloaded. Returns a Win32 error code (0 = ok).
        public static int RenameExclusive(string from, string to)
        {
            const uint DELETE = 0x10000, SYNCHRONIZE = 0x100000, READ_ATTR = 0x80;
            using (SafeFileHandle h = CreateFileW(Lp(from), DELETE | SYNCHRONIZE | READ_ATTR, 0, IntPtr.Zero, 3, 0x02000000 | 0x00200000, IntPtr.Zero))
            {
                if (h.IsInvalid) return Marshal.GetLastWin32Error();
                byte[] name = Encoding.Unicode.GetBytes(Lp(to));
                // FILE_RENAME_INFO: BOOLEAN ReplaceIfExists; HANDLE RootDirectory; DWORD FileNameLength; WCHAR FileName[]
                int off = IntPtr.Size == 8 ? 20 : 12, size = off + name.Length + 2;
                IntPtr buf = Marshal.AllocHGlobal(size);
                try
                {
                    for (int i = 0; i < size; i++) Marshal.WriteByte(buf, i, 0);
                    Marshal.WriteInt32(buf, off - 4, name.Length);
                    Marshal.Copy(name, 0, new IntPtr(buf.ToInt64() + off), name.Length);
                    int err = 0; Limit(20, delegate { if (!SetFileInformationByHandle(h, 3, buf, size)) err = Marshal.GetLastWin32Error(); });
                    return err;
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
        }

        public static string ErrorText(int code) { return new Win32Exception(code).Message; }
    }

    // Placeholder states: 1=PLACEHOLDER 8=IN_SYNC (uploaded) 0x10=PARTIAL 0x20=PARTIALLY_ON_DISK
    static class Cf
    {
        public const uint PLACEHOLDER = 1, IN_SYNC = 8, INVALID = 0xFFFFFFFF;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct WFD
        {
            public uint Attr; public uint C1, C2, A1, A2, W1, W2; public uint SizeHigh, SizeLow, Res0, Res1;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] public string Alt;
        }
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr FindFirstFileExW(string p, int level, out WFD d, int op, IntPtr f, int flags);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool FindNextFileW(IntPtr h, out WFD d);
        [DllImport("kernel32.dll")] static extern bool FindClose(IntPtr h);
        [DllImport("cldapi.dll")] static extern uint CfGetPlaceholderStateFromAttributeTag(uint attr, uint tag);
        [DllImport("cldapi.dll")] static extern int CfGetPlaceholderInfo(SafeFileHandle h, int cls, byte[] buf, int len, out int ret);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFileW(string p, uint acc, uint share, IntPtr sa, uint disp, uint flags, IntPtr t);
        [DllImport("ntdll.dll")] static extern sbyte RtlSetProcessPlaceholderCompatibilityMode(sbyte m);

        static bool available = true;

        // Ask Windows not to hide placeholder reparse tags from this process
        public static void Expose() { try { RtlSetProcessPlaceholderCompatibilityMode(2); } catch { available = false; } }

        static uint State(uint attr, uint tag)
        {
            if (!available) return INVALID;
            try { return CfGetPlaceholderStateFromAttributeTag(attr, (attr & 0x400) != 0 ? tag : 0); }
            catch { available = false; return INVALID; }
        }

        public static FileRec Rec(ref WFD d)
        {
            long ft = ((long)d.W2 << 32) | d.W1; long ticks;
            try { ticks = DateTime.FromFileTimeUtc(ft).Ticks; } catch { ticks = 0; } // broken timestamps must not stop a scan
            return new FileRec { Attr = (int)d.Attr, Size = ((long)d.SizeHigh << 32) | d.SizeLow, Mtime = ticks, Cf = State(d.Attr, d.Res0) };
        }

        // Lists one directory. Returns false when the directory could not be read completely.
        public static bool List(string dir, Action<WFD> each)
        {
            WFD d;
            IntPtr h = FindFirstFileExW(Native.Lp(dir.TrimEnd('\\')) + "\\*", 1, out d, 0, IntPtr.Zero, 2);
            if (h == new IntPtr(-1)) return false;
            try
            {
                do
                {
                    if (d.Name == "." || d.Name == "..") continue;
                    each(d);
                } while (FindNextFileW(h, out d));
                return Marshal.GetLastWin32Error() == 18; // ERROR_NO_MORE_FILES
            }
            finally { FindClose(h); }
        }

        public static bool Stat(string path, out FileRec r, out bool isDir)
        {
            WFD d; r = new FileRec(); isDir = false;
            IntPtr h = FindFirstFileExW(Native.Lp(path), 1, out d, 0, IntPtr.Zero, 0);
            if (h == new IntPtr(-1)) return false;
            FindClose(h);
            isDir = (d.Attr & 0x10) != 0;
            r = Rec(ref d);
            return true;
        }

        [DllImport("kernel32.dll")] static extern bool GetFileInformationByHandleEx(SafeFileHandle h, int cls, long[] buf, int size);
        // When the file came to its place or was changed last (a file keeps its old dates when it is moved)
        public static DateTime Changed(string path)
        {
            try
            {
                using (SafeFileHandle h = CreateFileW(Native.Lp(path), 0x80, 7, IntPtr.Zero, 3, 0x02000000 | 0x00200000, IntPtr.Zero))
                {
                    long[] b = new long[5]; // FILE_BASIC_INFO: creation, access, write, change, attributes
                    return h.IsInvalid || !GetFileInformationByHandleEx(h, 0, b, 40) ? DateTime.MinValue : DateTime.FromFileTime(Math.Max(b[0], Math.Max(b[2], b[3])));
                }
            }
            catch { return DateTime.MinValue; }
        }

        [DllImport("cldapi.dll")] static extern int CfDehydratePlaceholder(SafeFileHandle h, long start, long length, int flags, IntPtr ov);
        // Removes the content from this PC. Windows refuses when the file is not in sync, pinned or in use, so nothing can get lost
        public static bool FreeUp(string path)
        {
            try { using (SafeFileHandle h = CreateFileW(Native.Lp(path), 0x40000000, 7, IntPtr.Zero, 3, 0x02000000 | 0x00200000, IntPtr.Zero)) return !h.IsInvalid && CfDehydratePlaceholder(h, 0, -1, 0, IntPtr.Zero) == 0; }
            catch { return false; }
        }

        // The id iCloud gave to a file, null if there is none. It is part of the identity that iCloud stores in the placeholder
        public static string ItemId(string path)
        {
            if (!available) return null;
            try
            {
                using (SafeFileHandle h = CreateFileW(Native.Lp(path), 0x80, 7, IntPtr.Zero, 3, 0x02000000 | 0x00200000, IntPtr.Zero))
                {
                    byte[] b = new byte[1024]; int n;
                    if (h.IsInvalid || CfGetPlaceholderInfo(h, 1 /* STANDARD */, b, b.Length, out n) != 0) return null;
                    System.Text.RegularExpressions.Match m = System.Text.RegularExpressions.Regex.Match(Encoding.ASCII.GetString(b, 60, Math.Max(0, Math.Min(n, b.Length) - 60)), "[0-9A-Fa-f]{8}(-[0-9A-Fa-f]{4}){3}-[0-9A-Fa-f]{12}");
                    return m.Success ? m.Value : null;
                }
            }
            catch { return null; }
        }

        // Bytes that are really on this PC (download progress), -1 if unknown
        public static long OnDisk(string path)
        {
            if (!available) return -1;
            try
            {
                using (SafeFileHandle h = CreateFileW(Native.Lp(path), 0x80, 7, IntPtr.Zero, 3, 0x02000000 | 0x00200000, IntPtr.Zero))
                {
                    if (h.IsInvalid) return -1;
                    byte[] b = new byte[128]; int ret;
                    int hr = CfGetPlaceholderInfo(h, 1 /* STANDARD */, b, b.Length, out ret);
                    if (hr != 0 && hr != unchecked((int)0x800700EA)) return -1;
                    return BitConverter.ToInt64(b, 0);
                }
            }
            catch { return -1; }
        }
    }
}
