// The rows of the lists (the tree, files, file types) and their look, made from XAML so long lists stay quick.
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;
using Kudutree.Core;

namespace Kudutree.Views
{
    /// <summary>A list that can be refilled in one go (one "reset" instead of a change per row), for big folders.</summary>
    public sealed class RowList<T> : ObservableCollection<T>
    {
        /// <summary>Puts these rows in place of the old ones, in one go.</summary>
        public void Replace(IEnumerable<T> items)
        {
            Items.Clear();
            foreach (var i in items) Items.Add(i);
            OnPropertyChanged(new PropertyChangedEventArgs("Count"));
            OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        }
    }

    /// <summary>What every row shows; shared by the folder tree, the largest files and search results.</summary>
    public abstract class RowBase : INotifyPropertyChanged
    {
        /// <summary>Tells the list a value changed.</summary>
        public event PropertyChangedEventHandler PropertyChanged;
        /// <summary>Tells the list every value may have changed.</summary>
        public void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
        /// <summary>Tells the list one value changed.</summary>
        protected void Changed(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

        /// <summary>Measure by room taken on the drive (else the files' size), for every row.</summary>
        public static bool OnDisk = true;
        /// <summary>The file types, for the colours.</summary>
        public static FileTypes Types;
    }

    /// <summary>A row of the folder tree (or the "more items" row at the end of a big folder).</summary>
    public sealed class TreeRow : RowBase
    {
        /// <summary>The file or folder.</summary>
        public Node Node { get; set; }
        /// <summary>How deep it is.</summary>
        public int Depth { get; set; }
        /// <summary>True when it's an open folder.</summary>
        public bool Expanded { get; set; }
        /// <summary>The row standing for the rest of a big folder's contents.</summary>
        public Node MoreOf { get; set; }
        /// <summary>How many items the "more" row stands for.</summary>
        public int MoreCount { get; set; }
        /// <summary>How big they are together.</summary>
        public long MoreSize { get; set; }

        /// <summary>True for the "more" row.</summary>
        public bool IsMore => MoreOf != null;
        /// <summary>Moves the row in by its depth.</summary>
        public Thickness Indent => new Thickness(Depth * 18, 0, 0, 0);

        public string Expander
        {
            get
            {
                if (IsMore || Node == null || !Node.IsDir || Node.Has(NodeFlags.Link)) return string.Empty;
                if (!Node.Has(NodeFlags.Listed)) return "…";
                if (Node.Children.Count == 0) return string.Empty;
                return Expanded ? "▾" : "▸";
            }
        }

        /// <summary>The picture: a folder, a link, or "more".</summary>
        public Geometry Icon => IsMore ? Res("IconMore") : Node.IsDir ? Res(Node.Has(NodeFlags.Link) ? "IconLink" : "IconFolder") : null;
        /// <summary>The colour of the file's kind.</summary>
        public Brush Swatch => IsMore || Node.IsDir ? Brushes.Transparent : TypeBrush(Node);
        /// <summary>Shows the colour for files.</summary>
        public Visibility SwatchVisible => !IsMore && !Node.IsDir ? Visibility.Visible : Visibility.Collapsed;
        /// <summary>Shows the picture for folders.</summary>
        public Visibility IconVisible => IsMore || Node.IsDir ? Visibility.Visible : Visibility.Collapsed;

        public string Name
        {
            get
            {
                if (IsMore) return Lang.T("{0} smaller items", MoreCount.ToString("N0"));
                var name = Node.Name;
                if (Node.Has(NodeFlags.Unreadable)) name += "  " + Lang.T("(couldn't be read)");
                else if (Node.Has(NodeFlags.Link)) name += "  " + Lang.T("(link, not followed)");
                else if (Node.Has(NodeFlags.HardLink)) name += "  " + Lang.T("(hard link)");
                return name;
            }
        }

        /// <summary>Its size.</summary>
        public long Value => IsMore ? MoreSize : Node.Measure(OnDisk);
        /// <summary>Its size in words.</summary>
        public string SizeText => Format.Size(Value);

        private double Share
        {
            get
            {
                var parent = IsMore ? MoreOf : Node.Parent;
                var total = parent?.Measure(OnDisk) ?? 0;
                if (parent == null) return Value > 0 ? 1 : 0;
                return total <= 0 ? 0 : Math.Max(0, Math.Min(1, (double)Value / total));
            }
        }

        /// <summary>The width of its bar.</summary>
        public double BarWidth => Share * 90;
        /// <summary>Its share of its folder, in percent.</summary>
        public string PercentText => Node?.Parent == null && !IsMore ? string.Empty : (Share * 100).ToString(Share >= 0.1 || Share == 0 ? "0" : "0.0") + "%";
        /// <summary>How many files it holds.</summary>
        public string FilesText => IsMore ? string.Empty : Node.IsDir ? Node.Files.ToString("N0") : string.Empty;
        /// <summary>When it was last changed.</summary>
        public string ModifiedText => IsMore || Node.Mtime <= 0 ? string.Empty : Node.Modified.ToString("d");
        /// <summary>Its path, or "Click to show more".</summary>
        public string Tip => IsMore ? Lang.T("Click to show more") : Node.Path;

        /// <summary>A picture from the theme.</summary>
        internal static Geometry Res(string key) => Application.Current?.TryFindResource(key) as Geometry;

        /// <summary>The colours made so far, by kind.</summary>
        private static readonly Dictionary<int, Brush> Brushes_ = new Dictionary<int, Brush>();

        /// <summary>The colour of a file's kind.</summary>
        public static Brush TypeBrush(Node node)
        {
            var rgb = Treemap.ColorOf(node, Types);
            if (!Brushes_.TryGetValue(rgb, out var b))
            {
                b = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
                b.Freeze();
                Brushes_[rgb] = b;
            }
            return b;
        }
    }

    /// <summary>
    /// A row in the item lists: largest files, search results, old files, empty folders, duplicates and changes.
    /// Rows without a file or folder (a duplicate group's heading, or something removed since a saved scan) show their own text.
    /// </summary>
    public sealed class ItemRow : RowBase
    {
        /// <summary>The file or folder.</summary>
        public Node Node { get; set; }
        /// <summary>The title (else its name).</summary>
        public string Title { get; set; }
        /// <summary>The line under it (else its folder).</summary>
        public string Subtitle { get; set; }
        /// <summary>The size shown (else its size).</summary>
        public string Value { get; set; }
        /// <summary>A second number (else how many files).</summary>
        public string Extra { get; set; }
        /// <summary>A date.</summary>
        public string Date { get; set; }
        /// <summary>Its picture (else a folder or the kind's colour).</summary>
        public string IconKey { get; set; }
        /// <summary>True for a heading row (a group of duplicates...).</summary>
        public bool Header { get; set; }
        /// <summary>True for a row under a heading.</summary>
        public bool Nested { get; set; }
        /// <summary>Show when the file was last opened or changed, rather than changed.</summary>
        public bool ShowLastUsed { get; set; }
        /// <summary>A photo to show a small picture of, instead of its kind's colour (photos that look alike).</summary>
        public string PhotoPath { get; set; }
        /// <summary>True for the photo suggested to keep in its group.</summary>
        public bool Keep { get; set; }

        /// <summary>The small picture, once made.</summary>
        private ImageSource _picture;
        /// <summary>True once it was asked for.</summary>
        private bool _pictureAsked;

        /// <summary>The photo's small picture: asked for the first time the row is shown, and filled in when ready.</summary>
        public ImageSource Picture
        {
            get
            {
                if (_picture == null && !_pictureAsked && PhotoPath != null)
                {
                    _pictureAsked = true;
                    PhotoReader.Request(this);
                }
                return _picture;
            }
        }

        /// <summary>Puts the small picture in (on the window's thread).</summary>
        public void SetPicture(ImageSource picture)
        {
            _picture = picture;
            Changed(nameof(Picture));
        }

        /// <summary>Shows the small picture.</summary>
        public Visibility PictureVisible => PhotoPath != null ? Visibility.Visible : Visibility.Collapsed;
        /// <summary>Shows the colour or picture of its kind (not for photos with a small picture).</summary>
        public Visibility MarkVisible => PhotoPath != null ? Visibility.Collapsed : Visibility.Visible;
        /// <summary>What shows when pointing at it: the file's whole path when the line under it says something else.</summary>
        public string Tip => Subtitle != null && Node != null ? Node.Path : Folder;

        /// <summary>Its name.</summary>
        public string Name => Title ?? Node?.Name ?? string.Empty;
        /// <summary>Its folder.</summary>
        public string Folder => Subtitle ?? Node?.Parent?.Path ?? string.Empty;
        /// <summary>Its size.</summary>
        public string SizeText => Value ?? (Node == null ? string.Empty : Format.Size(Node.Measure(OnDisk)));
        /// <summary>How many files.</summary>
        public string FilesText => Extra ?? (Node != null && Node.IsDir ? Format.Count(Node.Files, "file") : string.Empty);

        public string ModifiedText
        {
            get
            {
                if (Date != null) return Date;
                if (Node == null) return string.Empty;
                var when = ShowLastUsed ? Node.LastUsed : Node.Modified;
                return when == DateTime.MinValue ? string.Empty : when.ToString("d");
            }
        }

        /// <summary>True when the kind's colour is shown instead of a picture.</summary>
        private bool UsesSwatch => IconKey == null && Node != null && !Node.IsDir;
        /// <summary>The colour of its kind.</summary>
        public Brush Swatch => UsesSwatch ? TreeRow.TypeBrush(Node) : System.Windows.Media.Brushes.Transparent;
        /// <summary>Its picture.</summary>
        public Geometry Icon => TreeRow.Res(IconKey ?? "IconFolder");
        /// <summary>Shows the colour.</summary>
        public Visibility SwatchVisible => UsesSwatch ? Visibility.Visible : Visibility.Collapsed;
        /// <summary>Shows the picture.</summary>
        public Visibility IconVisible => UsesSwatch ? Visibility.Collapsed : Visibility.Visible;
        /// <summary>Headings in bold.</summary>
        public FontWeight Weight => Header ? FontWeights.SemiBold : FontWeights.Normal;
        /// <summary>Rows under a heading are moved in.</summary>
        public Thickness Indent => new Thickness(Nested ? 26 : 6, 0, 0, 0);
    }

    /// <summary>A file type in the file types list.</summary>
    public sealed class TypeRow : RowBase
    {
        /// <summary>The file type.</summary>
        public FileType Type { get; set; }
        /// <summary>The total of all types.</summary>
        public long Total { get; set; }

        /// <summary>Its ending.</summary>
        public string Name => Lang.T(Type.Title); // "(no extension)"; extensions stay as they are
        /// <summary>Its group and how many files.</summary>
        public string Group => Lang.T(Type.Group) + " · " + Format.Count(Type.Count, "file");
        /// <summary>Its size.</summary>
        public string SizeText => Format.Size(Type.Measure(OnDisk));
        /// <summary>The width of its bar.</summary>
        public double BarWidth => Total <= 0 ? 0 : Math.Max(0, Math.Min(1, (double)Type.Measure(OnDisk) / Total)) * 60;
        /// <summary>Its share, in percent.</summary>
        public string PercentText => Total <= 0 ? string.Empty : ((double)Type.Measure(OnDisk) / Total * 100).ToString("0.0") + "%";
        public Brush Swatch
        {
            get
            {
                var rgb = Type.Color < 0 ? Treemap.Grey : Treemap.Palette[Type.Color % Treemap.Palette.Length];
                var b = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
                b.Freeze();
                return b;
            }
        }
    }

    /// <summary>Row templates, written in XAML and loaded at startup, so long lists only build the rows on screen.</summary>
    public static class Templates
    {
        /// <summary>The XAML namespaces the templates need.</summary>
        private const string Ns = "xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"";

        /// <summary>The widths of the tree's columns.</summary>
        public static readonly GridLength[] TreeColumns = { new GridLength(1, GridUnitType.Star), new GridLength(100), new GridLength(150), new GridLength(80), new GridLength(100) };

        /// <summary>The XAML of a picture in a colour (hidden by <paramref name="visible"/> when it's bound).</summary>
        private static string Icon(string brush, string visible = null) =>
            "<Grid Width=\"14\" Height=\"14\" Margin=\"0,0,8,0\" VerticalAlignment=\"Center\"" + (visible == null ? string.Empty : " Visibility=\"{Binding " + visible + "}\"") + ">" +
            "<Border Width=\"11\" Height=\"11\" CornerRadius=\"2\" Background=\"{Binding Swatch}\" Visibility=\"{Binding SwatchVisible}\"/>" +
            "<Viewbox Visibility=\"{Binding IconVisible}\"><Canvas Width=\"24\" Height=\"24\"><Path Data=\"{Binding Icon}\" Stroke=\"{DynamicResource " + brush + "}\" StrokeThickness=\"1.8\" StrokeLineJoin=\"Round\"/></Canvas></Viewbox></Grid>";

        /// <summary>The look of a tree row.</summary>
        public static DataTemplate Tree => Parse(
            "<DataTemplate " + Ns + "><Grid Height=\"26\" ToolTip=\"{Binding Tip}\" Background=\"Transparent\">" +
            "<Grid.ColumnDefinitions><ColumnDefinition Width=\"*\"/><ColumnDefinition Width=\"100\"/><ColumnDefinition Width=\"150\"/><ColumnDefinition Width=\"80\"/><ColumnDefinition Width=\"100\"/></Grid.ColumnDefinitions>" +
            "<StackPanel Orientation=\"Horizontal\" Margin=\"{Binding Indent}\">" +
            "<TextBlock x:Name=\"Exp\" Text=\"{Binding Expander}\" Width=\"18\" FontSize=\"12\" Foreground=\"{DynamicResource SubtleText}\" VerticalAlignment=\"Center\" TextAlignment=\"Center\" Cursor=\"Hand\" Background=\"Transparent\"/>" +
            Icon("SubtleText") +
            "<TextBlock Text=\"{Binding Name}\" VerticalAlignment=\"Center\" TextTrimming=\"CharacterEllipsis\"/></StackPanel>" +
            "<TextBlock Grid.Column=\"1\" Text=\"{Binding SizeText}\" HorizontalAlignment=\"Right\" VerticalAlignment=\"Center\" Margin=\"0,0,12,0\" FontWeight=\"SemiBold\"/>" +
            "<Grid Grid.Column=\"2\" VerticalAlignment=\"Center\"><Border Width=\"90\" Height=\"10\" HorizontalAlignment=\"Left\" CornerRadius=\"2\" Background=\"{DynamicResource NeutralChipBg}\"/>" +
            "<Border Width=\"{Binding BarWidth}\" Height=\"10\" HorizontalAlignment=\"Left\" CornerRadius=\"2\" Background=\"{DynamicResource Accent}\" Opacity=\"0.75\"/>" +
            "<TextBlock Text=\"{Binding PercentText}\" Margin=\"98,0,0,0\" FontSize=\"11.5\" Foreground=\"{DynamicResource SubtleText}\"/></Grid>" +
            "<TextBlock Grid.Column=\"3\" Text=\"{Binding FilesText}\" HorizontalAlignment=\"Right\" VerticalAlignment=\"Center\" Margin=\"0,0,12,0\" Foreground=\"{DynamicResource SubtleText}\"/>" +
            "<TextBlock Grid.Column=\"4\" Text=\"{Binding ModifiedText}\" VerticalAlignment=\"Center\" Foreground=\"{DynamicResource SubtleText}\"/>" +
            "</Grid></DataTemplate>");

        /// <summary>The look of a file row.</summary>
        public static DataTemplate Item => Parse(
            "<DataTemplate " + Ns + "><Grid Height=\"40\" Background=\"Transparent\" ToolTip=\"{Binding Tip}\">" +
            "<Grid.ColumnDefinitions><ColumnDefinition Width=\"*\"/><ColumnDefinition Width=\"100\"/><ColumnDefinition Width=\"90\"/><ColumnDefinition Width=\"100\"/></Grid.ColumnDefinitions>" +
            "<StackPanel Orientation=\"Horizontal\" Margin=\"{Binding Indent}\">" + Icon("SubtleText", "MarkVisible") +
            "<Border Width=\"34\" Height=\"34\" Margin=\"0,0,8,0\" CornerRadius=\"3\" VerticalAlignment=\"Center\" Background=\"{DynamicResource NeutralChipBg}\" Visibility=\"{Binding PictureVisible}\">" +
            "<Image Source=\"{Binding Picture}\" Stretch=\"Uniform\" RenderOptions.BitmapScalingMode=\"HighQuality\"/></Border>" +
            "<StackPanel VerticalAlignment=\"Center\"><TextBlock Text=\"{Binding Name}\" FontWeight=\"{Binding Weight}\" TextTrimming=\"CharacterEllipsis\"/>" +
            "<TextBlock Text=\"{Binding Folder}\" FontSize=\"11.5\" Foreground=\"{DynamicResource SubtleText}\" TextTrimming=\"CharacterEllipsis\"/></StackPanel></StackPanel>" +
            "<TextBlock Grid.Column=\"1\" Text=\"{Binding SizeText}\" HorizontalAlignment=\"Right\" VerticalAlignment=\"Center\" Margin=\"0,0,12,0\" FontWeight=\"SemiBold\"/>" +
            "<TextBlock Grid.Column=\"2\" Text=\"{Binding FilesText}\" HorizontalAlignment=\"Right\" VerticalAlignment=\"Center\" Margin=\"0,0,12,0\" Foreground=\"{DynamicResource SubtleText}\"/>" +
            "<TextBlock Grid.Column=\"3\" Text=\"{Binding ModifiedText}\" VerticalAlignment=\"Center\" Foreground=\"{DynamicResource SubtleText}\"/>" +
            "</Grid></DataTemplate>");

        /// <summary>The look of a file type row.</summary>
        public static DataTemplate Type => Parse(
            "<DataTemplate " + Ns + "><Grid Height=\"38\" Background=\"Transparent\">" +
            "<Grid.ColumnDefinitions><ColumnDefinition Width=\"22\"/><ColumnDefinition Width=\"*\"/><ColumnDefinition Width=\"Auto\"/></Grid.ColumnDefinitions>" +
            "<Border Width=\"12\" Height=\"12\" CornerRadius=\"2\" Background=\"{Binding Swatch}\" VerticalAlignment=\"Center\" HorizontalAlignment=\"Left\" Margin=\"6,0,0,0\"/>" +
            "<StackPanel Grid.Column=\"1\" VerticalAlignment=\"Center\" Margin=\"4,0,0,0\"><TextBlock Text=\"{Binding Name}\" FontWeight=\"SemiBold\" TextTrimming=\"CharacterEllipsis\"/>" +
            "<TextBlock Text=\"{Binding Group}\" FontSize=\"11.5\" Foreground=\"{DynamicResource SubtleText}\" TextTrimming=\"CharacterEllipsis\"/></StackPanel>" +
            "<StackPanel Grid.Column=\"2\" VerticalAlignment=\"Center\" Margin=\"8,0,8,0\"><TextBlock Text=\"{Binding SizeText}\" HorizontalAlignment=\"Right\" FontWeight=\"SemiBold\"/>" +
            "<Grid HorizontalAlignment=\"Right\" Margin=\"0,3,0,0\"><Border Width=\"60\" Height=\"5\" CornerRadius=\"2\" Background=\"{DynamicResource NeutralChipBg}\"/>" +
            "<Border Width=\"{Binding BarWidth}\" Height=\"5\" CornerRadius=\"2\" HorizontalAlignment=\"Left\" Background=\"{Binding Swatch}\"/></Grid></StackPanel>" +
            "</Grid></DataTemplate>");

        /// <summary>A template from its XAML.</summary>
        private static DataTemplate Parse(string xaml) => (DataTemplate)XamlReader.Parse(xaml);
    }
}
