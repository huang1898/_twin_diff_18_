using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;
using System.Xml;
using System.Xml.Linq;

namespace TwinDiff
{
    // Text only. Never activates Word, embedded objects, macros or external relationships.
    internal static class WordReader
    {
        const int MaxText = 16 * 1024 * 1024, MaxLines = 300000;
        const string Word = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        const string StrictWord = "http://purl.oclc.org/ooxml/wordprocessingml/main";
        const string Compatibility = "http://schemas.openxmlformats.org/markup-compatibility/2006";

        static InvalidDataException Invalid(string part)
        {
            return new InvalidDataException("Word 文档结构不完整或不受支持（" + part + "）。");
        }

        // Nested fields are visible only in their result branch, never in the instruction.
        sealed class Body
        {
            readonly Stack<bool> fields = new Stack<bool>();
            readonly StringBuilder text = new StringBuilder();
            int instructions;
            internal void Field(string kind)
            {
                if (kind == "begin")
                {
                    if (fields.Count >= 128) throw Invalid("域嵌套过深");
                    fields.Push(false);
                    instructions++;
                }
                else if (fields.Count != 0 && (kind == "separate" || kind == "end"))
                {
                    if (!fields.Pop()) instructions--;
                    if (kind == "separate") fields.Push(true);
                }
            }

            internal void Add(string value)
            {
                if (instructions != 0) return;
                if (value.Length > MaxText - text.Length) throw Invalid("正文超过 16,777,216 个字符");
                text.Append(value);
            }

            internal void Add(char value)
            {
                if (instructions != 0) return;
                if (text.Length >= MaxText) throw Invalid("正文超过 16,777,216 个字符");
                text.Append(value);
            }

            internal void EndCell(bool row)
            {
                if (instructions != 0) return;
                char delimiter = row ? '\n' : '\t';
                int last = text.Length - 1;
                if (last >= 0 && text[last] == (row ? '\t' : '\n')) text[last] = delimiter;
                else Add(delimiter);
            }

            internal string[] Lines()
            {
                var result = new List<string>();
                string value = text.ToString();
                int start = 0;
                for (int i = 0; i <= value.Length; i++)
                {
                    if (i == value.Length && start == i) break;
                    if (i < value.Length && value[i] != '\n' && value[i] != '\r') continue;
                    if (result.Count >= MaxLines) throw Invalid("正文超过 30 万行");
                    result.Add(value.Substring(start, i - start));
                    if (i + 1 < value.Length && value[i] == '\r' && value[i + 1] == '\n') i++;
                    start = i + 1;
                }
                return result.ToArray();
            }
        }

        static XmlReader Xml(ZipArchiveEntry entry, int limit)
        {
            if (entry == null) throw Invalid("缺少正文部件");
            if (entry.Length > limit) throw Invalid("XML 部件过大");
            return XmlReader.Create(entry.Open(), new XmlReaderSettings {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, CloseInput = true,
                MaxCharactersInDocument = limit, IgnoreComments = true, IgnoreProcessingInstructions = true
            });
        }

        static string MainPart(ZipArchive zip)
        {
            var rels = zip.GetEntry("_rels/.rels");
            if (rels != null)
            {
                using (var xml = Xml(rels, 256 * 1024))
                {
                    foreach (var rel in XElement.Load(xml).Elements())
                    {
                        string type = (string)rel.Attribute("Type") ?? "";
                        if (!type.EndsWith("/officeDocument", StringComparison.Ordinal)) continue;
                        string path = (string)rel.Attribute("Target");
                        if (String.IsNullOrEmpty(path) || (string)rel.Attribute("TargetMode") == "External" ||
                            path.Contains(":") || path.Contains("..")) throw Invalid("正文部件路径");
                        return path.TrimStart('/');
                    }
                }
            }
            return "word/document.xml";
        }

        internal static string[] ReadDocx(Stream stream, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var body = new Body();
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Read, true))
            using (var reader = Xml(zip.GetEntry(MainPart(zip)), 64 * 1024 * 1024))
            {
                bool found = false, hidden = false, deletedEnd = false;
                int bodyDepth = -1, run = -1, text = -1, skip = -1;
                while (reader.Read())
                {
                    token.ThrowIfCancellationRequested();
                    if (reader.Depth > 256) throw Invalid("XML 嵌套过深");
                    if (skip >= 0)
                    {
                        if (reader.Depth == skip && reader.NodeType == XmlNodeType.EndElement) skip = -1;
                        continue;
                    }
                    if (text >= 0 && (reader.NodeType == XmlNodeType.Text || reader.NodeType == XmlNodeType.CDATA ||
                        reader.NodeType == XmlNodeType.Whitespace || reader.NodeType == XmlNodeType.SignificantWhitespace))
                    {
                        body.Add(reader.Value);
                        continue;
                    }
                    string ns = reader.NamespaceURI, name = reader.LocalName;
                    bool start = reader.NodeType == XmlNodeType.Element;
                    if (start && ns == Compatibility && name == "Fallback" && !reader.IsEmptyElement)
                        skip = reader.Depth;
                    if (ns != Word && ns != StrictWord) continue;
                    if (name == "body" && start)
                    {
                        if (found) throw Invalid("多个正文");
                        found = true;
                        if (!reader.IsEmptyElement) bodyDepth = reader.Depth;
                        continue;
                    }
                    if (bodyDepth < 0) continue;
                    if (start)
                    {
                        switch (name)
                        {
                            case "del": case "moveFrom": case "txbxContent": case "rPrChange":
                            case "pPrChange": case "drawing": case "pict": case "object":
                                if (name == "del" && reader.IsEmptyElement && run < 0) deletedEnd = true;
                                if (!reader.IsEmptyElement) skip = reader.Depth;
                                continue;
                            case "p": deletedEnd = false; break;
                            case "r": run = reader.Depth; hidden = false; break;
                            case "vanish": case "specVanish":
                                string value = reader.GetAttribute("val", ns);
                                if (run >= 0 && value != "0" && value != "false" && value != "off") hidden = true;
                                break;
                            case "fldChar": body.Field(reader.GetAttribute("fldCharType", ns)); break;
                            case "t": if (run >= 0 && !hidden) text = reader.Depth; break;
                            case "tab": case "ptab": if (run >= 0 && !hidden) body.Add('\t'); break;
                            case "br": case "cr": if (run >= 0 && !hidden) body.Add('\n'); break;
                            case "noBreakHyphen": if (!hidden) body.Add('\u2011'); break;
                        }
                    }
                    if (reader.NodeType != XmlNodeType.EndElement && !(start && reader.IsEmptyElement)) continue;
                    switch (name)
                    {
                        case "t": text = -1; break;
                        case "r": run = -1; hidden = false; break;
                        case "p": if (!deletedEnd) body.Add('\n'); break;
                        case "tc": body.EndCell(false); break;
                        case "tr": body.EndCell(true); break;
                        case "body": bodyDepth = -1; break;
                    }
                }
                if (!found) throw Invalid("未找到正文");
            }
            return body.Lines();
        }

        static void Require(byte[] data, int offset, int count)
        {
            if (offset < 0 || count < 0 || offset > data.Length - count) throw Invalid("数据偏移或长度");
        }

        static int U16(byte[] data, int offset)
        {
            Require(data, offset, 2);
            return BitConverter.ToUInt16(data, offset);
        }

        static int I32(byte[] data, int offset)
        {
            Require(data, offset, 4);
            return BitConverter.ToInt32(data, offset);
        }

        // MS-DOC 2.2.5.1 and 2.6.1. Only direct run properties affect this text view.
        static bool Hidden(byte[] word, int pos, int end)
        {
            bool deleted = false, hidden = false, field = false;
            while (pos + 2 < end)
            {
                int sprm = U16(word, pos);
                pos += 2;
                bool on = (word[pos] & 1) != 0;
                if (sprm == 0x0800) deleted = on;
                if (sprm == 0x083C) hidden = on;
                if (sprm == 0x0802) field = on;
                switch (sprm >> 13)
                {
                    case 0: case 1: pos++; break;
                    case 2: case 4: case 5: pos += 2; break;
                    case 3: pos += 4; break;
                    case 6: pos += word[pos] + 1; break;
                    case 7: pos += 3; break;
                }
            }
            return deleted || hidden || field;
        }

        // PlcBteChpx maps physical file offsets to 512-byte character formatting pages.
        static BitArray HiddenRuns(byte[] word, byte[] table, int pairs, CancellationToken token)
        {
            int at = I32(word, pairs + 12 * 8), length = I32(word, pairs + 12 * 8 + 4);
            if (length == 0) return null;
            Require(table, at, length);
            if (length < 4 || (length - 4) % 8 != 0) throw Invalid("字符格式表");
            int pages = (length - 4) / 8;
            if (pages > word.Length / 512) throw Invalid("字符格式页数");
            BitArray hidden = null;
            int last = 0;
            for (int i = 0; i < pages; i++)
            {
                token.ThrowIfCancellationRequested();
                int page = (I32(table, at + (pages + 1 + i) * 4) & 0x3fffff) * 512;
                Require(word, page, 512);
                int runs = word[page + 511];
                if (runs > 101) throw Invalid("字符格式页");
                for (int j = 0; j < runs; j++)
                {
                    int index = word[page + (runs + 1) * 4 + j] * 2;
                    if (index == 0) continue;
                    int pos = page + index, end = pos + 1 + word[pos];
                    if (end > page + 511) throw Invalid("字符格式记录");
                    if (!Hidden(word, pos + 1, end)) continue;
                    int first = I32(word, page + j * 4), until = I32(word, page + 4 + j * 4);
                    if (first < last || until < first || until > word.Length) throw Invalid("隐藏文本范围");
                    if (hidden == null) hidden = new BitArray(word.Length);
                    for (int k = first; k < until; k++) hidden[k] = true;
                    last = until;
                }
            }
            return hidden;
        }

        // MS-DOC 2.9.73. Compressed pieces use a fixed map, independent of the Windows locale.
        const string Special = "\u0080\u0081‚ƒ„…†‡ˆ‰Š‹Œ\u008D\u008E\u008F\u0090‘’“”•–—˜™š›œ\u009D\u009EŸ";
        internal static string[] ReadDoc(Stream stream, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var file = new Compound(stream);
            byte[] word = file.Read("WordDocument");
            if (U16(word, 0) != 0xA5EC || U16(word, 2) < 0x00C1) throw Invalid("需要 Word 97 至 2003 文档");
            int flags = U16(word, 10);
            if ((flags & 0x8100) != 0) throw Invalid("文档已加密");
            byte[] table = file.Read((flags & 0x0200) != 0 ? "1Table" : "0Table");
            token.ThrowIfCancellationRequested();
            // FIB variable-length groups precede the FibRgFcLcb97 offset/length pairs.
            int longs = 34 + U16(word, 32) * 2;
            int count = U16(word, longs), pairs = longs + 2 + count * 4 + 2;
            if (count < 4 || U16(word, pairs - 2) < 34) throw Invalid("文件信息块");
            int chars = I32(word, longs + 2 + 3 * 4);
            if (chars < 0 || chars > MaxText) throw Invalid("正文长度超出 16,777,216 个字符");
            int clx = I32(word, pairs + 33 * 8), length = I32(word, pairs + 33 * 8 + 4);
            Require(table, clx, length);
            int end = clx + length;
            while (clx < end && table[clx] == 1)
            {
                token.ThrowIfCancellationRequested();
                clx += 3 + U16(table, clx + 1);
            }
            if (clx > end - 5 || table[clx] != 2) throw Invalid("缺少正文分段表");
            int size = I32(table, clx + 1), cp = clx + 5;
            if (size < 4 || size > end - cp || (size - 4) % 12 != 0 || I32(table, cp) != 0)
                throw Invalid("正文分段表");
            int pieces = (size - 4) / 12, descriptors = cp + (pieces + 1) * 4;
            BitArray hidden = HiddenRuns(word, table, pairs, token);
            var body = new Body();
            bool cell = false;
            int read = 0;
            // MS-DOC 2.4.1. Limit to ccpText, excluding headers, notes and comments.
            for (int i = 0; i < pieces && read < chars; i++)
            {
                token.ThrowIfCancellationRequested();
                int next = I32(table, cp + (i + 1) * 4);
                if (next < read) throw Invalid("分段次序");
                int take = Math.Min(chars, next) - read;
                int fc = I32(table, descriptors + i * 8 + 2);
                int step = (fc & 0x40000000) != 0 ? 1 : 2;
                int offset = (fc & 0x3fffffff) / (step == 1 ? 2 : 1);
                Require(word, offset, take * step);
                for (int n = 0; n < take; n++, offset += step)
                {
                    if ((n & 4095) == 0) token.ThrowIfCancellationRequested();
                    char ch = step == 2 ? (char)BitConverter.ToUInt16(word, offset) : (char)word[offset];
                    if (ch == '\u0013') { body.Field("begin"); continue; }
                    if (ch == '\u0014') { body.Field("separate"); continue; }
                    if (ch == '\u0015') { body.Field("end"); continue; }
                    if (hidden != null && hidden[offset]) continue;
                    if (step == 1 && ch >= 0x80 && ch < 0xA0) ch = Special[ch - 0x80];
                    if (ch == '\a')
                    {
                        if (cell) body.EndCell(true); else body.Add('\t');
                        cell = !cell;
                        continue;
                    }
                    cell = false;
                    if (ch == '\r' || ch == '\n' || ch == '\v' || ch == '\f' || ch == '\u000e') body.Add('\n');
                    else if (ch == '\u001e') body.Add('\u2011');
                    else if (ch == '\t' || !Char.IsControl(ch)) body.Add(ch);
                }
                read += take;
            }
            if (read != chars) throw Invalid("正文被截断");
            return body.Lines();
        }
    }
}
