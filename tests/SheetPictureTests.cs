using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.Threading;

namespace TwinDiff
{
    public static class SheetPictureTests
    {
        const string Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        const string Sheet = "xl/worksheets/sheet2.xml";
        static int checks;
        static void Check(bool ok, string message)
        {
            if (!ok) throw new Exception(message);
            checks++;
        }

        static void Write(ZipArchive zip, string path, string content)
        {
            using (var writer = new StreamWriter(zip.CreateEntry(path).Open())) writer.Write(content);
        }

        static string Anchor(int row, string id, int end)
        {
            string name = end == 0 ? "oneCellAnchor" : "twoCellAnchor";
            return "<" + name + "><from><col>4</col><row>" + row + "</row></from>" +
                   (end == 0 ? "" : "<to><row>" + end + "</row><rowOff>-10</rowOff></to>") +
                   "<pic><blipFill><blip r:embed='" + id + "'/></blipFill></pic></" + name + ">";
        }

        static MemoryStream Sample(bool dtd)
        {
            var stream = new MemoryStream();
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
            {
                Write(zip, Sheet, "<worksheet xmlns:r='" + Rel + "'><drawing r:id='d'/></worksheet>");
                Write(zip, "xl/worksheets/_rels/sheet2.xml.rels",
                    "<Relationships><Relationship Id='d' Type='" + Rel + "/drawing' Target='../drawings/test.xml'/></Relationships>");
                Write(zip, "xl/drawings/test.xml",
                    (dtd ? "<!DOCTYPE root [<!ENTITY test 'blocked'>]>" : "") +
                    "<root xmlns:r='" + Rel + "'>" + Anchor(0, "png", 0) + Anchor(1, "jpg", 3) +
                    Anchor(3, "bad", 4) + Anchor(4, "external", 5) + Anchor(5, "parent", 6) +
                    Anchor(6, "png", 7) + Anchor(7, "oversize", 8) + Anchor(8, "huge", 9) +
                    Anchor(9, "png", 9) + Anchor(10, "missing", 0) + "</root>");
                string tag = "<Relationship Type='" + Rel + "/image' ";
                Write(zip, "xl/drawings/_rels/test.xml.rels", "<Relationships>" +
                    tag + "Id='png' Target='../media/a.png'/>" + tag + "Id='jpg' Target='/xl/media/b.jpg'/>" +
                    tag + "Id='external' TargetMode='External' Target='../media/a.png'/>" +
                    tag + "Id='parent' Target='../../../xl/media/a.png'/>" +
                    tag + "Id='bad' Target='../media/bad.png'/>" +
                    tag + "Id='oversize' Target='../media/oversize.png'/>" +
                    tag + "Id='huge' Target='../media/huge.png'/>" + "</Relationships>");
                using (var b = new Bitmap(400, 200))
                using (var buffer = new MemoryStream())
                {
                    using (var g = Graphics.FromImage(b)) g.Clear(Color.Orange);
                    b.Save(buffer, ImageFormat.Png);
                    byte[] bytes = buffer.ToArray();
                    using (var file = zip.CreateEntry("xl/media/a.png").Open()) file.Write(bytes, 0, bytes.Length);
                    bytes[16] = 0x7f;
                    using (var file = zip.CreateEntry("xl/media/oversize.png").Open()) file.Write(bytes, 0, bytes.Length);
                    buffer.SetLength(0);
                    b.Save(buffer, ImageFormat.Jpeg);
                    using (var file = zip.CreateEntry("xl/media/b.jpg").Open()) buffer.WriteTo(file);
                }
                Write(zip, "xl/media/bad.png", "invalid image data passed as PNG");
                using (var file = zip.CreateEntry("xl/media/huge.png").Open())
                {
                    var block = new byte[65536];
                    for (int i = 0; i < 129; i++) file.Write(block, 0, block.Length);
                }
            }
            stream.Position = 0;
            return stream;
        }

        public static void Main(string[] args)
        {
            using (var pictures = new SheetPictures())
            {
                using (var stream = Sample(false))
                using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
                    pictures.Read(zip, Sheet, CancellationToken.None);
                Bitmap png = pictures.Get(1, 5), jpg = pictures.Get(2, 5);
                Check(png != null && png.Width == 180 && png.Height == 90, "PNG dimensions");
                Check(png.GetPixel(20, 20).ToArgb() == Color.Orange.ToArgb(), "Detached thumbnail");
                Check(jpg != null && jpg.Width == 180 && jpg.Height == 90, "JPEG dimensions");
                Check(pictures.Get(3, 5) == jpg, "Two-row overlap");
                Check(pictures.Get(7, 5) == png, "Reused image");
                foreach (int row in new[] { 4, 5, 6, 8, 9, 10, 11 })
                    Check(pictures.Get(row, 5) == null, "Unsupported image in row " + row);
                using (var stream = Sample(true))
                using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
                {
                    pictures.Read(zip, Sheet, CancellationToken.None);
                    Check(pictures.Get(1, 5) == null, "DTD should not be read");
                    bool cancelled = false;
                    try { pictures.Read(zip, Sheet, new CancellationToken(true)); }
                    catch (OperationCanceledException) { cancelled = true; }
                    Check(cancelled, "Cancellation");
                }
                foreach (string path in args)
                {
                    using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var zip = new ZipArchive(file, ZipArchiveMode.Read))
                    {
                        pictures.Read(zip, "xl/worksheets/sheet1.xml", CancellationToken.None);
                        Check(pictures.Get(3, 5) != null && pictures.Get(4, 5) != null, "First sheet");
                        pictures.Read(zip, Sheet, CancellationToken.None);
                    }
                    for (int row = 2; row <= 32; row++)
                    {
                        var b = pictures.Get(row, 5);
                        Check(b != null && b.Width <= 180 && b.Height <= 130, "Sample image in row " + row);
                    }
                    Console.WriteLine("Verified two worksheets and E2:E32 in {0}, E29/E30 shared: {1}",
                        Path.GetFileName(path), pictures.Get(29, 5) == pictures.Get(30, 5));
                }
            }
            Console.WriteLine("Sheet pictures: {0} checks passed", checks);
        }
    }
}
