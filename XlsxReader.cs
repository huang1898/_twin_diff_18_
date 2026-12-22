using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml;
using System.Xml.Linq;

namespace TwinDiff
{
    // SpreadsheetML. Read only the workbook's internal parts. Formulae are displayed, never executed.
    internal static class XlsxReader
    {
        const string Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        const string Strict = "http://purl.oclc.org/ooxml/spreadsheetml/main";
        const string Rels = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        const string StrictRels = "http://purl.oclc.org/ooxml/officeDocument/relationships";
        const int MiB = 1024 * 1024;
        static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

        internal static List<Sheet> Read(Stream stream, CancellationToken token, Action<ZipArchive, string, Sheet> onSheet,
            bool preferCachedValues=false)
        {
            token.ThrowIfCancellationRequested();
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Read, true))
                return new Book(zip, token, preferCachedValues).Read(onSheet);
        }

        static InvalidDataException Invalid(string reason)
        {
            return new InvalidDataException("无法读取 Excel 工作簿（" + reason + "）。");
        }

        static int Integer(string text, int min, int max)
        {
            int n;
            if (!Int32.TryParse(text, NumberStyles.None, Invariant, out n) || n < min || n > max)
                throw Invalid("数字或索引超出范围");
            return n;
        }

        static bool IsMain(string ns) { return ns == Main || ns == Strict; }

        static string Resolve(string source, string path)
        {
            if (String.IsNullOrEmpty(path) || path.Length > 2048 || path.StartsWith("//", StringComparison.Ordinal) ||
                path.IndexOfAny(new[] { ':', '\\', '?', '#', '\0' }) >= 0) throw Invalid("无效的内部部件路径");
            string joined = path[0] == '/' ? path.Substring(1) : source.Substring(0, source.LastIndexOf('/') + 1) + path;
            var parts = new List<string>();
            foreach (string part in joined.Split('/'))
            {
                if (part == ".") continue;
                if (part == ".." && parts.Count > 0) parts.RemoveAt(parts.Count - 1);
                else if (part == "" || part == "..") throw Invalid("内部部件路径越界");
                else parts.Add(part);
            }
            return String.Join("/", parts);
        }

        sealed class Link { internal string Kind, Path; }
        sealed class Formula { internal int Row, Col; internal string Text; }
        sealed class Book
        {
            readonly ZipArchive zip;
            readonly bool preferCachedValues;
            readonly CancellationToken token;
            readonly List<string> strings = new List<string>();
            readonly List<Display> dates = new List<Display>();
            long expanded, characters, textSize;
            int cells;
            bool date1904;

            internal Book(ZipArchive zip, CancellationToken token, bool preferCachedValues)
            {
                this.preferCachedValues=preferCachedValues;
                this.zip = zip;
                this.token = token;
                if (zip.Entries.Count > 50000) throw Invalid("压缩包部件过多");
                var names = new HashSet<string>(StringComparer.Ordinal);
                foreach (var part in zip.Entries)
                    if (!names.Add(part.FullName)) throw Invalid("存在重复的压缩包部件");
            }

            XmlReader Xml(string path, int limit)
            {
                token.ThrowIfCancellationRequested();
                var item = zip.GetEntry(path);
                if (item == null) throw Invalid("缺少 " + path);
                if (item.Length > limit || (expanded += item.Length) > 256L * MiB) throw Invalid("XML 部件过大");
                return XmlReader.Create(item.Open(), new XmlReaderSettings {
                    DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, CloseInput = true,
                    MaxCharactersInDocument = limit, IgnoreComments = true, IgnoreProcessingInstructions = true
                });
            }

            XElement Small(string path)
            {
                using (var xml = Xml(path, 4 * MiB)) return XElement.Load(xml);
            }

            Dictionary<string, Link> Links(string source)
            {
                var result = new Dictionary<string, Link>(StringComparer.Ordinal);
                int cut = source.LastIndexOf('/') + 1;
                string rels = source.Substring(0, cut) + "_rels/" + source.Substring(cut) + ".rels";
                if (source == "" && zip.GetEntry(rels) == null) return result;
                foreach (var item in Small(rels).Elements())
                {
                    if (item.Name.LocalName != "Relationship") continue;
                    string type = (string)item.Attribute("Type") ?? "";
                    if (!type.StartsWith(Rels + "/", StringComparison.Ordinal) &&
                        !type.StartsWith(StrictRels + "/", StringComparison.Ordinal)) continue;
                    string kind = type.Substring(type.LastIndexOf('/') + 1);
                    if (kind != "officeDocument" && kind != "worksheet" && kind != "styles" &&
                        kind != "sharedStrings" && kind != "chartsheet" && kind != "dialogsheet") continue;
                    string mode = (string)item.Attribute("TargetMode"), id = (string)item.Attribute("Id");
                    if (mode != null && mode != "Internal") throw Invalid("不支持外部工作表或数据部件");
                    if (String.IsNullOrEmpty(id) || result.ContainsKey(id)) throw Invalid("部件关系标识符");
                    result.Add(id, new Link { Kind = kind, Path = Resolve(source, (string)item.Attribute("Target")) });
                }
                return result;
            }

            internal List<Sheet> Read(Action<ZipArchive, string, Sheet> onSheet)
            {
                string book = "xl/workbook.xml";
                foreach (var link in Links("").Values)
                    if (link.Kind == "officeDocument") { book = link.Path; break; }
                var root = Small(book);
                XNamespace ns = root.Name.Namespace;
                if (root.Name != ns + "workbook" || !IsMain(ns.NamespaceName) || root.Element(ns + "sheets") == null)
                    throw Invalid("工作簿结构");
                var properties = root.Element(ns + "workbookPr");
                string calendar = properties == null ? "" : (string)properties.Attribute("date1904");
                date1904 = calendar == "1" || String.Equals(calendar, "true", StringComparison.OrdinalIgnoreCase);
                var links = Links(book);
                foreach (var link in links.Values)
                {
                    if (link.Kind == "sharedStrings") ReadStrings(link.Path);
                    if (link.Kind == "styles") ReadStyles(link.Path);
                }
                var sheets = new List<Sheet>();
                var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var tab in root.Element(ns + "sheets").Elements(ns + "sheet"))
                {
                    string id = (string)tab.Attribute(XName.Get("id", Rels)) ?? (string)tab.Attribute(XName.Get("id", StrictRels));
                    string name = (string)tab.Attribute("name");
                    Link link;
                    if (id == null || !links.TryGetValue(id, out link)) throw Invalid("工作表关系缺失");
                    if (link.Kind == "chartsheet" || link.Kind == "dialogsheet") continue;
                    if (link.Kind != "worksheet" || String.IsNullOrEmpty(name) || !names.Add(name)) throw Invalid("工作表名称或类型");
                    if (sheets.Count >= 512) throw Invalid("超过 512 个工作表");
                    var sheet = new Sheet(name);
                    ReadSheet(sheet, link.Path);
                    token.ThrowIfCancellationRequested();
                    sheets.Add(sheet);
                    if (onSheet != null) onSheet(zip, link.Path, sheet);
                }
                if (sheets.Count == 0) throw Invalid("未找到工作表");
                return sheets;
            }

            bool Next(XmlReader reader)
            {
                token.ThrowIfCancellationRequested();
                if (!reader.Read()) return false;
                if (reader.Depth > 128) throw Invalid("XML 嵌套过深");
                return true;
            }

            void ReadStrings(string path)
            {
                using (var reader = Xml(path, 128 * MiB))
                {
                    while (Next(reader))
                    {
                        if (reader.NodeType != XmlNodeType.Element || !IsMain(reader.NamespaceURI) ||
                            reader.Depth != 1 || reader.LocalName != "si") continue;
                        string text = RichText(reader);
                        if (strings.Count >= 1000000 || (textSize += text.Length) > 32000000)
                            throw Invalid("共享字符串表过大");
                        strings.Add(text);
                    }
                }
            }

            string RichText(XmlReader source)
            {
                // Keep actual runs and whitespace. Exclude rPh (phonetic guides).
                var text = new StringBuilder();
                using (var reader = source.ReadSubtree())
                {
                    bool run = false;
                    while (Next(reader))
                    {
                        if (reader.NodeType != XmlNodeType.Element || !IsMain(reader.NamespaceURI)) continue;
                        if (reader.Depth == 1) run = reader.LocalName == "r";
                        if (reader.LocalName == "t" && (reader.Depth == 1 || (reader.Depth == 2 && run)))
                            text.Append(reader.ReadString());
                        if (text.Length > 1048576) throw Invalid("单元格文本过长");
                    }
                }
                return Unescape(text.ToString());
            }

            void ReadStyles(string path)
            {
                var custom = new Dictionary<int, Display>();
                using (var reader = Xml(path, 16 * MiB))
                {
                    string group = "";
                    while (Next(reader))
                    {
                        if (reader.NodeType != XmlNodeType.Element || !IsMain(reader.NamespaceURI)) continue;
                        if (reader.Depth == 1) group = reader.LocalName;
                        if (reader.Depth != 2) continue;
                        if (group == "numFmts" && reader.LocalName == "numFmt")
                        {
                            int id = Integer(reader.GetAttribute("numFmtId"), 0, 65535);
                            custom[id] = ExcelFormat.ParseFormat(reader.GetAttribute("formatCode") ?? "");
                        }
                        if (group == "cellXfs" && reader.LocalName == "xf")
                        {
                            if (dates.Count >= 65536) throw Invalid("单元格格式过多");
                            int id = Integer(reader.GetAttribute("numFmtId") ?? "0", 0, 65535);
                            Display date;
                            if (!custom.TryGetValue(id, out date)) date = ExcelFormat.BuiltIn(id);
                            dates.Add(date);
                        }
                    }
                }
            }

            void ReadSheet(Sheet sheet, string path)
            {
                var formulae = new Dictionary<int, Formula>();
                using (var reader = Xml(path, 128 * MiB))
                {
                    bool data = false, found = false;
                    int row = 0, col = 0;
                    while (Next(reader))
                    {
                        if (reader.NodeType != XmlNodeType.Element || !IsMain(reader.NamespaceURI)) continue;
                        if (reader.Depth == 1) { data = reader.LocalName == "sheetData"; found |= data; }
                        if (!data) continue;
                        if (reader.Depth == 2 && reader.LocalName == "row")
                        {
                            string number = reader.GetAttribute("r");
                            row = number == null ? row + 1 : Integer(number, 1, 1048576);
                            col = 0;
                        }
                        if (reader.Depth != 3 || reader.LocalName != "c") continue;
                        string address = reader.GetAttribute("r");
                        if (address == null) col++;
                        else
                        {
                            int p = 0;
                            while (p < address.Length && Char.IsLetter(address[p])) p++;
                            if (p < 1 || p > 3 || Integer(address.Substring(p), 1, 1048576) != row)
                                throw Invalid("单元格坐标");
                            col = ColumnNumber(address.Substring(0, p));
                        }
                        if (col < 1 || col > 16384 || row < 1 || row > 1048576) throw Invalid("单元格坐标");
                        if (reader.IsEmptyElement) continue;
                        string text = Cell(reader, row, col, formulae);
                        if (text.Length == 0) continue;
                        if (++cells > 1000000 || (characters += text.Length) > 32000000)
                            throw Invalid("工作簿内容超过 100 万个单元格或 3200 万字符");
                        if (sheet.Get(row, col).Length != 0) throw Invalid("单元格重复");
                        sheet.Put(row, col, text);
                    }
                    if (!found) throw Invalid("缺少工作表数据");
                }
            }

            string Cell(XmlReader source, int row, int col, Dictionary<int, Formula> formulae)
            {
                string type = source.GetAttribute("t") ?? "n";
                int style = Integer(source.GetAttribute("s") ?? "0", 0, 65535);
                string value = "", formula = null;
                using (var reader = source.ReadSubtree())
                {
                    while (Next(reader))
                    {
                        if (reader.NodeType != XmlNodeType.Element || reader.Depth != 1 || !IsMain(reader.NamespaceURI)) continue;
                        if (reader.LocalName == "is") value = RichText(reader);
                        else if (reader.LocalName == "v") value = reader.ReadString();
                        else if (reader.LocalName == "f")
                        {
                            bool shared = reader.GetAttribute("t") == "shared";
                            string si = reader.GetAttribute("si");
                            formula = reader.ReadString();
                            if (formula.Length > 65536) throw Invalid("公式过长");
                            if (shared)
                            {
                                int id = Integer(si, 0, Int32.MaxValue);
                                Formula master;
                                if (formula.Length != 0) formulae[id] = new Formula { Row = row, Col = col, Text = formula };
                                else if (formulae.TryGetValue(id, out master))
                                    formula = Shift(master.Text, row - master.Row, col - master.Col);
                                else throw Invalid("找不到共享公式的主单元格");
                            }
                        }
                    }
                }
                if (value.Length > 1048576) throw Invalid("单元格文本过长");
                if (value.Length != 0)
                {
                    switch (type)
                    {
                        case "s": value = strings[Integer(value, 0, strings.Count - 1)]; break;
                        case "b":
                            if (value == "1" || value == "true") value = "TRUE";
                            else if (value == "0" || value == "false") value = "FALSE";
                            else throw Invalid("布尔值");
                            break;
                        case "n": value = Number(value, style < dates.Count ? dates[style] : Display.Numeric); break;
                        case "d":
                            DateTime date;
                            if (DateTime.TryParse(value, Invariant, DateTimeStyles.RoundtripKind, out date))
                                value = DateText(date, false, false);
                            break;
                        case "str": value = Unescape(value); break;
                        case "inlineStr": case "e": break;
                        default: throw Invalid("单元格类型 " + type);
                    }
                }
                // BIFF8 provides a cached result rather than the formula text in our XLS reader.
                if (String.IsNullOrEmpty(formula) || (preferCachedValues && value.Length!=0)) return value;
                return "=" + formula + (value.Length == 0 ? "" : " → " + value);
            }

            string Number(string text, Display date)
            {
                double value;
                if (!Double.TryParse(text, NumberStyles.Float, Invariant, out value) ||
                    Double.IsInfinity(value) || Double.IsNaN(value)) throw Invalid("单元格数值");
                return ExcelFormat.Number(value, date, date1904);
            }
        }

        static string DateText(DateTime date, bool leap, bool timeOnly)
        {
            string day = leap ? "1900-02-29" : date.ToString("yyyy-MM-dd", Invariant);
            if (!timeOnly && date.TimeOfDay == TimeSpan.Zero) return day;
            string time = date.ToString(date.Millisecond == 0 ? "HH:mm:ss" : "HH:mm:ss.fff", Invariant);
            return timeOnly ? time : day + " " + time;
        }


        static readonly Regex Escape = new Regex(@"_x([a-fA-F0-9]{4})_", RegexOptions.CultureInvariant);
        static string Unescape(string text)
        {
            return text.IndexOf("_x", StringComparison.Ordinal) < 0 ? text :
                Escape.Replace(text, m => ((char)Int32.Parse(m.Groups[1].Value, NumberStyles.HexNumber, Invariant)).ToString());
        }

        static int ColumnNumber(string name)
        {
            int result = 0;
            foreach (char c in name)
            {
                int n = Char.ToUpperInvariant(c) - 'A' + 1;
                if (n < 1 || n > 26) throw Invalid("列名");
                result = result * 26 + n;
            }
            return result;
        }

        // Shift A1 references in shared formulae, skipping strings, quoted sheet
        // names, table fields, function names, and absolute rows or columns.
        static readonly Regex Reference = new Regex(
            @"""(?:[^""]|"""")*""|'(?:[^']|'')*'|\[[^\]]*\]|(?<![\w.])(?:" +
            @"(\$?)([A-Za-z]{1,3})(\$?)([1-9][0-9]{0,6})|" +
            @"(\$?[A-Za-z]{1,3}):(\$?[A-Za-z]{1,3})|(\$?[1-9][0-9]{0,6}):(\$?[1-9][0-9]{0,6}))(?![\w.!(])",
            RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

        static string ShiftAxis(string part, bool column, int delta)
        {
            if (part[0] == '$') return part;
            int n = column ? ColumnNumber(part) : Int32.Parse(part, Invariant);
            if (n + delta < 1 || n + delta > (column ? 16384 : 1048576)) return "#REF!";
            return column ? Sheet.Column(n + delta) : (n + delta).ToString(Invariant);
        }

        static string Shift(string formula, int dy, int dx)
        {
            return Reference.Replace(formula, delegate(System.Text.RegularExpressions.Match m) {
                if (m.Groups[5].Success)
                    return ShiftAxis(m.Groups[5].Value, true, dx) + ":" + ShiftAxis(m.Groups[6].Value, true, dx);
                if (m.Groups[7].Success)
                    return ShiftAxis(m.Groups[7].Value, false, dy) + ":" + ShiftAxis(m.Groups[8].Value, false, dy);
                if (!m.Groups[2].Success) return m.Value;
                int col = ColumnNumber(m.Groups[2].Value), row = Int32.Parse(m.Groups[4].Value, Invariant);
                if (col > 16384 || row > 1048576) return m.Value;
                if (m.Groups[1].Length == 0) col += dx;
                if (m.Groups[3].Length == 0) row += dy;
                if (col < 1 || col > 16384 || row < 1 || row > 1048576) return "#REF!";
                return m.Groups[1].Value + Sheet.Column(col) + m.Groups[3].Value + row.ToString(Invariant);
            });
        }
    }
}
