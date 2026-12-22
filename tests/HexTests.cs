using System;
using System.IO;
using System.Linq;
using System.Threading;

namespace TwinDiff
{
    class HexTests
    {
        static int checks;

        static void Check(bool ok, string reason)
        {
            if (!ok) throw new Exception(reason);
            checks++;
        }

        public static void Main()
        {
            var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "TwinDiff-Hex-" + Guid.NewGuid().ToString("N")));
            try
            {
                string x = Path.Combine(root.FullName, "a.bin");
                string y = Path.Combine(root.FullName, "b.bin");
                var none = CancellationToken.None;
                var left = FileStore.Load(x);
                var right = FileStore.Load(y);
                Check(Hex.Preview(left).Length == 0, "Missing preview");
                Check(Hex.FirstDifference(left, right, none) == -1, "Both absent");
                File.WriteAllBytes(x, new byte[0]);
                left = FileStore.Load(x);
                Check(Hex.Preview(left).Length == 0, "Empty preview");
                Check(Hex.FirstDifference(left, right, none) == 0, "Missing versus empty");
                Check(Hex.FirstDifference(right, left, none) == 0, "Empty versus missing");
                File.WriteAllBytes(y, new byte[0]);
                right = FileStore.Load(y);
                Check(Hex.FirstDifference(left, right, none) == -1, "Both empty");
                var sample = new byte[] { 0, 1, 32, 65, 126, 127, 255, 48, 49, 50, 51, 52, 53, 54, 55, 56, 57 };
                File.WriteAllBytes(x, sample);
                left = FileStore.Load(x);
                string[] original = left.Lines;
                var rows = Hex.Preview(left);
                Check(rows.Length == 2 && rows[0].StartsWith("0000  00 01 20 41 7E 7F FF "), "Offset and bytes");
                Check(rows[0].EndsWith(".. A~..012345678") && rows[1].EndsWith("  9"), "ASCII display");
                Check(rows[1].StartsWith("0010  39 ") && rows[0].Length == rows[1].Length + 15, "Partial row aligned");
                Check(left.Binary && left.Lines == original && left.Length == sample.Length, "Source unchanged");
                Check(Hex.FirstDifference(left, right, none) == 0, "Empty versus nonempty");

                var data = new byte[Hex.Limit * 2 + 17];
                new Random(22).NextBytes(data);
                File.WriteAllBytes(x, data);
                File.WriteAllBytes(y, data);
                left = FileStore.Load(x);
                right = FileStore.Load(y);
                rows = Hex.Preview(left);
                Check(rows.Length == 4096 && rows.Last().StartsWith("FFF0  "), "Bounded hex preview");
                Check(Hex.FirstDifference(left, right, none) == -1, "Identical data");
                foreach (int at in new[] { 0, 1, 15, 16, 65535, 65536, 65537, 131072, data.Length - 1 })
                {
                    data[at] ^= 255;
                    File.WriteAllBytes(y, data);
                    right = FileStore.Load(y);
                    Check(Hex.FirstDifference(left, right, none) == at, "Byte difference at " + at);
                    data[at] ^= 255;
                }
                Check(rows.SequenceEqual(Hex.Preview(right)), "Difference beyond preview");
                foreach (int at in new[] { 1, 65535, 65536, 65537, 131072 })
                {
                    File.WriteAllBytes(y, data.Take(at).ToArray());
                    right = FileStore.Load(y);
                    Check(Hex.FirstDifference(left, right, none) == at && Hex.FirstDifference(right, left, none) == at, "Truncated at " + at);
                }
                bool cancelled = false;
                try { Hex.FirstDifference(left, right, new CancellationToken(true)); }
                catch (OperationCanceledException) { cancelled = true; }
                Check(cancelled, "Cancellation");
                Console.WriteLine("Hex: {0} assertions passed.", checks);
            }
            finally { root.Delete(true); }
        }
    }
}
