using System;
using System.IO;
using System.Linq;
using System.Text;

namespace TwinDiff
{
    internal static class CompoundTests
    {
        const int End = -2;
        static int checks;

        static void Check(bool ok, string message)
        {
            if (!ok) throw new Exception(message);
            checks++;
        }

        static void Refuse(Action read, string part)
        {
            try { read(); }
            catch (InvalidDataException ex) { Check(ex.Message.Contains(part), "Expected " + part + " in " + ex.Message); return; }
            throw new Exception("Expected rejection: " + part);
        }

        static void Put(byte[] bytes, int pos, int value)
        {
            Buffer.BlockCopy(BitConverter.GetBytes(value), 0, bytes, pos, 4);
        }

        static byte[] Header(int size, int sectors, int fats)
        {
            var b = new byte[(sectors + 1) * size];
            Buffer.BlockCopy(BitConverter.GetBytes(0xE11AB1A1E011CFD0UL), 0, b, 0, 8);
            b[24] = 0x3e;
            b[26] = (byte)(size == 512 ? 3 : 4);
            b[28] = 0xfe; b[29] = 0xff;
            b[30] = (byte)(size == 512 ? 9 : 12); b[32] = 6;
            Put(b, 40, size == 512 ? 0 : 1);
            Put(b, 44, fats);
            Put(b, 48, 1);
            Put(b, 56, 4096);
            Put(b, 60, End);
            Put(b, 68, End);
            for (int i = 0; i < 109; i++) Put(b, 76 + i * 4, i < fats ? i : -1);
            return b;
        }

        static void Entry(byte[] b, int pos, string name, int type, int first, int length,
                          int left = -1, int right = -1, int child = -1)
        {
            byte[] text = Encoding.Unicode.GetBytes(name + "\0");
            Buffer.BlockCopy(text, 0, b, pos, text.Length);
            b[pos + 64] = (byte)text.Length;
            b[pos + 66] = (byte)type;
            b[pos + 67] = 1;
            Put(b, pos + 68, left);
            Put(b, pos + 72, right);
            Put(b, pos + 76, child);
            Put(b, pos + 116, first);
            Put(b, pos + 120, length);
        }

        // A fragmented mini stream, fragmented main stream, and nested object
        // with a conflicting name. The latter is not a root-level document.
        static byte[] Fixture(int size)
        {
            int regular = 4096 / size + 1, miniStart = size / 64 + 1;
            var b = Header(size, 6 + regular, 1);
            Put(b, 60, 2);
            Put(b, 64, 1);
            for (int i = 0; i < size; i += 4) { Put(b, size + i, -1); Put(b, size * 3 + i, -1); }
            Put(b, size, -3);
            Put(b, size + 4, size == 512 ? 5 : End);
            Put(b, size + 8, End);
            Put(b, size + 12, End);
            Put(b, size + 16, 3);
            Put(b, size + 20, size == 512 ? End : -1);
            int directory = 2 * size;
            Entry(b, directory, "Root Entry", 5, 4, size * 2, child: 1);
            Entry(b, directory + 128, "Workbook", 2, 5 + regular, 4103, 3, 2);
            Entry(b, directory + 256, "WordDocument", 2, miniStart, 67, 5);
            Entry(b, directory + 384, "ObjectPool", 1, 0, 0, child: 4);
            int more = size == 512 ? 6 * size : directory + 512;
            Entry(b, more, "Workbook", 2, End, 0);
            Entry(b, more + 128, "Empty", 2, End, 0);
            Put(b, size * 3 + miniStart * 4, 1);
            Put(b, size * 3 + 4, End);
            for (int i = 0; i < 67; i++) b[(i < 64 ? 4 : 5) * size + 64 + i % 64] = (byte)(3 + i);
            for (int i = 0; i < regular; i++)
            {
                int sector = 5 + regular - i;
                Put(b, size + 4 * sector, i == regular - 1 ? End : sector - 1);
                for (int j = 0; j < size; j++) b[(sector + 1) * size + j] = (byte)((i * size + j) % 251);
            }
            return b;
        }

        static byte[] Large()
        {
            // 110 FAT sectors force the 110th FAT pointer into an extra DIFAT sector.
            const int last = 109 * 128, difat = 110, dir = 111;
            byte[] b = Header(512, last + 1, 110);
            Put(b, 48, dir);
            Put(b, 68, difat);
            Put(b, 72, 1);
            for (int i = 512; i < (difat + 2) * 512; i += 4) Put(b, i, -1);
            Put(b, (difat + 1) * 512, 109);
            Put(b, (difat + 2) * 512 - 4, End);
            for (int i = 0; i < 110; i++) Put(b, 512 + i * 4, -3);
            Put(b, 512 + difat * 4, -4);
            Put(b, 512 + dir * 4, End);
            Entry(b, (dir + 1) * 512, "Root Entry", 5, End, 0, child: 1);
            Entry(b, (dir + 1) * 512 + 128, "Book", 2, last - 7, 4096);
            for (int i = last - 7; i <= last; i++) Put(b, 512 + i * 4, i == last ? End : i + 1);
            b[b.Length - 1] = 42;
            return b;
        }

        static Compound Open(byte[] b) { return new Compound(new MemoryStream(b, false)); }

        public static void Main()
        {
            foreach (int size in new[] { 512, 4096 })
            {
                byte[] b = Fixture(size);
                using (var source = new MemoryStream(b, false))
                {
                    source.Position = 17;
                    var doc = new Compound(source);
                    Check(doc.Contains("workbook") && !doc.Contains("objectpool"), "Root streams only");
                    Check(doc.Read("Workbook").SequenceEqual(Enumerable.Range(0, 4103).Select(i => (byte)(i % 251))), "Regular stream");
                    Check(doc.Read("WordDocument").SequenceEqual(Enumerable.Range(3, 67).Select(i => (byte)i)), "Mini stream");
                    Check(doc.Read("workbook").Length == 4103 && doc.Read("worddocument").Length == 67, "Repeated read");
                    Check(doc.Read("Empty").Length == 0 && source.CanRead, "Empty and caller ownership");
                    Refuse(() => doc.Read("Missing"), "找不到");
                }
                int row = size * 2 + 128;
                Put(b, row + 124, 3);
                if (size == 512) Check(Open(b).Read("Workbook").Length == 4103, "Ignore uninitialized v3 high word");
                else Refuse(() => Open(b), "长度");
                b = Fixture(size); Put(b, row + 72, 1);
                Refuse(() => Open(b), "目录项链接");
                b = Fixture(size); Put(b, row + 116, 3000000);
                Refuse(() => Open(b).Read("Workbook"), "扇区链");
                b = Fixture(size); Put(b, size + 4 * (5 + 4096 / size + 1), 5 + 4096 / size + 1);
                Refuse(() => Open(b).Read("Workbook"), "扇区链");
                b = Fixture(size); Put(b, 3 * size + 4 * (size / 64 + 1), size / 64 + 1);
                Refuse(() => Open(b).Read("WordDocument"), "扇区链");
                b = Fixture(size); Put(b, size + 4, 1);
                Refuse(() => Open(b), "扇区链");
                b = Fixture(size); Put(b, 44, Int32.MaxValue);
                Refuse(() => Open(b), "分配表数量");
                b = Fixture(size); Entry(b, row, "EncryptedPackage", 2, End, 0);
                Refuse(() => Open(b), "加密");
                b = Fixture(size); b[row + 64] = 99;
                Refuse(() => Open(b), "名称");
                b = Fixture(size); b[0] = 0;
                Refuse(() => Open(b), "签名");
            }
            var large = Large();
            Check(Open(large).Read("Book").Last() == 42, "Extra DIFAT, boundary stream");
            Put(large, 112 * 512 - 4, 110);
            Refuse(() => Open(large), "扩展分配表尾");
            Refuse(() => Open(new byte[511]), "意外结束");
            Console.WriteLine("CompoundTests: {0} assertions passed.", checks);
        }
    }
}
