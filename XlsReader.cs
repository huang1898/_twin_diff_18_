using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace TwinDiff
{
    // BIFF8 workbook and worksheet substreams, as defined by MS-XLS.
    // Only stored cell values are read. No formula, macro or external link is executed.
    internal static class XlsReader
    {
        internal static List<Sheet> Read(Stream stream, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var compound = new Compound(stream);
            string name = compound.Contains("Workbook") ? "Workbook" : "Book";
            if (!compound.Contains(name)) throw new InvalidDataException("未找到 XLS 工作簿数据流。");
            return new Workbook(compound.Read(name), token).Parse();
        }

        static InvalidDataException Invalid()
        {
            return new InvalidDataException("XLS 记录不完整或格式无效，无法可靠读取工作簿。");
        }

        // A CONTINUE record carries a new compression flag only when it splits character data.
        // Rich text runs, phonetic data and the next string header resume without that byte.
        sealed class Reader
        {
            readonly byte[] data;
            readonly CancellationToken token;
            int pos, end;
            internal int NextOffset { get { return end; } }
            internal int Left { get { return end - pos; } }

            internal Reader(byte[] data, CancellationToken token)
            {
                this.data = data;
                this.token = token;
            }

            internal int Next()
            {
                token.ThrowIfCancellationRequested();
                if (end > data.Length - 4) throw Invalid();
                int id = BitConverter.ToUInt16(data, end);
                int length = BitConverter.ToUInt16(data, end + 2);
                pos = end + 4;
                if (length > data.Length - pos || length > 8224) throw Invalid();
                end = pos + length;
                if (id == 0x002F) throw new InvalidDataException("暂不支持加密或需要密码的 XLS 文件。");
                return id;
            }

            internal void Begin(int offset, int type)
            {
                if (offset < 0) throw Invalid();
                end = offset;
                if (Next() != 0x0809 || Word() != 0x0600)
                    throw new InvalidDataException("仅支持 Excel 97–2003 格式的 XLS 工作簿（BIFF8）。");
                if (Word() != type) throw Invalid();
            }

            internal int Byte()
            {
                if (Left < 1) throw Invalid();
                return data[pos++];
            }
            internal int Word()
            {
                if (Left < 2) throw Invalid();
                pos += 2;
                return BitConverter.ToUInt16(data, pos - 2);
            }
            internal int Integer()
            {
                if (Left < 4) throw Invalid();
                pos += 4;
                return BitConverter.ToInt32(data, pos - 4);
            }
            internal long Long()
            {
                if (Left < 8) throw Invalid();
                pos += 8;
                return BitConverter.ToInt64(data, pos - 8);
            }

            void Continue()
            {
                if (Next() != 0x003C || Left == 0) throw Invalid();
            }

            internal string Text(bool shortName = false)
            {
                if (Left == 0) Continue();
                int count = shortName ? Byte() : Word();
                if (count > 32767 || (shortName && (count == 0 || count > 31))) throw Invalid();
                int flags = Byte();
                bool wide = (flags & 1) != 0;
                int runs = (flags & 8) != 0 ? Word() : 0;
                int phonetic = (flags & 4) != 0 ? Integer() : 0;
                if (phonetic < 0 || phonetic > data.Length) throw Invalid();
                var chars = new char[count];
                for (int i = 0; i < count; i++)
                {
                    if (Left == 0)
                    {
                        Continue();
                        wide = (Byte() & 1) != 0;
                    }
                    chars[i] = (char)(wide ? Word() : Byte());
                }
                for (long skip = runs * 4L + phonetic; skip > 0;)
                {
                    if (Left == 0) Continue();
                    int block = (int)Math.Min(skip, Left);
                    pos += block;
                    skip -= block;
                }
                return new string(chars);
            }
        }

        sealed class Workbook
        {
            readonly Reader input;
            readonly Dictionary<int, Display> dateFormats = new Dictionary<int, Display>();
            readonly List<int> styles = new List<int>();
            readonly List<string> strings = new List<string>();
            readonly List<int> offsets = new List<int>();
            readonly List<Sheet> sheets = new List<Sheet>();
            bool date1904;
            int cellCount;

            internal Workbook(byte[] data, CancellationToken token)
            {
                input = new Reader(data, token);
            }

            internal List<Sheet> Parse()
            {
                input.Begin(0, 0x0005);
                int id;
                while ((id = input.Next()) != 0x000A)
                {
                    switch (id)
                    {
                        case 0x0085: // BoundSheet8
                            int offset = input.Integer();
                            input.Byte(); // Include hidden worksheets.
                            if (input.Byte() != 0) break; // Charts, macros and VBA modules.
                            if (sheets.Count >= 4096) throw new InvalidDataException("XLS 工作表过多。");
                            sheets.Add(new Sheet(input.Text(true)));
                            offsets.Add(offset);
                            break;
                        case 0x00FC: // SST
                            int total = input.Integer(), unique = input.Integer();
                            if (total < 0 || unique < 0 || strings.Count != 0) throw Invalid();
                            if (unique > 1000000) throw new InvalidDataException("XLS 共享字符串过多。");
                            for (int i = 0; i < unique; i++) strings.Add(input.Text());
                            break;
                        case 0x00E0: // XF
                            input.Word();
                            if (styles.Count > 65535) throw Invalid();
                            styles.Add(input.Word());
                            break;
                        case 0x041E: // FORMAT
                            int key = input.Word();
                            dateFormats[key] = ExcelFormat.ParseFormat(input.Text());
                            break;
                        case 0x0022: date1904 = input.Word() != 0; break;
                    }
                }
                if (sheets.Count == 0) throw new InvalidDataException("XLS 中没有可读取的工作表。");
                // Sheet order in the tabs can differ from stream order. Never parse overlapping streams.
                var order = new List<int>();
                for (int i = 0; i < sheets.Count; i++) order.Add(i);
                order.Sort((a, b) => offsets[a].CompareTo(offsets[b]));
                foreach (int i in order)
                {
                    if (offsets[i] < input.NextOffset) throw Invalid();
                    input.Begin(offsets[i], 0x0010);
                    ReadSheet(sheets[i]);
                }
                return sheets;
            }

            void ReadSheet(Sheet sheet)
            {
                int depth = 1, pendingRow = -1, pendingCol = -1;
                while (depth > 0)
                {
                    int id = input.Next();
                    if (id == 0x0809) { depth++; continue; }
                    if (id == 0x000A) { depth--; continue; }
                    if (depth != 1) continue; // Embedded chart substreams.
                    if (id == 0x0207 && pendingRow >= 0)
                    {
                        Put(sheet, pendingRow, pendingCol, input.Text());
                        pendingRow = -1;
                        continue;
                    }
                    if (id != 0x00BD && id != 0x0203 && id != 0x027E && id != 0x00FD &&
                        id != 0x0204 && id != 0x00D6 && id != 0x0205 && id != 0x0006) continue;
                    if (pendingRow >= 0) throw Invalid();
                    int row = input.Word(), col = input.Word();
                    if (id == 0x00BD) // MulRk
                    {
                        if (input.Left < 8 || (input.Left - 2) % 6 != 0) throw Invalid();
                        while (input.Left > 2)
                        {
                            int xf = input.Word();
                            Put(sheet, row, col++, Number(Rk(input.Integer()), xf));
                        }
                        if (input.Word() != col - 1) throw Invalid();
                        continue;
                    }
                    int style = input.Word();
                    string value;
                    switch (id)
                    {
                        case 0x0203: value = Number(BitConverter.Int64BitsToDouble(input.Long()), style); break;
                        case 0x027E: value = Number(Rk(input.Integer()), style); break;
                        case 0x00FD:
                            int index = input.Integer();
                            if (index < 0 || index >= strings.Count) throw Invalid();
                            value = strings[index];
                            break;
                        case 0x0204: case 0x00D6: value = input.Text(); break;
                        case 0x0205:
                            int code = input.Byte();
                            value = BoolOrError(code, input.Byte() != 0);
                            break;
                        default: // FormulaValue. Special result types use a 0xFFFF high word.
                            long bits = input.Long();
                            if ((ushort)(bits >> 48) != 0xFFFF)
                                value = Number(BitConverter.Int64BitsToDouble(bits), style);
                            else
                            {
                                int kind = (byte)bits;
                                if (kind == 0) { pendingRow = row; pendingCol = col; continue; }
                                if (kind == 3) continue;
                                if (kind != 1 && kind != 2) throw Invalid();
                                value = BoolOrError((byte)(bits >> 16), kind == 2);
                            }
                            break;
                    }
                    Put(sheet, row, col, value);
                }
                if (pendingRow >= 0) throw Invalid();
            }

            void Put(Sheet sheet, int row, int col, string text)
            {
                if (col > 255) throw Invalid();
                if (text.Length == 0) return;
                if (++cellCount > 1000000) throw new InvalidDataException("XLS 数据超过 100 万个单元格。");
                sheet.Put(row + 1, col + 1, text);
            }

            static double Rk(int bits)
            {
                double value = (bits & 2) != 0 ? bits >> 2 : BitConverter.Int64BitsToDouble((long)(bits & ~3) << 32);
                return (bits & 1) == 0 ? value : value / 100;
            }

            static string BoolOrError(int code, bool error)
            {
                if (!error) return code == 0 ? "FALSE" : "TRUE";
                switch (code)
                {
                    case 0: return "#NULL!";
                    case 7: return "#DIV/0!";
                    case 15: return "#VALUE!";
                    case 23: return "#REF!";
                    case 29: return "#NAME?";
                    case 36: return "#NUM!";
                    case 42: return "#N/A";
                    case 43: return "#GETTING_DATA";
                    default: return "#ERROR(" + code + ")";
                }
            }

            string Number(double value, int style)
            {
                if (Double.IsNaN(value) || Double.IsInfinity(value)) throw Invalid();
                int id = style < styles.Count ? styles[style] : 0;
                Display display;
                if (!dateFormats.TryGetValue(id, out display)) display = ExcelFormat.BuiltIn(id);
                return ExcelFormat.Number(value, display, date1904);
            }
        }
    }
}
