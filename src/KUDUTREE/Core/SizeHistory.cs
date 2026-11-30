// lang.py: only Lang.T texts
// Folder sizes over time: after each scan KUDUTREE notes how big the folder scanned and its bigger folders were (a few
// numbers, never file names inside them), so the "Over time" tab can say "Downloads grew 4 GB this month" and which
// folders inside grew. Kept in %LocalAppData%\KUDUTREE\Sizes, one file per place scanned; older notes are thinned out
// (one a day for a month, one a week for a year, then one a month).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Kudutree.Core
{
    /// <summary>A folder's two sizes at one time.</summary>
    public struct FolderSize
    {
        /// <summary>Room taken on the drive.</summary>
        public long Disk;
        /// <summary>The files' size.</summary>
        public long Size;

        public FolderSize(long disk, long size)
        {
            Disk = disk;
            Size = size;
        }

        /// <summary>One of the two.</summary>
        public long Measure(bool onDisk) => onDisk ? Disk : Size;
    }

    /// <summary>The sizes noted after one scan: the folder scanned and its bigger folders, by full path.</summary>
    public sealed class SizeNote
    {
        /// <summary>When the scan started (UTC).</summary>
        public DateTime When;
        /// <summary>The folder scanned.</summary>
        public string Root;
        /// <summary>The folders' sizes, by full path (upper and lower case alike).</summary>
        public Dictionary<string, FolderSize> Folders = new Dictionary<string, FolderSize>(StringComparer.OrdinalIgnoreCase);

        /// <summary>A folder's sizes then, when it was noted.</summary>
        public bool TryGet(string path, out FolderSize size) => Folders.TryGetValue(SizeHistory.Clean(path), out size);
    }

    /// <summary>A folder's size at one time, for the chart.</summary>
    public sealed class SizePoint
    {
        public DateTime When;
        public FolderSize Size;
    }

    /// <summary>A folder inside, then and now.</summary>
    public sealed class InsideChange
    {
        /// <summary>Its name.</summary>
        public string Name;
        /// <summary>Its size then (null when it wasn't noted: new, or too small to be followed then).</summary>
        public long? Before;
        /// <summary>Its size now (null when it's gone).</summary>
        public long? After;
        /// <summary>How much it changed (0 when not known).</summary>
        public long Delta => Before.HasValue && After.HasValue ? After.Value - Before.Value : After.HasValue ? 0 : -(Before ?? 0);
    }

    public static class SizeHistory
    {
        /// <summary>Folders smaller than this (on the drive) aren't followed, apart from the one scanned and those in it.</summary>
        public const long MinFolder = 50L * 1024 * 1024;
        /// <summary>How far down from the folder scanned folders are followed.</summary>
        public const int MaxDepth = 3;
        /// <summary>At most this many folders are noted per scan (the biggest).</summary>
        public const int MaxFolders = 1000;
        /// <summary>At most this many folders right inside the one scanned are noted, whatever their size.</summary>
        public const int MaxTop = 200;
        /// <summary>How many scans of the last day are all kept.</summary>
        public const int MaxRecent = 20;
        /// <summary>How many notes are kept per place.</summary>
        public const int MaxNotes = 150;

        /// <summary>The file's first line.</summary>
        private const string Header = "KUDUTREE sizes 1";

        /// <summary>Where the notes are kept (the tests and the self-test set their own).</summary>
        public static string Folder { get; set; } = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) is string local && local.Length > 0 ? local : Path.GetTempPath(),
            "KUDUTREE", "Sizes");

        /// <summary>A path written the same way each time (no "\" at the end, except for a drive).</summary>
        public static string Clean(string path)
        {
            if (string.IsNullOrEmpty(path)) return string.Empty;
            var p = path.Replace('/', '\\');
            while (p.Length > 3 && p.EndsWith("\\")) p = p.Substring(0, p.Length - 1);
            if (p.Length == 2 && p[1] == ':') p += "\\";
            return p;
        }

        /// <summary>Joins a folder and a name inside it.</summary>
        private static string Join(string folder, string name) => folder.EndsWith("\\") ? folder + name : folder + "\\" + name;

        /// <summary>True when <paramref name="path"/> is <paramref name="folder"/> or inside it.</summary>
        public static bool Within(string path, string folder)
        {
            path = Clean(path);
            folder = Clean(folder);
            if (string.Equals(path, folder, StringComparison.OrdinalIgnoreCase)) return true;
            var prefix = folder.EndsWith("\\") ? folder : folder + "\\";
            return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// The sizes to note after a scan: the folder scanned, the folders right inside it (the biggest <see cref="MaxTop"/>),
        /// and folders of <see cref="MinFolder"/> or more down to <see cref="MaxDepth"/> levels; links and unreadable
        /// folders are left out.
        /// </summary>
        public static SizeNote Take(ScanResult scan)
        {
            var root = Clean(scan.Path);
            var note = new SizeNote { When = scan.Started.ToUniversalTime(), Root = root };
            note.Folders[root] = new FolderSize(scan.Root.Alloc, scan.Root.Size);
            var found = new List<(string Path, Node Node, int Depth)>();
            var stack = new Stack<(Node Node, string Path, int Depth)>();
            stack.Push((scan.Root, root, 0));
            while (stack.Count > 0)
            {
                var (node, path, depth) = stack.Pop();
                if (depth >= MaxDepth || node.Children == null) continue;
                foreach (var c in node.Children)
                {
                    if (!c.IsDir || c.Has(NodeFlags.Link) || c.Has(NodeFlags.Deleted)) continue;
                    var p = Join(path, c.Name);
                    if (depth == 0 || c.Alloc >= MinFolder) found.Add((p, c, depth + 1));
                    if (c.Alloc >= MinFolder) stack.Push((c, p, depth + 1));
                }
            }
            var top = found.Where(f => f.Depth == 1).OrderByDescending(f => f.Node.Alloc).Take(MaxTop);
            var deeper = found.Where(f => f.Depth > 1 && f.Node.Alloc >= MinFolder);
            foreach (var f in top.Concat(deeper).OrderBy(f => f.Depth).ThenByDescending(f => f.Node.Alloc).Take(MaxFolders - 1))
                note.Folders[f.Path] = new FolderSize(f.Node.Alloc, f.Node.Size);
            return note;
        }

        /// <summary>The file a place's notes are kept in.</summary>
        public static string FileFor(string root, string folder = null)
        {
            using (var sha = SHA1.Create())
            {
                var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(Clean(root).ToUpperInvariant()));
                return Path.Combine(folder ?? Folder, BitConverter.ToString(hash, 0, 8).Replace("-", string.Empty).ToLowerInvariant() + ".txt");
            }
        }

        /// <summary>Keeps a scan's sizes with the earlier ones of the same place (a note of the same time is replaced).</summary>
        public static void Record(SizeNote note, DateTime nowUtc, string folder = null)
        {
            var file = FileFor(note.Root, folder);
            var notes = File.Exists(file) ? Load(file) : new List<SizeNote>();
            // The same scan noted again (a saved scan opened keeps its time exactly); scans a moment apart are kept apart.
            notes.RemoveAll(n => n.When == note.When);
            notes.Add(note);
            Save(Thin(notes, nowUtc), file);
        }

        /// <summary>
        /// Fewer notes as they get older: every scan of the last day (the newest <see cref="MaxRecent"/>), then the newest
        /// of each day for the last 31 days, of each week for a year, then of each month; at most <see cref="MaxNotes"/>.
        /// Newest first.
        /// </summary>
        public static List<SizeNote> Thin(IEnumerable<SizeNote> notes, DateTime nowUtc)
        {
            var kept = new List<SizeNote>();
            var buckets = new HashSet<string>();
            var recent = 0;
            foreach (var n in notes.OrderByDescending(n => n.When))
            {
                var age = nowUtc - n.When;
                string bucket;
                if (age <= TimeSpan.FromDays(1) && recent < MaxRecent)
                {
                    recent++;
                    bucket = "s" + n.When.Ticks.ToString(CultureInfo.InvariantCulture);
                }
                else if (age <= TimeSpan.FromDays(31)) bucket = "d" + n.When.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
                else if (age <= TimeSpan.FromDays(366)) bucket = "w" + Math.Floor((n.When - new DateTime(2000, 1, 3, 0, 0, 0, DateTimeKind.Utc)).TotalDays / 7).ToString(CultureInfo.InvariantCulture);
                else bucket = "m" + n.When.ToString("yyyyMM", CultureInfo.InvariantCulture);
                if (buckets.Add(bucket)) kept.Add(n);
                if (kept.Count >= MaxNotes) break;
            }
            return kept;
        }

        /// <summary>Writes a place's notes (to a new file first, then put in place).</summary>
        public static void Save(List<SizeNote> notes, string file)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            var sb = new StringBuilder();
            sb.Append(Header).Append('\n');
            foreach (var n in notes.OrderBy(n => n.When))
            {
                sb.Append("scan\t").Append(n.When.ToString("o", CultureInfo.InvariantCulture)).Append('\t').Append(n.Root).Append('\n');
                foreach (var f in n.Folders)
                {
                    var rel = string.Equals(f.Key, n.Root, StringComparison.OrdinalIgnoreCase) ? "." : f.Key.Substring(n.Root.EndsWith("\\") ? n.Root.Length : n.Root.Length + 1);
                    sb.Append('\t').Append(f.Value.Disk.ToString(CultureInfo.InvariantCulture)).Append('\t')
                      .Append(f.Value.Size.ToString(CultureInfo.InvariantCulture)).Append('\t').Append(rel).Append('\n');
                }
            }
            var temp = file + ".new";
            File.WriteAllText(temp, sb.ToString(), new UTF8Encoding(false));
            if (File.Exists(file)) File.Replace(temp, file, null);
            else File.Move(temp, file);
        }

        /// <summary>Reads a place's notes (lines it doesn't understand are left out).</summary>
        public static List<SizeNote> Load(string file)
        {
            var notes = new List<SizeNote>();
            var lines = File.ReadAllLines(file, Encoding.UTF8);
            if (lines.Length == 0 || lines[0] != Header) return notes;
            SizeNote current = null;
            foreach (var line in lines.Skip(1))
            {
                var parts = line.Split('\t');
                if (parts.Length == 3 && parts[0] == "scan" &&
                    DateTime.TryParse(parts[1], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var when) && parts[2].Length > 0)
                {
                    current = new SizeNote { When = when.ToUniversalTime(), Root = Clean(parts[2]) };
                    notes.Add(current);
                }
                else if (current != null && parts.Length == 4 && parts[0].Length == 0 &&
                         long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var disk) &&
                         long.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var size) &&
                         parts[3].Length > 0 && !parts[3].Contains(".."))
                {
                    current.Folders[parts[3] == "." ? current.Root : Join(current.Root, parts[3])] = new FolderSize(disk, size);
                }
            }
            return notes;
        }

        /// <summary>Every note that has this folder's size, from any place scanned that holds it, oldest first.</summary>
        public static List<SizeNote> NotesFor(string path, string folder = null)
        {
            var list = new List<SizeNote>();
            folder = folder ?? Folder;
            if (!Directory.Exists(folder)) return list;
            foreach (var file in Directory.GetFiles(folder, "*.txt"))
            {
                try
                {
                    list.AddRange(Load(file).Where(n => Within(path, n.Root) && n.TryGet(path, out _)));
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    // A file that can't be read is left out.
                }
            }
            // The same time from two places (a drive and a folder in it scanned at once can't happen, but be safe): one.
            return list.GroupBy(n => n.When).Select(g => g.First()).OrderBy(n => n.When).ToList();
        }

        /// <summary>The folder's size at each note, oldest first.</summary>
        public static List<SizePoint> Series(string path, IEnumerable<SizeNote> notes) =>
            notes.Where(n => n.TryGet(path, out _)).OrderBy(n => n.When)
                 .Select(n => { n.TryGet(path, out var s); return new SizePoint { When = n.When, Size = s }; }).ToList();

        /// <summary>
        /// The note to compare with: the newest one at or before <paramref name="cutoffUtc"/>; when there's none that old,
        /// the oldest one before <paramref name="nowUtc"/> (so a month asked for with two weeks kept compares with two weeks
        /// ago). Null when there's no earlier note.
        /// </summary>
        public static SizeNote Before(IEnumerable<SizeNote> notes, DateTime cutoffUtc, DateTime nowUtc)
        {
            var earlier = notes.Where(n => n.When < nowUtc).OrderBy(n => n.When).ToList();
            if (earlier.Count == 0) return null;
            return earlier.LastOrDefault(n => n.When <= cutoffUtc) ?? earlier[0];
        }

        /// <summary>
        /// The folders inside <paramref name="path"/>, then (from the note) and now (name and size): those that grew most
        /// first, then new or not followed then, then gone.
        /// </summary>
        public static List<InsideChange> Inside(string path, SizeNote then, IEnumerable<(string Name, long Size)> now, bool onDisk)
        {
            path = Clean(path);
            var result = new Dictionary<string, InsideChange>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in then.Folders)
            {
                var cut = f.Key.LastIndexOf('\\');
                if (cut < 0 || cut == f.Key.Length - 1) continue;
                var parent = Clean(f.Key.Substring(0, cut + 1));
                if (!string.Equals(parent, path, StringComparison.OrdinalIgnoreCase)) continue;
                var name = f.Key.Substring(cut + 1);
                result[name] = new InsideChange { Name = name, Before = f.Value.Measure(onDisk) };
            }
            foreach (var (name, size) in now)
            {
                if (result.TryGetValue(name, out var c)) c.After = size;
                else if (size >= MinFolder) result[name] = new InsideChange { Name = name, After = size };
            }
            return result.Values
                .OrderBy(c => c.Before.HasValue && c.After.HasValue ? 0 : c.After.HasValue ? 1 : 2)
                .ThenByDescending(c => c.Before.HasValue && c.After.HasValue ? c.Delta : c.After ?? c.Before ?? 0)
                .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>Forgets every size kept. Returns false when something couldn't be removed.</summary>
        public static bool Forget(string folder = null)
        {
            folder = folder ?? Folder;
            try
            {
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return false;
            }
        }
    }
}
