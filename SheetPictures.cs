using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Xml;
using System.Xml.Linq;

namespace TwinDiff
{
    // Optional drawing layer. Images are independent of the cell comparison.
    internal sealed class SheetPictures : IDisposable
    {
        const int MiB = 1024 * 1024;
        readonly Dictionary<long, Bitmap> cells = new Dictionary<long, Bitmap>();
        internal readonly HashSet<int> Columns=new HashSet<int>();
        readonly Dictionary<string, Bitmap> thumbnails = new Dictionary<string, Bitmap>();
        const string Relations = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        const string Strict = "http://purl.oclc.org/ooxml/officeDocument/relationships";

        // Returned bitmaps belong to this sheet, including those shared by multiple anchors.
        internal Bitmap Get(int row, int col)
        {
            Bitmap image;
            return cells.TryGetValue(((long)row << 32) | (uint)col, out image) ? image : null;
        }

        public void Dispose()
        {
            cells.Clear();
            Columns.Clear();
            foreach (var image in thumbnails.Values)
                if (image != null) image.Dispose();
            thumbnails.Clear();
        }

        static XmlReaderSettings Settings(int max)
        {
            return new XmlReaderSettings {
                XmlResolver = null, DtdProcessing = DtdProcessing.Prohibit,
                MaxCharactersInDocument = max, IgnoreComments = true
            };
        }

        static XElement Xml(ZipArchive zip, string part)
        {
            var entry = zip.GetEntry(part);
            if (entry == null || entry.Length > MiB) return null;
            using (var stream = entry.Open())
            using (var reader = XmlReader.Create(stream, Settings(MiB)))
                return XElement.Load(reader);
        }

        // Resolve package part names only. Never pass a relationship target to a file or URL API.
        static string Resolve(string source, string target)
        {
            if (String.IsNullOrEmpty(target) || target.Length > 1024 ||
                target.StartsWith("//", StringComparison.Ordinal) ||
                target.IndexOfAny(new[] { ':', '\\', '?', '#' }) >= 0) return null;
            string path = target[0] == '/' ? target.Substring(1) :
                source.Substring(0, source.LastIndexOf('/') + 1) + target;
            var parts = new List<string>();
            foreach (string s in path.Split('/'))
            {
                if (s == ".") continue;
                if (s == "..")
                {
                    if (parts.Count == 0) return null;
                    parts.RemoveAt(parts.Count - 1);
                }
                else if (s == "") return null;
                else parts.Add(s);
            }
            return String.Join("/", parts);
        }

        static Dictionary<string, string> Links(ZipArchive zip, string part, string kind)
        {
            var links = new Dictionary<string, string>();
            int split = part.LastIndexOf('/') + 1;
            var root = Xml(zip, part.Substring(0, split) + "_rels/" + part.Substring(split) + ".rels");
            if (root == null) return links;
            foreach (var item in root.Elements().Take(4096))
            {
                string type = (string)item.Attribute("Type");
                string mode = (string)item.Attribute("TargetMode");
                string id = (string)item.Attribute("Id");
                if (item.Name.LocalName != "Relationship" || String.IsNullOrEmpty(id) ||
                    (mode != null && mode != "Internal") ||
                    (type != Relations + kind && type != Strict + kind)) continue;
                string target = Resolve(part, (string)item.Attribute("Target"));
                if (!String.IsNullOrEmpty(target)) links[id] = target;
            }
            return links;
        }

        static string Drawing(ZipArchive zip, string sheet, CancellationToken token)
        {
            var links = Links(zip, sheet, "/drawing");
            if (links.Count == 0) return null;
            var entry = zip.GetEntry(sheet);
            if (entry == null || entry.Length > 16 * MiB) return null;
            using (var stream = entry.Open())
            using (var reader = XmlReader.Create(stream, Settings(16 * MiB)))
            {
                int count = 0;
                while (reader.Read())
                {
                    if ((++count & 1023) == 0) token.ThrowIfCancellationRequested();
                    if (reader.NodeType != XmlNodeType.Element || reader.LocalName != "drawing") continue;
                    string id = reader.GetAttribute("id", Relations) ?? reader.GetAttribute("id", Strict);
                    string part;
                    if (id != null && links.TryGetValue(id, out part)) return part;
                }
            }
            return null;
        }

        internal void Read(ZipArchive zip, string worksheetPart, CancellationToken token)
        {
            Dispose();
            token.ThrowIfCancellationRequested();
            try
            {
                string drawing = Drawing(zip, worksheetPart.TrimStart('/'), token);
                if (drawing == null) return;
                var root = Xml(zip, drawing);
                if (root == null) return;
                var links = Links(zip, drawing, "/image");
                XNamespace xdr = root.Name.Namespace;
                long bytes = 64 * MiB, pixels = 80000000;
                foreach (var a in root.Elements().Take(1024))
                {
                    token.ThrowIfCancellationRequested();
                    if (a.Name != xdr + "oneCellAnchor" && a.Name != xdr + "twoCellAnchor") continue;
                    var from = a.Element(xdr + "from");
                    var pic = a.Element(xdr + "pic");
                    int r, c;
                    if (pic == null || from == null || !Int32.TryParse((string)from.Element(xdr + "row"), out r) ||
                        !Int32.TryParse((string)from.Element(xdr + "col"), out c) ||
                        r < 0 || r >= 1048576 || c < 0 || c >= 16384) continue;
                    var blip = pic.Descendants().FirstOrDefault(x => x.Name.LocalName == "blip");
                    if (blip == null) continue;
                    string id = (string)(blip.Attribute(XName.Get("embed", Relations)) ?? blip.Attribute(XName.Get("embed", Strict)));
                    string part;
                    if (id == null || !links.TryGetValue(id, out part)) continue;
                    var to = a.Element(xdr + "to");
                    int end = r + 1, last, off;
                    if (to != null && Int32.TryParse((string)to.Element(xdr + "row"), out last) &&
                        Int32.TryParse((string)to.Element(xdr + "rowOff"), out off) && off <= 0)
                    {
                        if (last <= r) continue; // Empty/inverted WPS anchor.
                        if (last == r + 2) end = last;
                    }
                    Bitmap image;
                    if (!thumbnails.TryGetValue(part, out image))
                    {
                        if (thumbnails.Count >= 128) continue;
                        image = Thumbnail(zip.GetEntry(part), ref bytes, ref pixels, token);
                        thumbnails[part] = image;
                    }
                    if (image == null) continue;
                    Columns.Add(c+1);
                    for (int row = r + 1; row <= end; row++)
                        cells[((long)row << 32) | (uint)(c + 1)] = image;
                }
                token.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException) { Dispose(); throw; }
            catch (XmlException) { }
            catch (IOException) { }
            catch (InvalidDataException) { }
            catch (NotSupportedException) { }
        }

        static int Word(byte[] data, int index)
        {
            return (data[index] << 8) | data[index + 1];
        }

        // Inspect PNG IHDR or JPEG SOF before GDI+ can allocate a decoded raster.
        static bool Dimensions(byte[] b, out int width, out int height)
        {
            width = height = 0;
            if (b.Length < 24) return false;
            if (Word(b, 0) == 0x8950 && Word(b, 2) == 0x4e47 && Word(b, 4) == 0x0d0a &&
                Word(b, 6) == 0x1a0a && Word(b, 8) == 0 && Word(b, 10) == 13 &&
                Word(b, 12) == 0x4948 && Word(b, 14) == 0x4452 && Word(b, 16) == 0 && Word(b, 20) == 0)
            {
                width = Word(b, 18);
                height = Word(b, 22);
                return true;
            }
            if (Word(b, 0) != 0xffd8) return false;
            int p = 2;
            while (p + 10 <= b.Length && b[p++] == 0xff)
            {
                while (p < b.Length && b[p] == 0xff) p++;
                if (p + 8 > b.Length) return false;
                int marker = b[p++], size = Word(b, p);
                if (size < 2 || p + size > b.Length || marker == 0xda || marker == 0xd9) return false;
                if (marker >= 0xc0 && marker <= 0xc2 && size >= 8)
                {
                    height = Word(b, p + 3);
                    width = Word(b, p + 5);
                    return true;
                }
                p += size;
            }
            return false;
        }

        static Bitmap Thumbnail(ZipArchiveEntry entry, ref long bytes, ref long pixels, CancellationToken token)
        {
            if (entry == null || entry.Length < 24 || entry.Length > 8 * MiB || entry.Length > bytes) return null;
            bytes -= entry.Length;
            try
            {
                byte[] data = new byte[(int)entry.Length];
                using (var stream = entry.Open())
                {
                    for (int i = 0; i < data.Length; )
                    {
                        token.ThrowIfCancellationRequested();
                        int n = stream.Read(data, i, Math.Min(65536, data.Length - i));
                        if (n == 0) return null;
                        i += n;
                    }
                    if (stream.ReadByte() >= 0) return null;
                }
                int w, h;
                if (!Dimensions(data, out w, out h) || w < 1 || h < 1 || w > 8192 || h > 8192 ||
                    w * h > 12000000 || w * h > pixels) return null;
                pixels -= w * h;
                using (var stream = new MemoryStream(data, false))
                using (var original = Image.FromStream(stream, false, true))
                {
                    if (original.Width != w || original.Height != h) return null;
                    double scale = Math.Min(1.0, Math.Min(180.0 / w, 130.0 / h));
                    var small = new Bitmap(Math.Max(1, (int)Math.Round(w * scale)),
                                           Math.Max(1, (int)Math.Round(h * scale)));
                    try
                    {
                        using (var g = Graphics.FromImage(small))
                        {
                            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                            g.DrawImage(original, 0, 0, small.Width, small.Height);
                        }
                        return small;
                    }
                    catch { small.Dispose(); throw; }
                }
            }
            catch (ArgumentException) { }
            catch (InvalidDataException) { }
            catch (IOException) { }
            catch (NotSupportedException) { }
            catch (ExternalException) { }
            catch (OutOfMemoryException) { } // GDI+ also uses this error for unsupported image formats.
            return null;
        }
    }
}
