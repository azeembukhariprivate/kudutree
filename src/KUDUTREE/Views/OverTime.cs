// The "Over time" tab: how the folder shown has grown or shrunk since earlier scans (the sizes KUDUTREE notes after
// each scan, Core/SizeHistory.cs), a small chart of its size, and which folders inside grew most.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Kudutree.Controls;
using Kudutree.Core;

namespace Kudutree.Views
{
    public sealed partial class ResultsView
    {
        /// <summary>The times to compare with.</summary>
        private static readonly (string Text, int Days)[] TimeChoices = { ("Last time", 0), ("A week", 7), ("A month", 30), ("A year", 365), ("The first time", -1) };

        /// <summary>The folders inside, then and now.</summary>
        private readonly RowList<ItemRow> _timeRows = new RowList<ItemRow>();
        /// <summary>What happened, in a sentence.</summary>
        private readonly TextBlock _timeHeadline = Ui.Text(string.Empty, 15, bold: true, wrap: true);
        /// <summary>Then and now, or how to get a history.</summary>
        private readonly TextBlock _timeStatus = Ui.Subtle(string.Empty, 12);
        /// <summary>The chart of its size.</summary>
        private readonly Canvas _chart = new Canvas { Height = 120, ClipToBounds = false, Margin = new Thickness(4, 10, 8, 8) };
        /// <summary>The page, once made.</summary>
        private UIElement _timePage;
        /// <summary>The time chosen (days back; 0 = the last time, -1 = the first).</summary>
        private int _timeDays = 30;
        /// <summary>The notes of the folder shown, and which folder they're for.</summary>
        private List<SizeNote> _timeNotes;
        private string _timeNotesFor;
        /// <summary>The sizes in the chart (for drawing again when its width changes).</summary>
        private List<(DateTime When, long Size)> _chartPoints = new List<(DateTime, long)>();

        /// <summary>The folders inside, then and now (for the self-test).</summary>
        public IReadOnlyList<ItemRow> TimeRows => _timeRows;
        /// <summary>The sentence shown (for the self-test).</summary>
        public string TimeHeadline => _timeHeadline.Text;
        /// <summary>How many points the chart has (for the self-test).</summary>
        public int ChartPoints => _chartPoints.Count;

        /// <summary>Compares with another time (days back; 0 = the last time, -1 = the first), as the chips do.</summary>
        public void CompareOverTime(int days)
        {
            _timeDays = days;
            if (_timePage is Grid g && g.Children[0] is WrapPanel chips)
                foreach (var chip in chips.Children.OfType<RadioButton>())
                    chip.IsChecked = TimeChoices.Any(c => c.Days == days && Equals(c.Text, chip.Tag));
            FillTime();
        }

        /// <summary>Notes this scan's sizes, so later scans can show how they changed (never stops a scan).</summary>
        public static void NoteSizes(ScanResult scan)
        {
            if (!Settings.KeepSizes || scan?.Root == null) return;
            try
            {
                SizeHistory.Record(SizeHistory.Take(scan), DateTime.UtcNow);
            }
            catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException)
            {
                // Not noted this time.
            }
        }

        /// <summary>The "Over time" page.</summary>
        private UIElement TimePage()
        {
            if (_timePage == null)
            {
                var chips = new WrapPanel();
                chips.Children.Add(Ui.Text("Compare with ", 13).Margin(0, 0, 4, 0));
                foreach (var (text, days) in TimeChoices)
                {
                    var chip = new RadioButton { Content = text, Tag = text, GroupName = "timespan", IsChecked = days == _timeDays }.Styled("ChipRadio");
                    var d = days;
                    chip.Checked += (s, e) =>
                    {
                        _timeDays = d;
                        FillTime();
                    };
                    chips.Children.Add(chip);
                }
                _chart.SizeChanged += (s, e) => DrawChart();
                var grid = new Grid();
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                grid.RowDefinitions.Add(new RowDefinition());
                grid.Children.Add(chips.Margin(4, 0, 0, 10).At(0));
                grid.Children.Add(_timeHeadline.Margin(4, 0, 0, 2).At(1));
                grid.Children.Add(_timeStatus.Margin(4, 0, 0, 0).At(2));
                grid.Children.Add(_chart.At(3));
                grid.Children.Add(ItemList(_timeRows).At(4));
                _timePage = grid;
            }
            FillTime();
            return _timePage;
        }

        /// <summary>Fills the page for the folder shown and the time chosen.</summary>
        private void FillTime()
        {
            if (_timePage == null) return;
            _timeRows.Replace(Enumerable.Empty<ItemRow>());
            _chartPoints = new List<(DateTime, long)>();
            var folder = ViewRoot;
            if (Scan == null || folder == null) return;
            if (_live)
            {
                _timeHeadline.Text = string.Empty;
                _timeStatus.Text = "How sizes changed is shown when the scan finishes.";
                DrawChart();
                return;
            }
            var path = SizeHistory.Clean(folder.Path);
            if (_timeNotesFor != path)
            {
                _timeNotes = SizeHistory.NotesFor(path);
                _timeNotesFor = path;
            }
            var onDisk = RowBase.OnDisk;
            var nowUtc = Scan.Started.ToUniversalTime();
            var name = folder.Parent == null ? Scan.Path : folder.Name;
            var earlier = _timeNotes.Where(n => n.When < nowUtc.AddSeconds(-1)).ToList();
            var cutoff = _timeDays == 0 ? nowUtc.AddSeconds(-1) : _timeDays < 0 ? DateTime.MinValue : nowUtc.AddDays(-_timeDays);
            var then = SizeHistory.Before(earlier, cutoff, nowUtc);
            var sizeNow = folder.Measure(onDisk);
            if (then == null || !then.TryGet(path, out var before))
            {
                _timeHeadline.Text = Lang.T("No earlier sizes of {0} yet.", name);
                _timeStatus.Text = Settings.KeepSizes
                    ? Lang.T("KUDUTREE notes folder sizes after each scan: the folder scanned, the folders in it, and folders of {0} or more down to three levels. Scan it again another day to see how it changes.", Format.Size(SizeHistory.MinFolder))
                    : "Noting folder sizes after each scan is turned off in Settings.";
                DrawChart();
                return;
            }

            var sizeThen = before.Measure(onDisk);
            var delta = sizeNow - sizeThen;
            var when = then.When.ToLocalTime();
            var date = when.ToString("d MMM yyyy", CultureInfo.CurrentCulture);
            var days = (int)Math.Round((nowUtc - then.When).TotalDays);
            if (Math.Abs(delta) < 1024 * 1024) _timeHeadline.Text = Lang.T("{0} is about the same size as on {1}.", name, date);
            else if (delta > 0) _timeHeadline.Text = Lang.T("{0} grew {1} since {2}.", name, Format.Size(delta), date);
            else _timeHeadline.Text = Lang.T("{0} shrank {1} since {2}.", name, Format.Size(-delta), date);
            _timeStatus.Text = Lang.T("Was {0}, now {1}", Format.Size(sizeThen), Format.Size(sizeNow)) + " · " +
                (days <= 0 ? Lang.T("earlier today") : days == 1 ? Lang.T("a day ago") : Lang.T("{0} days ago", days.ToString("N0", CultureInfo.CurrentCulture)));

            // The chart: every size noted, and now.
            _chartPoints = SizeHistory.Series(path, earlier).Select(p => (p.When, p.Size.Measure(onDisk))).ToList();
            _chartPoints.Add((nowUtc, sizeNow));
            DrawChart();

            // The folders inside.
            var inside = folder.Children?.Where(c => c.IsDir && !c.Has(NodeFlags.Link) && !c.Has(NodeFlags.Deleted)).ToList() ?? new List<Node>();
            var changes = SizeHistory.Inside(path, then, inside.Select(c => (c.Name, c.Measure(onDisk))), onDisk);
            _timeRows.Replace(changes.Take(500).Select(c =>
            {
                var node = inside.FirstOrDefault(n => string.Equals(n.Name, c.Name, StringComparison.OrdinalIgnoreCase));
                var both = c.Before.HasValue && c.After.HasValue;
                return new ItemRow
                {
                    Node = node,
                    Title = c.Name,
                    Subtitle = both ? Lang.T("Was {0}, now {1}", Format.Size(c.Before.Value), Format.Size(c.After.Value))
                        : c.After.HasValue ? Lang.T("Now {0} · new, or too small to follow then", Format.Size(c.After.Value))
                        : Lang.T("Gone · was {0}", Format.Size(c.Before.Value)),
                    Value = both ? (c.Delta >= 0 ? "+" : "−") + Format.Size(Math.Abs(c.Delta)) : string.Empty,
                    Extra = both ? Lang.T(Math.Abs(c.Delta) < 1024 * 1024 ? "Same" : c.Delta > 0 ? "Grew" : "Shrank") : c.After.HasValue ? string.Empty : Lang.T("Removed"),
                    IconKey = "IconFolder",
                    Date = string.Empty
                };
            }));
        }

        /// <summary>Draws the chart: the size at each time, oldest on the left.</summary>
        private void DrawChart()
        {
            _chart.Children.Clear();
            var points = _chartPoints;
            _chart.Visibility = points.Count >= 2 ? Visibility.Visible : Visibility.Collapsed;
            double w = _chart.ActualWidth, h = _chart.Height;
            if (points.Count < 2 || w < 60) return;
            var left = 0.0;
            var top = 18.0;
            var bottom = h - 18;
            var t0 = points[0].When.Ticks;
            var t1 = Math.Max(t0 + 1, points[points.Count - 1].When.Ticks);
            var max = Math.Max(1, points.Max(p => p.Size));
            var min = points.Min(p => p.Size);
            // From a little below the smallest, so changes show; never below nothing.
            var floor = Math.Max(0, min - (max - min) * 0.25);
            if (max - floor < 1) floor = Math.Max(0, max - 1);
            Point At((DateTime When, long Size) p) => new Point(
                left + (w - left) * (p.When.Ticks - t0) / (double)(t1 - t0),
                bottom - (bottom - top) * (p.Size - floor) / (max - floor));

            var baseLine = new Line { X1 = left, X2 = w, Y1 = bottom, Y2 = bottom, StrokeThickness = 1 };
            baseLine.Res(Shape.StrokeProperty, "BorderBrush");
            _chart.Children.Add(baseLine);

            var line = new Polyline { StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round };
            line.Res(Shape.StrokeProperty, "Accent");
            foreach (var p in points) line.Points.Add(At(p));
            _chart.Children.Add(line);
            foreach (var p in points)
            {
                var at = At(p);
                var dot = new Ellipse { Width = 7, Height = 7, ToolTip = p.When.ToLocalTime().ToString("g", CultureInfo.CurrentCulture) + " · " + Format.Size(p.Size) };
                dot.Res(Shape.FillProperty, "Accent");
                Canvas.SetLeft(dot, at.X - 3.5);
                Canvas.SetTop(dot, at.Y - 3.5);
                _chart.Children.Add(dot);
            }

            void Label(string text, double x, double y, bool right)
            {
                var t = Ui.Subtle(text, 11, false);
                t.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                Canvas.SetLeft(t, right ? x - t.DesiredSize.Width : x);
                Canvas.SetTop(t, y);
                _chart.Children.Add(t);
            }
            Label(points[0].When.ToLocalTime().ToString("d MMM yyyy", CultureInfo.CurrentCulture), left, bottom + 2, false);
            Label(Lang.T("Now"), w, bottom + 2, true);
            Label(Format.Size(max), left, 0, false);
        }
    }
}
