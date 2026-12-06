// The commands for scripts: what takes up space, exact copies, noting sizes for "Over time", sizes typed in, and
// mistakes in the command line.
using System;
using System.IO;
using System.Linq;
using Kudutree.Core;

namespace Kudutree.Tests
{
    public static partial class Program
    {
        /// <summary>Runs a command as a script would: its exit code and what it wrote.</summary>
        private static (int Code, string Output) Script(params string[] args)
        {
            var output = new StringWriter();
            ScriptOutput.Capture = output;
            try
            {
                return (Commands.Run(args), output.ToString().Replace("\r\n", "\n"));
            }
            finally
            {
                ScriptOutput.Capture = null;
            }
        }

        /// <summary>--size lists what's right in the folder, biggest first, and saves the list and the scan.</summary>
        private static void TestSizeCommand()
        {
            var dir = MakeTree();
            var r = Script("--size", dir);
            Equal(ScriptExit.Done, r.Code, "done: 0");
            var lines = r.Output.TrimEnd('\n').Split('\n');
            Check(lines[0].EndsWith(": 1.2 MB in 6 files and 5 folders."), "the total first: " + lines[0]);
            Check(lines[1].Contains("1.1 MB") && lines[1].Contains("94.4%") && lines[1].EndsWith("  Videos\\"), "the biggest next: " + lines[1]);
            Check(lines[2].EndsWith("  Docs\\") && lines.Length == 5, "then the rest: " + r.Output);

            var top = Script("--size", dir, "--top", "1");
            Equal(2, top.Output.TrimEnd('\n').Split('\n').Length, "--top 1");

            var files = Script("--size", dir, "--files", "--top", "2");
            var fl = files.Output.TrimEnd('\n').Split('\n');
            Check(fl[1].EndsWith("holiday.mp4") && fl[2].EndsWith("clip.mp4") && fl.Length == 3, "--files: the biggest files anywhere: " + files.Output);

            var csv = Path.Combine(_root, "lists", "sizes.csv");
            var save = Path.Combine(_root, "lists", "scan" + SavedScan.Extension);
            var saved = Script("--size", dir, "--csv", csv, "--save", save);
            var rows = File.ReadAllLines(csv);
            Equal("Path,Size,On the drive,Files,Folders,Modified", rows[0].TrimStart('\uFEFF'), "the spreadsheet's headings");
            Check(rows[1].StartsWith(Path.Combine(dir, "Videos") + ",1200000,") && rows.Length == 5, "a row per item, sizes in bytes: " + rows[1]);
            Equal(1_271_000L, SavedScan.Load(save).Root.Size, "the scan saved, to open later");
            Check(saved.Output.Contains("List saved: " + csv) && saved.Output.Contains("Scan saved: " + save), "says where");
            Equal(ScriptExit.WrongUse, Script("--size", dir, "--save", Path.Combine(_root, "x.txt")).Code, "--save needs the scan's own kind of name");
        }

        /// <summary>--remember notes the sizes "Over time" shows, in the place given.</summary>
        private static void TestSizeRemember()
        {
            var dir = MakeTree();
            Commands.SizesFolder = Path.Combine(_root, "sizes-" + Guid.NewGuid().ToString("N").Substring(0, 6));
            try
            {
                var r = Script("--size", dir, "--remember", "--top", "0");
                Check(r.Output.Contains("Sizes noted for \"Over time\"."), "says so");
                var notes = SizeHistory.NotesFor(dir, Commands.SizesFolder);
                Equal(1, notes.Count, "one note");
                Check(notes[0].Folders.Keys.Any(k => k.EndsWith("Videos")), "with the folders inside");
            }
            finally
            {
                Commands.SizesFolder = null;
            }
        }

        /// <summary>--duplicates finds exact copies (1 when there are some) and leaves small files out.</summary>
        private static void TestDuplicatesCommand()
        {
            var dir = Path.Combine(_root, "dups-" + Guid.NewGuid().ToString("N").Substring(0, 6));
            var same = new byte[300_000];
            new Random(5).NextBytes(same);
            Directory.CreateDirectory(Path.Combine(dir, "a"));
            Directory.CreateDirectory(Path.Combine(dir, "b"));
            File.WriteAllBytes(Path.Combine(dir, "a", "photo.jpg"), same);
            File.WriteAllBytes(Path.Combine(dir, "b", "photo copy.jpg"), same);
            File.WriteAllBytes(Path.Combine(dir, "a", "tiny.txt"), new byte[10]);
            File.WriteAllBytes(Path.Combine(dir, "b", "tiny.txt"), new byte[10]);

            var none = Script("--duplicates", dir);
            Equal(ScriptExit.Done, none.Code, "under 1 MB is left out: 0");
            Check(none.Output.Contains("No copies of 1 MB or more were found."), "says so");

            var csv = Path.Combine(_root, "lists", "dups.csv");
            var r = Script("--duplicates", dir, "--min-size", "100KB", "--csv", csv);
            Equal(ScriptExit.Found, r.Code, "copies found: 1");
            Check(r.Output.Contains("2 copies of 293 KB (293 KB could be freed):") && r.Output.Contains("photo copy.jpg") && !r.Output.Contains("tiny.txt"), "the group: " + r.Output);
            Check(r.Output.Contains("1 group of copies; 293 KB could be freed by keeping one of each."), "the summary");
            Equal(3, File.ReadAllLines(csv).Length, "the spreadsheet: headings and both copies");
            Check(File.Exists(Path.Combine(dir, "b", "photo copy.jpg")), "nothing is deleted");
            Equal(ScriptExit.Found, Script("--duplicates", dir, "--min-size", "1").Code, "the tiny copies too with a smaller size");
        }

        /// <summary>Sizes as typed, and the mistakes.</summary>
        private static void TestCommandSizesAndMistakes()
        {
            Equal(512L * 1024, Commands.ParseSize("512KB"), "KB");
            Equal((long)(2.5 * (1L << 30)), Commands.ParseSize("2.5 gb"), "GB, any case, a space");
            Equal(300L, Commands.ParseSize("300"), "plain bytes");
            Check(Commands.ParseSize("lots") == null && Commands.ParseSize("-1MB") == null, "not sizes");
            Equal("1.5 KB", Commands.Bytes(1536), "a full stop, whatever the PC's settings");

            var dir = MakeTree();
            Equal(ScriptExit.WrongUse, Script("--size").Code, "no folder");
            Equal(ScriptExit.WrongUse, Script("--size", dir, "--top", "-3").Code, "a wrong number");
            Equal(ScriptExit.WrongUse, Script("--duplicates", dir, "--min-size", "big").Code, "a wrong size");
            Equal(ScriptExit.WrongUse, Script("--size", dir, "--delete").Code, "an unknown option");
            Equal(ScriptExit.Failed, Script("--size", Path.Combine(dir, "no such folder")).Code, "a missing folder: 3");
            var help = Script("--help");
            Check(help.Code == 0 && help.Output.Contains("kudutree --size <folder>") && help.Output.Contains("Exit codes:"), "help");
            Check(Commands.IsScript(new[] { "--size", "C:\\" }) && !Commands.IsScript(new[] { "--scan", "C:\\" }), "only script commands skip the window");
        }
    }
}
