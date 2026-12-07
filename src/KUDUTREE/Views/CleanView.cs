// The "Safe to clean" page: each spot with what it holds, ticked to clean, and the Recycler that sends files to the
// Recycle Bin and reads or empties it.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Kudutree.Controls;
using Kudutree.Core;

namespace Kudutree.Views
{
    /// <summary>
    /// "Safe to clean": kinds of files that can go without harm, measured, with a tick box each. Your own files go to the
    /// Recycle Bin; Windows-wide leftovers (administrator rights) are deleted for good after asking; Windows.old and old
    /// system parts are left to Windows' own cleanup.
    /// </summary>
    public sealed class CleanView : Grid
    {
        /// <summary>The main window.</summary>
        private readonly MainWindow _owner;
        /// <summary>The PC's folders (made-up ones in the tests).</summary>
        private readonly Places _places;
        /// <summary>Every spot.</summary>
        private readonly List<CleanSpot> _spots;
        /// <summary>What each spot holds, once measured, by its id.</summary>
        private readonly Dictionary<string, Measured> _measured = new Dictionary<string, Measured>();
        /// <summary>Each spot's tick box.</summary>
        private readonly Dictionary<string, CheckBox> _boxes = new Dictionary<string, CheckBox>();
        /// <summary>The files found, by name, for the Downloads folder's spots (so they can be checked before ticking).</summary>
        private readonly Dictionary<string, TextBlock> _names = new Dictionary<string, TextBlock>();
        /// <summary>Each spot's size.</summary>
        private readonly Dictionary<string, TextBlock> _sizes = new Dictionary<string, TextBlock>();
        /// <summary>A note above the list (what was cleaned, what to do next).</summary>
        private readonly Border _note;
        /// <summary>Its text.</summary>
        private readonly TextBlock _noteText = Ui.Text(string.Empty, 13, wrap: true);
        /// <summary>Its buttons.</summary>
        private readonly StackPanel _noteButtons = Ui.Row();
        /// <summary>Cleans the spots ticked.</summary>
        private readonly Button _clean;
        /// <summary>Stops measuring or cleaning.</summary>
        private readonly Button _stop;
        /// <summary>How much the spots ticked hold.</summary>
        private readonly TextBlock _total = Ui.Subtle(string.Empty, 12.5, false);
        /// <summary>Stops the work going on (null when none is).</summary>
        private CancellationTokenSource _working;

        /// <summary>For the self-test: don't ask before cleaning.</summary>
        public bool SkipConfirm { get; set; }

        /// <summary>Makes the page and starts measuring.</summary>
        public CleanView(MainWindow owner, Places places = null)
        {
            _owner = owner;
            _places = places ?? Places.ThisPc();
            _spots = Cleanup.Spots(_places);
            RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var panel = new StackPanel { Margin = new Thickness(28, 24, 28, 24), MaxWidth = 980, HorizontalAlignment = HorizontalAlignment.Left };
            panel.Children.Add(Ui.Heading("Safe to clean", 22));
            panel.Children.Add(Ui.Subtle("Kinds of files that can go without harm, and how much room each gives back. Only these exact folders are cleaned; "
                                         + "the folders themselves stay, and anything in use is left.", 13).Margin(0, 6, 0, 14));
            _note = Ui.Banner("IconInfo", Ui.Column(_noteText, _noteButtons.Margin(0, 8, 0, 0)));
            _note.Visibility = Visibility.Collapsed;
            panel.Children.Add(_note.Margin(0, 0, 0, 14));

            panel.Children.Add(Section("Your files", "Ticked to start with. They go to the Recycle Bin, so you can still get them back."));
            foreach (var s in _spots.Where(x => x.Way == CleanWay.RecycleBin && x.StartsTicked)) panel.Children.Add(Row(s, true));

            panel.Children.Add(Section("Your Downloads folder", "Not ticked to start with: these are files you chose to download. They go to the Recycle Bin, and you're asked first."));
            foreach (var s in _spots.Where(x => x.Way == CleanWay.RecycleBin && !x.StartsTicked)) panel.Children.Add(Row(s, false));

            var admin = Admin.IsAdmin;
            panel.Children.Add(Section("Windows-wide leftovers", admin
                ? "Not ticked to start with. Windows doesn't put these in the Recycle Bin, so they're deleted for good (you're asked first)."
                : "These need administrator rights, and are deleted for good (you're asked first)."));
            if (!admin)
                panel.Children.Add(Ui.Small(Ui.Button("Restart KUDUTREE as administrator", "IconShield", "SecondaryButton", (s, e) =>
                {
                    if (Admin.RestartElevated(new[] { "--clean" })) _owner.Close();
                })).Margin(0, 0, 0, 8));
            foreach (var s in _spots.Where(x => x.Way == CleanWay.Permanently)) panel.Children.Add(Row(s, false, admin));

            panel.Children.Add(Section("Only Windows' own cleanup can remove these", "They're tied to how Windows runs and updates, so KUDUTREE doesn't delete them file by file."));
            foreach (var s in _spots.Where(x => x.Way == CleanWay.WindowsCleanup)) panel.Children.Add(Row(s, false));
            panel.Children.Add(Ui.Small(Ui.Button("Open Windows' cleanup", "IconExternal", "SecondaryButton", (s, e) => OpenWindowsCleanup())).Margin(0, 8, 0, 0));

            Children.Add(new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false });

            _clean = Ui.Button("Clean", "IconTrash", "PrimaryButton", async (s, e) => await Clean());
            _stop = Ui.Button("Stop", "IconStop", "SecondaryButton", (s, e) => _working?.Cancel());
            _stop.Visibility = Visibility.Collapsed;
        }

        /// <summary>The footer for this page (the total ticked and the buttons).</summary>
        public void ShowFooter() =>
            _owner.SetFooter(_total, Ui.Button("Measure again", "IconRefresh", "GhostButton", async (s, e) => await Measure()), _stop, _clean);

        // ================================================================ for the self-test

        /// <summary>True while measuring.</summary>
        public bool IsMeasuring { get; private set; }
        /// <summary>True while cleaning.</summary>
        public bool IsCleaning => _working != null;
        /// <summary>The note shown (null when none), for the self-test.</summary>
        public string Note => _note.Visibility == Visibility.Visible ? _noteText.Text : null;
        /// <summary>What a spot holds, once measured.</summary>
        public Measured MeasuredOf(string id) => _measured.TryGetValue(id, out var m) ? m : null;

        /// <summary>Ticks or unticks a spot.</summary>
        public void Tick(string id, bool on)
        {
            if (_boxes.TryGetValue(id, out var b) && b.IsEnabled) b.IsChecked = on;
        }

        /// <summary>The spots ticked.</summary>
        public IEnumerable<string> Ticked => _boxes.Where(b => b.Value.IsChecked == true && b.Value.IsEnabled).Select(b => b.Key);

        // ================================================================ building

        /// <summary>A heading with a line under it.</summary>
        private static UIElement Section(string title, string text) =>
            Ui.Column(Ui.Heading(title, 15), Ui.Subtle(text, 12.5, true).Margin(0, 3, 0, 6)).Margin(0, 14, 0, 0);

        /// <summary>A spot's row: its tick box, name, what it is and its size.</summary>
        private UIElement Row(CleanSpot spot, bool ticked, bool enabled = true)
        {
            var g = Ui.Columns(Ui.Auto, Ui.Star(), Ui.Auto);
            if (spot.Way != CleanWay.WindowsCleanup)
            {
                var box = new CheckBox { IsChecked = ticked, IsEnabled = enabled, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 10, 0) };
                System.Windows.Automation.AutomationProperties.SetName(box, spot.Name);
                box.Click += (s, e) => UpdateTotal();
                _boxes[spot.Id] = box;
                g.Children.Add(box.At(0, 0));
            }
            else g.Children.Add(Ui.Icon("IconInfo", 15).Margin(2, 2, 12, 0).At(0, 0));
            var text = Ui.Column(Ui.Text(spot.Name, 13.5, bold: true), Ui.Subtle(spot.About, 12, true).Margin(0, 2, 0, 0));
            var folder = spot.Folders.FirstOrDefault(f => !string.IsNullOrEmpty(f) && Directory.Exists(f));
            if (!spot.StartsTicked)
            {
                var names = Ui.Subtle(string.Empty, 11.5, true);
                names.Visibility = Visibility.Collapsed;
                _names[spot.Id] = names;
                text.Children.Add(names.Margin(0, 4, 0, 0));
            }
            if (folder != null) text.Children.Add(Ui.Link("Show the files", (s, e) => AppInfo.OpenFolder(folder)).Margin(0, 2, 0, 0));
            g.Children.Add(text.At(0, 1));
            var size = Ui.Text(spot.Folders.Count == 0 ? "–" : "Measuring...", 13, bold: true);
            size.HorizontalAlignment = HorizontalAlignment.Right;
            size.MinWidth = 110;
            size.TextAlignment = TextAlignment.Right;
            _sizes[spot.Id] = size;
            g.Children.Add(size.Margin(16, 0, 0, 0).At(0, 2));
            return new Border { Child = g, Padding = new Thickness(12, 10, 12, 10), BorderThickness = new Thickness(0, 0, 0, 1) }.Res(Border.BorderBrushProperty, "BorderBrush");
        }

        // ================================================================ measuring

        /// <summary>Measures every spot in the background.</summary>
        public async Task Measure()
        {
            if (IsMeasuring || IsCleaning) return;
            IsMeasuring = true;
            _clean.IsEnabled = false;
            _measured.Clear();
            foreach (var s in _spots.Where(x => x.Folders.Count > 0)) _sizes[s.Id].Text = "Measuring...";
            foreach (var spot in _spots.Where(x => x.Folders.Count > 0))
            {
                var m = await Task.Run(() => Cleanup.Measure(spot, DateTime.Now));
                _measured[spot.Id] = m;
                _sizes[spot.Id].Text = m.Bytes == 0 ? "Nothing" : Format.Size(m.Bytes);
                _sizes[spot.Id].ToolTip = Format.Count(m.Files, "file") + (m.TooNew > 0 ? $" ({m.TooNew:N0} recent ones left)" : string.Empty);
                if (_names.TryGetValue(spot.Id, out var names))
                {
                    // The files' own names, never translated; a copy says what it's a copy of.
                    var shown = m.Items.Take(8).Select(i => i.CopyOf == null ? Path.GetFileName(i.Path) : Lang.T("{0} (a copy of {1})", Path.GetFileName(i.Path), Path.GetFileName(i.CopyOf)));
                    names.Text = string.Join(" · ", shown) + (m.Items.Count > 8 ? " " + Lang.T("and {0} more", (m.Items.Count - 8).ToString("N0")) : string.Empty);
                    names.Visibility = m.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                }
                UpdateTotal();
            }
            IsMeasuring = false;
            _clean.IsEnabled = true;
            UpdateTotal();
        }

        /// <summary>Shows how much the spots ticked hold.</summary>
        private void UpdateTotal()
        {
            var bytes = Ticked.Select(id => MeasuredOf(id)?.Bytes ?? 0).Sum();
            _total.Text = IsMeasuring ? "Measuring..." : bytes == 0 ? "Tick what to clean." : $"Ticked: {Format.Size(bytes)}";
            _clean.Content = Ui.Label("IconTrash", bytes == 0 ? "Clean" : "Clean " + Format.Size(bytes));
        }

        // ================================================================ cleaning

        /// <summary>Cleans what's ticked. Returns what was done, or null when nothing was (cancelled before starting).</summary>
        public async Task<CleanResult> Clean()
        {
            if (IsMeasuring || IsCleaning) return null;
            var chosen = Ticked.Select(MeasuredOf).Where(m => m != null && m.Items.Count > 0).ToList();
            if (chosen.Count == 0)
            {
                ShowNote("Nothing ticked to clean.");
                return null;
            }
            var recycled = chosen.Where(m => m.Spot.Way == CleanWay.RecycleBin).Sum(m => m.Bytes);
            var permanent = chosen.Where(m => m.Spot.Way == CleanWay.Permanently).Sum(m => m.Bytes);
            if (!SkipConfirm)
            {
                if (permanent > 0 && !Dialogs.Confirm(_owner, $"Delete {Format.Size(permanent)} of Windows-wide leftovers for good? They don't go to the Recycle Bin."))
                    return null;
                // Files from your Downloads folder are always asked about, whatever Settings say.
                var downloads = chosen.Where(m => !m.Spot.StartsTicked).Sum(m => m.Bytes);
                if (downloads > 0 && !Dialogs.Confirm(_owner, Lang.T("Move {0} of files to the Recycle Bin, {1} of them from your Downloads folder?", Format.Size(recycled), Format.Size(downloads))))
                    return null;
                if (permanent == 0 && downloads == 0 && Settings.ConfirmRecycle && !Dialogs.Confirm(_owner, $"Move {Format.Size(recycled)} of files to the Recycle Bin?"))
                    return null;
            }
            _working = new CancellationTokenSource();
            var token = _working.Token;
            _clean.Visibility = Visibility.Collapsed;
            _stop.Visibility = Visibility.Visible;
            var total = recycled + permanent;
            ShowNote("Cleaning...");
            var finished = false; // set on this thread once cleaning ends
            try
            {
                var last = DateTime.MinValue;
                var result = await Task.Run(() => Cleanup.Clean(chosen, Recycler.Recycle, done =>
                {
                    if ((DateTime.UtcNow - last).TotalMilliseconds < 200) return;
                    last = DateTime.UtcNow;
                    // A progress line that arrives after the end mustn't cover the summary.
                    Dispatcher.BeginInvoke(new Action(() => { if (!finished) _noteText.Text = $"Cleaning: {Format.Size(done)} of {Format.Size(total)}"; }));
                }, token));
                finished = true;
                Report(result);
                return result;
            }
            catch (OperationCanceledException)
            {
                finished = true;
                ShowNote("Stopped. What was cleaned so far is gone; the rest is still there.");
                return null;
            }
            finally
            {
                finished = true;
                _working = null;
                _clean.Visibility = Visibility.Visible;
                _stop.Visibility = Visibility.Collapsed;
                await Measure();
            }
        }

        /// <summary>Says what was cleaned, and what couldn't be.</summary>
        private void Report(CleanResult r)
        {
            // Whole sentences, each in the language in use.
            var text = Lang.T("Cleaned {0} ({1}).", Format.Size(r.Freed), Format.Count(r.FilesCleaned, "file"));
            if (r.Skipped.Count > 0)
                text += " " + Lang.T(r.Skipped.Count == 1 ? "1 item was left because a program has it open (close it and clean again)." : "{0} items were left because a program has them open (close it and clean again).", r.Skipped.Count.ToString("N0"));
            var bin = Recycler.BinSize();
            if (bin > 0) text += " " + Lang.T("{0} is in the Recycle Bin: the space comes back when it's emptied.", Format.Size(bin));
            ShowNote(text, bin > 0 ? Ui.Small(Ui.Button("Empty the Recycle Bin", "IconTrash", "SecondaryButton", (s, e) =>
            {
                Recycler.EmptyBin(_owner);
                Report(new CleanResult { Freed = r.Freed, FilesCleaned = r.FilesCleaned });
            })) : null);
        }

        /// <summary>Shows a note above the list.</summary>
        private void ShowNote(string text, Button button = null)
        {
            _noteText.Text = text;
            _noteButtons.Children.Clear();
            if (button != null) _noteButtons.Children.Add(button);
            _noteButtons.Visibility = button != null ? Visibility.Visible : Visibility.Collapsed;
            _note.Visibility = Visibility.Visible;
        }

        /// <summary>Opens Windows' own cleanup (for Windows.old and old system parts).</summary>
        private static void OpenWindowsCleanup()
        {
            try { Process.Start(new ProcessStartInfo("cleanmgr.exe") { UseShellExecute = true }); }
            catch (Exception)
            {
                try { Process.Start(new ProcessStartInfo("ms-settings:storagesense") { UseShellExecute = true }); }
                catch (Exception) { /* nothing more to try */ }
            }
        }
    }

    /// <summary>Windows' Recycle Bin: moving many files into it at once, its size, and emptying it.</summary>
    public static class Recycler
    {
        /// <summary>Moves files and folders to the Recycle Bin, without asking or showing anything. True when all of it worked.</summary>
        public static bool Recycle(IList<string> paths)
        {
            if (paths.Count == 0) return true;
            var op = new SHFILEOPSTRUCT
            {
                wFunc = FO_DELETE,
                pFrom = string.Join("\0", paths.Select(p => p.StartsWith(@"\\?\") ? p.Substring(4) : p)) + "\0\0",
                fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI | FOF_NOCONFIRMMKDIR | FOF_WANTNUKEWARNING
            };
            try
            {
                var code = SHFileOperation(ref op);
                return code == 0 && !op.fAnyOperationsAborted;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>How much is in the Recycle Bin now (all drives).</summary>
        public static long BinSize()
        {
            try
            {
                // The answer is laid out differently by 32- and 64-bit Windows.
                if (IntPtr.Size == 8)
                {
                    var info = new SHQUERYRBINFO64 { cbSize = Marshal.SizeOf(typeof(SHQUERYRBINFO64)) };
                    return SHQueryRecycleBin(null, ref info) == 0 ? info.i64Size : 0;
                }
                var info32 = new SHQUERYRBINFO32 { cbSize = Marshal.SizeOf(typeof(SHQUERYRBINFO32)) };
                return SHQueryRecycleBin(null, ref info32) == 0 ? info32.i64Size : 0;
            }
            catch (Exception) { return 0; }
        }

        /// <summary>Empties the Recycle Bin; Windows asks first.</summary>
        public static void EmptyBin(Window owner)
        {
            var hwnd = owner == null ? IntPtr.Zero : new System.Windows.Interop.WindowInteropHelper(owner).Handle;
            try { SHEmptyRecycleBin(hwnd, null, 0); }
            catch (Exception) { /* Windows shows its own messages */ }
        }

        /// <summary>SHFileOperation's "delete".</summary>
        private const uint FO_DELETE = 3;
        /// <summary>Its flags: no progress window, no question, to the Recycle Bin, no error windows.</summary>
        private const ushort FOF_SILENT = 0x0004, FOF_NOCONFIRMATION = 0x0010, FOF_ALLOWUNDO = 0x0040, FOF_NOCONFIRMMKDIR = 0x0200, FOF_NOERRORUI = 0x0400;
        // If the Recycle Bin can't take something (too big, a network drive), Windows asks before deleting it for good,
        // instead of deleting it without a word.
        private const ushort FOF_WANTNUKEWARNING = 0x4000;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SHFILEOPSTRUCT
        {
            /// <summary>The window Windows' questions belong to.</summary>
            public IntPtr hwnd;
            /// <summary>What to do.</summary>
            public uint wFunc;
            /// <summary>The paths, each ending in a zero, the list ending in two.</summary>
            public string pFrom;
            /// <summary>Where to (not used for deleting).</summary>
            public string pTo;
            /// <summary>The flags.</summary>
            public ushort fFlags;
            /// <summary>Not used.</summary>
            [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
            public IntPtr hNameMappings;
            /// <summary>Not used.</summary>
            public string lpszProgressTitle;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 8)]
        private struct SHQUERYRBINFO64
        {
            /// <summary>The size of this structure.</summary>
            public int cbSize;
            /// <summary>How many bytes the Recycle Bin holds.</summary>
            public long i64Size;
            /// <summary>How many items it holds.</summary>
            public long i64NumItems;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        private struct SHQUERYRBINFO32
        {
            /// <summary>The size of this structure (for 32-bit Windows).</summary>
            public int cbSize;
            /// <summary>How many bytes the Recycle Bin holds.</summary>
            public long i64Size;
            /// <summary>How many items it holds.</summary>
            public long i64NumItems;
        }

        /// <summary>Windows' call that moves files to the Recycle Bin.</summary>
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHFileOperation(ref SHFILEOPSTRUCT lpFileOp);

        /// <summary>Asks how much the Recycle Bin holds (64-bit).</summary>
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHQueryRecycleBin(string pszRootPath, ref SHQUERYRBINFO64 pSHQueryRBInfo);

        /// <summary>Asks how much the Recycle Bin holds (32-bit).</summary>
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHQueryRecycleBin(string pszRootPath, ref SHQUERYRBINFO32 pSHQueryRBInfo);

        /// <summary>Empties the Recycle Bin.</summary>
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHEmptyRecycleBin(IntPtr hwnd, string pszRootPath, uint dwFlags);
    }
}
