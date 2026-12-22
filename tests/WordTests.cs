using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Xml;

namespace TwinDiff
{
    internal static class WordTests
    {
        static int checks;
        const string Word = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

        static void Check(bool ok, string message)
        {
            if (!ok) throw new Exception(message);
            checks++;
        }

        static void Reject<T>(Action run, string message) where T : Exception
        {
            try { run(); }
            catch (T) { checks++; return; }
            throw new Exception(message);
        }

        static void Part(ZipArchive zip, string name, string value)
        {
            using (var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false)))
                writer.Write(value);
        }

        internal static MemoryStream Docx(string body, string path = "word/document.xml", string prefix = "", string ns = Word)
        {
            var result = new MemoryStream();
            using (var zip = new ZipArchive(result, ZipArchiveMode.Create, true))
            {
                if (path != "word/document.xml")
                    Part(zip, "_rels/.rels", "<Relationships><Relationship Type='urn:test/officeDocument' Target='/" +
                        path + "'/></Relationships>");
                Part(zip, path, prefix + "<w:document xmlns:w='" + ns + "'><w:body>" +
                    body + "</w:body></w:document>");
                Part(zip, "word/header1.xml", "<w:t>header</w:t>");
            }
            result.Position = 0;
            return result;
        }

        static void TestDocx()
        {
            const string body =
                "<w:p><w:r><w:t xml:space='preserve'> 前 </w:t><w:tab/><w:t>后</w:t><w:br/><w:t>next</w:t></w:r>" +
                "<w:del><w:r><w:delText>removed</w:delText><w:t>deleted</w:t></w:r></w:del>" +
                "<w:moveFrom><w:r><w:t>old</w:t></w:r></w:moveFrom>" +
                "<w:r><w:rPr><w:vanish/></w:rPr><w:t>invisible</w:t></w:r>" +
                "<w:r><w:rPr><w:vanish w:val='0'/></w:rPr><w:t> OK</w:t></w:r></w:p>" +
                "<w:p/><w:p><w:r><w:fldChar w:fldCharType='begin'/><w:instrText> FORMULA </w:instrText>" +
                "<w:t>secret</w:t><w:fldChar w:fldCharType='separate'/><w:t>42</w:t><w:fldChar w:fldCharType='end'/></w:r>" +
                "<w:fldSimple w:instr='DATE'><w:r><w:t> 年</w:t></w:r></w:fldSimple></w:p>" +
                "<w:tbl><w:tr><w:tc><w:p><w:r><w:t>姓名</w:t></w:r></w:p></w:tc>" +
                "<w:tc><w:p/></w:tc><w:tc><w:p><w:r><w:t>年龄</w:t></w:r></w:p></w:tc></w:tr>" +
                "<w:tr><w:tc><w:p><w:r><w:t>小明</w:t></w:r></w:p></w:tc>" +
                "<w:tc><w:p><w:r><w:t>3</w:t></w:r></w:p></w:tc></w:tr></w:tbl>";
            using (var doc = Docx(body))
            {
                var lines = WordReader.ReadDocx(doc, CancellationToken.None);
                Check(lines.SequenceEqual(new[] { " 前 \t后", "next OK", "", "42 年", "姓名\t\t年龄", "小明\t3" }),
                    "DOCX fields, revisions, hidden text, whitespace and table rows");
                Check(doc.CanRead, "DOCX input ownership");
            }
            using (var doc = Docx("<w:p><w:r><w:t>严格</w:t></w:r></w:p>", "custom/main.xml", "",
                "http://purl.oclc.org/ooxml/wordprocessingml/main"))
                Check(WordReader.ReadDocx(doc, CancellationToken.None).Single() == "严格", "strict and custom main path");
            using (var doc = Docx("", "word/document.xml", "<!DOCTYPE doc [<!ENTITY a 'rejected'>]>"))
                Reject<XmlException>(() => WordReader.ReadDocx(doc, CancellationToken.None), "DTD allowed");
            using (var doc = Docx(""))
                Reject<OperationCanceledException>(() => WordReader.ReadDocx(doc, new CancellationToken(true)), "DOCX cancel");
            using (var doc = Docx("<w:p><w:r><w:t> " + new string('\n', 300001) + "</w:t></w:r></w:p>"))
                Reject<InvalidDataException>(() => WordReader.ReadDocx(doc, CancellationToken.None), "DOCX line limit");
        }

        static void DirectoryEntry(BinaryWriter w, string name, byte type, int first, int child, int next)
        {
            long start = w.BaseStream.Position;
            byte[] label = Encoding.Unicode.GetBytes(name + '\0');
            w.Write(label);
            w.BaseStream.Position = start + 64;
            w.Write((ushort)label.Length); w.Write(type); w.Write((byte)1);
            w.Write(-1); w.Write(next); w.Write(child);
            w.BaseStream.Position = start + 116;
            w.Write(first); w.Write(type == 5 ? 0L : 4096L);
        }

        // WordDocument and the table occupy separate full-size CFB streams.
        internal static MemoryStream Doc(string variant)
        {
            const int word = 1536, table = word + 4096;
            var stream = new MemoryStream(new byte[19 * 512]);
            var w = new BinaryWriter(stream);
            w.Write(0xE11AB1A1E011CFD0UL);
            stream.Position = 24;
            w.Write((ushort)62); w.Write((ushort)3); w.Write((ushort)0xfffe); w.Write((ushort)9); w.Write((ushort)6);
            stream.Position = 44;
            w.Write(1); w.Write(1); w.Write(0); w.Write(4096); w.Write(-2); w.Write(0); w.Write(-2); w.Write(0);
            w.Write(0);
            for (int i = 1; i < 109; i++) w.Write(-1);
            w.Write(-3); w.Write(-2);
            for (int i = 2; i < 128; i++) w.Write(i == 9 || i == 17 ? -2 : i < 18 ? i + 1 : -1);
            DirectoryEntry(w, "Root Entry", 5, -2, 1, -1);
            DirectoryEntry(w, "WordDocument", 2, 2, -1, 2);
            DirectoryEntry(w, variant == "zero" ? "0Table" : "1Table", 2, 10, -1, -1);
            const string first = "XD\u0093Hello\u0094\tA\r";
            const string second = "中文\v第二行\r\u0013DATE\u0014今天\u0015\r甲\a乙\a\a";
            int total = first.Length + second.Length;
            stream.Position = word;
            w.Write((ushort)0xa5ec); w.Write((ushort)0x00c1);
            stream.Position = word + 10;
            w.Write((ushort)(variant == "zero" ? 0 : variant == "encrypted" ? 0x300 : 0x200));
            stream.Position = word + 32; w.Write((ushort)14);
            stream.Position = word + 62; w.Write((ushort)22);
            stream.Position = word + 76; w.Write(variant == "overrun" ? 500 : total);
            stream.Position = word + 152; w.Write((ushort)93);
            stream.Position = word + 154 + 12 * 8; w.Write(200); w.Write(12);
            stream.Position = word + 154 + 33 * 8; w.Write(10); w.Write(38);
            stream.Position = word + 1500; w.Write(Encoding.GetEncoding(28591).GetBytes(first));
            stream.Position = word + 1100; w.Write(Encoding.Unicode.GetBytes(second + "footer"));
            stream.Position = table + 10;
            w.Write((byte)1); w.Write((ushort)2); w.Write((ushort)0);
            w.Write((byte)2); w.Write(variant == "bad" ? -1 : 28);
            w.Write(0); w.Write(first.Length); w.Write(total + 6);
            w.Write((ushort)0); w.Write(0x40000000 | 3000); w.Write((ushort)0);
            w.Write((ushort)0); w.Write(variant == "offset" ? 4094 : 1100); w.Write((ushort)0);
            stream.Position = table + 200;
            w.Write(1500); w.Write(1502); w.Write(6);
            const int page = word + 6 * 512;
            stream.Position = page;
            w.Write(1500); w.Write(1501); w.Write(1502); w.Write((byte)100); w.Write((byte)102);
            stream.Position = page + 200;
            w.Write((byte)3); w.Write((ushort)0x083c); w.Write((byte)1);
            w.Write((byte)3); w.Write((ushort)0x0800); w.Write((byte)1);
            stream.Position = page + 511; w.Write((byte)2);
            stream.Position = 0;
            return stream;
        }

        public static void Main()
        {
            TestDocx();
            foreach (string variant in new[] { "", "zero" })
            using (var doc = Doc(variant))
            {
                var lines = WordReader.ReadDoc(doc, CancellationToken.None);
                Check(lines.SequenceEqual(new[] { "“Hello”\tA", "中文", "第二行", "今天", "甲\t乙" }),
                    "DOC mixed compressed/UTF16 pieces, fields, hidden text and table");
                Check(doc.CanRead, "DOC input ownership");
            }
            foreach (string variant in new[] { "encrypted", "bad", "overrun", "offset" })
            using (var doc = Doc(variant))
                Reject<InvalidDataException>(() => WordReader.ReadDoc(doc, CancellationToken.None), "Accepted " + variant);
            using (var doc = Doc(""))
                Reject<OperationCanceledException>(() => WordReader.ReadDoc(doc, new CancellationToken(true)), "DOC cancel");
            Console.WriteLine("WordTests passed: " + checks);
        }
    }
}
