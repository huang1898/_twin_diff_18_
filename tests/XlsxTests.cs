using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Xml;

namespace TwinDiff
{
    internal static class XlsxTests
    {
        static int checks;
        static void Check(bool ok, string reason)
        {
            if (!ok) throw new Exception("Failed: " + reason);
            checks++;
        }

        static void Write(ZipArchive zip, string part, string xml)
        {
            using (var output = new StreamWriter(zip.CreateEntry(part).Open(), new UTF8Encoding(false)))
                output.Write(xml);
        }

        internal static MemoryStream Fixture(bool strict, string variant)
        {
            var stream = new MemoryStream();
            string ns = strict ? "http://purl.oclc.org/ooxml/spreadsheetml/main" :
                "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            string rel = strict ? "http://purl.oclc.org/ooxml/officeDocument/relationships" :
                "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
            string start = "<Relationships xmlns='http://schemas.openxmlformats.org/package/2006/relationships'>";
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
            {
                Write(zip, "_rels/.rels", start + "<Relationship Id='book' Type='" + rel +
                    "/officeDocument' Target='/xl/workbook.xml'/></Relationships>");
                Write(zip, "xl/workbook.xml", "<workbook xmlns='" + ns + "' xmlns:r='" + rel +
                    "'><workbookPr date1904='" + (variant == "1904" ? "true" : "0") +
                    "'/><sheets><sheet name='清单' r:id='b'/><sheet name='Second' state='hidden' r:id='a'/></sheets></workbook>");
                string target = variant == "external" ? "TargetMode='External' Target='https://example.invalid/x'" :
                    variant == "escape" ? "Target='../../other.xml'" : "Target='../xl/worksheets/sheet2.xml'";
                Write(zip, "xl/_rels/workbook.xml.rels", start +
                    "<Relationship Id='a' Type='" + rel + "/worksheet' Target='/xl/worksheets/sheet1.xml'/>" +
                    "<Relationship Id='b' Type='" + rel + "/worksheet' " + target + "/>" +
                    "<Relationship Id='s' Type='" + rel + "/sharedStrings' Target='sharedStrings.xml'/>" +
                    "<Relationship Id='style' Type='" + rel + "/styles' Target='styles.xml'/>" +
                    "<Relationship Id='h' Type='" + rel + "/hyperlink' TargetMode='External' Target='https://example.invalid/'/>" +
                    "</Relationships>");
                Write(zip, "xl/sharedStrings.xml", "<sst xmlns='" + ns + "'><si><r><t>版本</t></r>" +
                    "<rPh sb='0' eb='1'><t>ignore</t></rPh><r><t xml:space='preserve'> 甲 </t></r></si>" +
                    "<si><t>_x000D__x005F_x0041_</t></si></sst>");
                Write(zip, "xl/styles.xml", "<styleSheet xmlns='" + ns + "'><numFmts><numFmt numFmtId='165' " +
                    "formatCode='yyyy-mm-dd hh:mm:ss'/><numFmt numFmtId='166' formatCode='0 &quot;days&quot;'/></numFmts>" +
                    "<cellXfs><xf/><xf numFmtId='14'/><xf numFmtId='165'/><xf numFmtId='166'/><xf numFmtId='20'/></cellXfs></styleSheet>");
                Write(zip, "xl/worksheets/sheet1.xml", "<worksheet xmlns='" + ns + "'><sheetData/></worksheet>");
                var content = "<row><c t='s'><v>0</v></c><c t='inlineStr'><is><r><t>甲</t></r><r><t>乙</t></r></is></c>" +
                    "<c r='D1' t='b'><v>1</v></c><c t='b'><v>false</v></c><c t='e'><v>#DIV/0!</v></c>" +
                    "<c t='str'><f>IF(A1,&quot;ok&quot;,&quot;&quot;)</f><v>ok</v></c><c t='s'><v>1</v></c></row>" +
                    "<row r='3'><c r='A3' s='1'><v>61</v></c><c s='2'><v>61.5</v></c><c s='1'><v>60</v></c>" +
                    "<c s='3'><v>12.3456000000000</v></c><c t='d'><v>2026-12-22T03:02:01.004</v></c>" +
                    "<c s='4'><v>0.5</v></c><c><f>SUM(D1:E1)</f></c></row>" +
                    "<row r='9'><c r='B9'><f t='shared' si='0' ref='B9:C10'>A1+$B2+C$3+$D$4+LOG10(A1)+&quot;A1&quot;+'A1'!A1+SUM(A:$C,$1:2)</f><v>7</v></c></row>" +
                    "<row r='10'><c r='C10'><f t='shared' si='0'/><v>11</v></c></row>" +
                    "<row r='1048576'><c r='XFD1048576'><v>23</v></c></row>";
                if (variant == "1904") content = content.Replace("<v>60</v>", "<v>0</v>");
                if (variant == "index") content = content.Replace("<v>0</v>", "<v>9999</v>");
                if (variant == "bounds") content = content.Replace("XFD1048576", "XFE1048576");
                if (variant == "shared") content = content.Replace("si='0'/>", "si='2'/>");
                if (variant == "duplicate") content = content.Replace("r='D1'", "r='B1'");
                string dtd = variant == "dtd" ? "<!DOCTYPE worksheet [<!ENTITY x 'hidden'>]>" : "";
                Write(zip, "xl/worksheets/sheet2.xml", dtd + "<worksheet xmlns='" + ns +
                    "'><sheetData>" + content + "</sheetData></worksheet>");
            }
            stream.Position = 0;
            return stream;
        }

        public static void Main(string[] paths)
        {
            foreach (bool strict in new[] { false, true })
            using (var input = Fixture(strict, ""))
            {
                int count = 0;
                var sheets = XlsxReader.Read(input, CancellationToken.None, (zip, path, sheet) => {
                    Check(zip.GetEntry(path) != null && !path.StartsWith("/"), "Visitor has open zip and canonical path");
                    Check(count > 0 || (path == "xl/worksheets/sheet2.xml" && sheet.Rows.Count == 5), "Sheet ready before visit");
                    count++;
                });
                Check(count == 2 && input.CanRead && sheets[0].Name == "清单" && sheets[1].Rows.Count == 0, "Tabs and ownership");
                var s = sheets[0];
                Check(s.Get(1, 1) == "版本 甲 " && s.Get(1, 2) == "甲乙", "Shared, inline, rich and phonetic");
                Check(s.Get(1, 3) == "" && s.Get(1, 4) == "TRUE" && s.Get(1, 5) == "FALSE" && s.Get(1, 6) == "#DIV/0!", "Typed sparse cells");
                Check(s.Get(1, 7) == "=IF(A1,\"ok\",\"\") → ok" && s.Get(1, 8) == "\r_x0041_", "Cached strings and escapes");
                Check(s.Get(3, 1) == "1900-03-01" && s.Get(3, 2) == "1900-03-01 12:00:00" &&
                    s.Get(3, 3) == "1900-02-29" && s.Get(3, 6) == "12:00:00", "Date formats");
                Check(s.Get(3, 4) == "12.3456" && s.Get(3, 5) == "2026-12-22 03:02:01.004", "Numeric and ISO dates");
                Check(s.Get(3, 7) == "=SUM(D1:E1)", "Formula without cached result");
                Check(s.Get(10, 3) == "=B2+$B3+D$3+$D$4+LOG10(B2)+\"A1\"+'A1'!B2+SUM(B:$C,$1:3) → 11", "Shared formula, mixed references");
                Check(s.Get(1048576, 16384) == "23", "Last possible sparse cell");
            }
            using (var input = Fixture(false, "1904"))
            {
                var sheet=XlsxReader.Read(input,CancellationToken.None,null,true)[0];
                Check(sheet.Get(3,1)=="1904-03-02"&&sheet.Get(3,3)=="1904-01-01","1904 workbook date serial 0");
                Check(sheet.Get(10,3)=="11"&&sheet.Get(3,7)=="=SUM(D1:E1)","Mixed-version formula cache and fallback");
            }
            foreach (string variant in new[] { "index", "bounds", "shared", "duplicate", "dtd", "external", "escape" })
            using (var input = Fixture(false, variant))
            {
                bool rejected = false;
                try { XlsxReader.Read(input, CancellationToken.None, null); }
                catch (InvalidDataException) { rejected = true; }
                catch (XmlException) { rejected = variant == "dtd"; }
                Check(rejected, variant);
            }
            using (var input = Fixture(false, ""))
            {
                bool stopped = false;
                try { XlsxReader.Read(input, new CancellationToken(true), null); }
                catch (OperationCanceledException) { stopped = true; }
                Check(stopped, "Pre-cancelled");
            }
            foreach (string path in paths)
            using (var input = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                var sheets = XlsxReader.Read(input, CancellationToken.None, null);
                Console.WriteLine("Sample: {0} worksheets, {1} data rows, {2} populated cells", sheets.Count,
                    sheets.Sum(s => s.Rows.Count), sheets.Sum(s => s.Rows.Values.Sum(r => r.Count)));
            }
            Console.WriteLine("XlsxTests: {0} assertions passed.", checks);
        }
    }
}
