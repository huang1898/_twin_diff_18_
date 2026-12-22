using System;
using System.IO;
using System.Text;
using System.Threading;

namespace TwinDiff
{
    internal static class XlsTests
    {
        static int checks;
        static void Check(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
            checks++;
        }

        // Construct a v3 compound file in memory, including a regular 4096-byte Workbook stream.
        static void DirectoryEntry(BinaryWriter writer, string name, byte kind, int child, int first, int size)
        {
            long start = writer.BaseStream.Position;
            byte[] label = Encoding.Unicode.GetBytes(name + "\0");
            writer.Write(label);
            writer.BaseStream.Position = start + 64;
            writer.Write((ushort)label.Length); writer.Write(kind); writer.Write((byte)1);
            writer.Write(-1); writer.Write(-1); writer.Write(child);
            writer.BaseStream.Position = start + 116;
            writer.Write(first); writer.Write((long)size);
        }

        internal static MemoryStream Container(byte[] data)
        {
            if (data.Length > 4096) throw new Exception("Fixture overflow");
            var file = new MemoryStream(new byte[11 * 512]);
            var w = new BinaryWriter(file);
            w.Write(0xE11AB1A1E011CFD0UL);
            file.Position = 24;
            w.Write((ushort)62); w.Write((ushort)3); w.Write((ushort)0xFFFE);
            w.Write((ushort)9); w.Write((ushort)6);
            file.Position = 44;
            w.Write(1); w.Write(1); w.Write(0); w.Write(4096); w.Write(-2); w.Write(0); w.Write(-2); w.Write(0);
            w.Write(0);
            for (int i = 1; i < 109; i++) w.Write(-1);
            w.Write(-3); w.Write(-2);
            for (int sector = 2; sector < 128; sector++) w.Write(sector < 9 ? sector + 1 : sector == 9 ? -2 : -1);
            DirectoryEntry(w, "Root Entry", 5, 1, -2, 0);
            DirectoryEntry(w, "Workbook", 2, -1, 2, 4096);
            file.Position = 1536;
            w.Write(data);
            file.Position = 0;
            return file;
        }

        static void Record(BinaryWriter target, int id, params object[] values)
        {
            long start = target.BaseStream.Position;
            target.Write((ushort)id);
            target.Write((ushort)0);
            foreach (var obj in values)
            {
                if (obj is byte[]) target.Write((byte[])obj);
                else if (obj is int) target.Write((ushort)(int)obj);
                else if (obj is byte) target.Write((byte)obj);
                else if (obj is uint) target.Write((uint)obj);
                else if (obj is double) target.Write((double)obj);
                else if (obj is ulong) target.Write((ulong)obj);
                else throw new Exception("Bad fixture field");
            }
            long end = target.BaseStream.Position;
            target.BaseStream.Position = start + 2;
            target.Write((ushort)(end - start - 4));
            target.BaseStream.Position = end;
        }

        internal static byte[] Workbook(string variant)
        {
            var data = new MemoryStream();
            var w = new BinaryWriter(data);
            Record(w, 0x0809, variant == "old" ? 0x0500 : 0x0600, 5, new byte[12]);
            if (variant == "encrypted") Record(w, 0x002F, 1);
            Record(w, 0x0022, variant == "1904" ? 1 : 0);
            Record(w, 0x00E0, 0, 0, new byte[16]);
            Record(w, 0x00E0, 0, 14, new byte[16]);
            Record(w, 0x00E0, 0, 164, new byte[16]);
            Record(w, 0x00E0, 0, 20, new byte[16]);
            Record(w, 0x041E, 164, 10, (byte)0, Encoding.ASCII.GetBytes("yyyy-mm-dd"));
            long sheet2 = data.Position + 4;
            Record(w, 0x0085, 0U, 0, (byte)3, (byte)0, Encoding.ASCII.GetBytes("Two"));
            long sheet1 = data.Position + 4;
            Record(w, 0x0085, 0U, 1, (byte)2, (byte)1, Encoding.Unicode.GetBytes("清单"));
            // Compressed -> UTF-16 -> compressed, followed by rich runs, extension bytes
            // and a continuation that begins directly with the next string's header.
            Record(w, 0x00FC, 2U, 2U, 4, (byte)12, 1, 2U, (byte)'A');
            if (variant != "broken") Record(w, 0x003C, (byte)1, Encoding.Unicode.GetBytes("中文"));
            Record(w, 0x003C, (byte)0, (byte)'B', new byte[2]);
            Record(w, 0x003C, new byte[4]);
            Record(w, 0x003C, 2, (byte)0, new byte[] { 0xE9, 0x61 });
            Record(w, 0x000A);
            int first = (int)data.Position;
            Record(w, 0x0809, 0x0600, 0x10, new byte[12]);
            Record(w, 0x00FD, 0, 0, 0, variant == "index" ? 9U : 0U);
            Record(w, 0x00FD, 0, 1, 0, 1U);
            Record(w, 0x0203, 1, 0, 0, 1234.56);
            Record(w, 0x027E, 1, 1, 0, unchecked((uint)((-137 << 2) | 3)));
            Record(w, 0x00BD, 2, 0, 0, 42U * 4 + 2, 0, 0x3FF80000U, 1);
            Record(w, 0x0205, 3, 0, 0, (byte)1, (byte)0);
            Record(w, 0x0205, 3, 1, 0, (byte)42, (byte)1);
            Record(w, 0x0203, 4, 0, 1, 61.0);
            Record(w, 0x0203, 4, 1, 2, 61.5);
            Record(w, 0x0203, 4, 2, 1, 0.0);
            Record(w, 0x0203, 4, 3, 3, 0.5);
            Record(w, 0x0006, 5, 0, 0, 2.25, new byte[8]);
            Record(w, 0x0006, 5, 1, 0, 0xFFFF000000000001UL, new byte[8]);
            Record(w, 0x0006, 5, 2, 0, 0xFFFF000000070002UL, new byte[8]);
            Record(w, 0x0006, 5, 3, 0, 0xFFFF000000000003UL, new byte[8]);
            Record(w, 0x0006, 5, 4, 0, 0xFFFF000000000000UL, new byte[8]);
            Record(w, 0x0207, 2, (byte)1, Encoding.Unicode.GetBytes("结"));
            Record(w, 0x003C, (byte)1, Encoding.Unicode.GetBytes("果"));
            Record(w, 0x0809, 0x0600, 0x20, new byte[12]);
            Record(w, 0x0203, 6, 0, 0, 99.0);
            Record(w, 0x000A);
            Record(w, 0x000A);
            int second = (int)data.Position;
            Record(w, 0x0809, 0x0600, 0x10, new byte[12]);
            Record(w, 0x0204, 65535, 255, 0, 2, (byte)1, Encoding.Unicode.GetBytes("底部"));
            Record(w, 0x000A);
            data.Position = sheet1; w.Write(variant == "offset" ? Int32.MaxValue : first);
            data.Position = sheet2; w.Write(variant == "overlap" ? first : second);
            return data.ToArray();
        }

        public static void Main()
        {
            using (var file = Container(Workbook("")))
            {
                var sheets = XlsReader.Read(file, CancellationToken.None);
                Check(file.CanRead && sheets.Count == 2 && sheets[0].Name == "Two" && sheets[1].Name == "清单", "tab order");
                Check(sheets[0].Rows[65536][256] == "底部", "sparse, last cell");
                var rows = sheets[1].Rows;
                Check(rows.Count == 6, "skip chart");
                Check(rows[1][1] == "A中文B" && rows[1][2] == "éa", "continued SST");
                Check(rows[2][1] == "1234.56" && rows[2][2] == "-1.37", "numbers and RK");
                Check(rows[3][1] == "42" && rows[3][2] == "1.5", "MulRK");
                Check(rows[4][1] == "TRUE" && rows[4][2] == "#N/A", "BoolErr");
                Check(rows[5][1] == "1900-03-01" && rows[5][2] == "1900-03-01 12:00:00", "dates");
                Check(rows[5][4] == "12:00:00", "time");
                Check(rows[6][1] == "2.25" && rows[6][2] == "FALSE" && rows[6][3] == "#DIV/0!", "formula values");
                Check(!rows[6].ContainsKey(4) && rows[6][5] == "结果", "formula strings");
            }
            using (var file = Container(Workbook("1904")))
            {
                var day = XlsReader.Read(file, CancellationToken.None)[1].Rows[5];
                Check(day[1] == "1904-03-02" && day[3] == "1904-01-01", "1904 calendar");
            }
            foreach (string variant in new[] { "old", "encrypted", "broken", "index", "offset", "overlap" })
            {
                bool rejected = false;
                using (var file = Container(Workbook(variant)))
                    try { XlsReader.Read(file, CancellationToken.None); }
                    catch (InvalidDataException) { rejected = true; }
                Check(rejected, variant);
            }
            bool cancelled = false;
            using (var file = Container(Workbook("")))
                try { XlsReader.Read(file, new CancellationToken(true)); }
                catch (OperationCanceledException) { cancelled = true; }
            Check(cancelled, "cancellation");
            Console.WriteLine("XlsTests passed: " + checks);
        }
    }
}
