// The tests for the parts that don't need Windows: the fast scan on a made-up NTFS image, the usual scan, finding, the
// treemap, saved scans, comparing, duplicates, Safe to clean, and what can't be deleted. Run with "dotnet run".
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Kudutree.Core;

namespace Kudutree.Tests
{
    public static partial class Program
    {
        /// <summary>How many checks failed.</summary>
        private static int _failed;
        /// <summary>How many checks passed.</summary>
        private static int _passed;
        /// <summary>A folder for the test files, removed at the end.</summary>
        private static string _root;

        /// <summary>Runs every test and returns 1 when any check failed.</summary>
        public static int Main()
        {
            _root = Path.Combine(Path.GetTempPath(), "kudutree-tests-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(_root);
            try
            {
                foreach (var m in typeof(Program).GetMethods(BindingFlags.NonPublic | BindingFlags.Static).Where(m => m.Name.StartsWith("Test")))
                {
                    try
                    {
                        m.Invoke(null, null);
                        _passed++;
                        Console.WriteLine("PASS " + m.Name);
                    }
                    catch (TargetInvocationException ex)
                    {
                        _failed++;
                        Console.WriteLine("FAIL " + m.Name + ": " + ex.InnerException);
                    }
                }
            }
            finally
            {
                try { Directory.Delete(_root, true); }
                catch { /* ignore */ }
            }
            Console.WriteLine($"{_passed} passed, {_failed} failed");
            return _failed == 0 ? 0 : 1;
        }


        // ================================================================== safe to clean

        /// <summary>A made-up PC's folders, for Safe to clean.</summary>
        private static Places FakePc(out string root)
        {
            root = Path.Combine(_root, "pc-" + Guid.NewGuid().ToString("N").Substring(0, 6));
            var p = new Places
            {
                Temp = Path.Combine(root, "Users", "a", "AppData", "Local", "Temp"),
                LocalAppData = Path.Combine(root, "Users", "a", "AppData", "Local"),
                Windows = Path.Combine(root, "Windows"),
                ProgramData = Path.Combine(root, "ProgramData"),
                SystemDrive = root,
                Downloads = Path.Combine(root, "Users", "a", "Downloads")
            };
            return p;
        }

        /// <summary>Makes a test file of this size (and time).</summary>
        private static string Make(string path, int bytes, DateTime? when = null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllBytes(path, new byte[bytes]);
            var t = when ?? DateTime.Now.AddDays(-10);
            File.SetLastWriteTime(path, t);
            File.SetCreationTime(path, t);
            return path;
        }

        /// <summary>Makes everything in a folder old, so it counts as safe to clean.</summary>
        private static void Old(string folder)
        {
            foreach (var d in Directory.GetDirectories(folder, "*", SearchOption.AllDirectories).Concat(new[] { folder }))
            {
                Directory.SetLastWriteTime(d, DateTime.Now.AddDays(-10));
                Directory.SetCreationTime(d, DateTime.Now.AddDays(-10));
            }
        }

        /// <summary>The language tests.</summary>
        private static void TestOtherLanguages() => LangTests.Run();


        /// <summary>
        /// Safe to clean finds the right files: links and folders holding links are left, Windows.old is left to
        /// Windows' cleanup, a spot's own folder is never cleaned.
        /// </summary>
        private static void TestSafeToCleanFindsTheRightFiles()
        {
            var p = FakePc(out var root);
            Make(Path.Combine(p.Temp, "old.tmp"), 100);
            Make(Path.Combine(p.Temp, "now.tmp"), 50, DateTime.Now);
            Make(Path.Combine(p.Temp, "setup123", "a.bin"), 300);
            Make(Path.Combine(p.Temp, "setup123", "b.bin"), 200);
            Old(Path.Combine(p.Temp, "setup123"));
            Make(Path.Combine(p.LocalAppData, "Microsoft", "Edge", "User Data", "Default", "Cache", "Cache_Data", "f_000001"), 1000);
            Make(Path.Combine(p.LocalAppData, "Microsoft", "Edge", "User Data", "Profile 1", "Code Cache", "js", "x"), 500);
            Make(Path.Combine(p.LocalAppData, "Microsoft", "Edge", "User Data", "Default", "History"), 7000);
            Make(Path.Combine(p.LocalAppData, "Microsoft", "Edge", "User Data", "Default", "Login Data"), 7000);
            Make(Path.Combine(p.LocalAppData, "Mozilla", "Firefox", "Profiles", "abc.default", "cache2", "entries", "E1"), 400);
            Make(Path.Combine(p.LocalAppData, "Mozilla", "Firefox", "Profiles", "abc.default", "places.sqlite"), 9000);
            Make(Path.Combine(p.LocalAppData, "KUDUBROWSE", "Profiles", "Default", "EBWebView", "Default", "Cache", "Cache_Data", "data_1"), 600);
            Make(Path.Combine(p.LocalAppData, "KUDUBROWSE", "passwords.dat"), 700);
            Make(Path.Combine(p.LocalAppData, "Microsoft", "Windows", "Explorer", "thumbcache_256.db"), 800);
            Make(Path.Combine(p.LocalAppData, "Microsoft", "Windows", "Explorer", "iconcache_32.db"), 800);
            Make(Path.Combine(p.Windows, "SoftwareDistribution", "Download", "abcd", "update.cab"), 5000);
            Make(Path.Combine(p.Windows, "Minidump", "110126-01.dmp"), 2000);
            Make(Path.Combine(p.Windows, "MEMORY.DMP"), 9000);
            Make(Path.Combine(p.Windows, "System32", "kernel32.dll"), 9000);
            Make(Path.Combine(root, "Windows.old", "Windows", "x.dll"), 3000);

            // A link in the temp folder to your documents, and a folder in temp holding such a link: never followed.
            var docs = Path.Combine(root, "Documents");
            Make(Path.Combine(docs, "precious.docx"), 4000);
            Directory.CreateSymbolicLink(Path.Combine(p.Temp, "link-to-docs"), docs);
            Directory.CreateDirectory(Path.Combine(p.Temp, "holder"));
            Directory.CreateSymbolicLink(Path.Combine(p.Temp, "holder", "inner-link"), docs);
            Old(Path.Combine(p.Temp, "holder"));

            var spots = Cleanup.Spots(p);
            var now = DateTime.Now;
            Measured M(string id) => Cleanup.Measure(spots.Single(s => s.Id == id), now);

            var temp = M("temp");
            Equal(600L, temp.Bytes, "temporary files untouched for a day (a file, and a folder of two)");
            Equal(1, temp.TooNew, "a file changed just now is left");
            Check(!temp.Items.Any(i => i.Path.Contains("link-to-docs") || i.Path.Contains("holder")), "links, and folders holding links, are left alone");
            Equal(1500L, M("edge").Bytes, "the cache of every Edge profile, not its history or passwords");
            Equal(400L, M("firefox").Bytes, "Firefox's cache, not its history");
            Equal(600L, M("kudubrowse").Bytes, "KUDUBROWSE's page cache, not its passwords");
            Equal(800L, M("thumbnails").Bytes, "only the picture previews");
            Equal(0L, M("chrome").Bytes, "no Chrome: nothing");
            Equal(5000L, M("updates").Bytes, "downloaded updates");
            Equal(11000L, M("dumps").Bytes, "crash dumps, and the single memory dump");
            Equal(3000L, M("windowsold").Bytes, "Windows.old is measured");
            Check(spots.Single(s => s.Id == "windowsold").Way == CleanWay.WindowsCleanup, "but only Windows' cleanup removes it");
            Check(spots.Where(s => s.Way == CleanWay.RecycleBin).All(s => !s.NeedsAdmin) && spots.Where(s => s.Way != CleanWay.RecycleBin).All(s => s.NeedsAdmin), "only Windows-wide ones need administrator rights");
            Check(!Cleanup.Belongs(spots.Single(s => s.Id == "temp"), p.Temp), "a spot's folder itself is never cleaned");
            Check(!Cleanup.Belongs(spots.Single(s => s.Id == "updates"), Path.Combine(p.Windows, "System32", "kernel32.dll")), "nothing outside the known folders");
        }

        /// <summary>
        /// Cleaning removes only what's inside the spots, leaves files in use, keeps the spot's folder, and retries a
        /// failed batch one by one.
        /// </summary>
        /// <summary>Your Downloads folder: old setup files, and files downloaded more than once (exact copies only).</summary>
        private static void TestDownloadsCleanup()
        {
            var p = FakePc(out var root);
            var d = p.Downloads;
            var old = DateTime.Now.AddDays(-60);
            Make(Path.Combine(d, "OldSetup.exe"), 3000, old);
            Make(Path.Combine(d, "office.MSI"), 2000, old);
            Make(Path.Combine(d, "ubuntu.iso"), 9000, old);
            Make(Path.Combine(d, "NewSetup.exe"), 3100, DateTime.Now.AddDays(-3)); // downloaded this week: may not be installed yet
            Make(Path.Combine(d, "letter.pdf"), 400, old);                         // not a setup file
            Make(Path.Combine(d, "Tools", "inner.exe"), 500, old);                 // in a folder of its own: left
            Old(Path.Combine(d, "Tools"));

            File.WriteAllText(Path.Combine(d, "report.pdf"), "the same report");
            File.WriteAllText(Path.Combine(d, "report (1).pdf"), "the same report");
            File.WriteAllText(Path.Combine(d, "report (2).pdf"), "the same report");
            File.WriteAllText(Path.Combine(d, "photo (1).jpg"), "first photo..");  // same size as photo.jpg, other contents
            File.WriteAllText(Path.Combine(d, "photo.jpg"), "other photo..");
            File.WriteAllText(Path.Combine(d, "notes.txt"), "kept once, the oldest");
            File.WriteAllText(Path.Combine(d, "notes-copy.txt"), "kept once, the oldest");
            File.SetLastWriteTime(Path.Combine(d, "notes.txt"), DateTime.Now.AddDays(-5));
            File.SetCreationTime(Path.Combine(d, "notes.txt"), DateTime.Now.AddDays(-5));

            var spots = Cleanup.Spots(p);
            var installers = spots.Single(s => s.Id == "installers");
            var copies = spots.Single(s => s.Id == "downloadcopies");
            Check(!installers.StartsTicked && !copies.StartsTicked && spots.Where(s => s.Id != "installers" && s.Id != "downloadcopies").All(s => s.StartsTicked),
                "the Downloads kinds aren't ticked to start with; the others are as they were");
            Check(installers.Way == CleanWay.RecycleBin && copies.Way == CleanWay.RecycleBin, "both go to the Recycle Bin");

            var setup = Cleanup.Measure(installers, DateTime.Now);
            Equal("office.MSI, OldSetup.exe, ubuntu.iso", string.Join(", ", setup.Items.Select(i => Path.GetFileName(i.Path)).OrderBy(n => n, StringComparer.OrdinalIgnoreCase)),
                "setup files older than a month, whatever the letters' case; not new ones, other files or files in folders");
            Equal(1, setup.TooNew, "the new setup file is counted as left");

            var dup = Cleanup.Measure(copies, DateTime.Now);
            Equal("notes-copy.txt, report (1).pdf, report (2).pdf", string.Join(", ", dup.Items.Select(i => Path.GetFileName(i.Path))),
                "only exact copies: the first of each stays, files of the same size with other contents aren't copies");
            Check(dup.Items.All(i => i.CopyOf != null && File.Exists(i.CopyOf)), "each copy knows the file it copies");
            Equal(Path.Combine(d, "report.pdf"), dup.Items.First(i => i.Path.EndsWith("(1).pdf")).CopyOf, "the name not like a copy's is kept");
            Equal(Path.Combine(d, "notes.txt"), dup.Items.Single(i => i.Path.EndsWith(".txt")).CopyOf, "the copy-like name goes");

            var bin = Path.Combine(root, "Recycle Bin");
            Directory.CreateDirectory(bin);
            bool Recycle(IList<string> paths)
            {
                foreach (var path in paths) if (File.Exists(path)) File.Move(path, Path.Combine(bin, Guid.NewGuid().ToString("N")));
                return true;
            }
            // The original went in the meantime: its copies are kept, so one of them is left.
            File.Delete(Path.Combine(d, "notes.txt"));
            var result = Cleanup.Clean(new[] { setup, dup, Cleanup.Measure(installers, DateTime.Now) }, Recycle, null, System.Threading.CancellationToken.None);
            Equal(14000L + 30, result.Freed, "the setup files and the report's two copies, each counted once");
            Check(File.Exists(Path.Combine(d, "report.pdf")) && !File.Exists(Path.Combine(d, "report (1).pdf")) && !File.Exists(Path.Combine(d, "report (2).pdf")), "one report stays");
            Check(File.Exists(Path.Combine(d, "notes-copy.txt")), "a copy whose original is gone stays");
            Check(File.Exists(Path.Combine(d, "NewSetup.exe")) && File.Exists(Path.Combine(d, "letter.pdf")) && File.Exists(Path.Combine(d, "Tools", "inner.exe"))
                && File.Exists(Path.Combine(d, "photo.jpg")) && File.Exists(Path.Combine(d, "photo (1).jpg")), "everything else is left");
            Equal(5, Directory.GetFiles(bin).Length, "they went to the Recycle Bin");
        }

        private static void TestSafeToCleanCleans()
        {
            var p = FakePc(out var root);
            Make(Path.Combine(p.Temp, "a.tmp"), 100);
            Make(Path.Combine(p.Temp, "in-use.tmp"), 70);
            Make(Path.Combine(p.Temp, "folder", "b.tmp"), 30);
            Old(Path.Combine(p.Temp, "folder"));
            Make(Path.Combine(p.Windows, "SoftwareDistribution", "Download", "x", "u.cab"), 5000);
            Old(Path.Combine(p.Windows, "SoftwareDistribution", "Download", "x"));
            var bin = Path.Combine(root, "Recycle Bin");
            Directory.CreateDirectory(bin);
            var batches = new List<int>();
            // Stands in for the Recycle Bin: moves things into a folder; a file "in use" makes its batch fail.
            bool Recycle(IList<string> paths)
            {
                batches.Add(paths.Count);
                var ok = true;
                foreach (var path in paths)
                {
                    if (path.EndsWith("in-use.tmp")) { ok = false; continue; }
                    var to = Path.Combine(bin, Guid.NewGuid().ToString("N"));
                    if (Directory.Exists(path)) Directory.Move(path, to);
                    else if (File.Exists(path)) File.Move(path, to);
                }
                return ok;
            }
            var spots = Cleanup.Spots(p);
            var measured = spots.Where(s => s.Id == "temp" || s.Id == "updates").Select(s => Cleanup.Measure(s, DateTime.Now)).ToList();
            var steps = new List<long>();
            var result = Cleanup.Clean(measured, Recycle, steps.Add, System.Threading.CancellationToken.None);
            Equal(5130L, result.Freed, "everything but the file in use");
            Equal(new[] { Path.Combine(p.Temp, "in-use.tmp") }.First(), result.Skipped.Single(), "the file in use is skipped, alone");
            Check(File.Exists(Path.Combine(p.Temp, "in-use.tmp")), "and left where it was");
            Check(!File.Exists(Path.Combine(p.Temp, "a.tmp")) && !Directory.Exists(Path.Combine(p.Temp, "folder")), "the rest is gone from temp");
            Equal(2, Directory.GetFileSystemEntries(bin).Length, "your own files went to the Recycle Bin (a file and a folder)");
            Check(Directory.Exists(p.Temp), "the temp folder itself stays");
            Check(!Directory.Exists(Path.Combine(p.Windows, "SoftwareDistribution", "Download", "x")) && Directory.Exists(Path.Combine(p.Windows, "SoftwareDistribution", "Download")),
                "Windows-wide leftovers deleted for good, their folder kept");
            Check(batches[0] == 3 && batches.Skip(1).All(n => n == 1), "one batch, then one by one after it failed: " + string.Join(",", batches));
            Check(steps.Count > 0 && steps.Last() == result.Freed, "progress up to what was freed");

            // An item that isn't in the spot's folders is never touched, even if it's in the list.
            var outside = Make(Path.Combine(root, "Documents", "mine.docx"), 10);
            var forged = new Measured { Spot = spots.Single(s => s.Id == "updates") };
            forged.Items.Add(new CleanItem { Path = outside, Bytes = 10, Files = 1 });
            Cleanup.Clean(new[] { forged }, Recycle, null, System.Threading.CancellationToken.None);
            Check(File.Exists(outside), "a file outside the known folders stays");
        }

        /// <summary>Portable mode: settings and files next to the app.</summary>
        private static void TestPortable() => PortableTests.Run();

        /// <summary>Counts a check, writing what failed.</summary>
        private static void Check(bool condition, string what)
        {
            if (!condition) throw new Exception("Check failed: " + what);
        }

        /// <summary>Checks two values are equal, writing both when they aren't.</summary>
        private static void Equal<T>(T expected, T actual, string what)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new Exception($"{what}: expected {expected}, got {actual}");
        }

        /// <summary>The item with this name in a folder.</summary>
        private static Node Child(Node folder, string name) => folder.Children.Single(c => c.Name == name);

        // ================================================================== fast scan (file index)

        /// <summary>The image's cluster size.</summary>
        private const int C = NtfsImage.Cluster;

        /// <summary>A new record for the image.</summary>
        private static NtfsImage.Record R(long n, bool dir = false, int seq = 1) => new NtfsImage.Record { Number = n, InUse = true, Directory = dir, Sequence = seq };

        /// <summary>A non-resident attribute the way NTFS writes compressed or sparse ones: with the "really used" size at 0x40.</summary>
        private static byte[] CompressedData(long lcn, long clusters, long dataSize, long usedBytes)
        {
            var runs = NtfsImage.EncodeRuns(new[] { (lcn, clusters) });
            var length = (0x48 + runs.Length + 7) & ~7;
            var a = new byte[length];
            BitConverter.GetBytes(0x80).CopyTo(a, 0);
            BitConverter.GetBytes(length).CopyTo(a, 4);
            a[8] = 1;
            BitConverter.GetBytes((ushort)0x48).CopyTo(a, 10);
            BitConverter.GetBytes((ushort)0x0001).CopyTo(a, 12); // compressed
            BitConverter.GetBytes(clusters - 1).CopyTo(a, 24);
            BitConverter.GetBytes((ushort)0x48).CopyTo(a, 32);
            BitConverter.GetBytes((ushort)4).CopyTo(a, 34);
            BitConverter.GetBytes(clusters * C).CopyTo(a, 40);
            BitConverter.GetBytes(dataSize).CopyTo(a, 48);
            BitConverter.GetBytes(dataSize).CopyTo(a, 56);
            BitConverter.GetBytes(usedBytes).CopyTo(a, 0x40);
            runs.CopyTo(a, 0x48);
            return a;
        }

        /// <summary>Scans a made-up NTFS image the fast way.</summary>
        private static ScanResult FastScanOfTestDrive()
        {
            var img = new NtfsImage();

            var photos = R(20, dir: true);
            photos.Attributes.Add(NtfsImage.StandardInformation(0x10));
            photos.Attributes.Add(NtfsImage.FileName(5, 5, "Photos"));
            photos.Attributes.Add(NtfsImage.NonResident(0xA0, new[] { (60L, 1L) }, C, name: "$I30"));
            img.Add(photos);

            var a = R(21);
            a.Attributes.Add(NtfsImage.StandardInformation());
            a.Attributes.Add(NtfsImage.FileName(20, 1, "a.jpg"));
            a.Attributes.Add(NtfsImage.NonResident(0x80, new[] { (61L, 3L) }, 10000));
            img.Add(a);

            var tiny = R(22);
            tiny.Attributes.Add(NtfsImage.StandardInformation());
            tiny.Attributes.Add(NtfsImage.FileName(20, 1, "tiny.txt"));
            tiny.Attributes.Add(NtfsImage.Resident(0x80, new byte[50]));
            img.Add(tiny);

            var y2026 = R(23, dir: true);
            y2026.Attributes.Add(NtfsImage.StandardInformation(0x10));
            y2026.Attributes.Add(NtfsImage.FileName(20, 1, "2026"));
            img.Add(y2026);

            var b = R(24);
            b.Attributes.Add(NtfsImage.StandardInformation());
            b.Attributes.Add(NtfsImage.FileName(23, 1, "b.jpg"));
            b.Attributes.Add(NtfsImage.FileName(20, 1, "copy of b.jpg")); // a hard link in Photos
            b.Attributes.Add(NtfsImage.NonResident(0x80, new[] { (64L, 2L) }, 8000));
            img.Add(b);

            var longName = R(25);
            longName.Attributes.Add(NtfsImage.StandardInformation());
            longName.Attributes.Add(NtfsImage.FileName(5, 5, "LONGFI~1.DOC", 2));
            longName.Attributes.Add(NtfsImage.FileName(5, 5, "Long file name.docx", 1));
            longName.Attributes.Add(NtfsImage.Resident(0x80, new byte[100]));
            img.Add(longName);

            var compressed = R(26);
            compressed.Attributes.Add(NtfsImage.StandardInformation(0x800));
            compressed.Attributes.Add(NtfsImage.FileName(5, 5, "compressed.log"));
            compressed.Attributes.Add(CompressedData(70, 10, 40000, 2 * C));
            img.Add(compressed);

            var deleted = new NtfsImage.Record { Number = 27, InUse = false };
            deleted.Attributes.Add(NtfsImage.FileName(5, 5, "deleted.txt"));
            deleted.Attributes.Add(NtfsImage.NonResident(0x80, new[] { (90L, 5L) }, 20000));
            img.Add(deleted);

            var ads = R(28);
            ads.Attributes.Add(NtfsImage.StandardInformation());
            ads.Attributes.Add(NtfsImage.FileName(5, 5, "with stream.txt"));
            ads.Attributes.Add(NtfsImage.Resident(0x80, new byte[10]));
            ads.Attributes.Add(NtfsImage.NonResident(0x80, new[] { (95L, 1L) }, 3000, name: "Zone.Identifier"));
            img.Add(ads);

            var orphan = R(29);
            orphan.Attributes.Add(NtfsImage.StandardInformation());
            orphan.Attributes.Add(NtfsImage.FileName(40, 1, "orphan.bin"));
            orphan.Attributes.Add(NtfsImage.Resident(0x80, new byte[7]));
            img.Add(orphan);

            var stale = R(30);
            stale.Attributes.Add(NtfsImage.StandardInformation());
            stale.Attributes.Add(NtfsImage.FileName(23, 9, "stale parent.bin"));
            stale.Attributes.Add(NtfsImage.Resident(0x80, new byte[3]));
            img.Add(stale);

            var split = R(31);
            split.Attributes.Add(NtfsImage.StandardInformation());
            split.Attributes.Add(NtfsImage.AttributeList((0x30, 31, 0), (0x80, 32, 0)));
            split.Attributes.Add(NtfsImage.FileName(23, 1, "big split.iso"));
            img.Add(split);
            var extension = new NtfsImage.Record { Number = 32, InUse = true, BaseRecord = 31 };
            extension.Attributes.Add(NtfsImage.NonResident(0x80, new[] { (100L, 5L) }, 20000));
            img.Add(extension);

            var sparse = R(33);
            sparse.Attributes.Add(NtfsImage.StandardInformation(0x200));
            sparse.Attributes.Add(NtfsImage.FileName(5, 5, "sparse.vhd"));
            sparse.Attributes.Add(NtfsImage.NonResident(0x80, new[] { (110L, 2L), (-1L, 100000L) }, 100002L * C, flags: 0x8000));
            img.Add(sparse);

            var path = img.Save(Path.Combine(_root, "test-" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".img"));
            using (var device = new ImageDevice(path))
            {
                Check(MftScanner.IsNtfs(device), "recognised as NTFS");
                return MftScanner.Scan(device, "T:\\");
            }
        }

        /// <summary>The fast scan gives the right tree, sizes and times.</summary>
        private static void TestFastScanTree()
        {
            var scan = FastScanOfTestDrive();
            var root = scan.Root;
            Equal("T:\\", root.Name, "root name");
            Check(scan.Fast, "fast");
            var photos = Child(root, "Photos");
            var y2026 = Child(photos, "2026");
            Equal(10000L, Child(photos, "a.jpg").Size, "file size");
            Equal(3L * C, Child(photos, "a.jpg").Alloc, "space on disk");
            Equal(50L, Child(photos, "tiny.txt").Size, "small file size");
            Equal(0L, Child(photos, "tiny.txt").Alloc, "a file inside the index takes no clusters");
            Equal(8000L, Child(y2026, "b.jpg").Size, "hard-linked file");
            Equal(2L * C, Child(y2026, "b.jpg").Alloc, "first name counts the space");
            var link = Child(photos, "copy of b.jpg");
            Check(link.Has(NodeFlags.HardLink) && link.Size == 8000 && link.Alloc == 0, "second name: same size, no extra space");
            Check(root.Children.Any(c => c.Name == "Long file name.docx") && root.Children.All(c => c.Name != "LONGFI~1.DOC"), "long name used, not the 8.3 one");
            var compressed = Child(root, "compressed.log");
            Check(compressed.Size == 40000 && compressed.Alloc == 2 * C, $"compressed: size 40000, uses 8 KB ({compressed.Size}, {compressed.Alloc})");
            Check(root.Children.All(c => c.Name != "deleted.txt"), "deleted files aren't counted");
            var ads = Child(root, "with stream.txt");
            Check(ads.Size == 10 && ads.Alloc == C, "alternate data stream counts as space, not size");
            var lost = Child(root, "(Files without a folder)");
            Check(lost.Children.Any(c => c.Name == "orphan.bin") && lost.Children.Any(c => c.Name == "stale parent.bin"), "files whose folder is gone");
            var split = Child(y2026, "big split.iso");
            Check(split.Size == 20000 && split.Alloc == 5 * C, "size from an extension record");
            var sparse = Child(root, "sparse.vhd");
            Check(sparse.Size == 100002L * C && sparse.Alloc == 2 * C, $"sparse: only the clusters really there count ({sparse.Alloc})");
            Check(Child(root, "$MFT").Alloc == NtfsImage.MftRecords * NtfsImage.RecordSize, "the file index itself is counted");

            Equal(C + 3L * C + 0 + 0 + 2L * C + 5L * C, photos.Alloc, "folder total includes its own index and everything inside");
            Equal(10000L + 50 + 8000 + 8000 + 20000, photos.Size, "folder size (the hard link shows its size too, like File Explorer)");
            Equal(5, photos.Files, "files in Photos (with the hard link)");
            Equal(1, photos.Folders, "folders in Photos");
            Equal(root.Children.Sum(c => c.Alloc), root.Alloc, "root total");
            Equal(root.Children.Sum(c => c.IsDir ? c.Files : 1), root.Files, "root file count");
        }

        // ================================================================== folder listing

        /// <summary>Makes a folder tree for the tests.</summary>
        private static string MakeTree()
        {
            var dir = Path.Combine(_root, "tree-" + Guid.NewGuid().ToString("N").Substring(0, 6));
            void Put(string relative, int bytes)
            {
                var p = Path.Combine(dir, relative.Replace('\\', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(p));
                File.WriteAllBytes(p, new byte[bytes]);
                File.SetLastWriteTimeUtc(p, new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(bytes % 300));
            }
            Put(@"Videos\holiday.mp4", 900_000);
            Put(@"Videos\clip.mp4", 300_000);
            Put(@"Docs\report.pdf", 50_000);
            Put(@"Docs\notes.txt", 1_000);
            Put(@"Docs\Old\2019\tax.pdf", 20_000);
            Put(@"empty.txt", 0);
            Directory.CreateDirectory(Path.Combine(dir, "Empty folder"));
            return dir;
        }

        /// <summary>The usual scan gives the right tree and sizes.</summary>
        private static void TestFolderScan()
        {
            var dir = MakeTree();
            var progress = new ScanProgress();
            var scan = FolderScanner.Scan(dir, progress);
            var root = scan.Root;
            Equal(1_271_000L, root.Size, "total size");
            Equal(6, root.Files, "files");
            Equal(5, root.Folders, "folders");
            Equal(6L, progress.Files, "progress files");
            Equal(1_271_000L, progress.Bytes, "progress bytes");
            var docs = Child(root, "Docs");
            Equal(71_000L, docs.Size, "folder size");
            Equal(3, docs.Files, "files in Docs");
            Equal(2, docs.Folders, "folders in Docs");
            Equal(4096L, Child(docs, "notes.txt").Alloc, "space is whole clusters");
            Equal(0L, Child(root, "Empty folder").Mtime, "a folder with no files has no date");
            Equal(0L, Child(root, "empty.txt").Alloc, "empty file takes nothing");
            Check(root.Children.All(c => !c.IsDir || c.Has(NodeFlags.Listed)), "every folder listed");
            Equal(new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(900_000 % 300).Ticks, Child(root, "Videos").Mtime, "folder date is its newest file");
            Equal(dir + Path.DirectorySeparatorChar + "Docs" + Path.DirectorySeparatorChar + "Old", Child(docs, "Old").Path, "full path");
            Equal(Child(docs, "Old"), Queries.Find(root, Path.Combine(dir, "Docs", "Old")), "find by path");
            Equal(2, scan.Types.All.Single(t => t.Extension == ".pdf").Count, "file types counted");
            Check(scan.Types.All.Single(t => t.Extension == ".mp4").Color == 0, "biggest type gets the first colour");
            Equal("Video", scan.Types.All.Single(t => t.Extension == ".mp4").Group, "group");
        }

        /// <summary>Links to other folders aren't followed.</summary>
        private static void TestFolderLinksNotFollowed()
        {
            if (Paths.IsWindows) return; // the Windows self-test checks junctions
            var dir = MakeTree();
            Directory.CreateSymbolicLink(Path.Combine(dir, "link to Docs"), Path.Combine(dir, "Docs"));
            var scan = FolderScanner.Scan(dir);
            var link = Child(scan.Root, "link to Docs");
            Check(link.Has(NodeFlags.Link) && link.Children.Count == 0 && link.Size == 0, "a link isn't followed");
            Equal(1_271_000L, scan.Root.Size, "nothing counted twice");
        }

        /// <summary>A missing folder says so.</summary>
        private static void TestMissingFolder()
        {
            try
            {
                FolderScanner.Scan(Path.Combine(_root, "no such folder"));
                throw new Exception("accepted");
            }
            catch (DirectoryNotFoundException) { }
        }

        // ================================================================== queries

        /// <summary>The largest files and finding work.</summary>
        private static void TestLargestAndSearch()
        {
            var scan = FolderScanner.Scan(MakeTree());
            var largest = Queries.Largest(scan.Root, 3, false);
            Check(largest.Select(n => n.Name).SequenceEqual(new[] { "holiday.mp4", "clip.mp4", "report.pdf" }), "largest: " + string.Join(", ", largest.Select(n => n.Name)));

            List<string> Names(SearchQuery q) => Queries.Search(scan.Root, q, out _).Select(n => n.Name).ToList();
            Check(Names(new SearchQuery { Text = "*.pdf", OnDisk = false }).SequenceEqual(new[] { "report.pdf", "tax.pdf" }), "wildcard");
            Check(Names(new SearchQuery { Text = "OLI" }).SequenceEqual(new[] { "holiday.mp4" }), "part of a name, any case");
            Check(Names(new SearchQuery { Text = "*.mp4; *.txt", OnDisk = false, MinSize = 1 }).SequenceEqual(new[] { "holiday.mp4", "clip.mp4", "notes.txt" }), "several patterns and a minimum size");
            Check(Names(new SearchQuery { Kind = FindKind.Folders, OnDisk = false }).First() == "Videos", "folders only");
            Equal(6, Names(new SearchQuery { Kind = FindKind.Files }).Count, "files only");
            var old = Names(new SearchQuery { Kind = FindKind.Files, ChangedBefore = new DateTime(2024, 1, 2) });
            Check(old.OrderBy(n => n).SequenceEqual(new[] { "clip.mp4", "empty.txt", "holiday.mp4" }), "changed before: " + string.Join(", ", old));
            Queries.Search(scan.Root, new SearchQuery { Limit = 2 }, out var total);
            Equal(11, total, "total matches counted beyond the limit");
        }

        /// <summary>Removing an item updates the totals above it.</summary>
        private static void TestRemoveUpdatesTotals()
        {
            var scan = FolderScanner.Scan(MakeTree());
            var root = scan.Root;
            var docs = Child(root, "Docs");
            var old = Child(docs, "Old");
            Queries.Remove(scan, old);
            Equal(51_000L, docs.Size, "folder size after delete");
            Equal(2, docs.Files, "files after delete");
            Equal(0, docs.Folders, "folders after delete");
            Equal(1_251_000L, root.Size, "root size after delete");
            Equal(5, root.Files, "root files after delete");
            Equal(3, root.Folders, "root folders after delete");
            Check(old.Has(NodeFlags.Deleted) && !docs.Children.Contains(old), "removed from the tree");
            Equal(1, scan.Types.All.Single(t => t.Extension == ".pdf").Count, "file types after delete");
            Queries.Remove(scan, Child(Child(root, "Videos"), "clip.mp4"));
            Equal(1, scan.Types.All.Single(t => t.Extension == ".mp4").Count, "file delete");
            Equal(900_000L, Child(root, "Videos").Size, "file delete size");
        }

        // ================================================================== treemap

        /// <summary>The treemap's tiles fill their space, without overlaps.</summary>
        private static void TestTreemapLayout()
        {
            var sizes = new List<double> { 500, 250, 120, 60, 40, 20, 6, 3, 1 };
            foreach (var (w, h) in new[] { (800.0, 400.0), (300.0, 700.0), (100.0, 100.0) })
            {
                var rects = Treemap.Layout(sizes, 10, 20, w, h);
                Equal(sizes.Count, rects.Count, "one rectangle each");
                var total = sizes.Sum();
                for (var i = 0; i < sizes.Count; i++)
                {
                    var r = rects[i];
                    var expected = sizes[i] / total * w * h;
                    Check(Math.Abs(r.W * r.H - expected) < expected * 1e-6 + 1e-6, $"area of {i} matches its size ({r.W * r.H} vs {expected})");
                    Check(r.X >= 10 - 1e-9 && r.Y >= 20 - 1e-9 && r.X + r.W <= 10 + w + 1e-6 && r.Y + r.H <= 20 + h + 1e-6, $"rectangle {i} inside the space");
                }
                for (var i = 0; i < rects.Count; i++)
                for (var j = i + 1; j < rects.Count; j++)
                {
                    var a = rects[i];
                    var b = rects[j];
                    var overlap = Math.Max(0, Math.Min(a.X + a.W, b.X + b.W) - Math.Max(a.X, b.X)) * Math.Max(0, Math.Min(a.Y + a.H, b.Y + b.H) - Math.Max(a.Y, b.Y));
                    Check(overlap < 1e-6, $"rectangles {i} and {j} don't overlap");
                }
                Check(Math.Max(rects[0].W / rects[0].H, rects[0].H / rects[0].W) < 3, "the biggest rectangle is nearly square");
            }
        }

        /// <summary>The treemap is drawn.</summary>
        private static void TestTreemapRender()
        {
            var scan = FolderScanner.Scan(MakeTree());
            var image = Treemap.Render(scan.Root, 400, 300, false, scan.Types);
            Equal(400 * 300, image.Pixels.Length, "pixels");
            var holiday = Child(Child(scan.Root, "Videos"), "holiday.mp4");
            var bounds = image.Bounds(holiday);
            Check(bounds != null, "the biggest file is drawn");
            var t = bounds.Value;
            var share = (double)(t.W * t.H) / (400 * 300);
            Check(Math.Abs(share - 900_000.0 / 1_271_000) < 0.02, $"its area matches its share ({share:0.000})");
            Equal(holiday, image.HitTest(t.X + t.W / 2, t.Y + t.H / 2), "clicking it finds it");
            var pixel = image.Pixels[(t.Y + t.H / 2) * 400 + t.X + t.W / 2];
            Check(((pixel >> 16) & 0xFF) < ((pixel) & 0xFF), "drawn in its type's colour (blue for the biggest type)");
            Check(image.Bounds(Child(Child(Child(scan.Root, "Docs"), "Old"), "2019")) != null, "small items fall back to a drawn folder");
        }

        // ================================================================== v1.1: saved scans, comparing, duplicates, old and empty

        /// <summary>Checks two trees are the same.</summary>
        private static void SameTree(Node a, Node b, string where)
        {
            Equal(a.Name, b.Name, where + " name");
            Equal(a.IsDir, b.IsDir, where + " kind");
            Equal(a.Size, b.Size, where + " size");
            Equal(a.Alloc, b.Alloc, where + " space");
            Equal(a.Mtime, b.Mtime, where + " modified");
            Equal(a.Atime, b.Atime, where + " opened");
            Equal(a.Flags & ~NodeFlags.Listed, b.Flags & ~NodeFlags.Listed, where + " flags");
            if (!a.IsDir) return;
            Equal(a.Files, b.Files, where + " files");
            Equal(a.Folders, b.Folders, where + " folders");
            Equal(a.Children.Count, b.Children.Count, where + " items");
            for (var i = 0; i < a.Children.Count; i++)
            {
                Check(b.Children[i].Parent == b, "parent set");
                SameTree(a.Children[i], b.Children[i], where + "\\" + a.Children[i].Name);
            }
        }

        /// <summary>Scans are saved and opened again the same.</summary>
        private static void TestSaveAndOpenScans()
        {
            foreach (var scan in new[] { FolderScanner.Scan(MakeTree()), FastScanOfTestDrive() })
            {
                scan.DriveTotal = 1000;
                scan.DriveFree = 100;
                var file = Path.Combine(_root, "saved-" + Guid.NewGuid().ToString("N").Substring(0, 6) + SavedScan.Extension);
                SavedScan.Save(scan, file);
                var back = SavedScan.Load(file);
                SameTree(scan.Root, back.Root, "root");
                Equal(scan.Path, back.Path, "path");
                Equal(scan.Fast, back.Fast, "method");
                Equal(scan.Started, back.Started, "date");
                Equal(1000L, back.DriveTotal, "drive size");
                Equal(scan.Types.All.Sum(t => t.Count), back.Types.All.Sum(t => t.Count), "file types");
                var info = SavedScan.ReadInfo(file);
                Equal(scan.Root.Alloc, info.Alloc, "saved summary");
                Equal(scan.Root.Files, info.Files, "saved file count");
                Check(SavedScan.DefaultName(scan).EndsWith(SavedScan.Extension), "file name");
                Check(Queries.Find(back.Root, back.Root.Children[0].Path) == back.Root.Children[0], "paths work after opening");
            }
            File.WriteAllText(Path.Combine(_root, "bad" + SavedScan.Extension), "not a scan");
            try
            {
                SavedScan.Load(Path.Combine(_root, "bad" + SavedScan.Extension));
                throw new Exception("accepted");
            }
            catch (InvalidDataException) { }
            Check(SavedScan.ReadInfo(Path.Combine(_root, "bad" + SavedScan.Extension)) == null, "bad file has no summary");
        }

        /// <summary>Comparing scans finds what grew, shrank, is new and was removed.</summary>
        private static void TestCompareScans()
        {
            var dir = MakeTree();
            var then = FolderScanner.Scan(dir);
            File.WriteAllBytes(Path.Combine(dir, "Videos", "holiday.mp4"), new byte[1_500_000]);       // grew
            File.Delete(Path.Combine(dir, "Videos", "clip.mp4"));                                        // removed
            Directory.CreateDirectory(Path.Combine(dir, "Downloads", "setup"));
            File.WriteAllBytes(Path.Combine(dir, "Downloads", "setup", "installer.exe"), new byte[700_000]); // new folder
            File.WriteAllBytes(Path.Combine(dir, "Docs", "notes.txt"), new byte[10]);                     // shrank
            Directory.Delete(Path.Combine(dir, "Docs", "Old"), true);                                      // removed folder
            var now = FolderScanner.Scan(dir);
            var cmp = Comparison.Compare(now, then, false);
            Equal(1_271_000L, cmp.Before, "before");
            Equal(1_271_000L + 600_000 - 300_000 + 700_000 - 990 - 20_000, cmp.After, "after");
            Change Of(params string[] parts) => cmp.Changes.Single(c => c.Path == Path.Combine(new[] { dir }.Concat(parts).ToArray()));
            Equal(ChangeKind.New, Of("Downloads").Kind, "new folder listed once");
            Check(cmp.Changes.All(c => !c.Path.Contains("installer.exe")), "not what's inside a new folder");
            Equal(700_000L, Of("Downloads").Delta, "new folder size");
            Equal(ChangeKind.Grew, Of("Videos", "holiday.mp4").Kind, "grew");
            Equal(600_000L, Of("Videos", "holiday.mp4").Delta, "growth");
            Equal(ChangeKind.Removed, Of("Videos", "clip.mp4").Kind, "removed file");
            Equal(-300_000L, Of("Videos", "clip.mp4").Delta, "removed size");
            Equal(ChangeKind.Removed, Of("Docs", "Old").Kind, "removed folder");
            Equal(ChangeKind.Shrank, Of("Docs", "notes.txt").Kind, "shrank");
            Equal(ChangeKind.Grew, Of("Videos").Kind, "folder total grew");
            Equal(Of("Downloads"), cmp.Changes[0], "biggest change first");
            Check(cmp.Changes.All(c => c.Path != Path.Combine(dir, "Docs", "report.pdf")), "unchanged files aren't listed");
        }

        /// <summary>Duplicates are found and only real copies grouped.</summary>
        private static void TestDuplicates()
        {
            var dir = Path.Combine(_root, "dups-" + Guid.NewGuid().ToString("N").Substring(0, 6));
            void Put(string relative, byte[] data)
            {
                var p = Path.Combine(dir, relative.Replace('\\', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(p));
                File.WriteAllBytes(p, data);
            }
            byte[] Bytes(int length, int seed)
            {
                var b = new byte[length];
                new Random(seed).NextBytes(b);
                return b;
            }
            var photo = Bytes(200_000, 1);
            Put(@"a\photo.jpg", photo);
            Put(@"b\photo copy.jpg", photo);
            Put(@"c\deep\photo (2).jpg", photo);
            Put(@"same size 1.bin", Bytes(200_000, 2));          // same size, different contents
            var tail1 = Bytes(150_000, 3);
            var tail2 = (byte[])tail1.Clone();
            tail2[149_999] ^= 0xFF;                               // same first 64 KB, different end
            Put(@"tail 1.bin", tail1);
            Put(@"tail 2.bin", tail2);
            var small = Bytes(100, 4);
            Put(@"small 1.txt", small);
            Put(@"x\small 2.txt", small);
            Put(@"empty 1.txt", new byte[0]);
            Put(@"empty 2.txt", new byte[0]);

            var scan = FolderScanner.Scan(dir);
            var progress = new DuplicateProgress();
            var groups = Duplicates.Find(scan.Root, 1, progress);
            Equal(2, groups.Count, "two groups: " + string.Join(" | ", groups.Select(g => string.Join(", ", g.Files.Select(f => f.Name)))));
            Equal(3, groups[0].Files.Count, "three copies of the photo");
            Equal(400_000L, groups[0].Wasted, "space wasted by the extra copies");
            Check(groups[0].Files.All(f => f.Name.StartsWith("photo")), "the photos");
            Check(groups[1].Files.All(f => f.Name.StartsWith("small")), "the small files");
            Check(progress.BytesRead > 0 && progress.Unreadable == 0, "read the files");
            Equal(1, Duplicates.Find(scan.Root, 1000).Count, "a minimum size leaves out small files");
        }

        // ================================================================== photos that look alike

        /// <summary>A made-up picture's pixels: waves of colour (the other picture is another one), with grain when asked.</summary>
        private static byte[] Picture(int width, int height, bool other = false, int grain = 0, int seed = 1)
        {
            var pixels = new byte[width * height * 4];
            var random = new Random(seed);
            for (var y = 0; y < height; y++)
                for (var x = 0; x < width; x++)
                {
                    double u = (double)x / width, v = (double)y / height, r, g, b;
                    if (other)
                    {
                        r = 40 + 200 * v;
                        g = 120 + 100 * Math.Sin(6 * Math.PI * u);
                        b = 220 - 150 * u * v;
                    }
                    else
                    {
                        r = 128 + 110 * Math.Sin(3 * Math.PI * u) * Math.Cos(2 * Math.PI * v);
                        g = 128 + 90 * Math.Cos(2 * Math.PI * u + 1) * Math.Sin(3 * Math.PI * v);
                        b = 128 + 80 * Math.Sin(5 * Math.PI * u * v);
                    }
                    var n = grain == 0 ? 0 : random.Next(-grain, grain + 1);
                    var i = (y * width + x) * 4;
                    pixels[i] = (byte)Math.Max(0, Math.Min(255, b + n));
                    pixels[i + 1] = (byte)Math.Max(0, Math.Min(255, g + n));
                    pixels[i + 2] = (byte)Math.Max(0, Math.Min(255, r + n));
                    pixels[i + 3] = 255;
                }
            return pixels;
        }

        /// <summary>The same picture at another size or with grain gets (nearly) the same fingerprint; another doesn't.</summary>
        private static void TestPhotoFingerprints()
        {
            var big = LookAlike.Fingerprint(Picture(900, 600), 900, 600);
            var small = LookAlike.Fingerprint(Picture(96, 64), 96, 64);
            var grainy = LookAlike.Fingerprint(Picture(300, 200, grain: 20), 300, 200);
            var other = LookAlike.Fingerprint(Picture(900, 600, other: true), 900, 600);
            Check(LookAlike.Usable(big) && LookAlike.Usable(other), "real pictures have usable fingerprints");
            Check(LookAlike.Distance(big, small) <= 2, "a smaller copy: " + LookAlike.Distance(big, small) + " bits differ");
            Check(LookAlike.Distance(big, grainy) <= LookAlike.MaxDistance, "a grainy copy: " + LookAlike.Distance(big, grainy) + " bits differ");
            Check(LookAlike.Distance(big, other) > 12, "another picture: " + LookAlike.Distance(big, other) + " bits differ");

            var flat = new byte[50 * 40 * 4];
            for (var i = 0; i < flat.Length; i++) flat[i] = 200;
            var even = LookAlike.Fingerprint(flat, 50, 40);
            Equal(1UL << 63, even, "an even picture gets a fingerprint of its own (0 means unread)");
            Check(!LookAlike.Usable(even) && !LookAlike.Usable(0), "an even picture, or an unread one, isn't compared");
            Equal(0UL, LookAlike.Fingerprint(null, 10, 10), "no pixels: unread");
            Equal(0UL, LookAlike.Fingerprint(new byte[16], 10, 10), "too few pixels: unread");
            Equal(4, LookAlike.Distance(0b1111UL, 0), "bits counted");
        }

        /// <summary>Photos are grouped when they're the same picture; the one with the most detail is the one to keep.</summary>
        private static void TestLookAlikeGroups()
        {
            var dir = Path.Combine(_root, "looks-" + Guid.NewGuid().ToString("N").Substring(0, 6));
            var names = new (string Name, int Size)[]
            {
                ("sunset.jpg", 300_000), ("Sent/IMG-20240301-WA0001.jpg", 60_000), ("sunset.png", 900_000), ("sunset wide.jpg", 280_000),
                ("party/a.jpg", 200_000), ("party/b.jpg", 200_000), ("party/c.jpg", 150_000),
                ("cat.jpg", 100_000), ("cat (2).jpg", 100_000), ("black.jpg", 40_000), ("black 2.jpg", 40_000), ("beach.jpg", 250_000)
            };
            foreach (var (name, size) in names) Make(Path.Combine(dir, name), size);
            var scan = FolderScanner.Scan(dir);
            Node N(string name) => Queries.Files(scan.Root).Single(f => f.Path == Path.Combine(dir, name.Replace('/', Path.DirectorySeparatorChar)));

            var look = LookAlike.Fingerprint(Picture(900, 600), 900, 600);
            ulong Near(int bits) { var l = look; for (var i = 0; i < bits; i++) l ^= 1UL << (i * 9 % 64); return l; }
            var day = new DateTime(2024, 3, 1, 18, 30, 0);
            var catLook = LookAlike.Fingerprint(Picture(400, 300, other: true), 400, 300);
            var partyLook = ~look & 0x00FF_FF00_FF00_FF00UL | 0x0F0F_0000_0000_00F0UL;
            Check(LookAlike.Usable(partyLook) && LookAlike.Distance(partyLook, look) > 8 && LookAlike.Distance(partyLook, catLook) > 8, "the party photos look like neither");
            var photos = new List<Photo>
            {
                new Photo { Node = N("sunset.jpg"), Look = look, Width = 4000, Height = 3000, Taken = day },
                new Photo { Node = N("Sent/IMG-20240301-WA0001.jpg"), Look = Near(2), Width = 1600, Height = 1200 }, // a chat app drops the date
                new Photo { Node = N("sunset.png"), Look = Near(1), Width = 2000, Height = 1500, Taken = day.AddSeconds(1) },
                new Photo { Node = N("sunset wide.jpg"), Look = look, Width = 4000, Height = 2000, Taken = day }, // a crop: another shape
                // The same view on two days, and an undated copy between them: it can't link the two.
                new Photo { Node = N("party/a.jpg"), Look = partyLook, Width = 3000, Height = 2000, Taken = day },
                new Photo { Node = N("party/b.jpg"), Look = partyLook, Width = 3000, Height = 2000, Taken = day.AddDays(1) },
                new Photo { Node = N("party/c.jpg"), Look = partyLook, Width = 1500, Height = 1000 },
                new Photo { Node = N("cat (2).jpg"), Look = catLook, Width = 800, Height = 600 },
                new Photo { Node = N("cat.jpg"), Look = catLook, Width = 800, Height = 600 },
                new Photo { Node = N("black.jpg"), Look = 1UL << 63, Width = 800, Height = 600 },
                new Photo { Node = N("black 2.jpg"), Look = 1UL << 63, Width = 800, Height = 600 },
                new Photo { Node = N("beach.jpg"), Look = LookAlike.Fingerprint(Picture(900, 600, other: true, seed: 3), 900, 600) ^ 0xF0F0_F0F0UL, Width = 4000, Height = 3000 }
            };
            var groups = LookAlike.Find(photos);
            string Show(LookAlikeGroup g) => string.Join(", ", g.Photos.Select(p => p.Node.Name + (p == g.Keep ? "*" : string.Empty)));
            var all = string.Join(" | ", groups.Select(Show));
            Equal(3, groups.Count, "three sets: " + all);

            var sunset = groups.Single(g => g.Photos.Any(p => p.Node.Name == "sunset.jpg"));
            Equal("sunset.jpg*, sunset.png, IMG-20240301-WA0001.jpg", Show(sunset), "the photo, its PNG and the chat copy; the most pixels kept first");
            Equal(960_000L, sunset.Freed, "space freed by keeping the best copy");
            Check(groups.All(g => g.Photos.All(p => p.Node.Name != "sunset wide.jpg")), "a crop isn't the same photo");

            var party = groups.Single(g => g.Photos.Any(p => p.Node.Path.Contains("party")));
            Equal(2, party.Photos.Count, "an undated copy joins only one of two photos taken on different days: " + Show(party));
            Check(party.Photos.Any(p => p.Node.Name == "c.jpg"), "the undated copy is in it");

            var cat = groups.Single(g => g.Photos.Any(p => p.Node.Name == "cat.jpg"));
            Equal("cat.jpg", cat.Keep.Node.Name, "same size and pixels: the name that isn't a copy's is kept");
            Check(groups.All(g => g.Photos.All(p => !p.Node.Name.StartsWith("black"))), "even pictures (all black) aren't compared");
            Equal("sunset.jpg", groups[0].Keep.Node.Name, "the most space freed first");

            Check(LookAlike.LooksLikeCopy("IMG-20240301-WA0001.jpg") && LookAlike.LooksLikeCopy("cat (2).jpg") && LookAlike.LooksLikeCopy("Photo copy.png"), "names of copies");
            Check(!LookAlike.LooksLikeCopy("sunset.jpg") && !LookAlike.LooksLikeCopy("IMG_0001.JPG"), "names of originals");
            Equal(0, LookAlike.Find(new List<Photo>()).Count, "no photos, no sets");
        }

        /// <summary>Only photo files of a fair size are looked at; hidden ones and other files aren't.</summary>
        private static void TestLookAlikeCandidates()
        {
            var dir = Path.Combine(_root, "candidates-" + Guid.NewGuid().ToString("N").Substring(0, 6));
            Make(Path.Combine(dir, "photo.jpg"), 30_000);
            Make(Path.Combine(dir, "PHOTO2.JPEG"), 30_000);
            Make(Path.Combine(dir, "phone", "IMG_1.heic"), 50_000);
            Make(Path.Combine(dir, "notes.txt"), 30_000);
            Make(Path.Combine(dir, "icon.png"), 10_000);
            var hidden = Make(Path.Combine(dir, ".hidden.jpg"), 30_000);
            try { File.SetAttributes(hidden, File.GetAttributes(hidden) | FileAttributes.Hidden); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is PlatformNotSupportedException) { }
            var scan = FolderScanner.Scan(dir);
            var names = LookAlike.Candidates(scan.Root).Select(n => n.Name).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
            Equal("IMG_1.heic, photo.jpg, PHOTO2.JPEG", string.Join(", ", names), "photos of 20 KB or more, not hidden ones or other files");
            Check(LookAlike.IsPhoto("a.webp") && LookAlike.IsPhoto("b.TIFF") && !LookAlike.IsPhoto("c.mp4") && !LookAlike.IsPhoto(null), "kinds of photo");
        }

        /// <summary>Fingerprints are kept for next time, and worked out again when a file changes.</summary>
        private static void TestLookStore()
        {
            var dir = Path.Combine(_root, "store-" + Guid.NewGuid().ToString("N").Substring(0, 6));
            Make(Path.Combine(dir, "a.jpg"), 30_000);
            Make(Path.Combine(dir, "b.jpg"), 40_000);
            Make(Path.Combine(dir, "c.jpg"), 50_000);
            var scan = FolderScanner.Scan(dir);
            Node N(string name) => Queries.Files(scan.Root).Single(f => f.Name == name);
            var file = Path.Combine(dir, "kept", "photo-looks.bin");

            var store = LookStore.Load(file);
            Equal(0, store.Count, "nothing kept yet");
            var taken = new DateTime(2023, 7, 8, 9, 10, 11);
            store.Put(new Photo { Node = N("a.jpg"), Look = 0x1234_5678_9ABC_DEF0UL, Width = 4000, Height = 3000, Taken = taken });
            store.Put(new Photo { Node = N("b.jpg"), Look = 0x0F0F_0F0F_0F0F_0F0FUL, Width = 1600, Height = 1200 });
            store.Put(new Photo { Node = N("c.jpg"), Look = 0 }); // couldn't be read: tried again next time
            Equal(2, store.Count, "two fingerprints kept");
            store.Save(file);
            store.Save(file); // saved again over the first
            Check(!File.Exists(file + ".saving"), "no half-saved file is left");

            var again = LookStore.Load(file);
            Equal(2, again.Count, "read back");
            Check(again.TryGet(N("a.jpg"), out var a) && a.Look == 0x1234_5678_9ABC_DEF0UL && a.Width == 4000 && a.Height == 3000 && a.Taken == taken && a.Node == N("a.jpg"), "a photo's fingerprint, size and date come back");
            Check(again.TryGet(N("b.jpg"), out var b) && b.Taken == null, "no date stays no date");
            Check(!again.TryGet(N("c.jpg"), out _), "an unread photo isn't kept");
            N("b.jpg").Size += 1;
            Check(!again.TryGet(N("b.jpg"), out _), "a changed file is read again");
            N("a.jpg").Mtime += 1;
            Check(!again.TryGet(N("a.jpg"), out _), "a file saved again is read again");

            File.WriteAllBytes(file, new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9 });
            Equal(0, LookStore.Load(file).Count, "a damaged store starts again");
            Equal(0, LookStore.Load(Path.Combine(dir, "none.bin")).Count, "no store yet");
        }

        /// <summary>Folder sizes noted after each scan: what is noted, kept, thinned out, read back and compared.</summary>
        private static void TestSizeHistory()
        {
            const long MB = 1024 * 1024;
            Node Dir(string name, long mb, params Node[] inside)
            {
                var n = new Node { Name = name, Children = new List<Node>(), Alloc = mb * MB, Size = mb * MB - 1000 };
                foreach (var c in inside) { c.Parent = n; n.Children.Add(c); }
                return n;
            }
            Node FileNode(string name, long mb) => new Node { Name = name, Alloc = mb * MB, Size = mb * MB };
            ScanResult Scan(DateTime when, long downloads, long video)
            {
                var root = Dir(@"C:\Users\Ann", 0,
                    Dir("Downloads", downloads, Dir("Installers", downloads - 10), Dir("tiny", 1)),
                    Dir("Videos", video, Dir("2026", video, Dir("Trip", video, Dir("Day 1", video)))),
                    Dir("Small", 2),
                    FileNode("notes.txt", 1));
                var link = Dir("Linked", 900);
                link.Flags = NodeFlags.Link;
                link.Parent = root;
                root.Children.Add(link);
                root.Alloc = root.Children.Where(c => !c.Has(NodeFlags.Link)).Sum(c => c.Alloc);
                root.Size = root.Children.Where(c => !c.Has(NodeFlags.Link)).Sum(c => c.Size);
                return new ScanResult { Root = root, Path = @"C:\Users\Ann\", Started = when };
            }

            // What is noted: the folder scanned, every folder right in it, bigger ones below, three levels at most.
            var t1 = new DateTime(2026, 10, 1, 9, 0, 0, DateTimeKind.Utc);
            var n1 = SizeHistory.Take(Scan(t1, 400, 2000));
            Equal(@"C:\Users\Ann", n1.Root, "the folder scanned, written the same way");
            Equal(t1, n1.When, "when");
            Check(n1.TryGet(@"C:\Users\Ann", out var all) && all.Disk == 2403 * MB, "its size: " + all.Disk / MB);
            Check(n1.TryGet(@"C:\Users\Ann\Small", out _), "a small folder right inside is noted");
            Check(n1.TryGet(@"c:\users\ann\downloads\installers", out var inst) && inst.Disk == 390 * MB, "a big folder below, upper and lower case alike");
            Check(!n1.TryGet(@"C:\Users\Ann\Downloads\tiny", out _), "a small folder below isn't");
            Check(n1.TryGet(@"C:\Users\Ann\Videos\2026\Trip", out _) && !n1.TryGet(@"C:\Users\Ann\Videos\2026\Trip\Day 1", out _), "three levels down, no more");
            Check(!n1.TryGet(@"C:\Users\Ann\Linked", out _) && !n1.TryGet(@"C:\Users\Ann\notes.txt", out _), "no links, no files");
            Check(inst.Measure(false) == 390 * MB - 1000, "both sizes");

            // Kept, read back, and the same time replaced.
            var folder = Path.Combine(_root, "sizes-" + Guid.NewGuid().ToString("N").Substring(0, 6));
            var now = new DateTime(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);
            SizeHistory.Record(n1, now, folder);
            SizeHistory.Record(SizeHistory.Take(Scan(new DateTime(2026, 11, 2, 9, 0, 0, DateTimeKind.Utc), 1500, 2000)), now, folder);
            SizeHistory.Record(SizeHistory.Take(Scan(new DateTime(2026, 11, 30, 8, 0, 0, DateTimeKind.Utc), 5500, 1000)), now, folder);
            SizeHistory.Record(SizeHistory.Take(Scan(new DateTime(2026, 11, 30, 8, 0, 0, DateTimeKind.Utc), 5600, 1000)), now, folder);
            var file = SizeHistory.FileFor(@"c:\users\ann", folder);
            Check(File.Exists(file) && file == SizeHistory.FileFor(@"C:\Users\Ann\", folder), "one file per place");
            var back = SizeHistory.Load(file);
            Equal(3, back.Count, "three times (the same time twice is noted once)");
            SizeHistory.Record(SizeHistory.Take(Scan(new DateTime(2026, 11, 30, 8, 0, 0, DateTimeKind.Utc).AddMilliseconds(400), 5600, 1000)), now, folder);
            Equal(4, SizeHistory.Load(file).Count, "a scan a moment later is noted apart");
            var moment = SizeHistory.Load(file);
            moment.RemoveAt(3);
            SizeHistory.Save(moment, file);
            Equal(3, SizeHistory.Load(file).Count, "(and taken out again for what follows)");
            Check(back[2].TryGet(@"C:\Users\Ann\Downloads", out var dl) && dl.Disk == 5600 * MB && dl.Size == 5600 * MB - 1000, "the later one kept, both sizes");
            Equal(back[0].Folders.Count, n1.Folders.Count, "every folder read back");

            // A folder inside has its own history, also from scans of a folder holding it.
            var notes = SizeHistory.NotesFor(@"C:\Users\Ann\Downloads", folder);
            Equal(3, notes.Count, "Downloads at each time");
            Equal(0, SizeHistory.NotesFor(@"C:\Users\Ann\Downloads\tiny", folder).Count, "a folder too small to follow has none");
            Equal(0, SizeHistory.NotesFor(@"C:\Users\Annie", folder).Count, "a folder with a name that starts the same isn't inside");
            var series = SizeHistory.Series(@"C:\Users\Ann\Downloads", notes);
            Check(series.Select(p => p.Size.Disk / MB).SequenceEqual(new long[] { 400, 1500, 5600 }), "the sizes, oldest first");

            // The time to compare with.
            var nowScan = new DateTime(2026, 11, 30, 18, 0, 0, DateTimeKind.Utc);
            Equal(new DateTime(2026, 11, 30, 8, 0, 0, DateTimeKind.Utc), SizeHistory.Before(notes, nowScan.AddSeconds(-1), nowScan).When, "the last time");
            Equal(new DateTime(2026, 10, 1, 9, 0, 0, DateTimeKind.Utc), SizeHistory.Before(notes, nowScan.AddDays(-30), nowScan).When, "a month ago: the newest at least that old");
            Equal(new DateTime(2026, 10, 1, 9, 0, 0, DateTimeKind.Utc), SizeHistory.Before(notes, nowScan.AddDays(-365), nowScan).When, "a year asked for, less kept: the first");
            Equal(new DateTime(2026, 11, 2, 9, 0, 0, DateTimeKind.Utc), SizeHistory.Before(notes, nowScan.AddDays(-7), nowScan).When, "a week ago");
            Check(SizeHistory.Before(notes, t1.AddDays(-1), t1) == null, "nothing before the first");
            var justAfter = notes[2].When.AddMilliseconds(300);
            Equal(notes[2].When, SizeHistory.Before(notes, justAfter.AddTicks(-1), justAfter).When, "a scan a moment before counts as the last time");

            // The folders inside, then and now: grew most first, then new or too small then, then gone.
            var then = SizeHistory.Before(notes, nowScan.AddDays(-30), nowScan);
            var inside = SizeHistory.Inside(@"C:\Users\Ann", then, new[] { ("Downloads", 5600 * MB), ("Videos", 1000 * MB), ("Small", 2 * MB), ("Games", 300 * MB), ("Tiny new", 1 * MB) }, true);
            Check(inside.Select(c => c.Name).SequenceEqual(new[] { "Downloads", "Small", "Videos", "Games" }), "in order: " + string.Join(", ", inside.Select(c => c.Name)));
            Equal(5200 * MB, inside[0].Delta, "Downloads grew");
            Equal(-1000 * MB, inside[2].Delta, "Videos shrank");
            Check(inside[3].Before == null && inside[3].After == 300 * MB, "a new big folder: no size then");
            var gone = SizeHistory.Inside(@"C:\Users\Ann", then, new[] { ("Downloads", 1L) }, true);
            Check(gone.Last().After == null && gone.Last().Before != null, "a folder that's gone comes last");
            Check(SizeHistory.Inside(@"C:\Users\Ann\Downloads", then, new (string, long)[0], true).Select(c => c.Name).SequenceEqual(new[] { "Installers" }), "one level only, of the folder asked for");

            // Thinning: every scan of the last day, then a day, a week, a month each.
            var many = new List<SizeNote>();
            for (var h = 0; h < 30; h++) many.Add(new SizeNote { When = now.AddHours(-h * 0.5), Root = "C:\\x" });
            for (var d = 2; d <= 800; d++) for (var k = 0; k < 2; k++) many.Add(new SizeNote { When = now.AddDays(-d).AddHours(-k), Root = "C:\\x" });
            var thin = SizeHistory.Thin(many, now);
            Check(thin.Count <= SizeHistory.MaxNotes, "at most " + SizeHistory.MaxNotes);
            var lastDay = thin.Where(n => now - n.When <= TimeSpan.FromDays(1)).ToList();
            Check(lastDay.Take(SizeHistory.MaxRecent).Select(n => n.When).SequenceEqual(many.Take(SizeHistory.MaxRecent).Select(n => n.When)), "the newest scans of the last day, each");
            Check(lastDay.Count <= SizeHistory.MaxRecent + 2, "older ones of the last day: one per day (today and yesterday), got " + lastDay.Count);
            Equal(30, thin.Count(n => now - n.When > TimeSpan.FromDays(1) && now - n.When <= TimeSpan.FromDays(31)), "one a day for a month");
            var weekly = thin.Count(n => now - n.When > TimeSpan.FromDays(31) && now - n.When <= TimeSpan.FromDays(366));
            Check(weekly >= 47 && weekly <= 49, "one a week for a year, got " + weekly);
            Check(thin.Any(n => now - n.When > TimeSpan.FromDays(400)), "monthly ones further back");
            Check(thin.SequenceEqual(thin.OrderByDescending(n => n.When)), "newest first");

            // A damaged or foreign file reads as nothing; forgetting removes everything.
            var bad = Path.Combine(folder, "bad.txt");
            File.WriteAllText(bad, "something else\nscan\tnot a date\tC:\\x\n");
            Equal(0, SizeHistory.Load(bad).Count, "not a sizes file");
            File.WriteAllText(bad, "KUDUTREE sizes 1\nscan\t2026-01-01T00:00:00.0000000Z\tC:\\x\n\t5\t5\t..\\..\\Windows\n\tx\t5\tA\n\t7\t6\t.\n");
            var odd = SizeHistory.Load(bad);
            Check(odd.Count == 1 && odd[0].Folders.Count == 1 && odd[0].TryGet("C:\\x", out var x) && x.Disk == 7, "odd lines left out");
            Check(SizeHistory.Forget(folder) && !Directory.Exists(folder), "forgotten");
            Equal(0, SizeHistory.NotesFor(@"C:\Users\Ann", folder).Count, "nothing left");
        }

        /// <summary>Old files and empty folders are found.</summary>
        private static void TestOldAndEmpty()
        {
            var dir = MakeTree();
            Directory.CreateDirectory(Path.Combine(dir, "Empty folder", "also empty", "and this"));
            Directory.CreateDirectory(Path.Combine(dir, "Docs", "Old", "nothing here"));
            var recent = Path.Combine(dir, "Docs", "report.pdf");
            File.SetLastWriteTimeUtc(recent, DateTime.UtcNow.AddDays(-400));
            File.SetLastAccessTimeUtc(recent, DateTime.UtcNow.AddDays(-2)); // opened recently: not old
            var scan = FolderScanner.Scan(dir);

            var empty = Queries.EmptyFolders(scan.Root).Select(n => n.Path).ToList();
            Check(empty.SequenceEqual(new[] { Path.Combine(dir, "Docs", "Old", "nothing here"), Path.Combine(dir, "Empty folder") }), "outermost empty folders: " + string.Join(", ", empty));

            foreach (var f in Queries.Files(scan.Root)) if (f.Name != "report.pdf") f.Atime = 0; // as if Windows didn't track opening
            var old = Queries.OldFiles(scan.Root, DateTime.Now.AddDays(-365), 1, false, out var total, out var totalSize);
            Check(old.All(f => f.Name != "report.pdf"), "a file opened recently isn't old");
            Equal(4, total, "old files (2024 dates, not empty)");
            Equal(900_000L + 300_000 + 20_000 + 1_000, totalSize, "their total");
            Equal("holiday.mp4", old[0].Name, "biggest first");
        }

        /// <summary>System files and folders can't be deleted.</summary>
        private static void TestSystemItemsCantBeDeleted()
        {
            var sys = new Protection.SystemFolders { Windows = "C:\\Windows", Users = "C:\\Users" };
            sys.Managed.AddRange(new[] { "C:\\Program Files", "C:\\Program Files (x86)", "C:\\ProgramData", "C:\\Users" });

            foreach (var path in new[]
                     {
                         "C:\\$MFT", "D:\\$LogFile", "E:\\$Extend", "E:\\$Extend\\$UsnJrnl", "C:\\$Secure",
                         "D:\\System Volume Information", "D:\\System Volume Information\\tracking.log",
                         "C:\\$Recycle.Bin", "C:\\$Recycle.Bin\\S-1-5-21\\$R1.txt",
                         "C:\\pagefile.sys", "C:\\hiberfil.sys", "C:\\Recovery",
                         "C:\\Windows", "C:\\Windows\\WinSxS", "c:\\windows\\System32\\drivers\\etc\\hosts",
                         "C:\\Program Files", "C:\\Program Files (x86)", "C:\\ProgramData", "C:\\Users", "C:\\Users\\Azeem"
                     })
            {
                Check(Protection.Reason(path, sys) != null, "protected: " + path);
            }

            foreach (var path in new[]
                     {
                         "C:\\Users\\Azeem\\Downloads", "C:\\Users\\Azeem\\Videos\\holiday.mp4", "C:\\Program Files\\Old App",
                         "C:\\ProgramData\\Some App\\cache", "D:\\pagefile.sys", "D:\\Recovery", "D:\\Games\\$MFT",
                         "C:\\$WINDOWS.~BT", "C:\\Windows.old", "D:\\Windows", "D:\\Backup\\Windows\\WinSxS", "\\\\nas\\share\\$MFT"
                     })
            {
                Check(Protection.Reason(path, sys) == null, "can be deleted: " + path);
            }

            // Without knowing where Windows is (as on this test machine), the drive's own records are still protected.
            Check(Protection.Reason("C:\\$MFT", new Protection.SystemFolders()) != null, "metafile with unknown Windows folder");
            Check(Protection.Reason("C:\\Windows", new Protection.SystemFolders()) == null, "unknown Windows folder isn't guessed");
        }

        // ================================================================== small things

        /// <summary>Paths and sizes are written right.</summary>
        private static void TestPathsAndFormat()
        {
            Check(Paths.IsDriveRoot("C:\\") && !Paths.IsDriveRoot("C:\\Users"), "drive root");
            Check(Paths.IsUnc(@"\\nas\share") && !Paths.IsUnc(@"\\?\C:\x"), "unc");
            Equal("1.5 GB", Format.Size(1610612736), "size text");
            Equal("0 B", Format.Size(0), "zero");
            Check(Queries.Matcher("IMG_????.jpg")("img_0001.JPG") && !Queries.Matcher("IMG_????.jpg")("IMG_01.jpg"), "? pattern");
        }
    }
}
