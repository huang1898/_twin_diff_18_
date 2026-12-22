using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace TwinDiff
{
    public static class CopyTests
    {
        static int checks;
        static string left, right;

        static void Check(bool result, string name)
        {
            if (!result) throw new Exception("Failed: " + name);
            checks++;
        }

        static void Refused(Action action, string name)
        {
            try { action(); }
            catch (IOException) { checks++; return; }
            throw new Exception("Unsafe operation allowed: " + name);
        }

        static List<Entry> Scan()
        {
            return FolderScan.Compare(left, right, CancellationToken.None, null);
        }

        static CopyDialog.Plan Plan(IEnumerable<Entry> selection, bool toRight, string filter)
        {
            return CopyDialog.Build(left, right, selection, toRight, filter, null, null);
        }

        static void Run(CopyDialog.Plan plan)
        {
            CopyDialog.Execute(plan, CancellationToken.None, null);
        }

        static void CheckPlan()
        {
            Directory.CreateDirectory(Path.Combine(left, "src"));
            Directory.CreateDirectory(Path.Combine(left, "empty"));
            Directory.CreateDirectory(Path.Combine(left, "conflict"));
            Directory.CreateDirectory(Path.Combine(right, "SRC"));
            File.WriteAllText(Path.Combine(left, @"src\same"), "same");
            File.WriteAllText(Path.Combine(right, @"SRC\SAME"), "same");
            File.WriteAllText(Path.Combine(right, "conflict"), "do not change");
            File.WriteAllText(Path.Combine(left, @"src\main.cpp"), "new");
            File.WriteAllText(Path.Combine(right, @"SRC\main.cpp"), "old");
            File.WriteAllText(Path.Combine(left, @"src\test.cpp"), "test");
            File.WriteAllText(Path.Combine(left, @"src\临时.tmp"), "temp");
            File.WriteAllText(Path.Combine(right, "right-only"), "right");
            var entries = Scan();
            var src = entries.Single(e => e.Name == "src");
            var all = Plan(entries, true, "*.*");
            Check(all.Items.Count == 4 && all.Folders == 1 && all.Overwrites == 1 && all.Skipped == 1,
                "skip equal, opposite, conflict");
            var selected = new[] { src, src.Children[0], src, src.Children[1] };
            var cpp = Plan(selected, true, "*.cpp");
            Check(cpp.Items.Count == 2 && cpp.Overwrites == 1 && cpp.Folders == 0, "filter and deduplication");
            Check(Plan(entries, true, "-src/*").Items.Count == 1, "excluded subtree");
            Check(CopyDialog.Build(left, right, entries, true, "*", e => e.State == Match.Different, null)
                .Items.Single().Relative == @"src\main.cpp", "status filter");
            Refused(() => CopyDialog.Build(left, right, selected, true, "*", null,
                p => p == Path.Combine(right, @"SRC\main.cpp")), "unsaved destination");
            Refused(() => CopyDialog.Build(left, right, selected, true, "*", null,
                p => p == Path.Combine(left, @"src\main.cpp")), "unsaved source");
            Refused(() => CopyDialog.Build(left, right, selected, false, "*", null,
                p => p == Path.Combine(right, @"SRC\main.cpp")), "unsaved reverse source");
            Check(CopyDialog.Build(left, right, selected, true, "*.cpp", null,
                p => p == Path.Combine(left, @"src\临时.tmp")).Items.Count == 2, "excluded unsaved source");
            Refused(() => CopyDialog.Build(left, left, selected, true, "*", null, null), "identical roots");
            Refused(() => CopyDialog.Build(left, left + @"\src", selected, true, "*", null, null), "overlap");
            Refused(() => CopyDialog.Build(right, left, selected, true, "*", null, null), "stale path selection");
            using (var form = new CopyDialog.Preview(all, true))
            using (var bitmap = new Bitmap(form.Width, form.Height))
            {
                form.DrawToBitmap(bitmap, form.ClientRectangle);
                Check(form.Controls.OfType<ListView>().Single().Items.Count == 4, "preview matches plan");
                Check(!form.Changed, "preview writes nothing");
            }
            var unexpected = Path.Combine(right, @"SRC\test.cpp");
            File.WriteAllText(unexpected, "unexpected");
            Refused(() => Run(cpp), "new destination after scan");
            Check(File.ReadAllText(Path.Combine(right, @"SRC\main.cpp")) == "old", "preflight before writing");
            File.Delete(unexpected);
            File.AppendAllText(Path.Combine(left, @"src\main.cpp"), " external change");
            Refused(() => Run(cpp), "source changed");
            var current = Plan(Scan(), true, "*.cpp");
            File.SetLastWriteTime(Path.Combine(right, @"SRC\main.cpp"), DateTime.Now.AddDays(-1));
            Refused(() => Run(current), "destination timestamp changed");
            current = Plan(Scan(), true, "*.cpp");
            using (var cancellation = new CancellationTokenSource())
            {
                bool interrupted = false;
                try { CopyDialog.Execute(current, cancellation.Token, (n, name) => cancellation.Cancel()); }
                catch (OperationCanceledException) { interrupted = true; }
                Check(interrupted && !File.Exists(unexpected), "cancel between files");
            }
            Check(File.ReadAllText(Path.Combine(right, @"SRC\main.cpp")) == "new external change", "overwrite");
            Run(Plan(Scan(), true, "-*.tmp"));
            Check(File.ReadAllText(unexpected) == "test", "create");
            Check(Directory.Exists(Path.Combine(right, "empty")), "create empty directory");
            Check(!File.Exists(Path.Combine(right, @"SRC\临时.tmp")), "excluded file");
            Check(File.ReadAllText(Path.Combine(right, "conflict")) == "do not change", "conflict untouched");
            Check(File.Exists(Path.Combine(right, "right-only")), "no deletion");
            Run(Plan(Scan(), false, "*"));
            Check(File.ReadAllText(Path.Combine(left, "right-only")) == "right", "reverse direction");
        }

        [STAThread]
        public static void Main()
        {
            Application.EnableVisualStyles();
            var parent = Path.GetFullPath(Path.GetTempPath());
            var root = Path.GetFullPath(Path.Combine(parent, "TwinDiff-Copy-" + Guid.NewGuid().ToString("N")));
            left = Path.Combine(root, "left");
            right = Path.Combine(root, "right");
            try
            {
                CheckPlan();
                Console.WriteLine("CopyTests passed: " + checks);
            }
            finally
            {
                if (Directory.Exists(FileStore.BackupDirectory))
                {
                    foreach (var note in Directory.EnumerateFiles(FileStore.BackupDirectory, "*.bak.txt"))
                    {
                        if (File.ReadLines(note).FirstOrDefault() != Path.Combine(right, @"SRC\main.cpp")) continue;
                        File.Delete(Path.ChangeExtension(note, null));
                        File.Delete(note);
                    }
                }
                if (Path.GetDirectoryName(root) == parent.TrimEnd('\\') && Directory.Exists(root))
                    Directory.Delete(root, true);
            }
        }
    }
}
