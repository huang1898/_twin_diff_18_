using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace TwinDiff
{
    // MS-CFB sections 2.2–2.6. Resolve root streams only. The caller owns the input.
    internal sealed class Compound
    {
        const int Free = -1, End = -2, FatSector = -3, DifatSector = -4;
        const int MiniSize = 64, Cutoff = 4096, MaxStream = 128 * 1024 * 1024;
        const int MaxDirectory = 16 * 1024 * 1024;
        readonly Stream input;
        readonly int size;
        readonly int[] fat, owners;
        readonly int[] miniFat, miniOwners, miniStream;
        readonly Dictionary<string, Entry> streams = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);

        sealed class Entry
        {
            internal int Id, First;
            internal long Length;
        }

        static InvalidDataException Invalid(string field)
        {
            return new InvalidDataException("Office 复合文档格式无效或文件已损坏（" + field + "）。");
        }

        static int Number(byte[] bytes, int offset)
        {
            return BitConverter.ToInt32(bytes, offset);
        }

        internal Compound(Stream input)
        {
            if (input == null || !input.CanRead || !input.CanSeek)
                throw new ArgumentException("读取复合文档需要可定位的输入流。", "input");
            this.input = input;
            byte[] header = new byte[512];
            ReadAt(0, header, 0, header.Length);
            if (BitConverter.ToUInt64(header, 0) != 0xE11AB1A1E011CFD0UL)
                throw Invalid("文件签名");
            int version = BitConverter.ToUInt16(header, 26);
            if ((version != 3 && version != 4) || BitConverter.ToUInt16(header, 28) != 0xfffe ||
                BitConverter.ToUInt16(header, 30) != (version == 3 ? 9 : 12) ||
                BitConverter.ToUInt16(header, 32) != 6 || Number(header, 56) != Cutoff)
                throw Invalid("文件头");
            size = version == 3 ? 512 : 4096;
            long length = input.Length;
            if (length > (version == 3 ? 2L : 4L) * 1024 * 1024 * 1024)
                throw new InvalidDataException("Office 复合文档过大，超出支持范围。");
            if (length < size * 3 || length % size != 0) throw Invalid("扇区大小");
            int sectors = (int)(length / size) - 1;
            int directories = Number(header, 40);
            int miniCount = Number(header, 64);
            if ((version == 3 ? directories != 0 : directories <= 0) || directories > MaxDirectory / size ||
                miniCount < 0 || miniCount > sectors || (long)miniCount * size > MaxStream / MiniSize * 4)
                throw Invalid("目录或短扇区数量");
            fat = new int[sectors];
            owners = new int[sectors];
            ReadFat(header);

            int[] directory = Chain(Number(header, 48), version == 3 ? -1 : directories,
                                    MaxDirectory / size, -5, false);
            var bytes = new byte[directory.Length * size];
            for (int i = 0; i < directory.Length; i++) ReadAt(Offset(directory[i]), bytes, i * size, size);
            Entry root = ReadDirectory(bytes);
            if (Contains("EncryptedPackage") || Contains("EncryptionInfo"))
                throw new InvalidDataException("暂不支持加密或受密码保护的 Office 文档。");

            if (root.Length > MaxStream || root.Length % MiniSize != 0) throw Invalid("短数据流大小");
            int[] miniBlocks = Chain(Number(header, 60), miniCount, miniCount, -6, false);
            miniOwners = new int[(int)root.Length / MiniSize];
            miniFat = new int[miniOwners.Length];
            if ((long)miniBlocks.Length * size / 4 < miniFat.Length) throw Invalid("短扇区分配表长度");
            byte[] buffer = new byte[size];
            for (int i = 0; i < miniBlocks.Length; i++)
            {
                ReadAt(Offset(miniBlocks[i]), buffer, 0, size);
                int start = i * (size / 4);
                for (int k = 0; k < size / 4 && start + k < miniFat.Length; k++)
                    miniFat[start + k] = Number(buffer, k * 4);
            }
            int count = ((int)root.Length + size - 1) / size;
            miniStream = Chain(root.First, count, count, -7, false);
        }

        long Offset(int sector)
        {
            if (sector < 0 || sector >= fat.Length) throw Invalid("扇区编号");
            return ((long)sector + 1) * size;
        }

        void ReadAt(long position, byte[] bytes, int offset, int count)
        {
            input.Position = position;
            while (count > 0)
            {
                int n = input.Read(bytes, offset, count);
                if (n == 0) throw Invalid("文件意外结束");
                offset += n;
                count -= n;
            }
        }

        void ReadFat(byte[] header)
        {
            int count = Number(header, 44), first = Number(header, 68), extra = Number(header, 72);
            int perSector = size / 4;
            if (count < 1 || count > fat.Length || (long)count * perSector < fat.Length ||
                count > 1 + (fat.Length - 1) / perSector + 128 ||
                extra != (Math.Max(0, count - 109) + perSector - 2) / (perSector - 1))
                throw Invalid("扇区分配表数量");
            var ids = new List<int>(count);
            for (int i = 0; i < Math.Min(count, 109); i++) ids.Add(Number(header, 76 + 4 * i));
            byte[] block = new byte[size];
            for (int i = 0; i < extra; i++)
            {
                long offset = Offset(first);
                if (owners[first] != 0) throw Invalid("扩展分配表循环");
                owners[first] = DifatSector;
                ReadAt(offset, block, 0, size);
                for (int p = 0; p < size - 4 && ids.Count < count; p += 4) ids.Add(Number(block, p));
                first = Number(block, size - 4);
            }
            if (first != End && !(extra == 0 && first == Free)) throw Invalid("扩展分配表尾");
            int index = 0;
            foreach (int id in ids)
            {
                long offset = Offset(id);
                if (owners[id] != 0) throw Invalid("重复的分配表扇区");
                owners[id] = FatSector;
                ReadAt(offset, block, 0, size);
                for (int p = 0; p < size && index < fat.Length; p += 4) fat[index++] = Number(block, p);
            }
            for (int i = 0; i < fat.Length; i++)
                if (owners[i] != 0 && owners[i] != fat[i]) throw Invalid("分配表扇区标记");
        }

        // Register each sector once. A second Read of the same stream is allowed,
        // but a chain cannot point back into itself or overlap a different stream.
        int[] Chain(int id, int expected, int limit, int owner, bool mini)
        {
            if (expected == 0) return new int[0];
            var table = mini ? miniFat : fat;
            var used = mini ? miniOwners : owners;
            var ids = new List<int>();
            while (id != End)
            {
                if (id < 0 || id >= table.Length || ids.Count >= limit ||
                    (used[id] != 0 && used[id] != owner)) throw Invalid("扇区链");
                // The transient marker rejects cycles before allocating the result.
                used[id] = Int32.MinValue;
                ids.Add(id);
                id = table[id];
            }
            if (ids.Count == 0 || (expected >= 0 && ids.Count != expected)) throw Invalid("扇区链长度");
            foreach (int sector in ids) used[sector] = owner;
            return ids.ToArray();
        }

        Entry ReadEntry(byte[] directory, int id)
        {
            int pos = id * 128;
            // Older v3 writers sometimes left the high size word uninitialized.
            long length = size == 512 ? BitConverter.ToUInt32(directory, pos + 120)
                                      : BitConverter.ToInt64(directory, pos + 120);
            if (length < 0 || length > (long)fat.Length * size) throw Invalid("数据流长度");
            return new Entry { Id = id, First = Number(directory, pos + 116), Length = length };
        }

        Entry ReadDirectory(byte[] directory)
        {
            if (directory[66] != 5) throw Invalid("根目录");
            var seen = new bool[directory.Length / 128];
            var pending = new Stack<int>();
            pending.Push(Number(directory, 76));
            while (pending.Count != 0)
            {
                int id = pending.Pop();
                if (id == Free) continue;
                if (id <= 0 || id >= seen.Length || seen[id]) throw Invalid("目录项链接");
                seen[id] = true;
                int pos = id * 128;
                pending.Push(Number(directory, pos + 68));
                pending.Push(Number(directory, pos + 72));
                // Never follow a storage's child pointer: embedded Office documents
                // can have their own WordDocument or Workbook stream.
                if (directory[pos + 66] == 1) continue;
                if (directory[pos + 66] != 2) throw Invalid("目录项类型");
                int len = BitConverter.ToUInt16(directory, pos + 64);
                if (len < 4 || len > 64 || len % 2 != 0 || BitConverter.ToUInt16(directory, pos + len - 2) != 0)
                    throw Invalid("数据流名称");
                string name = Encoding.Unicode.GetString(directory, pos, len - 2);
                if (name.IndexOf('\0') >= 0 || streams.ContainsKey(name)) throw Invalid("重复或无效的数据流名称");
                streams.Add(name, ReadEntry(directory, id));
            }
            return ReadEntry(directory, 0);
        }

        internal bool Contains(string name) { return streams.ContainsKey(name); }

        internal byte[] Read(string name)
        {
            Entry entry;
            if (!streams.TryGetValue(name, out entry)) throw Invalid("找不到数据流 " + name);
            if (entry.Length > MaxStream) throw new InvalidDataException("Office 数据流超过 128 MiB，无法载入。");
            int length = (int)entry.Length;
            bool mini = length < Cutoff;
            int block = mini ? MiniSize : size;
            int count = (length + block - 1) / block;
            int[] ids = Chain(entry.First, count, count, entry.Id, mini);
            var output = new byte[length];
            int offset = 0;
            foreach (int id in ids)
            {
                long position = mini ? Offset(miniStream[id * MiniSize / size]) + id * MiniSize % size : Offset(id);
                int bytes = Math.Min(block, length - offset);
                ReadAt(position, output, offset, bytes);
                offset += bytes;
            }
            return output;
        }
    }
}
