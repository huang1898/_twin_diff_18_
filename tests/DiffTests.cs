using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

namespace TwinDiff
{
    public static class DiffTests
    {
        static int checks;
        static void Check(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
            checks++;
        }

        static string Key(string s, DiffOptions options)
        {
            if (options.IgnoreWhiteSpace) s = String.Concat(s.Where(ch => !Char.IsWhiteSpace(ch)));
            return options.IgnoreCase ? s.ToUpperInvariant() : s;
        }

        static IEnumerable<string> Keys(string[] lines, DiffOptions options)
        {
            return lines.Where(s => !options.IgnoreBlankLines || !String.IsNullOrWhiteSpace(s))
                        .Select(s => Key(s, options));
        }

        static int CommonLength(string[] a, string[] b)
        {
            int[,] dp = new int[a.Length + 1, b.Length + 1];
            for (int i = 1; i <= a.Length; i++)
                for (int j = 1; j <= b.Length; j++)
                    dp[i, j] = a[i - 1] == b[j - 1] ? 1 + dp[i - 1, j - 1]
                        : Math.Max(dp[i - 1, j], dp[i, j - 1]);
            return dp[a.Length, b.Length];
        }

        static DiffResult Verify(string[] a, string[] b, DiffOptions options)
        {
            DiffResult diff = Diff.Compare(a, b, options, CancellationToken.None);
            int ia = 0, ib = 0, blocks = 0, common = 0;
            for (int i = 0; i < diff.Rows.Count; i++)
            {
                DiffRow row = diff.Rows[i];
                Check(row.Left >= 0 || row.Right >= 0, "empty row");
                Check(row.Left == -1 || row.Left == ia, "left sequence");
                Check(row.Right == -1 || row.Right == ib, "right sequence");
                if (row.Block == -1)
                {
                    bool blankA = row.Left == -1 || String.IsNullOrWhiteSpace(a[ia]);
                    bool blankB = row.Right == -1 || String.IsNullOrWhiteSpace(b[ib]);
                    if (!options.IgnoreBlankLines || !blankA || !blankB)
                    {
                        Check(row.Left != -1 && row.Right != -1 && Key(a[ia], options) == Key(b[ib], options), "equality");
                        common++;
                    }
                }
                else
                {
                    Hunk block = diff.Blocks[row.Block];
                    if (i == 0 || diff.Rows[i - 1].Block == -1)
                    {
                        Check(block.RowStart == i && block.LeftStart == ia && block.RightStart == ib, "block start");
                        blocks++;
                    }
                    Check(row.Block == blocks - 1, "block order");
                    if (i + 1 == diff.Rows.Count || diff.Rows[i + 1].Block == -1)
                    {
                        Check(block.RowCount == i - block.RowStart + 1, "block rows");
                        Check(block.LeftCount == ia - block.LeftStart + (row.Left < 0 ? 0 : 1), "block left");
                        Check(block.RightCount == ib - block.RightStart + (row.Right < 0 ? 0 : 1), "block right");
                    }
                }
                if (row.Left != -1) ia++;
                if (row.Right != -1) ib++;
            }
            Check(ia == a.Length && ib == b.Length && blocks == diff.Blocks.Count, "incomplete traversal");
            if (a.Length + b.Length < 100)
                Check(CommonLength(Keys(a, options).ToArray(), Keys(b, options).ToArray()) == common, "not a shortest edit path");
            string[] toA = a, toB = b;
            for (int i = diff.Blocks.Count - 1; i >= 0; i--)
            {
                toA = Diff.Apply(b, toA, diff.Blocks[i], false);
                toB = Diff.Apply(a, toB, diff.Blocks[i], true);
            }
            Check(Keys(a, options).SequenceEqual(Keys(toB, options)), "merge right failed");
            Check(Keys(b, options).SequenceEqual(Keys(toA, options)), "merge left failed");
            return diff;
        }

        static void Inline(string a, string b)
        {
            int i = 0, j = 0;
            foreach (int[] span in Diff.Highlights(a, b))
            {
                Check(span[1] + span[3] > 0, "empty highlight");
                Check(a.Substring(i, span[0] - i) == b.Substring(j, span[2] - j), "unmatched highlight prefix");
                i = span[0] + span[1]; j = span[2] + span[3];
                Check(span[0] == a.Length || !Char.IsLowSurrogate(a[span[0]]), "left start inside surrogate pair");
                Check(span[2] == b.Length || !Char.IsLowSurrogate(b[span[2]]), "right start inside surrogate pair");
                Check(i == a.Length || !Char.IsLowSurrogate(a[i]), "left end inside surrogate pair");
                Check(j == b.Length || !Char.IsLowSurrogate(b[j]), "right end inside surrogate pair");
            }
            Check(a.Substring(i) == b.Substring(j), "unmatched highlight suffix");
        }

        public static void Main(string[] paths)
        {
            DiffOptions exact = new DiffOptions();
            Check(Verify(new string[0], new string[0], exact).Blocks.Count == 0, "empty files");
            Check(Verify(new[] { "id", "int value = 1;", "body" },
                new[] { "id", "// header", "int value = 2;", "body" }, exact).Rows[2].Left == 1, "similar line pairing");
            Check(Verify(new[] { "A B", " ", "C", "\t" }, new[] { "", "ab", "c" },
                new DiffOptions { IgnoreWhiteSpace = true, IgnoreBlankLines = true, IgnoreCase = true }).Blocks.Count == 0, "ignore");
            Check(Diff.Highlights("before 22 after", "before 33 after")[0].SequenceEqual(new[] { 7, 2, 7, 2 }), "inline highlight");
            Check(Diff.Highlights("x1 middle y2", "x7 middle y3").Count == 2, "multiple highlights");
            Inline("\U0001F30Dabc\U0001F98A", "\U0001F30Cabc\U0001F98B");
            Inline("a" + new string('c', 12000) + "x", "b" + new string('c', 12000) + "y");
            Random random = new Random(731);
            string[] pool = { "a", "b", "c", "", " ", "\t", "A", "A\t", "AB", "a b", "\u4e2d", "\U0001F600", "\U0001F603" };
            Func<string[]> lines = () => Enumerable.Range(0, random.Next(28)).Select(i => pool[random.Next(pool.Length)]).ToArray();
            for (int i = 0; i < 3000; i++)
            {
                string[] a = lines(), b = lines();
                Verify(a, b, new DiffOptions { IgnoreCase = (i & 1) != 0, IgnoreWhiteSpace = (i & 2) != 0, IgnoreBlankLines = (i & 4) != 0 });
                Inline(String.Concat(a), String.Concat(b));
            }
            bool cancelled = false;
            try { Diff.Compare(lines(), lines(), exact, new CancellationToken(true)); }
            catch (OperationCanceledException) { cancelled = true; }
            Check(cancelled, "cancellation");
            string[] many = Enumerable.Range(0, 100000).Select(i => "A" + i).ToArray();
            string[] other = Enumerable.Range(0, 100000).Select(i => "B" + i).ToArray();
            Stopwatch watch = Stopwatch.StartNew();
            DiffResult large = Diff.Compare(many, other, exact, CancellationToken.None);
            Check(large.Blocks.Count == 1 && large.Rows.Count == many.Length, "large files");
            Console.WriteLine("100k + 100k unrelated lines: {0} ms", watch.ElapsedMilliseconds);
            Array.Copy(many, 45000, other, 44000, 10000);
            Check(Verify(many, other, exact).Blocks.Count == 2, "large shifted anchor");
            if (paths.Length == 2)
            {
                string[] a = File.ReadAllLines(paths[0]), b = File.ReadAllLines(paths[1]);
                watch.Restart();
                DiffResult sample = Verify(a, b, exact);
                Console.WriteLine("Sample: {0}/{1} lines, {2} blocks, {3} ms including verification", a.Length, b.Length, sample.Blocks.Count, watch.ElapsedMilliseconds);
            }
            Console.WriteLine("DiffTests: {0} checks passed", checks);
        }
    }
}
