using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace TwinDiff
{
    public class Document
    {
        public string Path;
        public string[] Lines = new string[0];
        public string Eol = "\r\n";
        public bool FinalNewline, Exists, Binary, MixedEol;
        public string EncodingName = "UTF-8";
        internal bool PendingCreation;
        public long Length;
        public DateTime Modified;

        internal byte[] OriginalHash;
        internal string OriginalPath, OriginalEol;
        internal string[] OriginalLines, Endings;
    }

    public static class FileStore
    {
        public const long MaxTextBytes = 32L * 1024 * 1024;
        public const int MaxTextLines = 300000;
        public static string BackupDirectory
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TwinDiff", "Backups"); }
        }

        public static Document Load(string path) { return Load(path, null); }

        public static Document Load(string path, string encodingName)
        {
            path = FullPath(path);
            var doc = new Document { Path = path, OriginalPath = path };
            FileAttributes? attributes = Attributes(path);
            if (!attributes.HasValue) return doc;
            if ((attributes & FileAttributes.Directory) != 0)
                throw new IOException("请选择文件，不能打开文件夹作为文本。");

            byte[] data;
            using (var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                doc.Exists = true;
                doc.Modified = File.GetLastWriteTime(path);
                doc.Length = stream.Length;
                if (doc.Length > MaxTextBytes) return BinaryDocument(doc);
                data = new byte[(int)stream.Length];
                int offset = 0;
                while (offset < data.Length)
                {
                    int n = stream.Read(data, offset, data.Length - offset);
                    if (n == 0) throw new EndOfStreamException("读取文件时内容已改变，请重新载入。");
                    offset += n;
                }
            }

            string name, text;
            if (!TryDecode(data, encodingName, out name, out text) || TooManyLines(text)) return BinaryDocument(doc);
            doc.EncodingName = name;
            using (var hash = SHA256.Create()) doc.OriginalHash = hash.ComputeHash(data);
            Parse(doc, text);
            return doc;
        }

        static Document BinaryDocument(Document doc)
        {
            doc.EncodingName = "二进制";
            doc.Binary = true;
            return doc;
        }

        static string Bom(byte[] data)
        {
            if (data.Length >= 4)
            {
                if (data[0] == 0xff && data[1] == 0xfe && data[2] == 0 && data[3] == 0) return "UTF-32 LE BOM";
                if (data[0] == 0 && data[1] == 0 && data[2] == 0xfe && data[3] == 0xff) return "UTF-32 BE BOM";
            }
            if (data.Length >= 3 && data[0] == 0xef && data[1] == 0xbb && data[2] == 0xbf) return "UTF-8 BOM";
            if (data.Length >= 2)
            {
                if (data[0] == 0xff && data[1] == 0xfe) return "UTF-16 LE BOM";
                if (data[0] == 0xfe && data[1] == 0xff) return "UTF-16 BE BOM";
            }
            return null;
        }

        static string GuessUnicode(byte[] data)
        {
            if (data.Length % 2 != 0 || data.Length < 4) return null;
            int pairs = Math.Min(4096, data.Length / 2), le = 0, be = 0;
            for (int i = 0; i < pairs * 2; i += 2)
            {
                if (data[i] == 0) be++;
                if (data[i + 1] == 0) le++;
            }
            if (le > pairs / 4 && be * 10 < le) return "UTF-16 LE";
            if (be > pairs / 4 && le * 10 < be) return "UTF-16 BE";
            return null;
        }

        static Encoding Codec(string name)
        {
            switch (name)
            {
                case "UTF-8": return new UTF8Encoding(false, true);
                case "UTF-8 BOM": return new UTF8Encoding(true, true);
                case "UTF-16 LE": return new UnicodeEncoding(false, false, true);
                case "UTF-16 BE": return new UnicodeEncoding(true, false, true);
                case "UTF-16 LE BOM": return new UnicodeEncoding(false, true, true);
                case "UTF-16 BE BOM": return new UnicodeEncoding(true, true, true);
                case "UTF-32 LE BOM": return new UTF32Encoding(false, true, true);
                case "UTF-32 BE BOM": return new UTF32Encoding(true, true, true);
                case "GB18030": return Encoding.GetEncoding(54936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
                case "Windows-1252": return Encoding.GetEncoding(1252, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
                default: throw new ArgumentException("不支持的文件编码：" + name);
            }
        }

        static bool TryDecode(byte[] data, string selected, out string name, out string text)
        {
            string bom = Bom(data);
            bool automatic = String.IsNullOrEmpty(selected) || selected == "自动";
            name = automatic ? (bom ?? GuessUnicode(data) ?? "UTF-8") : selected;
            if (String.Equals(name, "GBK", StringComparison.OrdinalIgnoreCase)) name = "GB18030";
            if (bom != null && name + " BOM" == bom) name = bom;
            int skip = name == bom ? Codec(bom).GetPreamble().Length : 0;
            text = null;
            try
            {
                text = Codec(name).GetString(data, skip, data.Length - skip);
            }
            catch (DecoderFallbackException)
            {
                if (!automatic) throw new IOException("文件内容不符合所选编码，请使用其他编码重新载入。");
                if (name != "UTF-8") return false;
                name = "GB18030";
                try { text = Codec(name).GetString(data); }
                catch (DecoderFallbackException) { return false; }
            }
            int controls = 0;
            foreach (char ch in text)
            {
                if (ch == '\0') return false;
                if (ch < ' ' && ch != '\t' && ch != '\r' && ch != '\n' && ch != '\f') controls++;
            }
            if (controls > text.Length / 100) return false;
            // Some legacy byte sequences decode to the same character. Reject lossy round trips.
            if (name == "GB18030" || name == "Windows-1252")
            {
                try { if (!Equal(data, Codec(name).GetBytes(text))) return false; }
                catch (EncoderFallbackException) { return false; }
            }
            return true;
        }

        static bool TooManyLines(string text)
        {
            int lines = 0;
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] != '\r' && text[i] != '\n') continue;
                if (++lines > MaxTextLines) return true;
                if (text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
            }
            return lines == MaxTextLines && text[text.Length - 1] != '\n' && text[text.Length - 1] != '\r';
        }

        static void Parse(Document doc, string text)
        {
            var lines = new List<string>();
            var ends = new List<string>();
            int start = 0, crlf = 0, lf = 0, cr = 0;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c != '\r' && c != '\n') continue;
                lines.Add(text.Substring(start, i - start));
                if (c == '\n') { ends.Add("\n"); lf++; }
                else if (i + 1 < text.Length && text[i + 1] == '\n') { ends.Add("\r\n"); crlf++; i++; }
                else { ends.Add("\r"); cr++; }
                start = i + 1;
            }
            if (start != text.Length) lines.Add(text.Substring(start));
            doc.Lines = lines.ToArray();
            doc.FinalNewline = text.Length > 0 && start == text.Length;
            int most = Math.Max(crlf, Math.Max(lf, cr));
            if (most != 0) doc.Eol = most == crlf ? "\r\n" : most == lf ? "\n" : "\r";
            doc.MixedEol = most < ends.Count;
            doc.OriginalEol = doc.Eol;
            doc.OriginalLines = doc.MixedEol ? (string[])doc.Lines.Clone() : null;
            doc.Endings = doc.MixedEol ? ends.ToArray() : null;
        }

        static string Format(Document doc)
        {
            if (doc.Eol != "\r\n" && doc.Eol != "\n" && doc.Eol != "\r")
                throw new InvalidDataException("无效的换行符。");
            var result = new StringBuilder();
            // Keep mixed endings for unchanged prefix/suffix lines and one-for-one edits.
            int prefix = 0, suffix = 0, count = doc.Lines.Length;
            bool mixed = doc.MixedEol && doc.OriginalLines != null && doc.Eol == doc.OriginalEol;
            int old = mixed ? doc.OriginalLines.Length : 0;
            if (mixed)
            {
                while (prefix < Math.Min(count, old) && doc.Lines[prefix] == doc.OriginalLines[prefix]) prefix++;
                while (suffix < Math.Min(count, old) - prefix && doc.Lines[count - 1 - suffix] == doc.OriginalLines[old - 1 - suffix]) suffix++;
            }
            for (int i = 0; i < count; i++)
            {
                result.Append(doc.Lines[i]);
                if (i == count - 1 && !doc.FinalNewline) break;
                int original = i >= count - suffix ? i + old - count : (i < prefix || count == old ? i : -1);
                result.Append(mixed && original >= 0 && original < doc.Endings.Length ? doc.Endings[original] : doc.Eol);
            }
            return result.ToString();
        }

        public static void Save(Document doc)
        {
            SaveCore(doc, doc);
        }

        public static void SaveAs(Document doc, string dest)
        {
            if (doc == null) throw new ArgumentNullException("doc");
            if (String.Equals(FullPath(doc.Path), FullPath(dest), StringComparison.OrdinalIgnoreCase))
                throw new IOException("另存为需要选择其他文件。");
            SaveCore(doc, Load(dest));
        }

        static void SaveCore(Document doc, Document target)
        {
            if (doc == null) throw new ArgumentNullException("doc");
            if (doc.Binary || target.Binary) throw new IOException("二进制文件或超大文件不能以文本方式保存。");
            string path = FullPath(target.Path);
            if (!String.Equals(path, target.OriginalPath, StringComparison.OrdinalIgnoreCase))
                throw new IOException("目标路径已更改，请重新打开目标文件。");
            Encoding codec = Codec(doc.EncodingName);
            string text = Format(doc);
            if (TooManyLines(text)) throw new IOException("合并后的文件超过 30 万行文本上限。");
            byte[] data;
            try
            {
                data = codec.GetBytes(text);
                if (codec.GetString(data) != text) throw new EncoderFallbackException();
            }
            catch (EncoderFallbackException)
            {
                throw new IOException("当前编码无法无损保存所有字符，请改用 UTF-8。");
            }
            byte[] prefix = codec.GetPreamble();
            if (data.LongLength + prefix.Length > MaxTextBytes)
                throw new IOException("合并后的文件超过 32 MiB 文本大小上限。");
            byte[] newHash;
            using (var hash = SHA256.Create())
            {
                hash.TransformBlock(prefix, 0, prefix.Length, prefix, 0);
                hash.TransformFinalBlock(data, 0, data.Length);
                newHash = hash.Hash;
            }
            Write(path, target, delegate(FileStream output)
            {
                output.Write(prefix, 0, prefix.Length);
                output.Write(data, 0, data.Length);
            }, null, null);
            if (!Object.ReferenceEquals(doc, target)) return;
            doc.Exists = true;
            doc.PendingCreation = false;
            doc.Length = prefix.LongLength + data.Length;
            doc.Modified = File.GetLastWriteTime(path);
            doc.OriginalHash = newHash;
            Parse(doc, text);
        }

        public static void Copy(string source, string destination)
        {
            CopyCore(source, destination, null, null);
        }

        public static void CopyChecked(string source, string destination, long sourceSize,
            DateTime sourceTime, bool destinationExists, long destinationSize, DateTime destinationTime)
        {
            CopyCore(source, destination,
                delegate(string path) { Verify(path, true, sourceSize, sourceTime); },
                delegate(string path) { Verify(path, destinationExists, destinationSize, destinationTime); });
        }

        static void Verify(string path, bool exists, long size, DateTime time)
        {
            var info = new FileInfo(path);
            if (info.Exists != exists || (exists && (info.Length != size || info.LastWriteTime != time)))
                throw new IOException("文件已发生变化，请刷新比较结果后重新复制：" + path);
        }

        static void CopyCore(string source, string destination, Action<string> checkSource, Action<string> checkTarget)
        {
            string from = FullPath(source), to = FullPath(destination);
            if (String.Equals(from, to, StringComparison.OrdinalIgnoreCase)) throw new IOException("源文件和目标文件相同。");
            CheckPath(from);
            using (var input = File.Open(from, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (checkSource != null) checkSource(from);
                Write(to, null, delegate(FileStream output) { input.CopyTo(output); }, File.GetLastWriteTimeUtc(from), checkTarget);
            }
        }

        static string FullPath(string path)
        {
            if (String.IsNullOrWhiteSpace(path)) throw new ArgumentException("请输入文件或文件夹路径。");
            string full = Path.GetFullPath(path);
            if (full.StartsWith(@"\\?\") || full.StartsWith(@"\\.\") || full.IndexOf(':', Path.GetPathRoot(full).Length) >= 0)
                throw new IOException("不支持设备路径或备用数据流。");
            return full;
        }

        static FileAttributes? Attributes(string path)
        {
            try { return File.GetAttributes(path); }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
        }

        static void CheckPath(string path)
        {
            for (string part = path; part != null; part = Path.GetDirectoryName(part))
            {
                FileAttributes? attributes = Attributes(part);
                if (attributes.HasValue && (attributes.Value & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("为避免写入链接指向的其他位置，已跳过链接或重解析点：" + part);
            }
        }

        public static void EnsureDirectory(string path)
        {
            path = FullPath(path);
            CheckPath(path);
            Directory.CreateDirectory(path);
            CheckPath(path);
        }

        static bool Equal(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        // Stage in the target directory so the final rename is on the same volume.
        static void Write(string path, Document expected, Action<FileStream> write, DateTime? modified, Action<string> checkTarget)
        {
            string folder = Path.GetDirectoryName(path);
            CheckPath(path);
            if (checkTarget != null) checkTarget(path);
            FileAttributes? attributes = Attributes(path);
            if (expected != null && expected.Exists != attributes.HasValue)
                throw new IOException("磁盘上的文件已被删除或新建，请重新载入后再合并。");
            if (attributes.HasValue && (attributes.Value & (FileAttributes.ReadOnly | FileAttributes.Directory)) != 0)
                throw new IOException("目标为只读文件或目录，无法覆盖：" + path);
            EnsureDirectory(folder);
            string temp = Path.Combine(folder, ".twindiff-" + Guid.NewGuid().ToString("N") + ".tmp");
            bool staged = false;
            try
            {
                using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    staged = true;
                    write(output);
                    output.Flush(true);
                }
                if (modified.HasValue) File.SetLastWriteTimeUtc(temp, modified.Value);
                CheckPath(path);
                if (!attributes.HasValue) File.Move(temp, path);
                else
                {
                    using (var original = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                    {
                        if (expected != null)
                        {
                            using (var hash = SHA256.Create())
                                if (!Equal(expected.OriginalHash, hash.ComputeHash(original)))
                                    throw new IOException("磁盘上的文件已在其他程序中修改，请重新载入后再合并。");
                            original.Position = 0;
                        }
                        Backup(path, original);
                        if (checkTarget != null) checkTarget(path);
                        File.Replace(temp, path, null);
                    }
                }
                staged = false;
            }
            finally
            {
                if (staged) File.Delete(temp);
            }
        }

        static void Backup(string path, FileStream original)
        {
            EnsureDirectory(BackupDirectory);
            string name = Path.GetFileName(path);
            if (name.Length > 55) name = name.Substring(0, 55);
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
            string backup = Path.Combine(BackupDirectory, stamp + "-" + Guid.NewGuid().ToString("N").Substring(0, 10) + "-" + name + ".bak");
            using (var copy = new FileStream(backup, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                original.CopyTo(copy);
                copy.Flush(true);
            }
            File.WriteAllText(backup + ".txt", path + Environment.NewLine, Encoding.UTF8);
        }
    }
}
