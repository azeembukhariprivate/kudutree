// KUDUTREE's commands for scripts (no window): what takes up space in a folder, exact copies, and noting sizes for
// "Over time" from a scheduled task. Nothing is ever deleted from here. What this writes stays in English.
// lang.py: only Lang.T texts
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace Kudutree.Core
{
    public static class Commands
    {
        /// <summary>What --help shows.</summary>
        public const string HelpText =
@"Commands for scripts (they open no window and never delete anything):

  kudutree --size <folder> [options]
      Scans the folder and lists what takes up the space in it, biggest first.
      --top <n>              how many to list (the usual: 20; 0 lists everything)
      --files                the biggest files anywhere inside, instead of what is right in the folder
      --on-disk              sizes as they take up the drive, instead of the files' own sizes
      --csv <file.csv>       also save the list as a spreadsheet (sizes in bytes)
      --save <file.kudutree> also save the whole scan, to open in KUDUTREE later
      --remember             note the sizes for KUDUTREE's ""Over time"" tab (for a scheduled task)
      Exit code 0, or 1 when some folders couldn't be read.

  kudutree --duplicates <folder> [options]
      Finds files with exactly the same contents.
      --min-size <size>      leave out smaller files (the usual: 1MB; for example 100KB, 2GB)
      --csv <file.csv>       also save the groups as a spreadsheet
      Exit code 0 when there are none, 1 when copies were found.

  kudutree --scan <folder>            open KUDUTREE and scan it, in a window
  kudutree --help | --version";

        /// <summary>True when the command line asks for a script command rather than a window.</summary>
        public static bool IsScript(string[] args)
        {
            var first = args.FirstOrDefault(a => a.StartsWith("--", StringComparison.Ordinal))?.ToLowerInvariant();
            return first == "--size" || first == "--duplicates" || first == "--help" || first == "--version" || args.Any(a => a == "-h" || a == "/?");
        }

        /// <summary>For the tests: where --remember notes sizes (null: KUDUTREE's own place).</summary>
        public static string SizesFolder { get; set; }

        /// <summary>Runs a script command and returns its exit code.</summary>
        public static int Run(string[] args) => ScriptOutput.Run(() =>
        {
            if (args.Any(a => a == "-h" || a == "/?")) return ScriptOutput.Help(HelpText);
            var cmd = ScriptArgs.Parse(args, "files", "on-disk", "remember");
            switch (cmd.Command)
            {
                case "help": return ScriptOutput.Help(HelpText);
                case "version":
                    ScriptOutput.Line($"{AppInfo.Name} {AppInfo.VersionText}");
                    return ScriptExit.Done;
                case "size": return Size(cmd);
                case "duplicates": return FindDuplicates(cmd);
                default: throw new ScriptUsageException($"Unknown command --{cmd.Command}.");
            }
        });

        /// <summary>--size: the folder's total, then the biggest items.</summary>
        private static int Size(ScriptArgs cmd)
        {
            var folder = Path.GetFullPath(cmd.Expect(1, "a folder or drive")[0]);
            var top = cmd.Number("top", 20, 0);
            var files = cmd.Has("files");
            var onDisk = cmd.Has("on-disk");
            var csv = Full(cmd.Value("csv"));
            var save = Full(cmd.Value("save"));
            var remember = cmd.Has("remember");
            cmd.NothingElse();
            if (save != null && !save.EndsWith(SavedScan.Extension, StringComparison.OrdinalIgnoreCase))
                throw new ScriptUsageException("--save needs a file name ending in " + SavedScan.Extension + ".");

            var scan = FolderScanner.Scan(folder);
            var root = scan.Root;
            ScriptOutput.Line($"{scan.Path}: {Bytes(root.Measure(onDisk))} in {Plural(root.Files, "file")} and {Plural(root.Folders, "folder")}" + (onDisk ? " (on the drive)." : "."));

            List<Node> rows;
            if (files)
                rows = Queries.Largest(root, top == 0 ? Math.Max(1, root.Files) : top, onDisk);
            else
            {
                rows = (root.Children ?? new List<Node>()).OrderByDescending(n => n.Measure(onDisk)).ThenBy(n => n.Name, StringComparer.OrdinalIgnoreCase).ToList();
                if (top > 0) rows = rows.Take(top).ToList();
            }
            var total = Math.Max(1, root.Measure(onDisk));
            foreach (var n in rows)
            {
                var share = (double)n.Measure(onDisk) / total * 100;
                var name = files ? Relative(root, n) : n.Name + (n.IsDir ? "\\" : string.Empty);
                ScriptOutput.Line($"{Bytes(n.Measure(onDisk)),10}  {share.ToString("0.0", CultureInfo.InvariantCulture),5}%  {name}");
            }

            if (csv != null)
            {
                var sb = new StringBuilder("Path,Size,On the drive,Files,Folders,Modified\r\n");
                foreach (var n in rows)
                    sb.Append(Csv(n.Path)).Append(',').Append(n.Size).Append(',').Append(n.Alloc).Append(',')
                      .Append(n.IsDir ? n.Files : 1).Append(',').Append(n.IsDir ? n.Folders : 0).Append(',')
                      .Append(n.Modified == DateTime.MinValue ? string.Empty : n.Modified.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)).Append("\r\n");
                Save(csv, sb.ToString());
                ScriptOutput.Line("List saved: " + csv);
            }
            if (save != null)
            {
                SavedScan.Save(scan, save);
                ScriptOutput.Line("Scan saved: " + save);
            }
            if (remember)
            {
                SizeHistory.Record(SizeHistory.Take(scan), DateTime.UtcNow, SizesFolder);
                ScriptOutput.Line("Sizes noted for \"Over time\".");
            }
            if (scan.Unreadable.Count > 0)
            {
                ScriptOutput.Line($"{Plural(scan.Unreadable.Count, "folder")} couldn't be read:");
                foreach (var u in scan.Unreadable.Take(20)) ScriptOutput.Line("  " + u);
                if (scan.Unreadable.Count > 20) ScriptOutput.Line($"  and {scan.Unreadable.Count - 20} more.");
                return ScriptExit.Found;
            }
            return ScriptExit.Done;
        }

        /// <summary>--duplicates: the groups of exact copies, the most space wasted first.</summary>
        private static int FindDuplicates(ScriptArgs cmd)
        {
            var folder = Path.GetFullPath(cmd.Expect(1, "a folder or drive")[0]);
            var minText = cmd.Value("min-size", "1MB");
            var csv = Full(cmd.Value("csv"));
            cmd.NothingElse();
            var min = ParseSize(minText) ?? throw new ScriptUsageException("--min-size must be a size such as 500KB, 1MB or 2GB.");

            var scan = FolderScanner.Scan(folder);
            var progress = new DuplicateProgress();
            var groups = Duplicates.Find(scan.Root, Math.Max(1, min), progress);
            var root = scan.Root;
            foreach (var g in groups)
            {
                ScriptOutput.Line($"{Plural(g.Files.Count, "copy", "copies")} of {Bytes(g.Size)} ({Bytes(g.Wasted)} could be freed):");
                foreach (var f in g.Files) ScriptOutput.Line("  " + Relative(root, f));
            }
            ScriptOutput.Line(groups.Count == 0
                ? $"No copies of {Bytes(Math.Max(1, min))} or more were found."
                : $"{Plural(groups.Count, "group")} of copies; {Bytes(groups.Sum(g => g.Wasted))} could be freed by keeping one of each.");
            if (progress.Unreadable > 0) ScriptOutput.Line($"{Plural(progress.Unreadable, "file")} couldn't be read.");

            if (csv != null)
            {
                var sb = new StringBuilder("Group,Size,Path\r\n");
                for (var i = 0; i < groups.Count; i++)
                    foreach (var f in groups[i].Files)
                        sb.Append(i + 1).Append(',').Append(groups[i].Size).Append(',').Append(Csv(f.Path)).Append("\r\n");
                Save(csv, sb.ToString());
                ScriptOutput.Line("List saved: " + csv);
            }
            return groups.Count == 0 ? ScriptExit.Done : ScriptExit.Found;
        }

        /// <summary>"500KB", "1 MB", "2.5GB", "300" (bytes) as bytes; null when it isn't a size.</summary>
        public static long? ParseSize(string text)
        {
            var t = (text ?? string.Empty).Trim().ToUpperInvariant().Replace(" ", string.Empty);
            long factor = 1;
            foreach (var (unit, f) in new[] { ("TB", 1L << 40), ("GB", 1L << 30), ("MB", 1L << 20), ("KB", 1L << 10), ("B", 1L) })
                if (t.EndsWith(unit, StringComparison.Ordinal))
                {
                    t = t.Substring(0, t.Length - unit.Length);
                    factor = f;
                    break;
                }
            if (!double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) || n < 0 || double.IsInfinity(n * factor) || n * factor > long.MaxValue) return null;
            return (long)(n * factor);
        }

        /// <summary>A size in plain words with a full stop as the decimal point, whatever the PC's settings ("3.4 MB").</summary>
        public static string Bytes(long bytes)
        {
            string[] units = { "B", "KB", "MB", "GB", "TB" };
            double size = bytes < 0 ? 0 : bytes;
            var unit = 0;
            while (size >= 1024 && unit < units.Length - 1)
            {
                size /= 1024;
                unit++;
            }
            if (unit == 0) return bytes + " B";
            return (size >= 100 ? size.ToString("0", CultureInfo.InvariantCulture) : size.ToString("0.#", CultureInfo.InvariantCulture)) + " " + units[unit];
        }

        /// <summary>A file's path from the folder scanned.</summary>
        private static string Relative(Node root, Node n)
        {
            var path = n.Path;
            var start = root.Path.TrimEnd('\\', '/');
            return path.StartsWith(start, StringComparison.OrdinalIgnoreCase) && path.Length > start.Length ? path.Substring(start.Length).TrimStart('\\', '/') : path;
        }

        /// <summary>"1 file", "3 files" (in English, for scripts).</summary>
        private static string Plural(long n, string one, string many = null) => n + " " + (n == 1 ? one : many ?? one + "s");

        private static string Full(string path) => path == null ? null : Path.GetFullPath(path);

        /// <summary>A CSV field, quoted when it needs to be.</summary>
        private static string Csv(string text) =>
            text.IndexOfAny(new[] { ',', '"', '\r', '\n' }) < 0 ? text : "\"" + text.Replace("\"", "\"\"") + "\"";

        /// <summary>Saves a list (UTF-8 with a mark, so spreadsheets read the names right).</summary>
        private static void Save(string path, string text)
        {
            var folder = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
            File.WriteAllText(path, text, new UTF8Encoding(true));
        }
    }
}
