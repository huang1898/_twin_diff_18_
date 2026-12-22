using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace TwinDiff
{
    public static class FolderTests
    {
        static int checks;
        static void Check(bool ok, string message)
        {
            if (!ok) throw new Exception(message);
            checks++;
        }

        static Entry Get(List<Entry> items, string name)
        {
            var entry = items.Find(e => e.Name == name);
            if (entry == null) throw new Exception("Missing " + name);
            return entry;
        }

        static void Filters()
        {
            Check(FolderScan.Fits("readme", "*.*"), "no extension");
            Check(FolderScan.Fits("src\\A.H", "*.cpp; *.h; -*.tmp;-bin/*"), "case insensitive");
            Check(!FolderScan.Fits("bin\\a.cpp", "*.cpp;*.h;-*.tmp;-bin/*"), "directory exclusion");
            Check(!FolderScan.Fits("bin\\sub\\b.h", "-bin\\*.*"), "nested exclusions");
            Check(FolderScan.Fits("a.cpp", "-*.tmp"), "exclusion only");
            Check(!FolderScan.Fits("a.cpp", "*.h;*.hpp"), "inclusion miss");
            Check(FolderScan.Fits("src/子/测试.cpp", "src/*/??.cpp"), "unicode glob");
            Check(!FolderScan.Fits("src/子/测试.cpp", "src/?.cpp"), "one wildcard");
            Check(!FolderScan.Fits("build/a.TMP", "*.*;-*.tmp;*.TMP"), "exclusion priority");
            Check(FolderScan.Fits("sub/README", "sub/*.*"), "path no extension");
            Check(FolderScan.Fits("notes[1].txt", "notes[1].txt"), "literal brackets");
            Check(FolderScan.Fits("a", "  ;  "), "empty filter");
        }

        static void ScanFiles(string root)
        {
            string left = Path.Combine(root, "left"), right = Path.Combine(root, "right");
            Directory.CreateDirectory(Path.Combine(left, @"src\左\sub"));
            Directory.CreateDirectory(Path.Combine(right, "SRC"));
            Directory.CreateDirectory(Path.Combine(left, "empty"));
            Directory.CreateDirectory(Path.Combine(right, "empty"));
            Directory.CreateDirectory(Path.Combine(right, "only-right"));
            Directory.CreateDirectory(Path.Combine(left, "conflict"));
            File.WriteAllText(Path.Combine(right, "conflict"), "a");
            File.WriteAllText(Path.Combine(left, @"src\左\sub\a.txt"), "0123");
            File.WriteAllText(Path.Combine(right, @"SRC\only-right"), "12345");
            File.WriteAllText(Path.Combine(left, "same"), "value");
            File.WriteAllText(Path.Combine(right, "SAME"), "value");
            File.SetLastWriteTime(Path.Combine(left, "same"), DateTime.Now.AddDays(-1));
            byte[] bytes = new byte[1024 * 128 + 17];
            File.WriteAllBytes(Path.Combine(left, @"src\big.bin"), bytes);
            bytes[bytes.Length - 1] = 1;
            File.WriteAllBytes(Path.Combine(right, @"SRC\big.bin"), bytes);
            File.SetLastWriteTime(Path.Combine(left, @"src\big.bin"),
                File.GetLastWriteTime(Path.Combine(right, @"SRC\big.bin")));
            int total = 0;
            var list = FolderScan.Compare(left, right, CancellationToken.None, (count, path) => {
                Check(count == ++total && !Path.IsPathRooted(path), "progress");
            });
            Check(total == 10 && list.Count == 5, "count");
            Check(list[0].Name == "conflict" && list[4].Name == "same", "sorting");
            Check(Get(list, "conflict").State == Match.Conflict, "conflict");
            Check(Get(list, "only-right").State == Match.RightOnly, "one sided empty folder");
            Check(Get(list, "empty").State == Match.Same, "empty folder");
            var same = Get(list, "same");
            Check(same.State == Match.Same && same.LeftTime != same.RightTime, "ignore dates");
            Check(same.LeftTime.Kind == DateTimeKind.Local && same.RightTime.Kind == DateTimeKind.Local, "local time");
            var src = Get(list, "src");
            Check(src.State == Match.Different && src.Directory, "directory aggregate");
            Check(src.LeftSize == bytes.Length + 4 && src.RightSize == bytes.Length + 5, "aggregate sizes");
            Check(Get(src.Children, "big.bin").State == Match.Different, "binary tail, date/size equal");
            Check(Get(src.Children, "only-right").State == Match.RightOnly, "right only file");
            var file = Get(src.Children, "左").Children[0].Children[0];
            Check(file.State == Match.LeftOnly && file.HasLeft && !file.HasRight, "nested left only file");
            Check(file.LeftPath == Path.Combine(left, file.Relative), "left path");
            Check(file.RightPath == Path.Combine(right, @"SRC\左\sub\a.txt"), "case preserving missing path");
            using (File.Open(Path.Combine(left, @"src\big.bin"), FileMode.Open, FileAccess.Read, FileShare.None))
            {
                list = FolderScan.Compare(left, right, CancellationToken.None, null);
                src = Get(list, "src");
                Check(src.State == Match.Error && Get(src.Children, "big.bin").State == Match.Error, "locked file");
                Check(Get(list, "same").State == Match.Same, "other entries remain available");
            }
            string book=Path.Combine(left,"book.xlsx");
            File.WriteAllText(book,"test");
            File.WriteAllText(Path.Combine(right,"book.xlsx"),"test");
            using(File.Open(book,FileMode.Open,FileAccess.ReadWrite,FileShare.ReadWrite))
                Check(Get(FolderScan.Compare(left,right,CancellationToken.None,null),"book.xlsx").State==Match.Same,
                    "Workbook with shared editor handle");
            bool cancelled = false;
            using (var cts = new CancellationTokenSource())
            {
                try { FolderScan.Compare(left, right, cts.Token, (n, p) => cts.Cancel()); }
                catch (OperationCanceledException) { cancelled = true; }
            }
            Check(cancelled, "cancel");
            bool failed = false;
            try { FolderScan.Compare(Path.Combine(root, "missing"), right, CancellationToken.None, null); }
            catch (IOException) { failed = true; }
            Check(failed, "missing root");
        }

        public static void Main()
        {
            Filters();
            string parent = Path.GetFullPath(Path.GetTempPath());
            string root = Path.GetFullPath(Path.Combine(parent, "TwinDiff-test-" + Guid.NewGuid().ToString("N")));
            Directory.CreateDirectory(root);
            try { ScanFiles(root); }
            finally
            {
                if (Path.GetDirectoryName(root) == parent.TrimEnd(Path.DirectorySeparatorChar))
                    Directory.Delete(root, true);
            }
            Console.WriteLine("FolderTests passed: " + checks);
        }
    }
}
