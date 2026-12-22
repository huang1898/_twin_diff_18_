using System;
using System.IO;
using System.Linq;
using System.Text;

namespace TwinDiff
{
    class FileTests
    {
        static int checks;
        static readonly string Id = Guid.NewGuid().ToString("N");
        static readonly string Root = Path.Combine(Path.GetTempPath(), "TwinDiff-FileTests-" + Id);
        static readonly string Data = Path.Combine(Root, Id + "-中文.txt");

        static void Check(bool ok, string reason)
        {
            if (!ok) throw new Exception(reason);
            checks++;
        }

        static void Blocked(Action action, string reason)
        {
            try { action(); }
            catch (IOException) { checks++; return; }
            throw new Exception("Expected safe refusal: " + reason);
        }

        static string[] Backups()
        {
            return Directory.Exists(FileStore.BackupDirectory)
                ? Directory.GetFiles(FileStore.BackupDirectory, "*-" + Id + "-*.bak") : new string[0];
        }

        static void CheckRoundTrip(string name, Encoding enc, string content)
        {
            File.WriteAllText(Data, content, enc);
            byte[] before = File.ReadAllBytes(Data);
            var doc = FileStore.Load(Data);
            Check(!doc.Binary && doc.EncodingName == name, name + " was detected as " + doc.EncodingName);
            int count = Backups().Length;
            FileStore.Save(doc);
            Check(File.ReadAllBytes(Data).SequenceEqual(before), "Byte-for-byte round trip " + name);
            Check(Backups().Length == count + 1, "Backup before save");
            Check(doc.Length == before.Length && doc.Modified == File.GetLastWriteTime(Data), "Save metadata");
        }

        static void Tests()
        {
            FileStore.EnsureDirectory(Root);
            var doc = FileStore.Load(Data);
            Check(!doc.Exists && !doc.Binary && doc.Lines.Length == 0 && doc.EncodingName == "UTF-8", "Absent file");
            FileStore.Save(doc);
            Check(doc.Exists && File.Exists(Data) && doc.Length == 0, "Create empty");
            doc.Lines = new[] { "first", "", "中文" };
            doc.Eol = "\n";
            doc.FinalNewline = true;
            FileStore.Save(doc);
            Check(File.ReadAllText(Data) == "first\n\n中文\n", "Save after create");
            var backup = Backups().Single();
            Check(File.ReadAllText(backup + ".txt").Trim() == Data && new FileInfo(backup).Length == 0, "Backup path and bytes");

            const string text = "test() { 版本一; }\r\n\r\n# abc\n尾行\r";
            CheckRoundTrip("UTF-8", new UTF8Encoding(false), text);
            CheckRoundTrip("UTF-8 BOM", new UTF8Encoding(true), text);
            CheckRoundTrip("GB18030", Encoding.GetEncoding(54936), text);
            CheckRoundTrip("UTF-16 LE", new UnicodeEncoding(false, false), text);
            CheckRoundTrip("UTF-16 BE", new UnicodeEncoding(true, false), text);
            CheckRoundTrip("UTF-16 LE BOM", new UnicodeEncoding(false, true), text);
            CheckRoundTrip("UTF-16 BE BOM", new UnicodeEncoding(true, true), text);
            CheckRoundTrip("UTF-32 LE BOM", new UTF32Encoding(false, true), text);
            CheckRoundTrip("UTF-32 BE BOM", new UTF32Encoding(true, true), text);
            foreach (string sample in new[] { "", "a", "\n", "\n\n", "\r", "a\rb", "a\r\n\r\n", "a\n\nb" })
                CheckRoundTrip("UTF-8", new UTF8Encoding(false), sample);
            File.WriteAllText(Data, "甲\r\n乙\n丙\r", new UTF8Encoding(false));
            doc = FileStore.Load(Data);
            Check(doc.MixedEol && doc.FinalNewline && doc.Lines.SequenceEqual(new[] { "甲", "乙", "丙" }), "Mixed split");
            doc.Lines = new[] { "甲", "新", "乙", "丙" };
            FileStore.Save(doc);
            Check(File.ReadAllText(Data) == "甲\r\n新\r\n乙\n丙\r", "Unchanged endings after insertion");
            doc.Eol = "\n";
            FileStore.Save(doc);
            Check(File.ReadAllText(Data) == "甲\n新\n乙\n丙\n" && !doc.MixedEol, "Explicit EOL conversion");

            string exported = Path.Combine(Root, "out", Id + "-export.txt");
            string[] pending = new[] { "导出内容", "🚀" };
            doc.Lines = pending;
            doc.EncodingName = "UTF-8 BOM";
            long originalSize = doc.Length;
            DateTime originalTime = doc.Modified;
            Blocked(delegate { FileStore.SaveAs(doc, Data); }, "Save as same path");
            FileStore.SaveAs(doc, exported);
            Check(File.ReadAllText(exported) == "导出内容\n🚀\n" && FileStore.Load(exported).EncodingName == "UTF-8 BOM", "Export changes");
            Check(doc.Lines == pending && doc.Length == originalSize && doc.Path == Data && doc.Modified == originalTime, "No export mutation");
            Check(File.ReadAllText(Data) == "甲\n新\n乙\n丙\n", "Original retained on export");
            int backups = Backups().Length;
            doc.Lines = new[] { "另一版本" };
            FileStore.SaveAs(doc, exported);
            Check(Backups().Length == backups + 1 && File.ReadAllText(exported) == "另一版本\n", "Overwrite export with backup");
            FileStore.Save(doc);
            Check(File.ReadAllText(Data) == "另一版本\n", "Original hash still usable after export");

            File.WriteAllText(Data, "a", Encoding.GetEncoding(1252));
            doc = FileStore.Load(Data, "Windows-1252");
            doc.Lines = new[] { "无法编码" };
            Blocked(delegate { FileStore.Save(doc); }, "Lossy encoding");
            Check(File.ReadAllText(Data) == "a", "Lossy encoding preserved original");
            doc.EncodingName = "UTF-8 BOM";
            FileStore.Save(doc);
            Check(File.ReadAllText(Data) == "无法编码", "Encoding conversion");
            DateTime modified = doc.Modified;
            File.WriteAllText(Data, "外部编辑", new UTF8Encoding(true));
            File.SetLastWriteTime(Data, modified);
            Blocked(delegate { FileStore.Save(doc); }, "Same timestamp and size, different bytes");
            Check(File.ReadAllText(Data) == "外部编辑", "External edit preserved");
            doc = FileStore.Load(Data);
            File.Delete(Data);
            Blocked(delegate { FileStore.Save(doc); }, "Deleted externally");
            doc = FileStore.Load(Data);
            File.WriteAllText(Data, "new");
            Blocked(delegate { FileStore.Save(doc); }, "Created externally");
            doc = FileStore.Load(Data);
            File.SetAttributes(Data, FileAttributes.ReadOnly);
            try { Blocked(delegate { FileStore.Save(doc); }, "Read-only file"); }
            finally { File.SetAttributes(Data, FileAttributes.Normal); }

            var binary = new byte[] { 0, 1, 2, 3, 4, 0, 255, 0, 98 };
            File.WriteAllBytes(Data, binary);
            Blocked(delegate { FileStore.SaveAs(FileStore.Load(exported), Data); }, "Export onto binary");
            doc = FileStore.Load(Data);
            Check(doc.Binary, "Binary detection");
            Blocked(delegate { FileStore.Save(doc); }, "Binary save");
            string nested = Path.Combine(Root, "child", Id + "-target.bin");
            FileStore.Copy(Data, nested);
            Check(File.ReadAllBytes(nested).SequenceEqual(binary) && File.GetLastWriteTimeUtc(Data) == File.GetLastWriteTimeUtc(nested),
                "Binary copy metadata and new directories");
            Blocked(delegate { FileStore.Copy(Data, Data); }, "Self-copy");
            File.WriteAllText(nested, "old");
            var info = new FileInfo(Data);
            var target = new FileInfo(nested);
            Blocked(delegate { FileStore.CopyChecked(Data, nested, info.Length, info.LastWriteTime, false, 0, default(DateTime)); }, "New target exists");
            Blocked(delegate { FileStore.CopyChecked(Data, nested, info.Length + 1, info.LastWriteTime, true, target.Length, target.LastWriteTime); }, "Changed source");
            Blocked(delegate { FileStore.CopyChecked(Data, nested, info.Length, info.LastWriteTime, true, target.Length + 1, target.LastWriteTime); }, "Changed target");
            FileStore.CopyChecked(Data, nested, info.Length, info.LastWriteTime, true, target.Length, target.LastWriteTime);
            Check(File.ReadAllBytes(nested).SequenceEqual(binary), "Copy replaces bytes");
            Check(File.GetLastWriteTimeUtc(nested) == File.GetLastWriteTimeUtc(Data), "Copy replaces time");
            Check(Backups().Any(x => File.ReadAllText(x) == "old"), "Copy backup");
            File.WriteAllText(Data, new string('\n', FileStore.MaxTextLines));
            doc = FileStore.Load(Data);
            Check(!doc.Binary && doc.Lines.Length == FileStore.MaxTextLines, "Exactly at line limit");
            File.AppendAllText(Data, "X");
            Check(FileStore.Load(Data).Binary, "Over line limit without final newline");
            File.AppendAllText(Data, "\r\n");
            Check(FileStore.Load(Data).Binary, "Over line limit with final newline");
            doc.Lines = new string[FileStore.MaxTextLines + 1];
            Blocked(delegate { FileStore.SaveAs(doc, exported); }, "Too many lines on export");
            using (var stream = File.Create(Data)) stream.SetLength(FileStore.MaxTextBytes + 1);
            Check(FileStore.Load(Data).Binary, "Large file fallback");
            Check(!Directory.EnumerateFiles(Root, ".twindiff-*.tmp", SearchOption.AllDirectories).Any(), "No leaked temp files");
        }

        public static void Main()
        {
            try { Tests(); Console.WriteLine("FileStore: {0} assertions passed.", checks); }
            finally
            {
                foreach (string path in Backups())
                {
                    File.Delete(path);
                    File.Delete(path + ".txt");
                }
                if (Directory.Exists(Root)) Directory.Delete(Root, true);
            }
        }
    }
}
