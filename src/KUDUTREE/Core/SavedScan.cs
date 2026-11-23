// Saving a scan to a .kudutree file and opening it again (to look at later, or to compare with a newer scan).
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace Kudutree.Core
{
    /// <summary>A saved scan's details, read without loading the whole tree (for the list of saved scans).</summary>
    public sealed class SavedScanInfo
    {
        /// <summary>The file it's kept in.</summary>
        public string File;
        /// <summary>What was scanned.</summary>
        public string Path;
        /// <summary>How it was scanned.</summary>
        public string Method;
        /// <summary>When.</summary>
        public DateTime Started;
        /// <summary>The files' size.</summary>
        public long Size;
        /// <summary>The room they took.</summary>
        public long Alloc;
        /// <summary>How many files.</summary>
        public int Files;
        /// <summary>True when it was the fast scan.</summary>
        public bool Fast;
        /// <summary>How long it took.</summary>
        public TimeSpan Duration;
        /// <summary>The drive's cluster size.</summary>
        public int ClusterSize;
        /// <summary>The drive's size (-1 when not known).</summary>
        public long DriveTotal = -1;
        /// <summary>How much room it had free.</summary>
        public long DriveFree = -1;
        /// <summary>Folders that couldn't be read.</summary>
        public List<string> Unreadable = new List<string>();

        /// <summary>Its size: room taken, or the files' size.</summary>
        public long Measure(bool onDisk) => onDisk ? Alloc : Size;
    }

    /// <summary>
    /// Saving a scan to a file (.kudutree) to look at again later, or to compare with a later scan to see what grew.
    /// Compressed and compact: a scan of a drive with a million files takes a few tens of megabytes.
    /// </summary>
    public static class SavedScan
    {
        /// <summary>The ending of saved scans.</summary>
        public const string Extension = ".kudutree";
        /// <summary>The choice of file kind in the save and open windows.</summary>
        public const string FileFilter = "KUDUTREE scans (*.kudutree)|*.kudutree";
        /// <summary>The first bytes of every saved scan, to know it's one.</summary>
        private const string Magic = "KTS1";

        /// <summary>Where scans are saved unless another place is chosen.</summary>
        public static string Folder => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KUDUTREE", "Scans");

        /// <summary>A name for a saved scan: what was scanned and when.</summary>
        public static string DefaultName(ScanResult scan)
        {
            var name = scan.Path.TrimEnd('\\', '/');
            if (name.Length == 2 && name[1] == ':') name = "Drive " + name[0];
            else name = System.IO.Path.GetFileName(name);
            var safe = new string(name.Select(c => System.IO.Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray()).Trim();
            if (safe.Length == 0) safe = "Scan";
            return safe + " " + scan.Started.ToString("yyyy-MM-dd HHmm") + Extension;
        }

        /// <summary>Saves a scan (compressed), under a temporary name first.</summary>
        public static void Save(ScanResult scan, string file)
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file));
            var temp = file + ".saving";
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write))
            using (var zip = new GZipStream(stream, CompressionLevel.Optimal))
            using (var w = new BinaryWriter(zip, Encoding.UTF8))
            {
                w.Write(Magic);
                w.Write(scan.Path ?? string.Empty);
                w.Write(scan.Method ?? string.Empty);
                w.Write(scan.Fast);
                w.Write(scan.Started.ToBinary());
                w.Write(scan.Duration.Ticks);
                w.Write(scan.ClusterSize);
                w.Write(scan.DriveTotal);
                w.Write(scan.DriveFree);
                w.Write(scan.Root.Size);
                w.Write(scan.Root.Alloc);
                w.Write(scan.Root.Files);
                w.Write(scan.Unreadable.Count);
                foreach (var u in scan.Unreadable) w.Write(u);

                // The tree, folder before its contents; each folder says how many items follow it.
                var stack = new Stack<Node>();
                stack.Push(scan.Root);
                while (stack.Count > 0)
                {
                    var n = stack.Pop();
                    var children = n.IsDir ? n.Children.Where(c => !c.Has(NodeFlags.Deleted)).ToList() : null;
                    w.Write(n.Name ?? string.Empty);
                    w.Write(n.IsDir);
                    w.Write((byte)n.Flags);
                    w.Write((int)n.Attributes);
                    w.Write(n.Size);
                    w.Write(n.Alloc);
                    w.Write(n.Mtime);
                    w.Write(n.Atime);
                    if (children == null) continue;
                    w.Write(n.Files);
                    w.Write(n.Folders);
                    w.Write(children.Count);
                    for (var i = children.Count - 1; i >= 0; i--) stack.Push(children[i]);
                }
            }
            if (File.Exists(file)) File.Delete(file);
            File.Move(temp, file);
        }

        /// <summary>Opens a saved scan.</summary>
        public static ScanResult Load(string file)
        {
            try
            {
                using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var zip = new GZipStream(stream, CompressionMode.Decompress))
                using (var r = new BinaryReader(zip, Encoding.UTF8))
                {
                    var info = ReadHeader(r, file);
                    var scan = new ScanResult
                    {
                        Path = info.Path,
                        Method = info.Method,
                        Fast = info.Fast,
                        Started = info.Started,
                        Duration = info.Duration,
                        ClusterSize = info.ClusterSize,
                        DriveTotal = info.DriveTotal,
                        DriveFree = info.DriveFree
                    };
                    scan.Unreadable.AddRange(info.Unreadable);

                    var pending = new Stack<(Node Folder, int Left)>();
                    Node root = null;
                    while (true)
                    {
                        var n = new Node { Name = r.ReadString() };
                        var isDir = r.ReadBoolean();
                        n.Flags = (NodeFlags)r.ReadByte() & ~NodeFlags.Deleted;
                        n.Attributes = (FileAttributes)r.ReadInt32();
                        n.Size = r.ReadInt64();
                        n.Alloc = r.ReadInt64();
                        n.Mtime = r.ReadInt64();
                        n.Atime = r.ReadInt64();
                        var count = 0;
                        if (isDir)
                        {
                            n.Files = r.ReadInt32();
                            n.Folders = r.ReadInt32();
                            count = r.ReadInt32();
                            if (count < 0 || count > 50_000_000) throw new InvalidDataException("Damaged scan file.");
                            n.Children = new List<Node>(count);
                            n.Flags |= NodeFlags.Listed;
                        }
                        if (root == null) root = n;
                        else
                        {
                            var (folder, left) = pending.Pop();
                            n.Parent = folder;
                            folder.Children.Add(n);
                            if (left > 1) pending.Push((folder, left - 1));
                        }
                        if (count > 0) pending.Push((n, count));
                        if (pending.Count == 0) break;
                    }
                    scan.Root = root;
                    scan.Finish();
                    return scan;
                }
            }
            catch (Exception ex) when (ex is EndOfStreamException || ex is InvalidDataException || ex is IOException && !(ex is FileNotFoundException) || ex is FormatException)
            {
                throw new InvalidDataException("This scan file can't be read: " + ex.Message);
            }
        }

        /// <summary>Reads a saved scan's details at its start.</summary>
        private static SavedScanInfo ReadHeader(BinaryReader r, string file)
        {
            if (r.ReadString() != Magic) throw new InvalidDataException("This isn't a KUDUTREE scan file.");
            var info = new SavedScanInfo { File = file, Path = r.ReadString(), Method = r.ReadString() };
            info.Fast = r.ReadBoolean();
            info.Started = DateTime.FromBinary(r.ReadInt64());
            info.Duration = TimeSpan.FromTicks(r.ReadInt64());
            info.ClusterSize = r.ReadInt32();
            info.DriveTotal = r.ReadInt64();
            info.DriveFree = r.ReadInt64();
            info.Size = r.ReadInt64();
            info.Alloc = r.ReadInt64();
            info.Files = r.ReadInt32();
            var count = r.ReadInt32();
            if (count < 0 || count > 1_000_000) throw new InvalidDataException("Damaged scan file.");
            for (var i = 0; i < count; i++) info.Unreadable.Add(r.ReadString());
            return info;
        }

        /// <summary>A saved scan's details, without reading the whole tree.</summary>
        public static SavedScanInfo ReadInfo(string file)
        {
            try
            {
                using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var zip = new GZipStream(stream, CompressionMode.Decompress))
                using (var r = new BinaryReader(zip, Encoding.UTF8))
                    return ReadHeader(r, file);
            }
            catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is FormatException || ex is UnauthorizedAccessException)
            {
                return null;
            }
        }

        /// <summary>Saved scans in the usual folder, newest first; those of <paramref name="path"/> only, if given.</summary>
        public static List<SavedScanInfo> List(string path = null)
        {
            if (!Directory.Exists(Folder)) return new List<SavedScanInfo>();
            return Directory.GetFiles(Folder, "*" + Extension)
                .Select(ReadInfo)
                .Where(i => i != null && (path == null || string.Equals(i.Path.TrimEnd('\\'), path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)))
                .OrderByDescending(i => i.Started)
                .ToList();
        }
    }
}
