using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;

namespace TwinDiff
{
    public class DiffOptions
    {
        public bool IgnoreCase, IgnoreWhiteSpace, IgnoreBlankLines;
    }

    public class Hunk
    {
        public int LeftStart, LeftCount, RightStart, RightCount, RowStart, RowCount;
    }

    public class DiffRow
    {
        public int Left, Right, Block;
    }

    public class DiffResult
    {
        public List<DiffRow> Rows = new List<DiffRow>();
        public List<Hunk> Blocks = new List<Hunk>();
    }

    public static class Diff
    {
        private struct Pair
        {
            public readonly int A, B;
            public Pair(int a, int b) { A = a; B = b; }
        }

        public static DiffResult Compare(string[] left, string[] right, DiffOptions options, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            return new Comparison(left, right, options ?? new DiffOptions(), token).Run();
        }

        // The positions belong to the original input arrays. Apply multiple blocks bottom-up.
        public static string[] Apply(string[] source, string[] target, Hunk block, bool toRight)
        {
            int from = toRight ? block.LeftStart : block.RightStart;
            int count = toRight ? block.LeftCount : block.RightCount;
            int into = toRight ? block.RightStart : block.LeftStart;
            int remove = toRight ? block.RightCount : block.LeftCount;
            if (from < 0 || count < 0 || from > source.Length - count ||
                into < 0 || remove < 0 || into > target.Length - remove)
                throw new ArgumentOutOfRangeException("block");
            string[] merged = new string[target.Length - remove + count];
            Array.Copy(target, merged, into);
            Array.Copy(source, from, merged, into, count);
            Array.Copy(target, into + remove, merged, into + count, target.Length - into - remove);
            return merged;
        }

        // Myers shortest edit path. Store only reachable diagonals, and cap trace memory
        // independently of file size. Large edit distances use unique line anchors below.
        private static bool Myers(int a, int endA, int b, int endB, Func<int, int, bool> equal,
                                  int limit, List<Pair> matches, CancellationToken token)
        {
            int n = endA - a, m = endB - b;
            if (Math.Abs(n - m) > limit) return false;
            int[][] trace = new int[Math.Min(limit, n + m) + 1][];
            for (int d = 0; d < trace.Length; d++)
            {
                token.ThrowIfCancellationRequested();
                int[] prev = d == 0 ? null : trace[d - 1];
                int[] row = trace[d] = new int[d + 1];
                for (int i = 0; i <= d; i++)
                {
                    int x = d == 0 ? 0 : (i == 0 || (i < d && prev[i - 1] < prev[i]))
                        ? prev[i] : prev[i - 1] + 1;
                    int y = x - (2 * i - d);
                    while (x < n && y < m && equal(a + x, b + y))
                    {
                        if ((x & 4095) == 0) token.ThrowIfCancellationRequested();
                        x++; y++;
                    }
                    row[i] = x;
                    if (x != n || y != m) continue;
                    int first = matches.Count;
                    for (int step = d; step > 0; step--)
                    {
                        prev = trace[step - 1];
                        if (i > 0 && (i == step || prev[i - 1] >= prev[i])) i--;
                        int px = prev[i], py = px - (2 * i - step + 1);
                        while (x > px && y > py) matches.Add(new Pair(a + --x, b + --y));
                        x = px; y = py;
                    }
                    while (x > 0 && y > 0) matches.Add(new Pair(a + --x, b + --y));
                    matches.Reverse(first, matches.Count - first);
                    return true;
                }
            }
            return false;
        }

        private sealed class Comparison
        {
            private readonly string[] originalA, originalB, left, right;
            private readonly bool skipBlank;
            private readonly CancellationToken token;
            private readonly StringComparer comparer;
            private readonly DiffResult result = new DiffResult();
            private readonly List<Pair> matches = new List<Pair>();
            private int lineA, lineB;

            public Comparison(string[] a, string[] b, DiffOptions options, CancellationToken cancellation)
            {
                originalA = a; originalB = b;
                token = cancellation;
                skipBlank = options.IgnoreBlankLines;
                comparer = options.IgnoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
                left = Keys(a, options);
                right = Keys(b, options);
            }

            private string[] Keys(string[] lines, DiffOptions options)
            {
                if (!skipBlank && !options.IgnoreWhiteSpace) return lines;
                List<string> keys = new List<string>(lines.Length);
                for (int i = 0; i < lines.Length; i++)
                {
                    if ((i & 1023) == 0) token.ThrowIfCancellationRequested();
                    string line = lines[i];
                    if (skipBlank && String.IsNullOrWhiteSpace(line)) continue;
                    if (options.IgnoreWhiteSpace)
                    {
                        StringBuilder key = new StringBuilder(line.Length);
                        foreach (char ch in line) if (!Char.IsWhiteSpace(ch)) key.Append(ch);
                        line = key.ToString();
                    }
                    keys.Add(line);
                }
                return keys.ToArray();
            }

            private bool Equal(int a, int b) { return comparer.Equals(left[a], right[b]); }

            public DiffResult Run()
            {
                FindMatches(0, left.Length, 0, right.Length, 0);
                int a = 0, b = 0;
                foreach (Pair match in matches)
                {
                    if (a != match.A || b != match.B) Align(a, match.A, b, match.B);
                    Emit(true, true, false);
                    a = match.A + 1; b = match.B + 1;
                }
                Align(a, left.Length, b, right.Length);
                EmitBlanks();
                return result;
            }

            private void FindMatches(int a, int endA, int b, int endB, int depth)
            {
                token.ThrowIfCancellationRequested();
                while (a < endA && b < endB && Equal(a, b))
                {
                    if ((a & 4095) == 0) token.ThrowIfCancellationRequested();
                    matches.Add(new Pair(a++, b++));
                }
                int suffix = 0;
                while (a < endA && b < endB && Equal(endA - 1, endB - 1))
                {
                    if ((suffix & 4095) == 0) token.ThrowIfCancellationRequested();
                    endA--; endB--; suffix++;
                }
                if (a < endA && b < endB && depth < 12 &&
                    !Myers(a, endA, b, endB, Equal, 512, matches, token))
                {
                    List<Pair> anchors = UniqueAnchors(a, endA, b, endB);
                    foreach (Pair anchor in anchors)
                    {
                        FindMatches(a, anchor.A, b, anchor.B, depth + 1);
                        matches.Add(anchor);
                        a = anchor.A + 1; b = anchor.B + 1;
                    }
                    if (anchors.Count > 0) FindMatches(a, endA, b, endB, depth + 1);
                }
                for (int i = 0; i < suffix; i++) matches.Add(new Pair(endA + i, endB + i));
            }

            // Patience diff: pick the longest ordered sequence of lines unique to both sides.
            private List<Pair> UniqueAnchors(int a, int endA, int b, int endB)
            {
                Dictionary<string, int> positions = new Dictionary<string, int>(comparer);
                for (int i = a; i < endA; i++)
                {
                    if ((i & 1023) == 0) token.ThrowIfCancellationRequested();
                    positions[left[i]] = positions.ContainsKey(left[i]) ? -1 : i;
                }
                int[] partner = new int[endA - a];
                for (int j = b; j < endB; j++)
                {
                    if ((j & 1023) == 0) token.ThrowIfCancellationRequested();
                    int i;
                    if (positions.TryGetValue(right[j], out i) && i >= 0)
                        partner[i - a] = partner[i - a] == 0 ? j + 1 : -1;
                }
                int[] prev = new int[partner.Length], tails = new int[partner.Length];
                int count = 0;
                for (int i = 0; i < partner.Length; i++)
                {
                    if ((i & 1023) == 0) token.ThrowIfCancellationRequested();
                    if (partner[i] <= 0) continue;
                    int lo = 0, hi = count;
                    while (lo < hi)
                    {
                        int mid = lo + (hi - lo) / 2;
                        if (partner[tails[mid]] < partner[i]) lo = mid + 1;
                        else hi = mid;
                    }
                    prev[i] = lo == 0 ? -1 : tails[lo - 1];
                    tails[lo] = i;
                    if (lo == count) count++;
                }
                List<Pair> anchors = new List<Pair>(count);
                for (int i = count == 0 ? -1 : tails[count - 1]; i >= 0; i = prev[i])
                    anchors.Add(new Pair(a + i, partner[i] - 1));
                anchors.Reverse();
                return anchors;
            }

            // Prefer pairing related changed lines, even when a nearby line was inserted.
            private static HashSet<int>[] Bigrams(string[] text, int start, int count)
            {
                HashSet<int>[] result = new HashSet<int>[count];
                for (int i = 0; i < count; i++)
                {
                    string line = text[start + i].Trim();
                    HashSet<int> grams = result[i] = new HashSet<int>();
                    for (int j = 1; j < line.Length && j <= 160; j++)
                        grams.Add((line[j - 1] << 16) | line[j]);
                }
                return result;
            }

            private void Align(int a, int endA, int b, int endB)
            {
                int n = endA - a, m = endB - b;
                int[,] score = null;
                if (n > 0 && m > 0 && n + m > 2 && n <= 512 && m <= 512 && n * m <= 32768)
                {
                    HashSet<int>[] x = Bigrams(left, a, n), y = Bigrams(right, b, m);
                    score = new int[n + 1, m + 1];
                    for (int i = n - 1; i >= 0; i--)
                    {
                        token.ThrowIfCancellationRequested();
                        for (int j = m - 1; j >= 0; j--)
                        {
                            int shared = 0;
                            foreach (int gram in x[i]) if (y[j].Contains(gram)) shared++;
                            int weight = 100 + 600 * shared / Math.Max(1, x[i].Count + y[j].Count);
                            score[i, j] = Math.Max(weight + score[i + 1, j + 1],
                                                  Math.Max(score[i + 1, j], score[i, j + 1]));
                        }
                    }
                }
                for (int i = 0, j = 0; i < n || j < m; )
                {
                    bool takeA = i < n, takeB = j < m;
                    if (takeA && takeB && score != null)
                    {
                        if (score[i, j] == score[i + 1, j]) takeB = false;
                        else if (score[i, j] == score[i, j + 1]) takeA = false;
                    }
                    Emit(takeA, takeB, !takeA || !takeB || !Equal(a + i, b + j));
                    if (takeA) i++;
                    if (takeB) j++;
                }
            }

            private void Emit(bool takeA, bool takeB, bool changed)
            {
                EmitBlanks();
                AddRow(takeA, takeB, changed);
            }

            private void EmitBlanks()
            {
                while (skipBlank)
                {
                    bool a = lineA < originalA.Length && String.IsNullOrWhiteSpace(originalA[lineA]);
                    bool b = lineB < originalB.Length && String.IsNullOrWhiteSpace(originalB[lineB]);
                    if (!a && !b) break;
                    AddRow(a, b, false);
                }
            }

            private void AddRow(bool takeA, bool takeB, bool changed)
            {
                int row = result.Rows.Count, block = -1;
                if ((row & 1023) == 0) token.ThrowIfCancellationRequested();
                if (changed)
                {
                    if (row == 0 || result.Rows[row - 1].Block == -1)
                        result.Blocks.Add(new Hunk { LeftStart = lineA, RightStart = lineB, RowStart = row });
                    block = result.Blocks.Count - 1;
                    Hunk h = result.Blocks[block];
                    h.RowCount++;
                    if (takeA) h.LeftCount++;
                    if (takeB) h.RightCount++;
                }
                result.Rows.Add(new DiffRow { Left = takeA ? lineA++ : -1, Right = takeB ? lineB++ : -1, Block = block });
            }
        }

        // Each span is [left start, left length, right start, right length] in UTF-16.
        public static List<int[]> Highlights(string left, string right)
        {
            List<int[]> spans = new List<int[]>();
            if (left == right) return spans;
            int a = 0, b = 0, endA = left.Length, endB = right.Length;
            Func<int, int, bool> same = delegate(int i, int j)
            {
                char c = left[i];
                if (c != right[j]) return false;
                if (Char.IsHighSurrogate(c))
                    return i + 1 < left.Length && j + 1 < right.Length && left[i + 1] == right[j + 1];
                if (Char.IsLowSurrogate(c))
                    return i > 0 && j > 0 && left[i - 1] == right[j - 1];
                return true;
            };
            while (a < endA && b < endB && same(a, b)) { a++; b++; }
            while (a < endA && b < endB && same(endA - 1, endB - 1)) { endA--; endB--; }
            List<Pair> inner = new List<Pair>();
            if (a < endA && b < endB && endA - a + endB - b <= 8192)
                Myers(a, endA, b, endB, same, 128, inner, CancellationToken.None);
            foreach (Pair match in inner)
            {
                if (match.A != a || match.B != b)
                    spans.Add(new int[] { a, match.A - a, b, match.B - b });
                a = match.A + 1; b = match.B + 1;
            }
            if (a < endA || b < endB) spans.Add(new int[] { a, endA - a, b, endB - b });
            return spans;
        }
    }
}
