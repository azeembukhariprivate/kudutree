// KUDUTREE.exe --self-test: makes a small virtual drive with known files, scans it both ways and compares, then drives
// the windows, keeping screenshots (run by the build on Windows, with administrator rights).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Kudutree.Core;

namespace Kudutree.Views
{
    /// <summary>
    /// KUDUTREE.exe --self-test: creates a small virtual drive (VHD), fills it with known files (compressed, sparse, hard
    /// links, a junction, tiny files), scans it both ways (fast scan of the file index, and folder listing) and checks
    /// every size against what was written and against each other; runs a fast scan of the system drive; then drives
    /// every screen (tree, treemap, file types, largest files, search, delete, scan again) in both themes. Needs
    /// administrator rights (the GitHub build has them). Writes self-test.log next to the exe; exits with 0 when everything passed.
    /// </summary>
    public static class SelfTest
    {
        /// <summary>True while the self-test runs (errors are kept instead of shown).</summary>
        public static bool Running { get; private set; }
        /// <summary>Errors that weren't expected.</summary>
        public static List<string> Errors { get; } = new List<string>();

        /// <summary>The self-test's log.</summary>
        private static StringBuilder _log;
        private static string _temp;
        /// <summary>The virtual drive's file.</summary>
        private static string _vhd;
        /// <summary>The virtual drive's letter.</summary>
        private static string _drive;
        /// <summary>The test folder on it.</summary>
        private static string Data => _drive + @"\Data";

        /// <summary>Runs every step and returns 0 when all passed.</summary>
        public static int Run()
        {
            Running = true;
            _log = new StringBuilder();
            _temp = Path.Combine(Path.GetTempPath(), "kudutree-selftest-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(_temp);

            Step("Running as administrator", () => Expect(Admin.IsAdmin, "administrator rights (needed for the virtual drive and the fast scan)"));
            Step("Create a test drive (VHD, NTFS) with known files", CreateDrive);
            ScanResult walk = null, fast = null;
            Step("Folder listing scan of the test drive", () => walk = WalkScan());
            Step("Fast scan (file index) of the test drive", () => fast = FastScan());
            Step("Both scans agree", () => Compare(walk, fast));
            Step("Fast scan of the system drive", SystemDriveScan);
            Step("Right-click menu", () =>
            {
                ShellIntegration.Register();
                Expect(ShellIntegration.IsRegistered, "the menu is added");
                Expect((ShellIntegration.Command() ?? string.Empty).Contains("--scan \"%1\""), "folder command");
                Expect((ShellIntegration.Command(true) ?? string.Empty).Contains("--scan \"%1\""), "drive command");
                ShellIntegration.Remove();
                Expect(!ShellIntegration.IsRegistered, "the menu is removed");
            });

            Step("Load themes and styles", () => ThemeManager.Init(ThemeMode.Light));
            Step("Theme keys exist", () =>
            {
                foreach (var key in new[] { "WindowBg", "SurfaceBg", "SurfaceAltBg", "Text", "SubtleText", "Accent", "NeutralChipBg", "TableList", "TabRadio", "SegmentRadio",
                                            "PrimaryButton", "SecondaryButton", "GhostButton", "LinkButton", "Card", "IconFolder", "IconFile", "IconLink", "IconMore", "IconDrive",
                                            "IconUsb", "IconServer", "IconShield", "IconSearch", "IconRefresh", "IconUp", "IconTrash", "IconExternal", "IconStop" })
                    Application.Current.FindResource(key);
                Expect(Templates.Tree != null && Templates.Item != null && Templates.Type != null, "row templates load");
            });
            UiRound();
            Step("Remove the test drive", () => Diskpart($"select vdisk file=\"{_vhd}\"", "detach vdisk"));

            _log.AppendLine(Errors.Count == 0 ? "SELF-TEST PASSED" : $"SELF-TEST FAILED ({Errors.Count})");
            try { File.WriteAllText(Path.Combine(Path.GetDirectoryName(AppInfo.ExePath) ?? ".", "self-test.log"), _log.ToString()); }
            catch { /* read-only folder */ }
            try { Directory.Delete(_temp, true); }
            catch { /* ignore */ }
            return Errors.Count == 0 ? 0 : 1;
        }

        // ================================================================== helpers

        /// <summary>Runs one step, writing to the log whether it passed.</summary>
        private static void Step(string name, Action action)
        {
            var before = Errors.Count;
            var started = DateTime.UtcNow;
            try
            {
                action();
                Pump();
                Screenshots.All(name);
                if (Errors.Count > before) throw new Exception(string.Join(" | ", Errors.Skip(before)));
                _log.AppendLine($"ok    {name} ({(DateTime.UtcNow - started).TotalSeconds:0.0}s)");
            }
            catch (Exception ex)
            {
                if (Errors.Count == before) Errors.Add(name + ": " + ex.Message);
                _log.AppendLine("FAIL  " + name + ": " + ex);
            }
        }

        /// <summary>Adds a note to the log under the step.</summary>
        private static void Note(string text) => _log.AppendLine("      " + text);

        /// <summary>Fails the step when the condition isn't true.</summary>
        private static void Expect(bool condition, string what)
        {
            if (!condition) throw new Exception("expected " + what);
        }

        /// <summary>Waits until the condition is true (failing after some seconds).</summary>
        private static void WaitFor(Func<bool> condition, int seconds, string what)
        {
            var until = DateTime.UtcNow.AddSeconds(seconds);
            while (!condition())
            {
                if (DateTime.UtcNow > until) throw new Exception("timed out waiting for " + what);
                Pump();
                Thread.Sleep(50);
            }
        }

        /// <summary>Waits for a task while the windows keep working.</summary>
        private static void Wait(Task task, int seconds, string what)
        {
            WaitFor(() => task.IsCompleted, seconds, what);
            if (task.IsFaulted) throw task.Exception.InnerException ?? task.Exception;
        }

        /// <summary>Lets the windows handle what's waiting.</summary>
        private static void Pump()
        {
            foreach (Window w in Application.Current.Windows) w.UpdateLayout();
            Application.Current.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            Thread.Sleep(20);
            Application.Current.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
        }

        /// <summary>Puts a window where it can't be seen.</summary>
        private static void OffScreen(Window w)
        {
            w.WindowStartupLocation = WindowStartupLocation.Manual;
            w.WindowState = WindowState.Normal;
            w.Left = -20000;
            w.Top = -20000;
            w.ShowActivated = false;
            w.ShowInTaskbar = false;
        }

        /// <summary>Shows a window, takes its screenshot and closes it.</summary>
        private static void ShowAndClose(Window w)
        {
            OffScreen(w);
            w.Show();
            Pump();
            Screenshots.One(w, w.Title);
            w.Close();
        }

        /// <summary>Runs a program and returns its exit code and output.</summary>
        private static (int Code, string Output) Exec(string file, string args)
        {
            var info = new ProcessStartInfo(file, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            using (var p = Process.Start(info))
            {
                var output = p.StandardOutput.ReadToEndAsync();
                var error = p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit(180000))
                {
                    p.Kill();
                    throw new Exception(Path.GetFileName(file) + " didn't finish");
                }
                return (p.ExitCode, output.Result + error.Result);
            }
        }

        /// <summary>Runs a program, failing when it fails.</summary>
        private static void Run(string file, string args)
        {
            var (code, output) = Exec(file, args);
            if (code != 0) throw new Exception($"{file} {args} failed ({code}): {output}");
        }

        /// <summary>Runs Windows' diskpart with these commands.</summary>
        private static void Diskpart(params string[] commands)
        {
            var script = Path.Combine(_temp, "diskpart-" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".txt");
            File.WriteAllLines(script, commands);
            Run("diskpart.exe", "/s \"" + script + "\"");
        }

        /// <summary>Bytes in a pattern, different for each seed.</summary>
        private static byte[] Pattern(int length, int seed)
        {
            var data = new byte[length];
            var x = (uint)seed * 2654435761u + 1;
            for (var i = 0; i < length; i++)
            {
                x ^= x << 13;
                x ^= x >> 17;
                x ^= x << 5;
                data[i] = (byte)x;
            }
            return data;
        }

        /// <summary>
        /// Writes a made-up photo on the virtual drive: waves of colour with a little grain (so it's a real-sized file),
        /// as a JPEG of this quality, or a PNG when quality is 0. The other picture is another photo altogether; a crop
        /// is the middle half of the picture, from top to bottom.
        /// </summary>
        private static void MakePhoto(string relative, int width, int height, bool other, int quality, bool crop = false)
        {
            var pixels = new byte[width * height * 4];
            var random = new Random(width * 31 + height);
            for (var y = 0; y < height; y++)
                for (var x = 0; x < width; x++)
                {
                    var u = (double)x / width;
                    var v = crop ? 0.25 + 0.5 * y / height : (double)y / height;
                    double r, g, b;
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
                    var grain = random.Next(-14, 15);
                    var i = (y * width + x) * 4;
                    pixels[i] = (byte)Math.Max(0, Math.Min(255, b + grain));
                    pixels[i + 1] = (byte)Math.Max(0, Math.Min(255, g + grain));
                    pixels[i + 2] = (byte)Math.Max(0, Math.Min(255, r + grain));
                    pixels[i + 3] = 255;
                }
            var bitmap = System.Windows.Media.Imaging.BitmapSource.Create(width, height, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, pixels, width * 4);
            System.Windows.Media.Imaging.BitmapEncoder encoder = quality == 0
                ? (System.Windows.Media.Imaging.BitmapEncoder)new System.Windows.Media.Imaging.PngBitmapEncoder()
                : new System.Windows.Media.Imaging.JpegBitmapEncoder { QualityLevel = quality };
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(quality == 0 ? bitmap
                : new System.Windows.Media.Imaging.FormatConvertedBitmap(bitmap, System.Windows.Media.PixelFormats.Bgr24, null, 0)));
            var path = Path.Combine(Data, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            using (var fs = File.Create(path)) encoder.Save(fs);
        }

        /// <summary>Writes a test file on the virtual drive.</summary>
        private static void Put(string relative, byte[] data)
        {
            var path = Path.Combine(Data, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllBytes(path, data);
        }

        // ================================================================== the test drive

        /// <summary>Each test file's size.</summary>
        private static readonly Dictionary<string, long> Sizes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Makes the virtual drive (NTFS) with the test files, links and a compressed file.</summary>
        private static void CreateDrive()
        {
            var used = new HashSet<char>(DriveInfo.GetDrives().Select(d => char.ToUpperInvariant(d.Name[0])));
            var letter = "RSTUVWXYZQPONMLKJ".First(c => !used.Contains(c));
            _drive = letter + ":";
            _vhd = Path.Combine(_temp, "kudutree-test.vhdx");
            Diskpart($"create vdisk file=\"{_vhd}\" maximum=400 type=expandable", $"select vdisk file=\"{_vhd}\"", "attach vdisk",
                "create partition primary", "format fs=ntfs quick label=KTTEST", $"assign letter={letter}");
            WaitFor(() => Directory.Exists(_drive + "\\"), 30, "drive " + _drive);

            void Add(string relative, int length, int seed)
            {
                Put(relative, Pattern(length, seed));
                Sizes[relative] = length;
            }
            Add(@"Photos\IMG_0001.jpg", 2_400_000, 1);
            Add(@"Photos\IMG_0002.jpg", 1_900_000, 2);
            Add(@"Photos\2026\IMG_0100.jpg", 3_100_000, 3);
            Add(@"Videos\holiday.mp4", 40_000_000, 4);
            Add(@"Docs\report.pdf", 150_000, 5);
            Add(@"Docs\notes.txt", 120, 6);                // small enough to live inside the file index
            Add(@"Docs\Old\2019\tax.pdf", 70_000, 7);
            Add(@"Docs\Old\2019\receipt.pdf", 30_000, 8);
            Directory.CreateDirectory(Path.Combine(Data, "Empty folder", "inside"));
            var longAgo = DateTime.Now.AddYears(-2);
            File.SetLastWriteTime(Path.Combine(Data, @"Videos\holiday.mp4"), longAgo);
            File.SetLastAccessTime(Path.Combine(Data, @"Videos\holiday.mp4"), longAgo);

            // A compressed file: very compressible content, then NTFS compression.
            var text = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("KUDUTREE compresses well. ", 200_000)));
            Put(@"Logs\big.log", text);
            Sizes[@"Logs\big.log"] = text.Length;
            Run("compact.exe", $"/c /q \"{Path.Combine(Data, @"Logs\big.log")}\"");

            // A sparse file: 200 MB long, almost nothing stored.
            var sparse = Path.Combine(Data, @"Logs\sparse.bin");
            Run("fsutil.exe", $"file createnew \"{sparse}\" 0");
            Run("fsutil.exe", $"sparse setflag \"{sparse}\"");
            using (var f = new FileStream(sparse, FileMode.Open, FileAccess.Write)) f.SetLength(200L * 1024 * 1024);
            Sizes[@"Logs\sparse.bin"] = 200L * 1024 * 1024;

            // A hard link (a second name for the same file) and a junction (a link to a folder).
            Run("fsutil.exe", $"hardlink create \"{Path.Combine(Data, @"Docs\report (link).pdf")}\" \"{Path.Combine(Data, @"Docs\report.pdf")}\"");
            Sizes[@"Docs\report (link).pdf"] = 150_000;
            Run("cmd.exe", $"/c mklink /J \"{Path.Combine(Data, "Link to Photos")}\" \"{Path.Combine(Data, "Photos")}\"");

            // Make sure everything is written to the drive before the fast scan reads it.
            Run("fsutil.exe", $"volume flush {_drive}");
            Thread.Sleep(1000);
            Note($"test drive {_drive}");
        }

        /// <summary>The item at this path in a scan.</summary>
        private static Node Find(ScanResult scan, string relative)
        {
            var node = Queries.Find(scan.Root, Path.Combine(Data, relative));
            if (node == null) throw new Exception($"{relative} wasn't found by the {scan.Method}");
            return node;
        }

        /// <summary>Checks a scan found the test files with the right sizes.</summary>
        private static void CheckScan(ScanResult scan)
        {
            foreach (var pair in Sizes)
                Expect(Find(scan, pair.Key).Size == pair.Value, $"{pair.Key} is {pair.Value:N0} bytes ({scan.Method}: {Find(scan, pair.Key).Size:N0})");
            var photo = Find(scan, @"Photos\IMG_0001.jpg");
            Expect(photo.Alloc == (2_400_000 + scan.ClusterSize - 1) / scan.ClusterSize * scan.ClusterSize, $"space on disk is whole clusters ({photo.Alloc:N0})");
            var log = Find(scan, @"Logs\big.log");
            Expect(log.Alloc > 0 && log.Alloc < log.Size / 4, $"the compressed file takes much less space ({log.Alloc:N0} of {log.Size:N0})");
            var sparse = Find(scan, @"Logs\sparse.bin");
            Expect(sparse.Alloc < 1024 * 1024, $"the sparse file takes almost nothing ({sparse.Alloc:N0})");
            var report = Find(scan, @"Docs\report.pdf");
            var link = Find(scan, @"Docs\report (link).pdf");
            Expect(report.Alloc + link.Alloc == (150_000 + scan.ClusterSize - 1) / scan.ClusterSize * scan.ClusterSize && (report.Alloc == 0 || link.Alloc == 0),
                $"the hard-linked file's space is counted once ({report.Alloc:N0} + {link.Alloc:N0})");
            var junction = Find(scan, "Link to Photos");
            Expect(junction.IsDir && junction.Files == 0 && junction.Alloc < 64 * 1024, "the junction isn't followed");
            var docs = Find(scan, "Docs");
            Expect(docs.Files == 5 && docs.Folders == 2, $"Docs has 5 files in 2 folders ({docs.Files}, {docs.Folders})");
            Expect(docs.Size == 150_000 * 2 + 120 + 70_000 + 30_000, $"Docs' size adds up ({docs.Size:N0})");
            Expect(Find(scan, "Empty folder").Files == 0, "empty folder");
            var types = scan.Types.All.ToDictionary(t => t.Extension);
            Expect(types[".jpg"].Count == 3 && types[".jpg"].Size == 2_400_000 + 1_900_000 + 3_100_000, "file types count the photos");
        }

        /// <summary>Scans the virtual drive the usual way.</summary>
        private static ScanResult WalkScan()
        {
            var scan = FolderScanner.Scan(_drive + "\\");
            CheckScan(scan);
            Expect(Find(scan, "Link to Photos").Has(NodeFlags.Link), "the junction is marked as a link");
            Note($"folder listing: {scan.Root.Files:N0} files, {Format.Size(scan.Root.Alloc)} on disk, {scan.Duration.TotalMilliseconds:0} ms");
            return scan;
        }

        /// <summary>Scans the virtual drive the fast way.</summary>
        private static ScanResult FastScan()
        {
            ScanResult scan;
            using (var device = VolumeDevice.Open(_drive))
                scan = MftScanner.Scan(device, _drive + "\\");
            CheckScan(scan);
            Expect(Find(scan, @"Docs\notes.txt").Alloc == 0, "a tiny file inside the index takes no clusters");
            Expect(scan.Root.Children.Any(c => c.Name == "$MFT" && c.Alloc > 0), "the file index itself is counted");
            Note($"fast scan: {scan.Root.Files:N0} files, {Format.Size(scan.Root.Alloc)} on disk, {scan.Duration.TotalMilliseconds:0} ms");
            return scan;
        }

        /// <summary>Checks both ways found the same.</summary>
        private static void Compare(ScanResult walk, ScanResult fast)
        {
            var a = Find(walk, string.Empty);
            var b = Find(fast, string.Empty);
            Expect(a.Files == b.Files && a.Folders == b.Folders, $"same counts ({a.Files}/{a.Folders} and {b.Files}/{b.Folders})");
            Expect(a.Size == b.Size, $"same total size ({a.Size:N0} and {b.Size:N0})");
            var difference = Math.Abs(a.Alloc - b.Alloc);
            Expect(difference <= 64 * 1024, $"the same space on disk, give or take folder indexes and tiny files ({a.Alloc:N0} and {b.Alloc:N0})");
            foreach (var file in Queries.Files(a))
            {
                var other = Queries.Find(b, file.Path);
                Expect(other != null && other.Size == file.Size, file.Path + " has the same size in both");
            }
        }

        /// <summary>Scans the Windows drive the fast way (it must work on a real, busy drive).</summary>
        private static void SystemDriveScan()
        {
            var system = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
            var clock = Stopwatch.StartNew();
            ScanResult scan;
            using (var device = VolumeDevice.Open(system))
                scan = MftScanner.Scan(device, system);
            var drive = new DriveInfo(system);
            var used = drive.TotalSize - drive.TotalFreeSpace;
            Note($"{system} fast scan: {scan.Root.Files:N0} files in {scan.Root.Folders:N0} folders, {Format.Size(scan.Root.Alloc)} on disk of {Format.Size(used)} used, {clock.Elapsed.TotalSeconds:0.0} s");
            Note("biggest on disk: " + string.Join(", ", Queries.Largest(scan.Root, 8, true).Select(n => n.Path + " " + Format.Size(n.Alloc))));
            Note("top folders: " + string.Join(", ", scan.Root.Children.OrderByDescending(c => c.Alloc).Take(8).Select(c => c.Name + " " + Format.Size(c.Alloc))));
            Expect(scan.Root.Files > 50_000, "a real system drive has many files");
            Expect(Queries.Find(scan.Root, Path.Combine(system, "Windows", "System32")) != null, "Windows\\System32 is found");
            Expect(scan.Root.Alloc > used * 0.6 && scan.Root.Alloc < used * 1.1, "the scan accounts for most of the used space");
            var image = Treemap.Render(scan.Root, 1600, 900, true, scan.Types);
            Note($"treemap of {system}: {image.Tiles.Count:N0} rectangles");
        }

        // ================================================================== the window

        /// <summary>
        /// Opens real windows and drives them: scanning, the pages, saving and opening, deleting, Safe to clean.
        /// </summary>
        private static void UiRound()
        {
            MainWindow main = null;
            // The sizes noted after each scan go to the test's own folder.
            SizeHistory.Folder = Path.Combine(_temp, "Sizes");
            Step("Main window: drives", () =>
            {
                main = new MainWindow();
                OffScreen(main);
                Application.Current.MainWindow = main;
                main.Show();
                Pump();
                Expect(main.PageName == "start", "the start page");
            });
            Step("Scan a folder (listing), with the tree growing as it goes", () =>
            {
                Wait(main.StartScanAsync(Data, false), 120, "the scan");
                Expect(main.PageName == "results" && !main.IsScanning, "results shown");
                Expect(main.Scan.Root.Size == Sizes.Values.Sum(), "total size");
                var rows = main.Results.Tree.Rows;
                Expect(rows.Count > 1 && rows[0].Node == main.Scan.Root && rows[1].Node.Name == "Videos", "biggest folder first (" + string.Join(", ", rows.Take(4).Select(r => r.Name)) + ")");
            });
            Step("Treemap", () =>
            {
                WaitFor(() => main.Results.Map.Picture != null, 30, "the treemap");
                var picture = main.Results.Map.Picture;
                var video = Queries.Find(main.Scan.Root, Path.Combine(Data, @"Videos\holiday.mp4"));
                var tile = picture.Bounds(video);
                Expect(tile != null && tile.Value.Node == video, "the video is drawn");
                var hit = picture.HitTest(tile.Value.X + tile.Value.W / 2, tile.Value.Y + tile.Value.H / 2);
                Expect(hit == video, "clicking it finds it");
                main.Results.Select(video, main.Results.Map);
                Pump();
                Expect(main.Results.Tree.SelectedNode == video, "selecting in the treemap selects in the tree");
            });
            Step("File types and largest files", () =>
            {
                Expect(main.Results.TypeRows.Count >= 5 && main.Results.TypeRows[0].Type.Extension == ".mp4", "types, biggest first");
                main.Results.ShowTab("Largest files");
                Pump();
                Expect(main.Results.LargestRows.Count >= 8 && main.Results.LargestRows[0].Node.Name == "holiday.mp4", "largest files");
                main.Results.ShowTab("Folders");
            });
            Step("Size on disk and file size", () =>
            {
                Settings.SizeOnDisk = false;
                RowBase.OnDisk = false;
                main.Results.Tree.Rebuild();
                Expect(main.Results.Tree.Rows[1].Node.Name == "Logs", "by file size the sparse file makes Logs biggest");
                Settings.SizeOnDisk = true;
                RowBase.OnDisk = true;
                main.Results.Tree.Rebuild();
                Expect(main.Results.Tree.Rows[1].Node.Name == "Videos", "on disk the video folder is biggest (" + main.Results.Tree.Rows[1].Name + ")");
            });
            Step("Search", () =>
            {
                Wait(main.Results.SearchFor("*.pdf"), 30, "the search");
                Expect(main.Results.SearchRows.Count == 4, "4 PDFs (with the hard link): " + main.Results.SearchRows.Count);
                Wait(main.Results.SearchFor("IMG", 2), 30, "the search");
                Expect(main.Results.SearchRows.Count == 0, "no photos of 10 MB or more");
                main.Results.ShowTab("Folders");
            });
            Step("Show only one folder, then go up", () =>
            {
                var docs = Queries.Find(main.Scan.Root, Path.Combine(Data, "Docs"));
                main.Results.SetViewRoot(docs);
                Pump();
                Expect(main.Results.Tree.Rows[0].Node == docs, "the folder is the top of the tree");
                main.Results.SetViewRoot(docs.Parent);
                Pump();
            });
            Step("Move a file to the Recycle Bin", () =>
            {
                var tax = Queries.Find(main.Scan.Root, Path.Combine(Data, @"Docs\Old\2019\tax.pdf"));
                var folder = tax.Parent;
                var before = folder.Size;
                Wait(main.DeleteNodeAsync(tax, false, false), 60, "the delete");
                Expect(!File.Exists(Path.Combine(Data, @"Docs\Old\2019\tax.pdf")), "the file is gone");
                Expect(folder.Size == before - 70_000 && !folder.Children.Contains(tax), "the folder's size is updated without scanning again");
            });
            Step("Delete a folder permanently", () =>
            {
                var old = Queries.Find(main.Scan.Root, Path.Combine(Data, @"Docs\Old"));
                var docs = old.Parent;
                Wait(main.DeleteNodeAsync(old, true, false), 60, "the delete");
                Expect(!Directory.Exists(Path.Combine(Data, @"Docs\Old")) && docs.Folders == 0, "the folder is gone");
            });
            Step("Scan one folder again", () =>
            {
                var photos = Queries.Find(main.Scan.Root, Path.Combine(Data, "Photos"));
                Put(@"Photos\new.png", Pattern(500_000, 9));
                Wait(main.RescanFolderAsync(photos), 60, "the folder scan");
                Expect(photos.Files == 4 && photos.Size == 2_400_000 + 1_900_000 + 3_100_000 + 500_000, "the new file is counted");
                Expect(main.Scan.Root.Files == photos.Files + main.Scan.Root.Children.Where(c => c != photos).Sum(c => c.IsDir ? c.Files : 1), "the totals above it follow");
            });
            Step("Old and empty", () =>
            {
                main.Results.ShowTab("Old & empty");
                Pump();
                Expect(main.Results.OldRows.Any(r => r.Node.Name == "holiday.mp4"), "the video not used for two years is listed");
                Expect(main.Results.OldRows.All(r => r.Node.Name != "IMG_0001.jpg"), "a recent file isn't");
                Expect(main.Results.EmptyRows.Count == 1 && main.Results.EmptyRows[0].Node.Name == "Empty folder", "the empty folder (with an empty folder inside) is listed once");
                var moved = main.Results.RecycleEmptyFolders(false);
                Wait(moved, 60, "the empty folders to go");
                Expect(moved.Result == 1 && !Directory.Exists(Path.Combine(Data, "Empty folder")), "moved to the Recycle Bin");
            });
            Step("Duplicates", () =>
            {
                var photo = File.ReadAllBytes(Path.Combine(Data, @"Photos\IMG_0001.jpg"));
                Put(@"Dups\IMG_0001 copy.jpg", photo);
                Put(@"Dups\Old\IMG_0001 (2).jpg", photo);
                var almost = (byte[])photo.Clone();
                almost[almost.Length - 1] ^= 1;
                Put(@"Dups\IMG_0001 edited.jpg", almost); // same size and start, different end
                Wait(main.RescanFolderAsync(main.Scan.Root), 60, "the rescan");
                main.Results.ShowTab("Duplicates");
                Wait(main.Results.FindDuplicates(1), 120, "the duplicate search");
                var rows = main.Results.DuplicateRows;
                Expect(rows.Count == 4 && rows[0].Header && rows.Skip(1).All(r => r.Node != null && r.Node.Name.StartsWith("IMG_0001") && !r.Node.Name.Contains("edited")),
                    "one set of three identical photos: " + string.Join(", ", rows.Select(r => r.Name)));
                Wait(main.DeleteNodeAsync(rows[3].Node, false, false), 60, "the delete");
                Expect(main.Results.DuplicateRows.Count == 3, "a deleted copy leaves the set");
            });
            Step("Photos that look alike", () =>
            {
                // A photo, a smaller and more squeezed copy (as a chat app sends it), a PNG of it, a crop of it (another
                // shape: not the same photo) and another photo.
                MakePhoto(@"Looks\sunset.jpg", 1600, 1200, false, 92);
                MakePhoto(@"Looks\Sent\IMG-20240301-WA0001.jpg", 800, 600, false, 55);
                MakePhoto(@"Looks\sunset.png", 1200, 900, false, 0);
                MakePhoto(@"Looks\sunset wide.jpg", 1600, 800, false, 90, crop: true);
                MakePhoto(@"Looks\beach.jpg", 1600, 1200, true, 92);
                ResultsView.LookStoreFile = Path.Combine(_temp, "photo-looks.bin");
                Wait(main.RescanFolderAsync(main.Scan.Root), 60, "the rescan");
                main.Results.ShowTab("Duplicates");
                main.Results.ShowDuplicateKind(true);
                Pump();
                Expect(main.Results.ShowingLookAlikes && main.Results.DuplicateRows.Count == 0, "photos that look alike chosen, nothing listed yet");
                Wait(main.Results.FindLookAlikes(), 120, "the look for photos");
                void Check(string when)
                {
                    var rows = main.Results.DuplicateRows;
                    var names = string.Join(", ", rows.Select(r => r.Name + (r.Keep ? " (keep)" : string.Empty)));
                    Expect(rows.Count == 4 && rows[0].Header, when + ": one set of three photos: " + names);
                    Expect(rows[1].Node.Name == "sunset.jpg" && rows[1].Keep && rows.Skip(2).All(r => !r.Keep), when + ": the biggest is the one to keep: " + names);
                    Expect(rows.Skip(1).Select(r => r.Node.Name).OrderBy(n => n).SequenceEqual(new[] { "IMG-20240301-WA0001.jpg", "sunset.jpg", "sunset.png" }), when + ": the copies, not the crop or the other photo: " + names);
                    Expect(rows[1].Subtitle.StartsWith("1600 × 1200"), when + ": the size shown: " + rows[1].Subtitle);
                }
                Check("first look");
                Expect(File.Exists(ResultsView.LookStoreFile) && LookStore.Load(ResultsView.LookStoreFile).Count == 5, "the five photos' fingerprints are kept");
                Wait(main.Results.FindLookAlikes(), 120, "the second look for photos");
                Check("second look (from the kept fingerprints)");
                var pictures = main.Results.DuplicateRows.Where(r => r.PhotoPath != null).ToList();
                try { WaitFor(() => pictures.All(r => r.Picture != null), 30, "the small pictures"); }
                catch (Exception)
                {
                    var here = PhotoReader.Small(pictures[0].PhotoPath) != null ? "made" : "not made";
                    throw new Exception($"expected the small pictures: {pictures.Count(r => r.Picture != null)} of {pictures.Count} came; made on the window's thread: {here}; last problem: {PhotoReader.LastProblem ?? "none"}");
                }
            });
            Step("Photos that look alike: the extra copies to the Recycle Bin", () =>
            {
                var moved = main.Results.RecycleExtraPhotos(false);
                Wait(moved, 60, "the extra copies to go");
                Expect(moved.Result == 2, "two extra copies moved: " + moved.Result);
                Expect(File.Exists(Path.Combine(Data, @"Looks\sunset.jpg")) && !File.Exists(Path.Combine(Data, @"Looks\sunset.png")) && !File.Exists(Path.Combine(Data, @"Looks\Sent\IMG-20240301-WA0001.jpg")),
                    "the best copy stays, the others are in the Recycle Bin");
                Expect(File.Exists(Path.Combine(Data, @"Looks\sunset wide.jpg")) && File.Exists(Path.Combine(Data, @"Looks\beach.jpg")), "the other photos are left alone");
                Expect(main.Results.DuplicateRows.Count == 0, "the set leaves the list");
                main.Results.ShowDuplicateKind(false);
                Pump();
                Expect(!main.Results.ShowingLookAlikes, "back to exact copies");
            });
            Step("Save, open and compare scans", () =>
            {
                var file = Path.Combine(_temp, "Data" + SavedScan.Extension);
                Wait(main.SaveScanToAsync(file), 60, "the save");
                Expect(File.Exists(file) && SavedScan.ReadInfo(file).Files == main.Scan.Root.Files, "saved");
                Put(@"Downloads\setup.exe", Pattern(3_000_000, 10));
                File.Delete(Path.Combine(Data, @"Videos\holiday.mp4"));
                Wait(main.StartScanAsync(Data, false), 120, "the new scan");
                main.Results.ShowTab("Changes");
                Wait(main.Results.CompareWith(file), 60, "the comparison");
                var c = main.Results.LastComparison;
                Expect(c != null && c.Changes.Count > 0, "changes found");
                Expect(c.Changes.Any(x => x.Kind == ChangeKind.Removed && x.Path.EndsWith("holiday.mp4")), "the deleted video is listed");
                Expect(Math.Abs(c.Changes[0].Delta) >= 40_000_000, "biggest change first: " + c.Changes[0].Path);
                Expect(c.Changes.Any(x => x.Kind == ChangeKind.New && x.Path.EndsWith("Downloads") && x.After >= 3_000_000), "the new folder is listed");
                Expect(main.Results.ChangeRows.Count == c.Changes.Count, "all listed");
                Wait(main.OpenSavedScanAsync(file), 60, "opening the saved scan");
                Expect(main.Scan.SavedAs == file && Queries.Find(main.Scan.Root, Path.Combine(Data, @"Videos\holiday.mp4")) != null, "the saved scan shows how it was");
            });
            Step("Over time: how sizes changed since the last scan", () =>
            {
                Put(@"Downloads\installer.msi", Pattern(5_000_000, 11));
                Wait(main.StartScanAsync(Data, false), 120, "another scan");
                Expect(SizeHistory.NotesFor(Data, SizeHistory.Folder).Count >= 3, "each scan's sizes noted: " + SizeHistory.NotesFor(Data, SizeHistory.Folder).Count);
                main.Results.ShowTab("Over time");
                main.Results.CompareOverTime(0);
                Pump();
                Expect(main.Results.TimeHeadline.Contains(" grew "), "it says it grew: " + main.Results.TimeHeadline);
                var downloads = main.Results.TimeRows.FirstOrDefault(r => r.Title == "Downloads");
                Expect(downloads != null && downloads.Value.StartsWith("+") && downloads.Node != null, "Downloads grew, first among the folders inside: " + string.Join(", ", main.Results.TimeRows.Select(r => r.Title + " " + r.Value)));
                Expect(main.Results.TimeRows[0].Title == "Downloads", "the one that grew most first");
                Expect(main.Results.ChartPoints >= 3, "a point for each time, got " + main.Results.ChartPoints);
                main.Results.CompareOverTime(-1);
                Pump();
                Expect(main.Results.TimeHeadline.Length > 0, "since the first time");
                var docs = Queries.Find(main.Scan.Root, Path.Combine(Data, "Docs"));
                main.Results.SetViewRoot(docs);
                main.Results.ShowTab("Over time");
                Pump();
                Expect(main.Results.TimeHeadline.Length > 0, "a folder inside has its own: " + main.Results.TimeHeadline);
                main.Results.SetViewRoot(main.Scan.Root);
                main.Results.ShowTab("Over time");
                main.Results.CompareOverTime(0);
            });
            Step("Fast scan from the window", () =>
            {
                Wait(main.StartScanAsync(_drive + "\\", true), 120, "the fast scan");
                Expect(main.Scan.Fast && main.PageName == "results", "fast scan results");
                WaitFor(() => main.Results.Map.Picture != null && !main.Results.Map.IsRendering, 30, "the treemap");
            });
            Step("Safe to clean: measured, cleaned to the Recycle Bin and for good, files in use left", () =>
            {
                // A made-up PC in the test folder, so nothing real is cleaned.
                var pc = Path.Combine(_temp, "pc");
                var places = new Places
                {
                    Temp = Path.Combine(pc, "Temp"), LocalAppData = Path.Combine(pc, "Local"), Windows = Path.Combine(pc, "Windows"),
                    ProgramData = Path.Combine(pc, "ProgramData"), SystemDrive = pc, Downloads = Path.Combine(pc, "Downloads")
                };
                string Old(string path, int bytes)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    File.WriteAllBytes(path, new byte[bytes]);
                    File.SetLastWriteTime(path, DateTime.Now.AddDays(-5));
                    File.SetCreationTime(path, DateTime.Now.AddDays(-5));
                    return path;
                }
                Old(Path.Combine(places.Temp, "old.tmp"), 100_000);
                var busy = Old(Path.Combine(places.Temp, "in-use.tmp"), 50_000);
                File.WriteAllBytes(Path.Combine(places.Temp, "just-now.tmp"), new byte[10_000]);
                for (var i = 0; i < 450; i++) Old(Path.Combine(places.LocalAppData, "Google", "Chrome", "User Data", "Default", "Cache", "Cache_Data", $"f_{i:x6}"), 2_000);
                Old(Path.Combine(places.LocalAppData, "Google", "Chrome", "User Data", "Default", "Bookmarks"), 3_000);
                Old(Path.Combine(places.Windows, "SoftwareDistribution", "Download", "abc", "update.cab"), 300_000);
                Old(Path.Combine(pc, "Windows.old", "Windows", "x.dll"), 70_000);
                // The Downloads folder: an old setup file, a new one, and a report downloaded twice.
                var setup = Old(Path.Combine(places.Downloads, "OldSetup.exe"), 200_000);
                File.SetLastWriteTime(setup, DateTime.Now.AddDays(-45));
                File.SetCreationTime(setup, DateTime.Now.AddDays(-45));
                File.WriteAllBytes(Path.Combine(places.Downloads, "NewSetup.exe"), new byte[150_000]);
                var report = Pattern(25_000, 3);
                File.WriteAllBytes(Path.Combine(places.Downloads, "report.pdf"), report);
                File.WriteAllBytes(Path.Combine(places.Downloads, "report (1).pdf"), report);

                var page = main.ShowClean(places);
                page.SkipConfirm = true;
                Pump();
                WaitFor(() => !page.IsMeasuring && page.MeasuredOf("windowsold") != null, 60, "measuring");
                Expect(page.MeasuredOf("temp").Bytes == 150_000, "temporary files untouched for a day, got " + page.MeasuredOf("temp").Bytes);
                Expect(page.MeasuredOf("chrome").Bytes == 900_000, "Chrome's cache, not its bookmarks");
                Expect(page.MeasuredOf("updates").Bytes == 300_000, "downloaded updates");
                Expect(page.MeasuredOf("windowsold").Bytes == 70_000, "Windows.old measured");
                Expect(page.Ticked.Contains("temp") && page.Ticked.Contains("chrome") && !page.Ticked.Contains("updates"), "your files ticked, Windows-wide ones not");
                Expect(page.MeasuredOf("installers").Bytes == 200_000, "the old setup file, not the new one: " + page.MeasuredOf("installers").Bytes);
                Expect(page.MeasuredOf("downloadcopies").Bytes == 25_000 && page.MeasuredOf("downloadcopies").Items.Single().Path.EndsWith("report (1).pdf"),
                    "the report's copy, not the report");
                Expect(!page.Ticked.Contains("installers") && !page.Ticked.Contains("downloadcopies"), "the Downloads kinds aren't ticked to start with");
                Screenshots.All("Safe to clean");

                page.Tick("updates", true);
                var binBefore = Recycler.BinSize();
                CleanResult result;
                using (new FileStream(busy, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    var clean = page.Clean();
                    Wait(clean, 180, "cleaning");
                    result = clean.Result;
                }
                Expect(result != null, "cleaned");
                Note($"freed {result.Freed:N0} bytes, {result.Skipped.Count} skipped; Recycle Bin {binBefore:N0} → {Recycler.BinSize():N0} bytes");
                Expect(result.Freed == 1_300_000, "everything ticked but the file in use, got " + result.Freed);
                Expect(result.Skipped.Count == 1 && result.Skipped[0].EndsWith("in-use.tmp"), "the file in use is left: " + string.Join(", ", result.Skipped));
                Expect(File.Exists(busy) && File.Exists(Path.Combine(places.Temp, "just-now.tmp")), "files in use, and recent ones, stay");
                var cache = Path.Combine(places.LocalAppData, "Google", "Chrome", "User Data", "Default", "Cache");
                Expect(Directory.Exists(cache) && !Directory.EnumerateFileSystemEntries(cache).Any(), "the cache emptied (its folder kept; the browser fills it again)");
                Expect(File.Exists(Path.Combine(places.LocalAppData, "Google", "Chrome", "User Data", "Default", "Bookmarks")), "bookmarks kept");
                Expect(Directory.Exists(Path.Combine(places.Windows, "SoftwareDistribution", "Download")) && !Directory.Exists(Path.Combine(places.Windows, "SoftwareDistribution", "Download", "abc")),
                    "downloaded updates deleted, their folder kept");
                Expect(Directory.Exists(Path.Combine(pc, "Windows.old")), "Windows.old left to Windows' cleanup");
                Expect(Recycler.BinSize() >= binBefore + 1_000_000, "your files are in the Recycle Bin");
                Expect(page.Note.StartsWith("Cleaned"), "a summary: " + page.Note);
                WaitFor(() => !page.IsMeasuring, 60, "measuring again");
                Expect(page.MeasuredOf("chrome").Bytes == 0, "measured again: nothing left in the cache");
                Expect(File.Exists(setup) && File.Exists(Path.Combine(places.Downloads, "report (1).pdf")), "nothing in Downloads went while it wasn't ticked");
                Screenshots.All("Safe to clean: cleaned");

                // Now the Downloads kinds alone.
                foreach (var id in page.Ticked.ToList()) page.Tick(id, false);
                page.Tick("installers", true);
                page.Tick("downloadcopies", true);
                var again = page.Clean();
                Wait(again, 120, "cleaning Downloads");
                Expect(again.Result != null && again.Result.Freed == 225_000, "the old setup file and the copy: " + again.Result?.Freed);
                Expect(!File.Exists(setup) && !File.Exists(Path.Combine(places.Downloads, "report (1).pdf")), "they went to the Recycle Bin");
                Expect(File.Exists(Path.Combine(places.Downloads, "report.pdf")) && File.Exists(Path.Combine(places.Downloads, "NewSetup.exe")), "the report and the new setup file stay");
                WaitFor(() => !page.IsMeasuring, 60, "measuring again");
            });
            Step("Dark theme", () =>
            {
                ThemeManager.Apply(ThemeMode.Dark);
                main.Results.ShowTab("Largest files");
                Pump();
                Screenshots.All("Dark theme");
                main.Results.ShowTab("Search");
                Pump();
                Screenshots.All("Dark theme");
                foreach (var tab in new[] { "Old & empty", "Duplicates", "Changes" })
                {
                    main.Results.ShowTab(tab);
                    Pump();
                    Screenshots.All("Dark theme");
                }
                main.Results.ShowTab("Folders");
                main.ShowClean();
                Pump();
                Screenshots.All("Dark theme");
                main.ShowStart();
                Pump();
                Screenshots.All("Dark theme");
                ThemeManager.Apply(ThemeMode.Light);
                Pump();
            });
            Step("Portable mode: settings kept next to the app, and brought from this PC by a new portable copy", () =>
            {
                // What this PC has in the registry goes into a new portable copy's settings file.
                Settings.Theme = Settings.Theme; // so there's one to bring
                var copy = Path.Combine(_temp, "Portable copy");
                Portable.BringIn(Path.Combine(_temp, "no files"), copy, @"Software\" + AppInfo.Name);
                var brought = File.Exists(Path.Combine(copy, "settings.txt")) ? File.ReadAllText(Path.Combine(copy, "settings.txt")) : string.Empty;
                Expect(brought.Contains("\tTheme\t"), "the settings came along: " + brought.Replace("\n", " | "));
                // In portable mode settings go to the file, not the registry.
                var before = Settings.Theme;
                Portable.UseForTests(Path.Combine(_temp, "Portable data"));
                try
                {
                    Settings.Theme = ThemeMode.Dark;
                    Expect(Settings.Theme == ThemeMode.Dark && File.ReadAllText(Portable.SettingsFile).Contains("\tTheme\tDark"), "kept in the Data folder");
                }
                finally { Portable.UseForTests(null); }
                Expect(Settings.Theme == before, "the registry's own setting untouched");
            });
            Step("Settings window", () => ShowAndClose(new SettingsWindow(main)));
            Step("About window", () => ShowAndClose(About.Build(main)));
            foreach (var (code, heading) in new[] { ("ml", "ക്രമീകരണങ്ങൾ"), ("hi", "सेटिंग्स"), ("ar", "الإعدادات"), ("ta", "அமைப்புகள்") })
                Step("In another language: " + code, () =>
                {
                    LangUi.Use(code);
                    try
                    {
                        Expect(Lang.Current == code, "the language to be loaded from the app");
                        var w = new SettingsWindow(main);
                        OffScreen(w);
                        w.Show();
                        Pump();
                        var texts = LangTexts(w);
                        Expect(texts.Any(t => t != null && t.Contains(heading)), "the settings window in the language: " + string.Join(" | ", texts.Take(8)));
                        Expect(!texts.Contains("Settings") && !texts.Contains("Appearance") && !texts.Contains("Updates"), "no English headings left: " + string.Join(" | ", texts.Take(12)));
                        Expect(w.FlowDirection == (code == "ar" ? FlowDirection.RightToLeft : FlowDirection.LeftToRight), "Arabic windows mirrored, others not");
                        Screenshots.One(w, "Settings in " + code);
                        w.Close();
                        Pump();
                    }
                    finally
                    {
                        LangUi.Use("en");
                    }
                });
            Step("Close main window", () =>
            {
                main?.Close();
                Pump();
            });
        }

        /// <summary>Every text a window shows (its title too), for checking it's in the chosen language.</summary>
        private static List<string> LangTexts(Window w)
        {
            var list = new List<string> { w.Title };
            void Walk(DependencyObject o)
            {
                if (o is System.Windows.Controls.TextBlock t) list.Add(t.Text);
                else if (o is System.Windows.Controls.ContentControl c && c.Content is string text) list.Add(text);
                foreach (var child in LogicalTreeHelper.GetChildren(o))
                    if (child is DependencyObject d) Walk(d);
            }
            Walk(w);
            return list;
        }
    }
}
