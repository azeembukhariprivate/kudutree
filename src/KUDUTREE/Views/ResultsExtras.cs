// The results' other pages: old files, empty folders, duplicates, and what changed since a saved scan.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Kudutree.Controls;
using Kudutree.Core;

namespace Kudutree.Views
{
    /// <summary>The "Old & empty", "Duplicates" and "Changes" tabs.</summary>
    public sealed partial class ResultsView
    {
        /// <summary>How long ago old files last changed.</summary>
        private static readonly (string Text, int Days)[] AgeChoices = { ("for a year", 365), ("for 2 years", 730), ("for 3 years", 1095), ("for 5 years", 1826) };
        /// <summary>How big old files must be.</summary>
        private static readonly (string Text, long Bytes)[] OldSizeChoices = { ("of any size", 1), ("of 1 MB or more", 1L << 20), ("of 10 MB or more", 10L << 20), ("of 100 MB or more", 100L << 20) };
        /// <summary>How big duplicates must be.</summary>
        private static readonly (string Text, long Bytes)[] DupSizeChoices = { ("100 KB or more", 100L << 10), ("1 MB or more", 1L << 20), ("10 MB or more", 10L << 20), ("100 MB or more", 100L << 20), ("Any size", 1) };

        /// <summary>The old files' rows.</summary>
        private readonly RowList<ItemRow> _oldRows = new RowList<ItemRow>();
        /// <summary>The empty folders' rows.</summary>
        private readonly RowList<ItemRow> _emptyRows = new RowList<ItemRow>();
        /// <summary>The duplicates' rows.</summary>
        private readonly RowList<ItemRow> _dupRows = new RowList<ItemRow>();
        /// <summary>The changes' rows.</summary>
        private readonly RowList<ItemRow> _changeRows = new RowList<ItemRow>();
        /// <summary>The age chosen.</summary>
        private readonly ComboBox _age = new ComboBox { MinWidth = 120 };
        /// <summary>The size of old files chosen.</summary>
        private readonly ComboBox _oldSize = new ComboBox { MinWidth = 150 };
        /// <summary>The size of duplicates chosen.</summary>
        private readonly ComboBox _dupSize = new ComboBox { MinWidth = 150 };
        /// <summary>The saved scan to compare with.</summary>
        private readonly ComboBox _savedScans = new ComboBox { MinWidth = 320 };
        /// <summary>A line about the old files.</summary>
        private readonly TextBlock _oldStatus = Ui.Subtle(string.Empty, 12, false);
        /// <summary>A line about the empty folders.</summary>
        private readonly TextBlock _emptyStatus = Ui.Subtle(string.Empty, 12, false);
        /// <summary>A line about the duplicates.</summary>
        private readonly TextBlock _dupStatus = Ui.Subtle(string.Empty, 12, false);
        /// <summary>A line about the changes.</summary>
        private readonly TextBlock _changeStatus = Ui.Subtle(string.Empty, 12);
        /// <summary>The pages, once made.</summary>
        private UIElement _oldPage, _dupPage, _changePage;
        /// <summary>Stops looking for duplicates.</summary>
        private CancellationTokenSource _dupCancel;
        /// <summary>The last comparison.</summary>
        private ComparisonResult _comparison;
        /// <summary>The kind of change shown ("All", "Grew"...).</summary>
        private string _changeFilter = "All";

        /// <summary>The old files' rows (for the self-test).</summary>
        public IReadOnlyList<ItemRow> OldRows => _oldRows;
        /// <summary>The empty folders' rows.</summary>
        public IReadOnlyList<ItemRow> EmptyRows => _emptyRows;
        /// <summary>The duplicates' rows.</summary>
        public IReadOnlyList<ItemRow> DuplicateRows => _dupRows;
        /// <summary>The changes' rows.</summary>
        public IReadOnlyList<ItemRow> ChangeRows => _changeRows;
        /// <summary>The last comparison.</summary>
        public ComparisonResult LastComparison => _comparison;

        /// <summary>The button that moves the empty folders to the Recycle Bin.</summary>
        private Button RecycleEmptyButton => _recycleEmptyButton ?? (_recycleEmptyButton = Ui.Small(Ui.Button("Move them all to the Recycle Bin", "IconTrash", "SecondaryButton", async (s, e) => await RecycleEmptyFolders(true))));
        /// <summary>That button, once made.</summary>
        private Button _recycleEmptyButton;

        // ================================================================== old and empty

        /// <summary>The old files and empty folders page.</summary>
        private UIElement OldPage()
        {
            if (_oldPage == null)
            {
                foreach (var c in AgeChoices) _age.Items.Add(c.Text);
                foreach (var c in OldSizeChoices) _oldSize.Items.Add(c.Text);
                _age.SelectedIndex = 0;
                _oldSize.SelectedIndex = 1;
                _age.SelectionChanged += (s, e) => FillOld();
                _oldSize.SelectionChanged += (s, e) => FillOld();

                var oldHead = Ui.Row(Ui.Text("Files not opened or changed ", 13), _age, Ui.Text("  ", 13), _oldSize);
                var grid = new Grid();
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(3, GridUnitType.Star) });
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2, GridUnitType.Star) });
                grid.Children.Add(oldHead.Margin(4, 0, 0, 4).At(0));
                grid.Children.Add(Ui.Column(_oldStatus, Ui.Subtle("Windows doesn't always record when a file is opened, so a file counts as old only if it wasn't changed or (as far as Windows knows) opened.", 11.5))
                    .Margin(4, 0, 0, 6).At(1));
                grid.Children.Add(ItemList(_oldRows).At(2));
                var emptyHead = Ui.Columns(Ui.Star(), Ui.Auto);
                emptyHead.Children.Add(Ui.Column(Ui.Heading("Empty folders", 14), _emptyStatus).At(0, 0));
                emptyHead.Children.Add(RecycleEmptyButton.At(0, 1));
                grid.Children.Add(emptyHead.Margin(4, 14, 0, 6).At(3));
                grid.Children.Add(ItemList(_emptyRows).At(4));
                _oldPage = grid;
            }
            if (_oldRows.Count == 0 && _emptyRows.Count == 0) FillOld();
            return _oldPage;
        }

        /// <summary>Fills the old files and empty folders.</summary>
        private void FillOld()
        {
            if (Scan == null || _live || _age.SelectedIndex < 0) return;
            var days = AgeChoices[_age.SelectedIndex].Days;
            var min = OldSizeChoices[Math.Max(0, _oldSize.SelectedIndex)].Bytes;
            var old = Queries.OldFiles(ViewRoot, DateTime.Now.AddDays(-days), min, RowBase.OnDisk, out var total, out var totalSize, 2000);
            _oldRows.Replace(old.Select(n => new ItemRow { Node = n, ShowLastUsed = true }));
            _oldStatus.Text = total == 0 ? "None found." : $"{Format.Count(total, "file")}, {Format.Size(totalSize)} in all" + (total > old.Count ? $" (the biggest {old.Count:N0} are listed)" : string.Empty) + ". The date is when each was last opened or changed.";

            var empty = Queries.EmptyFolders(ViewRoot);
            _emptyRows.Replace(empty.Select(n => new ItemRow { Node = n, Extra = n.Folders > 0 ? Lang.T("{0} inside", Format.Count(n.Folders, "empty folder")) : string.Empty }));
            _emptyStatus.Text = empty.Count == 0 ? "No empty folders." : $"{Format.Count(empty.Count, "folder")} with no files in them (counting empty folders inside only once).";
            RecycleEmptyButton.IsEnabled = empty.Count > 0;
        }

        /// <summary>Moves every listed empty folder to the Recycle Bin. Returns how many went.</summary>
        public async Task<int> RecycleEmptyFolders(bool ask)
        {
            var folders = _emptyRows.Select(r => r.Node).Where(n => n != null && !n.Has(NodeFlags.Deleted)).ToList();
            if (folders.Count == 0) return 0;
            if (ask && !Dialogs.Confirm(Window.GetWindow(this), $"Move {Format.Count(folders.Count, "empty folder")} to the Recycle Bin?")) return 0;
            var done = 0;
            foreach (var folder in folders)
            {
                if (folder.Files > 0 || Protection.Reason(folder) != null) continue; // something was added since, or Windows needs it
                await Actions.Delete(folder, false);
                if (Actions.Exists(folder)) continue;
                Queries.Remove(Scan, folder);
                done++;
            }
            AfterChange();
            return done;
        }

        // ================================================================== duplicates

        /// <summary>The duplicates page: exact copies, or photos that look alike.</summary>
        private UIElement DuplicatesPage()
        {
            if (_dupPage != null) return _dupPage;
            foreach (var c in DupSizeChoices) _dupSize.Items.Add(c.Text);
            _dupSize.SelectedIndex = 1;
            var find = Ui.Button("Find duplicates", "IconSearch", "PrimaryButton", async (s, e) => await FindDuplicates());
            var findPhotos = Ui.Button("Find look-alike photos", "IconSearch", "PrimaryButton", async (s, e) => await FindLookAlikes());
            var stop = Ui.Button("Stop", "IconStop", "SecondaryButton", (s, e) => _dupCancel?.Cancel());
            stop.Visibility = Visibility.Collapsed;
            findPhotos.Visibility = Visibility.Collapsed;
            _findDupsButton = find;
            _findPhotosButton = findPhotos;
            _stopDupsButton = stop;
            _dupSizeLabel = Ui.Text("Files of ", 13);
            _recyclePhotosButton = Ui.Button("Move the extra copies to the Recycle Bin", "IconTrash", "SecondaryButton", async (s, e) => await RecycleExtraPhotos(true));
            _recyclePhotosButton.Visibility = Visibility.Collapsed;
            _recyclePhotosButton.IsEnabled = false;
            var kinds = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
            foreach (var photos in new[] { false, true })
            {
                var chip = new RadioButton { Content = photos ? "Photos that look alike" : "Exact copies", GroupName = "dupkind", IsChecked = !photos }.Styled("ChipRadio");
                chip.Checked += (s, e) => SetDuplicateKind(photos);
                kinds.Children.Add(chip);
                if (photos) _photosChip = chip;
                else _exactChip = chip;
            }
            var head = Ui.Row(_dupSizeLabel, _dupSize, find.Margin(10, 0, 0, 0), findPhotos, stop.Margin(8, 0, 0, 0), _recyclePhotosButton.Margin(8, 0, 0, 0));
            _dupNote = Ui.Subtle(ExactNote, 11.5);
            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition());
            grid.Children.Add(Ui.Column(kinds, head).Margin(4, 0, 0, 6).At(0));
            grid.Children.Add(Ui.Column(_dupStatus, _dupNote).Margin(4, 0, 0, 8).At(1));
            grid.Children.Add(ItemList(_dupRows).At(2));
            _dupStatus.Text = Lang.T("Looks for identical files in {0}.", ViewRoot?.Path ?? Lang.T("the scan"));
            return _dupPage = grid;
        }

        /// <summary>The note under the exact copies.</summary>
        private const string ExactNote = "Files count as duplicates only when their whole contents are the same. Online-only OneDrive files aren't read (that would download them), and hard links are one file already.";
        /// <summary>The note under the photos that look alike.</summary>
        private const string PhotosNote = "Photos count as alike when they show the same picture at another size, quality or file type, such as a photo and the smaller copy a chat app sent. The copy with the most detail is suggested to keep. Online-only OneDrive files aren't read.";

        /// <summary>True while photos that look alike are shown (else exact copies).</summary>
        private bool _lookAlikes;
        /// <summary>The kind chips.</summary>
        private RadioButton _exactChip, _photosChip;
        /// <summary>"Files of", before the size.</summary>
        private TextBlock _dupSizeLabel;
        /// <summary>The note under the status line.</summary>
        private TextBlock _dupNote;
        /// <summary>The buttons to look for photos and to move the extra copies to the Recycle Bin.</summary>
        private Button _findPhotosButton, _recyclePhotosButton;

        /// <summary>True while photos that look alike are shown (for the self-test).</summary>
        public bool ShowingLookAlikes => _lookAlikes;
        /// <summary>Where the photos' fingerprints are kept (the self-test uses its own).</summary>
        public static string LookStoreFile = LookStore.DefaultFile;

        /// <summary>Shows exact copies, or photos that look alike.</summary>
        public void ShowDuplicateKind(bool photos)
        {
            DuplicatesPage();
            var chip = photos ? _photosChip : _exactChip;
            if (chip.IsChecked == true) SetDuplicateKind(photos);
            else chip.IsChecked = true;
        }

        /// <summary>Switches between exact copies and photos that look alike (a search running is stopped).</summary>
        private void SetDuplicateKind(bool photos)
        {
            if (_dupPage == null) return;
            if (_lookAlikes != photos)
            {
                _dupCancel?.Cancel();
                _dupRows.Replace(Enumerable.Empty<ItemRow>());
                PhotoReader.Forget();
            }
            _lookAlikes = photos;
            var exact = photos ? Visibility.Collapsed : Visibility.Visible;
            var look = photos ? Visibility.Visible : Visibility.Collapsed;
            _dupSizeLabel.Visibility = exact;
            _dupSize.Visibility = exact;
            _findDupsButton.Visibility = exact;
            _findPhotosButton.Visibility = look;
            _recyclePhotosButton.Visibility = look;
            _recyclePhotosButton.IsEnabled = ExtraPhotos().Count > 0;
            _dupNote.Text = Lang.T(photos ? PhotosNote : ExactNote);
            if (_dupRows.Count == 0 && _dupCancel == null)
                _dupStatus.Text = photos
                    ? Lang.T("Looks for photos that look alike in {0}.", ViewRoot?.Path ?? Lang.T("the scan"))
                    : Lang.T("Looks for identical files in {0}.", ViewRoot?.Path ?? Lang.T("the scan"));
        }

        /// <summary>The buttons to look for duplicates and stop.</summary>
        private Button _findDupsButton, _stopDupsButton;

        /// <summary>Looks for duplicates in the background and lists them.</summary>
        public async Task FindDuplicates(long? minSize = null)
        {
            if (Scan == null || _live || _dupCancel != null) return;
            DuplicatesPage();
            if (_lookAlikes) ShowDuplicateKind(false);
            var min = minSize ?? DupSizeChoices[Math.Max(0, _dupSize.SelectedIndex)].Bytes;
            var cancel = _dupCancel = new CancellationTokenSource();
            var progress = new DuplicateProgress();
            _findDupsButton.IsEnabled = false;
            _stopDupsButton.Visibility = Visibility.Visible;
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            timer.Tick += (s, e) => _dupStatus.Text = $"{progress.Phase}… {progress.Done:N0} of {progress.Total:N0} files · {Format.Size(progress.BytesRead)} read";
            timer.Start();
            var root = ViewRoot;
            try
            {
                var groups = await Task.Run(() => Duplicates.Find(root, min, progress, cancel.Token));
                cancel.Token.ThrowIfCancellationRequested(); // stopped (or switched to photos) just as it finished
                var rows = new List<ItemRow>();
                foreach (var g in groups.Take(2000))
                {
                    rows.Add(new ItemRow
                    {
                        Header = true,
                        IconKey = "IconCopy",
                        Title = Lang.T("{0} copies of {1}", g.Files.Count, g.Files[0].Name),
                        Subtitle = Lang.T("{0} each", Format.Size(g.Size)),
                        Value = Format.Size(g.Wasted),
                        Extra = Lang.T("could be freed"),
                        Date = string.Empty
                    });
                    rows.AddRange(g.Files.Select(f => new ItemRow { Node = f, Nested = true, Value = Format.Size(f.Size) }));
                }
                _dupRows.Replace(rows);
                var wasted = groups.Sum(g => g.Wasted);
                _dupStatus.Text = groups.Count == 0 ? "No duplicates found." :
                    $"{Format.Count(groups.Count, "set")} of identical files; {Format.Size(wasted)} could be freed by keeping one of each." +
                    (groups.Count > 2000 ? " The 2,000 biggest sets are listed." : string.Empty) +
                    (progress.Unreadable > 0 ? $" {Format.Count(progress.Unreadable, "file")} couldn't be read." : string.Empty);
            }
            catch (OperationCanceledException)
            {
                if (!_lookAlikes) _dupStatus.Text = "Stopped.";
                else if (_dupRows.Count == 0) _dupStatus.Text = Lang.T("Looks for photos that look alike in {0}.", ViewRoot?.Path ?? Lang.T("the scan"));
            }
            finally
            {
                timer.Stop();
                if (_dupCancel == cancel) _dupCancel = null;
                _findDupsButton.IsEnabled = true;
                _stopDupsButton.Visibility = Visibility.Collapsed;
            }
        }

        /// <summary>
        /// Looks for photos that look alike in the background (each photo opened small for its fingerprint; ones seen
        /// before and not changed since come from the store) and lists them, the copy to keep first in each group.
        /// </summary>
        public async Task FindLookAlikes()
        {
            if (Scan == null || _live || _dupCancel != null) return;
            DuplicatesPage();
            if (!_lookAlikes) ShowDuplicateKind(true);
            var cancel = _dupCancel = new CancellationTokenSource();
            var progress = new LookAlikeProgress();
            _findPhotosButton.IsEnabled = false;
            _recyclePhotosButton.IsEnabled = false;
            _stopDupsButton.Visibility = Visibility.Visible;
            _dupRows.Replace(Enumerable.Empty<ItemRow>());
            PhotoReader.Forget();
            _dupStatus.Text = Lang.T("Looking for photos…");
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            timer.Tick += (s, e) =>
            {
                if (progress.Total > 0) _dupStatus.Text = Lang.T("Looking at photos… {0} of {1}", progress.Done.ToString("N0"), progress.Total.ToString("N0"));
            };
            timer.Start();
            var root = ViewRoot;
            var storeFile = LookStoreFile;
            try
            {
                var (groups, looked) = await Task.Run(() =>
                {
                    var files = LookAlike.Candidates(root);
                    var store = LookStore.Load(storeFile);
                    List<Photo> photos;
                    try { photos = PhotoReader.ReadAll(files, store, progress, cancel.Token); }
                    finally
                    {
                        try { store.Save(storeFile); }
                        catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException) { /* only slower next time */ }
                    }
                    return (LookAlike.Find(photos, cancel.Token), files.Count);
                });
                cancel.Token.ThrowIfCancellationRequested();
                var rows = new List<ItemRow>();
                foreach (var g in groups.Take(2000))
                {
                    rows.Add(new ItemRow
                    {
                        Header = true,
                        IconKey = "IconCopy",
                        Title = Lang.T("{0} copies of {1}", g.Photos.Count, g.Keep.Node.Name),
                        Subtitle = Lang.T("The best copy is {0} × {1}", g.Keep.Width, g.Keep.Height),
                        Value = Format.Size(g.Freed),
                        Extra = Lang.T("could be freed"),
                        Date = string.Empty
                    });
                    rows.AddRange(g.Photos.Select(p => new ItemRow
                    {
                        Node = p.Node,
                        Nested = true,
                        Value = Format.Size(p.Node.Size),
                        PhotoPath = p.Node.Path,
                        Keep = p == g.Keep,
                        Extra = p == g.Keep ? Lang.T("Keep") : string.Empty,
                        Subtitle = $"{p.Width} × {p.Height} · {p.Node.Parent?.Path}"
                    }));
                }
                _dupRows.Replace(rows);
                var freed = groups.Sum(g => g.Freed);
                var text = Lang.T("Looked at {0}.", Format.Count(looked, "photo")) + " " + (groups.Count == 0
                    ? Lang.T("No photos that look alike were found.")
                    : Lang.T("{0} of photos that look alike; {1} could be freed by keeping the best copy of each.", Format.Count(groups.Count, "set"), Format.Size(freed)));
                if (groups.Count > 2000) text += " " + Lang.T("The 2,000 biggest sets are listed.");
                if (progress.Unreadable > 0) text += " " + Lang.T("{0} couldn't be opened.", Format.Count(progress.Unreadable, "photo"));
                _dupStatus.Text = text;
            }
            catch (OperationCanceledException)
            {
                if (_lookAlikes) _dupStatus.Text = Lang.T("Stopped.");
                else if (_dupRows.Count == 0) _dupStatus.Text = Lang.T("Looks for identical files in {0}.", ViewRoot?.Path ?? Lang.T("the scan"));
            }
            finally
            {
                timer.Stop();
                if (_dupCancel == cancel) _dupCancel = null;
                _findPhotosButton.IsEnabled = true;
                _stopDupsButton.Visibility = Visibility.Collapsed;
                _recyclePhotosButton.IsEnabled = ExtraPhotos().Count > 0;
            }
        }

        /// <summary>
        /// The photos that could go: in each group, every photo but the one to keep, and only while the one to keep is
        /// still there. Photos Windows needs, and photos on network drives (which have no Recycle Bin), are left.
        /// </summary>
        private List<Node> ExtraPhotos(bool checkKept = false)
        {
            var extra = new List<Node>();
            var rows = _dupRows.ToList();
            for (var i = 0; i < rows.Count; i++)
            {
                if (!rows[i].Header) continue;
                var members = new List<ItemRow>();
                for (var j = i + 1; j < rows.Count && !rows[j].Header; j++)
                    if (rows[j].PhotoPath != null && rows[j].Node != null && !rows[j].Node.Has(NodeFlags.Deleted)) members.Add(rows[j]);
                var keep = members.FirstOrDefault(r => r.Keep);
                if (keep == null || (checkKept && !Actions.Exists(keep.Node))) continue;
                extra.AddRange(members.Where(r => !r.Keep && Protection.Reason(r.Node) == null && !Paths.IsUnc(r.Node.Path)).Select(r => r.Node));
            }
            return extra.Distinct().ToList();
        }

        /// <summary>
        /// Moves every photo but the one to keep in each group to the Recycle Bin (asked first). Returns how many went.
        /// </summary>
        public async Task<int> RecycleExtraPhotos(bool ask)
        {
            if (Scan == null || _live || _dupCancel != null || !_lookAlikes) return 0;
            var extra = ExtraPhotos(true);
            if (extra.Count == 0) return 0;
            var size = extra.Sum(n => n.Size);
            if (ask && !Dialogs.Confirm(Window.GetWindow(this), Lang.T("Move {0} ({1}) to the Recycle Bin? The best copy of each photo is kept.", Format.Count(extra.Count, "photo"), Format.Size(size))))
                return 0;
            _recyclePhotosButton.IsEnabled = false;
            _findPhotosButton.IsEnabled = false;
            var paths = extra.Select(n => n.Path).ToList();
            try
            {
                await Task.Run(() =>
                {
                    for (var i = 0; i < paths.Count; i += 200) Recycler.Recycle(paths.Skip(i).Take(200).ToList());
                });
            }
            finally
            {
                _findPhotosButton.IsEnabled = true;
            }
            var done = 0;
            foreach (var n in extra)
            {
                if (Actions.Exists(n)) continue;
                Queries.Remove(Scan, n);
                done++;
            }
            AfterChange();
            _dupStatus.Text = done == extra.Count
                ? Lang.T("{0} moved to the Recycle Bin.", Format.Count(done, "photo"))
                : Lang.T("{0} moved to the Recycle Bin; {1} couldn't be moved.", Format.Count(done, "photo"), Format.Count(extra.Count - done, "photo"));
            _recyclePhotosButton.IsEnabled = ExtraPhotos().Count > 0;
            return done;
        }

        // ================================================================== changes since a saved scan

        /// <summary>The changes page.</summary>
        private UIElement ChangesPage()
        {
            if (_changePage == null)
            {
                var compare = Ui.Button("Compare", null, "PrimaryButton", async (s, e) => await CompareWithSelected());
                var other = Ui.Button("Other file…", "IconFolder", "SecondaryButton", async (s, e) =>
                {
                    var file = Dialogs.PickFile(Window.GetWindow(this), "Choose a saved scan to compare with", SavedScan.FileFilter);
                    if (file != null) await CompareWith(file);
                });
                var head = Ui.Row(Ui.Text("Compare with ", 13), _savedScans, compare.Margin(10, 0, 0, 0), other.Margin(8, 0, 0, 0));
                var filters = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
                foreach (var f in new[] { "All", "Folders", "Files", "New", "Removed" })
                {
                    var chip = new RadioButton { Content = f, GroupName = "changefilter", IsChecked = f == "All" }.Styled("ChipRadio");
                    chip.Checked += (s, e) =>
                    {
                        _changeFilter = f;
                        FillChanges();
                    };
                    filters.Children.Add(chip);
                }
                var grid = new Grid();
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                grid.RowDefinitions.Add(new RowDefinition());
                grid.Children.Add(Ui.Column(head, filters).Margin(4, 0, 0, 6).At(0));
                grid.Children.Add(_changeStatus.Margin(4, 0, 0, 8).At(1));
                grid.Children.Add(ItemList(_changeRows).At(2));
                _changePage = grid;
            }
            FillSavedScans();
            return _changePage;
        }

        /// <summary>Fills the list of saved scans of the same place.</summary>
        private void FillSavedScans()
        {
            _savedScans.Items.Clear();
            if (Scan == null) return;
            foreach (var info in SavedScan.List(Scan.Path).Where(i => i.Started != Scan.Started))
                _savedScans.Items.Add(new ComboBoxItem { Content = $"{info.Started:g} · {Format.Size(info.Measure(RowBase.OnDisk))} · {Format.Count(info.Files, "file")}", Tag = info.File });
            if (_savedScans.Items.Count > 0) _savedScans.SelectedIndex = 0;
            if (_comparison == null)
                _changeStatus.Text = _savedScans.Items.Count == 0
                    ? "No saved scans of this place yet. Use \"Save scan\" now, and next time you scan it you'll see here what changed."
                    : "Choose a saved scan to see what grew, shrank, appeared or went away since then.";
        }

        /// <summary>Compares with the saved scan chosen.</summary>
        private async Task CompareWithSelected()
        {
            if ((_savedScans.SelectedItem as ComboBoxItem)?.Tag is string file) await CompareWith(file);
        }

        /// <summary>Compares the scan with a saved one and lists what changed.</summary>
        public async Task CompareWith(string file)
        {
            if (Scan == null || _live) return;
            ChangesPage();
            _changeStatus.Text = "Comparing…";
            var now = Scan;
            var onDisk = RowBase.OnDisk;
            try
            {
                _comparison = await Task.Run(() =>
                {
                    var then = SavedScan.Load(file);
                    return Comparison.Compare(now, then, onDisk);
                });
                FillChanges();
            }
            catch (System.IO.InvalidDataException ex)
            {
                _changeStatus.Text = ex.Message;
            }
            catch (System.IO.IOException ex)
            {
                _changeStatus.Text = "The saved scan couldn't be opened: " + ex.Message;
            }
        }

        /// <summary>Fills the changes (the kind chosen).</summary>
        private void FillChanges()
        {
            if (_comparison == null) return;
            var c = _comparison;
            var under = ViewRoot?.Path ?? Scan.Path;
            IEnumerable<Change> list = c.Changes.Where(x => x.Path.StartsWith(under, StringComparison.OrdinalIgnoreCase) && (x.Now == null || !x.Now.Has(NodeFlags.Deleted)));
            switch (_changeFilter)
            {
                case "Folders": list = list.Where(x => x.IsDir); break;
                case "Files": list = list.Where(x => !x.IsDir); break;
                case "New": list = list.Where(x => x.Kind == ChangeKind.New); break;
                case "Removed": list = list.Where(x => x.Kind == ChangeKind.Removed); break;
            }
            var shown = list.Take(3000).ToList();
            _changeRows.Replace(shown.Select(x => new ItemRow
            {
                Node = x.Now,
                Title = x.Path.Length > under.Length ? x.Path.Substring(under.Length).TrimStart('\\', '/') : x.Path,
                Subtitle = x.Kind == ChangeKind.New ? Lang.T("New · {0}", Format.Size(x.After))
                    : x.Kind == ChangeKind.Removed ? Lang.T("Gone · was {0}", Format.Size(x.Before))
                    : Lang.T("Was {0}, now {1}", Format.Size(x.Before), Format.Size(x.After)),
                Value = (x.Delta >= 0 ? "+" : "−") + Format.Size(Math.Abs(x.Delta)),
                Extra = Lang.T(x.Kind == ChangeKind.New ? "New" : x.Kind == ChangeKind.Removed ? "Removed" : x.Kind == ChangeKind.Grew ? "Grew" : "Shrank"),
                IconKey = x.IsDir ? "IconFolder" : x.Now == null ? "IconFile" : null,
                Date = string.Empty
            }));
            var since = c.Then.Started.ToString("g");
            _changeStatus.Text = Lang.T("Since {0}: {1}{2} (was {3}, now {4}).", since, c.Delta >= 0 ? "+" : "−", Format.Size(Math.Abs(c.Delta)), Format.Size(c.Before), Format.Size(c.After)) + " " +
                                 (c.Changes.Count == 0 ? Lang.T("Nothing changed.")
                                     : shown.Count >= 3000 ? Lang.T("{0} changed, biggest change first; the first 3,000 are listed.", Format.Count(c.Changes.Count, "item"))
                                     : Lang.T("{0} changed, biggest change first.", Format.Count(c.Changes.Count, "item")));
        }

        // ================================================================== keeping the tabs in step

        /// <summary>Empties the other pages (for a new scan).</summary>
        private void ResetExtras()
        {
            _oldRows.Replace(Enumerable.Empty<ItemRow>());
            _emptyRows.Replace(Enumerable.Empty<ItemRow>());
            _dupRows.Replace(Enumerable.Empty<ItemRow>());
            _changeRows.Replace(Enumerable.Empty<ItemRow>());
            _dupCancel?.Cancel();
            PhotoReader.Forget();
            if (_recyclePhotosButton != null) _recyclePhotosButton.IsEnabled = false;
            _comparison = null;
            _timeNotesFor = null;
            _timeRows.Replace(Enumerable.Empty<ItemRow>());
            _dupStatus.Text = string.Empty;
            _changeStatus.Text = string.Empty;
        }

        /// <summary>After deleting: drop deleted items from the lists (and duplicate sets with one file left).</summary>
        private void PruneExtras()
        {
            foreach (var list in new[] { _oldRows, _emptyRows, _changeRows })
                foreach (var r in list.Where(r => r.Node != null && r.Node.Has(NodeFlags.Deleted)).ToList()) list.Remove(r);
            var rows = _dupRows.ToList();
            var kept = new List<ItemRow>();
            for (var i = 0; i < rows.Count; i++)
            {
                if (!rows[i].Header) continue;
                var files = new List<ItemRow>();
                for (var j = i + 1; j < rows.Count && !rows[j].Header; j++)
                    if (!rows[j].Node.Has(NodeFlags.Deleted)) files.Add(rows[j]);
                if (files.Count < 2) continue;
                if (files[0].PhotoPath != null && files.Count != CountUntilHeader(rows, i))
                {
                    // Photos that look alike: when the one to keep went, the best one left is kept; the heading follows.
                    if (!files.Any(f => f.Keep))
                    {
                        files[0].Keep = true;
                        files[0].Extra = Lang.T("Keep");
                        files[0].Refresh();
                    }
                    var keep = files.First(f => f.Keep);
                    rows[i].Title = Lang.T("{0} copies of {1}", files.Count, keep.Node.Name);
                    rows[i].Value = Format.Size(files.Where(f => !f.Keep).Sum(f => f.Node.Size));
                    rows[i].Refresh();
                }
                kept.Add(rows[i]);
                kept.AddRange(files);
            }
            if (kept.Count != rows.Count) _dupRows.Replace(kept);
            if (_recyclePhotosButton != null && _lookAlikes && _dupCancel == null) _recyclePhotosButton.IsEnabled = ExtraPhotos().Count > 0;
        }

        /// <summary>How many rows are under a heading.</summary>
        private static int CountUntilHeader(List<ItemRow> rows, int header)
        {
            var n = 0;
            for (var j = header + 1; j < rows.Count && !rows[j].Header; j++) n++;
            return n;
        }
    }
}
