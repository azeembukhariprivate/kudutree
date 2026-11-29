// Photos that look alike: the same picture kept more than once at another size, quality or file type (a phone photo and
// the smaller copy a chat app sent, a JPEG and a PNG of it...). Each photo gets a fingerprint from its pixels: shrunk to
// 9 × 8 grey squares, each bit says whether a square is brighter than the one to its right (the same way KUDUPIX does
// it). Photos whose fingerprints differ in only a few bits, with the same shape and, when both say so, taken at the same
// moment, are put together; the copy with the most detail is the one suggested to keep. Reading the pixels is Windows'
// job (Views/PhotoReader.cs); this part is plain sums, so it's tested on any OS.
// lang.py: only Lang.T texts
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace Kudutree.Core
{
    /// <summary>A photo, as far as finding look-alikes goes.</summary>
    public sealed class Photo
    {
        /// <summary>The file.</summary>
        public Node Node;
        /// <summary>Its fingerprint (0 when it couldn't be read).</summary>
        public ulong Look;
        /// <summary>Its width and height as shown (turned upright).</summary>
        public int Width, Height;
        /// <summary>When it was taken, if the photo says.</summary>
        public DateTime? Taken;

        /// <summary>How many pixels it has.</summary>
        public long Pixels => (long)Width * Height;
    }

    /// <summary>Photos that are the same picture: one to keep, the rest could go.</summary>
    public sealed class LookAlikeGroup
    {
        /// <summary>The photos, the one to keep first.</summary>
        public List<Photo> Photos = new List<Photo>();
        /// <summary>The one suggested to keep (the most detail).</summary>
        public Photo Keep;

        /// <summary>Space freed by keeping only that one.</summary>
        public long Freed => Photos.Where(p => p != Keep).Sum(p => p.Node.Size);
    }

    /// <summary>How far the look is.</summary>
    public sealed class LookAlikeProgress
    {
        /// <summary>Photos looked at so far.</summary>
        public long Done;
        /// <summary>Photos to look at.</summary>
        public long Total;
        /// <summary>Photos Windows couldn't open (no way to read that kind, or damaged).</summary>
        public int Unreadable;
    }

    public static class LookAlike
    {
        /// <summary>How many of the 64 fingerprint bits may differ for two photos to count as the same picture.</summary>
        public const int MaxDistance = 4;
        /// <summary>Smaller files are left out (icons, buttons, pictures inside programs).</summary>
        public const long MinSize = 20 * 1024;
        /// <summary>Pictures smaller than this on their longer side are left out (thumbnails, icons).</summary>
        public const int MinSide = 256;
        /// <summary>The kinds of photo looked at.</summary>
        public static readonly HashSet<string> Extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".jpg", ".jpeg", ".jpe", ".jfif", ".png", ".bmp", ".gif", ".tif", ".tiff", ".heic", ".heif", ".webp"
        };

        /// <summary>True for a file of a kind of photo.</summary>
        public static bool IsPhoto(string name) => Extensions.Contains(System.IO.Path.GetExtension(name ?? string.Empty));

        /// <summary>
        /// The photos to look at: files of a photo kind, of 20 KB or more. Hard links (one file under two names), hidden and
        /// system files, and online-only files (reading them would download them) are left out.
        /// </summary>
        public static List<Node> Candidates(Node root) =>
            Queries.Files(root)
                .Where(f => f.Size >= MinSize && IsPhoto(f.Name) && !f.Has(NodeFlags.HardLink)
                            && (f.Attributes & (Duplicates.Cloud | FileAttributes.Hidden | FileAttributes.System)) == 0)
                .ToList();

        /// <summary>
        /// A picture's fingerprint from its pixels (4 bytes each: blue, green, red, alpha; rows one after another): shrunk
        /// to 9 × 8 grey squares, each bit says whether a square is brighter than the one to its right. Resized, saved again
        /// or slightly changed copies get the same or nearly the same fingerprint.
        /// </summary>
        public static ulong Fingerprint(byte[] bgra, int width, int height)
        {
            if (bgra == null || width <= 0 || height <= 0 || bgra.Length < width * height * 4) return 0;
            var grey = new double[8, 9];
            var sx = (double)width / 9;
            var sy = (double)height / 8;
            for (var y = 0; y < 8; y++)
            {
                var ya = (int)(y * sy);
                var yb = Math.Max(ya + 1, Math.Min(height, (int)Math.Ceiling((y + 1) * sy)));
                for (var x = 0; x < 9; x++)
                {
                    var xa = (int)(x * sx);
                    var xb = Math.Max(xa + 1, Math.Min(width, (int)Math.Ceiling((x + 1) * sx)));
                    double b = 0, g = 0, r = 0;
                    var count = 0;
                    for (var yy = ya; yy < yb; yy++)
                        for (var xx = xa; xx < xb; xx++)
                        {
                            var i = (yy * width + xx) * 4;
                            b += bgra[i];
                            g += bgra[i + 1];
                            r += bgra[i + 2];
                            count++;
                        }
                    // Each colour rounded to a whole value first, as a shrunk picture would hold it.
                    grey[y, x] = 0.114 * Math.Round(b / count) + 0.587 * Math.Round(g / count) + 0.299 * Math.Round(r / count);
                }
            }
            ulong hash = 0;
            var bit = 0;
            for (var y = 0; y < 8; y++)
                for (var x = 0; x < 8; x++)
                {
                    if (grey[y, x] > grey[y, x + 1]) hash |= 1UL << bit;
                    bit++;
                }
            // 0 means "couldn't be read": a perfectly even picture gets a fingerprint of its own.
            return hash == 0 ? 1UL << 63 : hash;
        }

        /// <summary>How many bits two fingerprints differ in.</summary>
        public static int Distance(ulong a, ulong b)
        {
            var x = a ^ b;
            var n = 0;
            while (x != 0)
            {
                x &= x - 1;
                n++;
            }
            return n;
        }

        /// <summary>Fingerprints of nearly flat pictures (all black, all white) say little: they aren't compared.</summary>
        public static bool Usable(ulong look)
        {
            if (look == 0) return false;
            var n = Distance(look, 0);
            return n >= 6 && n <= 58;
        }

        /// <summary>
        /// True when two photos are probably the same picture: close fingerprints, the same shape (a crop is another photo),
        /// and, when both say when they were taken, taken at the same moment.
        /// </summary>
        public static bool Alike(Photo a, Photo b)
        {
            if (a.Look == 0 || b.Look == 0 || Distance(a.Look, b.Look) > MaxDistance) return false;
            if (a.Width > 0 && a.Height > 0 && b.Width > 0 && b.Height > 0)
            {
                var ra = (double)a.Width / a.Height;
                var rb = (double)b.Width / b.Height;
                if (Math.Abs(ra - rb) / Math.Max(ra, rb) > 0.03) return false;
            }
            if (a.Taken.HasValue && b.Taken.HasValue && Math.Abs((a.Taken.Value - b.Taken.Value).TotalSeconds) > 2) return false;
            return true;
        }

        /// <summary>
        /// The groups of photos that are the same picture, the most space freed first. Photos are only compared with those
        /// sharing a part of their fingerprint (two within 4 bits always share one of its 8 bytes), and a photo joins a group
        /// only when it looks like every photo in it, so a photo without a date can't link two different photos.
        /// </summary>
        public static List<LookAlikeGroup> Find(IList<Photo> photos, CancellationToken token = default)
        {
            var usable = photos.Where(p => p?.Node != null && Usable(p.Look)).Distinct().ToList();
            var buckets = new Dictionary<(int, byte), List<Photo>>();
            foreach (var p in usable)
                for (var band = 0; band < 8; band++)
                {
                    var key = (band, (byte)(p.Look >> (band * 8)));
                    if (!buckets.TryGetValue(key, out var list)) buckets[key] = list = new List<Photo>();
                    list.Add(p);
                }
            var paths = usable.ToDictionary(p => p, p => p.Node.Path);
            var pairs = new List<(Photo A, Photo B, int Distance)>();
            var seen = new HashSet<(Photo, Photo)>();
            foreach (var list in buckets.Values)
            {
                if (list.Count < 2 || list.Count > 2000) continue; // a huge bucket is a flat pattern, not copies
                token.ThrowIfCancellationRequested();
                for (var x = 0; x < list.Count; x++)
                    for (var y = x + 1; y < list.Count; y++)
                    {
                        var (p1, p2) = string.CompareOrdinal(paths[list[x]], paths[list[y]]) < 0 ? (list[x], list[y]) : (list[y], list[x]);
                        if (!seen.Add((p1, p2)) || !Alike(p1, p2)) continue;
                        pairs.Add((p1, p2, Distance(p1.Look, p2.Look)));
                    }
            }

            // Closest pairs first (and, between equals, the biggest files first, so a small copy goes with its best match).
            var group = usable.ToDictionary(p => p, p => new List<Photo> { p });
            foreach (var (a, b, _) in pairs.OrderBy(x => x.Distance).ThenByDescending(x => Math.Max(x.A.Node.Size, x.B.Node.Size)).ThenBy(x => paths[x.A], StringComparer.Ordinal))
            {
                var ga = group[a];
                var gb = group[b];
                if (ga == gb || !ga.All(m => gb.All(n => Alike(m, n)))) continue;
                gb.AddRange(ga);
                foreach (var m in ga) group[m] = gb;
            }

            return group.Values.Distinct().Where(g => g.Count > 1).Select(g =>
            {
                var keep = Best(g);
                var rest = g.Where(p => p != keep).OrderByDescending(p => p.Pixels).ThenByDescending(p => p.Node.Size).ThenBy(p => paths[p], StringComparer.OrdinalIgnoreCase);
                return new LookAlikeGroup { Keep = keep, Photos = new[] { keep }.Concat(rest).ToList() };
            }).OrderByDescending(g => g.Freed).ThenBy(g => paths[g.Keep], StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>Names that look like a copy's: "(2)", "copy", "kopie", "-1", "~1", "WhatsApp", "edited".</summary>
        private static readonly Regex CopyName = new Regex(@"(\(\d+\)|\bcopy\b|\bkopie\b|-\d+$|~\d+$|\bwhatsapp\b|\bedited\b|-wa\d+$)", RegexOptions.IgnoreCase);

        /// <summary>True when a file's name looks like a copy's.</summary>
        public static bool LooksLikeCopy(string name) => CopyName.IsMatch(System.IO.Path.GetFileNameWithoutExtension(name ?? string.Empty));

        /// <summary>
        /// The copy to keep: the most pixels, then the biggest file (the least squeezed), then the one whose name doesn't
        /// look like a copy's, then the oldest file, then the shortest path.
        /// </summary>
        public static Photo Best(IEnumerable<Photo> photos) =>
            photos.OrderByDescending(p => p.Pixels)
                  .ThenByDescending(p => p.Node.Size)
                  .ThenBy(p => LooksLikeCopy(p.Node.Name) ? 1 : 0)
                  .ThenBy(p => p.Node.Mtime)
                  .ThenBy(p => p.Node.Path.Length)
                  .ThenBy(p => p.Node.Path, StringComparer.OrdinalIgnoreCase)
                  .First();
    }

    /// <summary>
    /// The fingerprints worked out before, so looking again is quick: kept per file (its path, size and time changed),
    /// in %LocalAppData%\KUDUTREE\photo-looks.bin. Only fingerprints, sizes and dates are kept, never pictures.
    /// </summary>
    public sealed class LookStore
    {
        /// <summary>The most kept: the ones used last, then the others.</summary>
        public const int MaxEntries = 300_000;
        /// <summary>What the file starts with.</summary>
        private const string Magic = "KTLOOK1";

        private sealed class Entry
        {
            public long Size, Mtime, Taken;
            public ulong Look;
            public int Width, Height;
            public bool Used;
        }

        private readonly Dictionary<string, Entry> _entries = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        private readonly object _sync = new object();

        /// <summary>Where it's kept.</summary>
        public static string DefaultFile => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KUDUTREE", "photo-looks.bin");

        /// <summary>How many photos it knows.</summary>
        public int Count
        {
            get { lock (_sync) return _entries.Count; }
        }

        /// <summary>The photo's fingerprint as worked out before, when the file hasn't changed since.</summary>
        public bool TryGet(Node node, out Photo photo)
        {
            photo = null;
            lock (_sync)
            {
                if (!_entries.TryGetValue(node.Path, out var e) || e.Size != node.Size || e.Mtime != node.Mtime) return false;
                e.Used = true;
                photo = new Photo { Node = node, Look = e.Look, Width = e.Width, Height = e.Height, Taken = e.Taken == 0 ? (DateTime?)null : new DateTime(e.Taken) };
                return true;
            }
        }

        /// <summary>Keeps a photo's fingerprint (not when it couldn't be read: it's tried again next time).</summary>
        public void Put(Photo photo)
        {
            if (photo?.Node == null || photo.Look == 0) return;
            lock (_sync)
                _entries[photo.Node.Path] = new Entry
                {
                    Size = photo.Node.Size, Mtime = photo.Node.Mtime, Look = photo.Look, Width = photo.Width, Height = photo.Height,
                    Taken = photo.Taken?.Ticks ?? 0, Used = true
                };
        }

        /// <summary>Reads the store; an empty one when there's none yet or it can't be read.</summary>
        public static LookStore Load(string file)
        {
            var store = new LookStore();
            try
            {
                if (!File.Exists(file)) return store;
                using (var r = new BinaryReader(File.OpenRead(file), Encoding.UTF8))
                {
                    if (r.ReadString() != Magic) return store;
                    var count = r.ReadInt32();
                    if (count < 0 || count > MaxEntries) return store;
                    for (var i = 0; i < count; i++)
                    {
                        var path = r.ReadString();
                        store._entries[path] = new Entry
                        {
                            Size = r.ReadInt64(), Mtime = r.ReadInt64(), Look = r.ReadUInt64(), Width = r.ReadInt32(), Height = r.ReadInt32(), Taken = r.ReadInt64()
                        };
                    }
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is FormatException || ex is OverflowException)
            {
                store._entries.Clear(); // a damaged store is started again
            }
            return store;
        }

        /// <summary>Saves the store (written under another name first, so a cut-off save never spoils it).</summary>
        public void Save(string file)
        {
            List<KeyValuePair<string, Entry>> keep;
            lock (_sync)
                keep = _entries.OrderByDescending(e => e.Value.Used).Take(MaxEntries).ToList();
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file));
            var temp = file + ".saving";
            using (var w = new BinaryWriter(File.Create(temp), Encoding.UTF8))
            {
                w.Write(Magic);
                w.Write(keep.Count);
                foreach (var kv in keep)
                {
                    var e = kv.Value;
                    w.Write(kv.Key);
                    w.Write(e.Size);
                    w.Write(e.Mtime);
                    w.Write(e.Look);
                    w.Write(e.Width);
                    w.Write(e.Height);
                    w.Write(e.Taken);
                }
            }
            if (File.Exists(file)) File.Replace(temp, file, null);
            else File.Move(temp, file);
        }
    }
}
