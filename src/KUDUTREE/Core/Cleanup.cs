// Safe to clean: the spots that hold leftovers (temporary files, caches, the Recycle Bin, Windows' own leftovers),
// measuring them, and cleaning only what's inside them.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace Kudutree.Core
{
    /// <summary>What happens to a kind of file when it's cleaned.</summary>
    public enum CleanWay
    {
        /// <summary>Your own files: moved to the Recycle Bin.</summary>
        RecycleBin,

        /// <summary>Windows-wide leftovers: deleted permanently (after asking), with administrator rights.</summary>
        Permanently,

        /// <summary>Too tangled to delete file by file: only measured, and Windows' own cleanup is offered.</summary>
        WindowsCleanup
    }

    /// <summary>One kind of file that's safe to clean, and the exact folders it lives in.</summary>
    public sealed class CleanSpot
    {
        /// <summary>Its short name, used in settings and tests.</summary>
        public string Id { get; set; }
        /// <summary>Its name as shown.</summary>
        public string Name { get; set; }
        /// <summary>What it is and why it's safe to clean.</summary>
        public string About { get; set; }
        /// <summary>How it's cleaned: to the Recycle Bin, or for good (Windows-wide leftovers).</summary>
        public CleanWay Way { get; set; }
        /// <summary>The folders whose contents are cleaned (never the folders themselves).</summary>
        public List<string> Folders { get; set; } = new List<string>();
        /// <summary>Single files cleaned as they are (like a memory dump).</summary>
        public List<string> SingleFiles { get; set; } = new List<string>();
        /// <summary>Only items with nothing changed for this long (temporary files a program may still be using are left).</summary>
        public TimeSpan MinAge { get; set; }
        /// <summary>Only files whose names match this, like "thumbcache_*.db" (null: everything).</summary>
        public string Pattern { get; set; }
        /// <summary>Only files of these kinds (".exe", ".iso"...), not folders (null: everything).</summary>
        public HashSet<string> Extensions { get; set; }
        /// <summary>
        /// Only files that are exact copies of another file in the same folder (the same contents); in each set of
        /// copies the one kept is the first (a name not like a copy's, then the oldest).
        /// </summary>
        public bool CopiesOnly { get; set; }
        /// <summary>Ticked to start with (your Downloads folder's kinds aren't: those are files you chose to keep).</summary>
        public bool StartsTicked { get; set; } = true;
        /// <summary>
        /// True when cleaning it needs administrator rights (everything not sent to the Recycle Bin).
        /// </summary>
        public bool NeedsAdmin => Way != CleanWay.RecycleBin;
    }

    /// <summary>A file or folder that will be cleaned as one: a top-level item in one of a spot's folders.</summary>
    public sealed class CleanItem
    {
        /// <summary>Where it is.</summary>
        public string Path { get; set; }
        /// <summary>True for a folder.</summary>
        public bool IsDir { get; set; }
        /// <summary>How many bytes it holds.</summary>
        public long Bytes { get; set; }
        /// <summary>How many files it holds.</summary>
        public int Files { get; set; }
        /// <summary>When the newest thing in it last changed.</summary>
        public DateTime Newest { get; set; }
        /// <summary>For a copy: the file it's a copy of (which stays).</summary>
        public string CopyOf { get; set; }
    }

    /// <summary>What a spot holds now.</summary>
    public sealed class Measured
    {
        /// <summary>The spot measured.</summary>
        public CleanSpot Spot { get; set; }
        /// <summary>The items found in it.</summary>
        public List<CleanItem> Items { get; set; } = new List<CleanItem>();
        /// <summary>How many bytes they hold.</summary>
        public long Bytes => Items.Sum(i => i.Bytes);
        /// <summary>How many files they hold.</summary>
        public int Files => Items.Sum(i => i.Files);
        /// <summary>Items left because they changed too recently.</summary>
        public int TooNew { get; set; }
    }

    /// <summary>What cleaning did.</summary>
    public sealed class CleanResult
    {
        /// <summary>How many bytes were freed.</summary>
        public long Freed { get; set; }
        /// <summary>How many files were cleaned.</summary>
        public int FilesCleaned { get; set; }
        /// <summary>Items that couldn't be cleaned (usually because a program has them open).</summary>
        public List<string> Skipped { get; } = new List<string>();
    }

    /// <summary>The folders this PC uses (passed in, so the tests can use made-up ones).</summary>
    public sealed class Places
    {
        /// <summary>The temporary files folder.</summary>
        public string Temp { get; set; }
        /// <summary>The person's local app data folder.</summary>
        public string LocalAppData { get; set; }
        /// <summary>The Windows folder.</summary>
        public string Windows { get; set; }
        /// <summary>The folder shared by every user's programs (ProgramData).</summary>
        public string ProgramData { get; set; }
        /// <summary>The drive Windows is on.</summary>
        public string SystemDrive { get; set; }
        /// <summary>The person's Downloads folder.</summary>
        public string Downloads { get; set; }

        /// <summary>This PC's real folders.</summary>
        public static Places ThisPc()
        {
            var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            return new Places
            {
                Temp = Path.GetTempPath(),
                LocalAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Windows = windows,
                ProgramData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                SystemDrive = string.IsNullOrEmpty(windows) ? string.Empty : Path.GetPathRoot(windows),
                Downloads = DownloadsFolder()
            };
        }

        /// <summary>Where Windows keeps this person's downloads (it can be moved), else the usual place.</summary>
        private static string DownloadsFolder()
        {
            if (Paths.IsWindows)
            {
                try
                {
                    var id = new Guid("374DE290-123F-4565-9164-39C4925E467B");
                    if (SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out var ptr) == 0)
                        try { return System.Runtime.InteropServices.Marshal.PtrToStringUni(ptr); }
                        finally { System.Runtime.InteropServices.Marshal.FreeCoTaskMem(ptr); }
                }
                catch (Exception ex) when (ex is DllNotFoundException || ex is EntryPointNotFoundException) { }
            }
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return string.IsNullOrEmpty(home) ? null : Path.Combine(home, "Downloads");
        }

        /// <summary>Windows' list of its own folders.</summary>
        [System.Runtime.InteropServices.DllImport("shell32.dll")]
        private static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);
    }

    /// <summary>
    /// "Safe to clean": kinds of files that can go without harm, in exact, known folders only. Nothing outside those
    /// folders is ever touched, the folders themselves are kept, and links inside them are never followed.
    /// </summary>
    public static class Cleanup
    {
        /// <summary>The kinds of file programs are installed from.</summary>
        public static readonly string[] SetupKinds = { ".exe", ".msi", ".msix", ".msixbundle", ".appx", ".appxbundle", ".iso", ".img" };

        /// <summary>The cache folders browsers keep inside each profile.</summary>
        private static readonly string[] CacheFolders = { "Cache", "Code Cache", "GPUCache" };

        /// <summary>Every spot, for these places.</summary>
        public static List<CleanSpot> Spots(Places p)
        {
            var spots = new List<CleanSpot>();
            string In(params string[] parts) => Path.Combine(parts);

            // ---- your own files (to the Recycle Bin)
            spots.Add(new CleanSpot
            {
                Id = "temp", Name = "Your temporary files", Way = CleanWay.RecycleBin, MinAge = TimeSpan.FromDays(1),
                About = "Files programs make while they work and usually forget to remove. Only ones untouched for a day are cleaned, so nothing a program is using now goes.",
                Folders = { p.Temp }
            });
            spots.Add(Browser("edge", "Microsoft Edge", ChromiumProfiles(In(p.LocalAppData, "Microsoft", "Edge", "User Data"))));
            spots.Add(Browser("chrome", "Google Chrome", ChromiumProfiles(In(p.LocalAppData, "Google", "Chrome", "User Data"))));
            spots.Add(Browser("brave", "Brave", ChromiumProfiles(In(p.LocalAppData, "BraveSoftware", "Brave-Browser", "User Data"))));
            spots.Add(Browser("firefox", "Firefox", Subfolders(In(p.LocalAppData, "Mozilla", "Firefox", "Profiles")).Select(f => In(f, "cache2")).ToList()));
            spots.Add(Browser("kudubrowse", "KUDUBROWSE",
                Subfolders(In(p.LocalAppData, "KUDUBROWSE", "Profiles")).SelectMany(f => ChromiumProfiles(In(f, "EBWebView"))).ToList()));
            spots.Add(new CleanSpot
            {
                Id = "thumbnails", Name = "Picture previews", Way = CleanWay.RecycleBin, Pattern = "thumbcache_*.db",
                About = "Small previews File Explorer keeps of your pictures and videos. They're made again when folders are opened. Some may be in use and stay.",
                Folders = { In(p.LocalAppData, "Microsoft", "Windows", "Explorer") }
            });
            spots.Add(new CleanSpot
            {
                Id = "reports", Name = "Your error reports and crash files", Way = CleanWay.RecycleBin,
                About = "Reports kept after programs stopped working, and their crash files. Windows has already sent what it needed.",
                Folders = { In(p.LocalAppData, "Microsoft", "Windows", "WER", "ReportArchive"), In(p.LocalAppData, "Microsoft", "Windows", "WER", "ReportQueue"), In(p.LocalAppData, "CrashDumps") }
            });

            // ---- your Downloads folder (to the Recycle Bin, not ticked to start with)
            spots.Add(new CleanSpot
            {
                Id = "installers", Name = "Old setup files", Way = CleanWay.RecycleBin, MinAge = TimeSpan.FromDays(30), StartsTicked = false,
                About = "Programs' setup files and disc images (.exe, .msi, .iso...) downloaded more than a month ago. Once a program is installed its setup file is rarely needed again; check them first with \"Show the files\".",
                Folders = { p.Downloads }, Extensions = new HashSet<string>(SetupKinds, StringComparer.OrdinalIgnoreCase)
            });
            spots.Add(new CleanSpot
            {
                Id = "downloadcopies", Name = "Files downloaded more than once", Way = CleanWay.RecycleBin, StartsTicked = false, CopiesOnly = true,
                About = "Files in Downloads whose contents are exactly the same as another one there, like \"report (1).pdf\" next to \"report.pdf\". The first one of each is kept.",
                Folders = { p.Downloads }
            });

            // ---- Windows-wide leftovers (permanently, administrator rights)
            spots.Add(new CleanSpot
            {
                Id = "updates", Name = "Downloaded Windows updates", Way = CleanWay.Permanently,
                About = "Update files Windows downloaded and has already installed. Windows downloads them again if it ever needs them.",
                Folders = { In(p.Windows, "SoftwareDistribution", "Download") }
            });
            spots.Add(new CleanSpot
            {
                Id = "wintemp", Name = "Windows' temporary files", Way = CleanWay.Permanently, MinAge = TimeSpan.FromDays(1),
                About = "Windows' own temporary files. Only ones untouched for a day are cleaned.",
                Folders = { In(p.Windows, "Temp") }
            });
            spots.Add(new CleanSpot
            {
                Id = "dumps", Name = "Crash dumps and error reports for everyone", Way = CleanWay.Permanently,
                About = "Copies of memory Windows saved when the PC or a program crashed, and error reports for all accounts. Only useful to someone fixing that crash.",
                Folders = { In(p.Windows, "Minidump"), In(p.Windows, "LiveKernelReports"), In(p.ProgramData, "Microsoft", "Windows", "WER", "ReportArchive"), In(p.ProgramData, "Microsoft", "Windows", "WER", "ReportQueue") },
                SingleFiles = { In(p.Windows, "MEMORY.DMP") }
            });
            spots.Add(new CleanSpot
            {
                Id = "delivery", Name = "Update sharing files", Way = CleanWay.Permanently,
                About = "Pieces of updates Windows keeps to share with other PCs. They're fetched again if needed.",
                Folders = { In(p.Windows, "ServiceProfiles", "NetworkService", "AppData", "Local", "Microsoft", "Windows", "DeliveryOptimization", "Cache") }
            });

            // ---- only Windows' own cleanup can remove these
            spots.Add(new CleanSpot
            {
                Id = "windowsold", Name = "Your previous Windows (Windows.old)", Way = CleanWay.WindowsCleanup,
                About = "Kept after a big Windows update, to go back to the earlier version. Windows' cleanup removes it safely (it's usually removed by itself after 10 days).",
                Folders = { In(p.SystemDrive ?? string.Empty, "Windows.old") }
            });
            spots.Add(new CleanSpot
            {
                Id = "components", Name = "Old system parts from updates", Way = CleanWay.WindowsCleanup,
                About = "Earlier copies of Windows' own parts that updates replaced. They're shared with the running Windows, so only Windows' cleanup can tell which can go.",
            });
            return spots;
        }

        /// <summary>A browser's caches as a spot.</summary>
        private static CleanSpot Browser(string id, string name, List<string> folders) => new CleanSpot
        {
            Id = id, Name = name + " cache", Way = CleanWay.RecycleBin, Folders = folders,
            About = "Copies of web pages and pictures " + name + " keeps to load sites faster. They're fetched again when needed; your passwords, history and logins aren't touched. While " + name + " is open some of it stays."
        };

        /// <summary>The cache folders of every profile in a Chromium browser's data folder ("Default", "Profile 1"...).</summary>
        private static List<string> ChromiumProfiles(string userData) =>
            Subfolders(userData).SelectMany(profile => CacheFolders.Select(c => Path.Combine(profile, c))).ToList();

        /// <summary>The folders directly inside a folder (none when it can't be listed).</summary>
        private static IEnumerable<string> Subfolders(string folder)
        {
            try
            {
                return Directory.Exists(folder)
                    ? new DirectoryInfo(folder).EnumerateDirectories().Where(d => (d.Attributes & FileAttributes.ReparsePoint) == 0).Select(d => d.FullName).ToList()
                    : new List<string>();
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return new List<string>();
            }
        }

        // ================================================================ measuring

        /// <summary>Lists what a spot holds now, as items to clean (the top-level files and folders in its folders).</summary>
        public static Measured Measure(CleanSpot spot, DateTime now, CancellationToken cancel = default)
        {
            var m = new Measured { Spot = spot };
            var match = spot.Pattern == null ? null : new Regex("^" + Regex.Escape(spot.Pattern).Replace("\\*", ".*").Replace("\\?", ".") + "$", RegexOptions.IgnoreCase);
            foreach (var folder in spot.Folders.Where(f => !string.IsNullOrEmpty(f)))
            {
                cancel.ThrowIfCancellationRequested();
                DirectoryInfo dir;
                try
                {
                    dir = new DirectoryInfo(folder);
                    if (!dir.Exists || (dir.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException) { continue; }
                IEnumerable<FileSystemInfo> entries;
                try { entries = dir.EnumerateFileSystemInfos().ToList(); }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { continue; }
                foreach (var e in entries)
                {
                    cancel.ThrowIfCancellationRequested();
                    // Links (junctions, symbolic links) are never followed or removed.
                    if ((e.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    if (match != null && (e is DirectoryInfo || !match.IsMatch(e.Name))) continue;
                    if ((spot.Extensions != null || spot.CopiesOnly) && !(e is FileInfo)) continue;
                    if (spot.Extensions != null && !spot.Extensions.Contains(Path.GetExtension(e.Name))) continue;
                    var item = Describe(e, cancel);
                    if (item == null) continue;
                    if (spot.MinAge > TimeSpan.Zero && now - item.Newest < spot.MinAge)
                    {
                        m.TooNew++;
                        continue;
                    }
                    m.Items.Add(item);
                }
            }
            if (spot.CopiesOnly) m.Items = Copies(m.Items, cancel);
            foreach (var file in spot.SingleFiles.Where(f => !string.IsNullOrEmpty(f)))
            {
                try
                {
                    var f = new FileInfo(file);
                    if (f.Exists && (f.Attributes & FileAttributes.ReparsePoint) == 0)
                        m.Items.Add(new CleanItem { Path = f.FullName, Bytes = f.Length, Files = 1, Newest = f.LastWriteTime });
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
            }
            return m;
        }

        /// <summary>Measures one item (skipping links, and folders holding links), or null when it's left.</summary>
        private static CleanItem Describe(FileSystemInfo e, CancellationToken cancel)
        {
            try
            {
                if (e is FileInfo f) return new CleanItem { Path = f.FullName, Bytes = f.Length, Files = 1, Newest = Latest(f) };
                var item = new CleanItem { Path = e.FullName, IsDir = true, Newest = Latest(e) };
                var stack = new Stack<DirectoryInfo>();
                stack.Push((DirectoryInfo)e);
                while (stack.Count > 0)
                {
                    cancel.ThrowIfCancellationRequested();
                    var d = stack.Pop();
                    foreach (var child in d.EnumerateFileSystemInfos())
                    {
                        // A folder holding a link is left whole: removing it could reach through the link.
                        if ((child.Attributes & FileAttributes.ReparsePoint) != 0) return null;
                        var t = Latest(child);
                        if (t > item.Newest) item.Newest = t;
                        if (child is DirectoryInfo sub) stack.Push(sub);
                        else if (child is FileInfo cf)
                        {
                            item.Bytes += cf.Length;
                            item.Files++;
                        }
                    }
                }
                return item;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return null;
            }
        }

        /// <summary>Names that look like a copy's: "(1)", "copy", "- Copy", "-1".</summary>
        private static readonly Regex CopyName = new Regex(@"(\(\d+\)|\bcopy\b|\bkopie\b|-\d+$|~\d+$)", RegexOptions.IgnoreCase);

        /// <summary>
        /// The files that are exact copies of another one in the list: only files of the same size are read, then compared
        /// by their whole contents (SHA-256). In each set the first one stays (a name not like a copy's, then the oldest,
        /// then the shortest name); the others are given back, with the file they're a copy of.
        /// </summary>
        public static List<CleanItem> Copies(IEnumerable<CleanItem> files, CancellationToken cancel = default)
        {
            var copies = new List<CleanItem>();
            foreach (var sameSize in files.Where(f => !f.IsDir && f.Bytes > 0).GroupBy(f => f.Bytes).Where(g => g.Count() > 1))
            {
                var byContents = new Dictionary<string, List<CleanItem>>(StringComparer.Ordinal);
                foreach (var f in sameSize)
                {
                    cancel.ThrowIfCancellationRequested();
                    string hash;
                    try { hash = Hash(f.Path, cancel); }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { continue; } // in use or unreadable: left
                    if (!byContents.TryGetValue(hash, out var list)) byContents[hash] = list = new List<CleanItem>();
                    list.Add(f);
                }
                foreach (var set in byContents.Values.Where(l => l.Count > 1))
                {
                    var keep = set.OrderBy(f => CopyName.IsMatch(Path.GetFileNameWithoutExtension(f.Path)) ? 1 : 0)
                                  .ThenBy(f => f.Newest)
                                  .ThenBy(f => Path.GetFileName(f.Path).Length)
                                  .ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
                                  .First();
                    foreach (var f in set.Where(f => f != keep))
                    {
                        f.CopyOf = keep.Path;
                        copies.Add(f);
                    }
                }
            }
            return copies.OrderBy(c => c.Path, StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>A file's SHA-256, as hex.</summary>
        private static string Hash(string path, CancellationToken cancel)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
            using (var fs = new FileStream(Paths.Long(path), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20))
            {
                var buffer = new byte[1 << 20];
                int n;
                while ((n = fs.Read(buffer, 0, buffer.Length)) > 0)
                {
                    cancel.ThrowIfCancellationRequested();
                    sha.TransformBlock(buffer, 0, n, null, 0);
                }
                sha.TransformFinalBlock(buffer, 0, 0);
                return BitConverter.ToString(sha.Hash).Replace("-", string.Empty);
            }
        }

        /// <summary>When an item last changed (written or made, whichever is later).</summary>
        private static DateTime Latest(FileSystemInfo i) => i.LastWriteTime > i.CreationTime ? i.LastWriteTime : i.CreationTime;

        // ================================================================ cleaning

        /// <summary>True when the path is strictly inside one of the spot's folders, or is one of its single files.</summary>
        public static bool Belongs(CleanSpot spot, string path)
        {
            string Full(string p) => Path.GetFullPath(p).TrimEnd('\\', '/');
            var full = Full(path);
            if (spot.SingleFiles.Any(f => !string.IsNullOrEmpty(f) && string.Equals(Full(f), full, StringComparison.OrdinalIgnoreCase))) return true;
            return spot.Folders.Any(f => !string.IsNullOrEmpty(f) && full.StartsWith(Full(f) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Cleans the measured items. <paramref name="recycle"/> moves a batch of paths to the Recycle Bin and says whether
        /// all of it worked; a batch that fails is tried one by one, so one file in use only keeps itself. Windows-wide
        /// spots are deleted permanently. <paramref name="progress"/> gets the bytes done.
        /// </summary>
        public static CleanResult Clean(IEnumerable<Measured> measured, Func<IList<string>, bool> recycle, Action<long> progress, CancellationToken cancel)
        {
            var result = new CleanResult();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // a file listed by two spots is cleaned once
            foreach (var m in measured)
            {
                if (m.Spot.Way == CleanWay.WindowsCleanup) continue;
                // A copy goes only while the file it's a copy of is still there.
                var items = m.Items.Where(i => Belongs(m.Spot, i.Path) && seen.Add(i.Path) && (i.CopyOf == null || File.Exists(i.CopyOf))).ToList();
                if (m.Spot.Way == CleanWay.RecycleBin)
                {
                    foreach (var batch in Batches(items, 200))
                    {
                        cancel.ThrowIfCancellationRequested();
                        if (recycle(batch.Select(i => i.Path).ToList()))
                        {
                            foreach (var i in batch) Done(result, i, progress);
                            continue;
                        }
                        foreach (var i in batch)
                        {
                            cancel.ThrowIfCancellationRequested();
                            if (!Exists(i)) Done(result, i, progress); // the batch got it before stopping
                            else if (recycle(new[] { i.Path }) && !Exists(i)) Done(result, i, progress);
                            else result.Skipped.Add(i.Path);
                        }
                    }
                }
                else
                {
                    foreach (var i in items)
                    {
                        cancel.ThrowIfCancellationRequested();
                        if (DeletePermanently(i)) Done(result, i, progress);
                        else result.Skipped.Add(i.Path);
                    }
                }
            }
            return result;
        }

        /// <summary>Counts an item as cleaned.</summary>
        private static void Done(CleanResult r, CleanItem i, Action<long> progress)
        {
            r.Freed += i.Bytes;
            r.FilesCleaned += i.Files;
            progress?.Invoke(r.Freed);
        }

        /// <summary>True when the item is still there.</summary>
        private static bool Exists(CleanItem i) => i.IsDir ? Directory.Exists(i.Path) : File.Exists(i.Path);

        /// <summary>Items in batches of this size.</summary>
        private static IEnumerable<List<CleanItem>> Batches(List<CleanItem> items, int size)
        {
            for (var i = 0; i < items.Count; i += size) yield return items.Skip(i).Take(size).ToList();
        }

        /// <summary>Deletes an item for good; a folder is emptied as far as it can be. True when it's all gone.</summary>
        public static bool DeletePermanently(CleanItem i)
        {
            try
            {
                if (!i.IsDir)
                {
                    var a = File.GetAttributes(i.Path);
                    if ((a & FileAttributes.ReadOnly) != 0) File.SetAttributes(i.Path, a & ~FileAttributes.ReadOnly);
                    File.Delete(i.Path);
                    return true;
                }
                // Inside out, never through links.
                var ok = true;
                foreach (var d in new DirectoryInfo(i.Path).EnumerateDirectories())
                {
                    if ((d.Attributes & FileAttributes.ReparsePoint) != 0) return false;
                    ok &= DeletePermanently(new CleanItem { Path = d.FullName, IsDir = true });
                }
                foreach (var f in new DirectoryInfo(i.Path).EnumerateFiles())
                {
                    try
                    {
                        if ((f.Attributes & FileAttributes.ReadOnly) != 0) f.Attributes &= ~FileAttributes.ReadOnly;
                        f.Delete();
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { ok = false; }
                }
                if (ok) Directory.Delete(i.Path, false);
                return ok;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return false;
            }
        }
    }
}
