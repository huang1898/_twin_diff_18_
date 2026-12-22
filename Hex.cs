using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace TwinDiff
{
    public static class Hex
    {
        public const int Limit = 65536;
        const int Width = 16;

        public static string[] Preview(Document doc)
        {
            if (!doc.Exists) return new string[0];
            var bytes = new byte[Limit];
            int count;
            using (var file = File.OpenRead(doc.Path))
                count = ReadBlock(file, bytes, CancellationToken.None);

            var rows = new string[(count + Width - 1) / Width];
            var line = new StringBuilder(72);
            for (int row = 0; row < rows.Length; row++)
            {
                int start = row * Width, end = Math.Min(start + Width, count);
                line.Clear();
                line.Append(start.ToString("X4", CultureInfo.InvariantCulture)).Append("  ");
                for (int i = start; i < end; i++)
                    line.Append(bytes[i].ToString("X2", CultureInfo.InvariantCulture)).Append(' ');
                line.Append(' ', (start + Width - end) * 3 + 1);
                for (int i = start; i < end; i++)
                    line.Append(bytes[i] >= 32 && bytes[i] <= 126 ? (char)bytes[i] : '.');
                rows[row] = line.ToString();
            }
            return rows;
        }

        public static long FirstDifference(Document left, Document right, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (!left.Exists || !right.Exists) return left.Exists == right.Exists ? -1 : 0;
            using (var a = File.OpenRead(left.Path))
            using (var b = File.OpenRead(right.Path))
            {
                var x = new byte[Limit];
                var y = new byte[Limit];
                long offset = 0;
                while (true)
                {
                    int nx = ReadBlock(a, x, token), ny = ReadBlock(b, y, token);
                    token.ThrowIfCancellationRequested();
                    int common = Math.Min(nx, ny);
                    for (int i = 0; i < common; i++)
                        if (x[i] != y[i]) return offset + i;
                    if (nx != ny) return offset + common;
                    if (nx < Limit) return -1;
                    offset += nx;
                }
            }
        }

        static int ReadBlock(Stream input, byte[] buffer, CancellationToken token)
        {
            int count = 0;
            while (count < buffer.Length)
            {
                token.ThrowIfCancellationRequested();
                int n = input.Read(buffer, count, buffer.Length - count);
                if (n == 0) break;
                count += n;
            }
            return count;
        }
    }
}
