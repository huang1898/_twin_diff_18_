using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;

namespace TwinDiff
{
    internal static class SheetDiff
    {
        // Only occupied worksheet rows take up space. Original row numbers never
        // enter the comparison key, so an insertion does not change later rows.
        sealed class Index
        {
            internal readonly int[] Numbers;
            internal readonly string[] Keys;
            internal readonly SortedDictionary<int, string>[] Cells;

            internal Index(Sheet sheet, CancellationToken token)
            {
                int count = sheet == null ? 0 : sheet.Rows.Count;
                Numbers = new int[count];
                Keys = new string[count];
                Cells = new SortedDictionary<int, string>[count];
                if (count == 0) return;
                int i = 0;
                var key = new StringBuilder();
                foreach (var row in sheet.Rows)
                {
                    token.ThrowIfCancellationRequested();
                    Numbers[i] = row.Key;
                    Cells[i] = row.Value;
                    key.Clear();
                    // Length framing keeps embedded separators, line breaks and sparse
                    // column coordinates unambiguous. Data is compared case-sensitively.
                    foreach (var cell in row.Value)
                    {
                        string value = cell.Value ?? "";
                        key.Append(cell.Key).Append(':').Append(value.Length).Append(':').Append(value);
                    }
                    Keys[i++] = key.ToString();
                }
            }

            internal Dictionary<string, int> Unique(int start, int count, int column, CancellationToken token)
            {
                var positions = new Dictionary<string, int>(StringComparer.Ordinal);
                for (int i = 0; i < count; i++)
                {
                    if ((i & 1023) == 0) token.ThrowIfCancellationRequested();
                    string value;
                    if (Cells[start + i].TryGetValue(column, out value) && !String.IsNullOrEmpty(value))
                        positions[value] = positions.ContainsKey(value) ? -1 : i;
                }
                return positions;
            }
        }

        // A changed amount and a newly inserted record can fall in the same hunk.
        // Find a distinguishing field, such as a part number, to align that hunk.
        // Partial matches affect alignment only, never the row's equality status.
        static DiffResult AlignRecords(Index a, Index b, Hunk h, CancellationToken token)
        {
            if (h.LeftCount == 0 || h.RightCount == 0 || h.LeftCount == h.RightCount) return null;
            int best = 0, tried = 0;
            string[] left = null, right = null;
            foreach (int column in a.Cells[h.LeftStart].Keys)
            {
                if (++tried > 6) break;
                var x = a.Unique(h.LeftStart, h.LeftCount, column, token);
                var y = b.Unique(h.RightStart, h.RightCount, column, token);
                int score = 0;
                foreach (var pair in x)
                {
                    int pos;
                    if (pair.Value >= 0 && y.TryGetValue(pair.Key, out pos) && pos >= 0) score++;
                }
                if (score <= best) continue;
                best = score;
                left = new string[h.LeftCount];
                right = new string[h.RightCount];
                foreach (var pair in x)
                {
                    int pos;
                    if (pair.Value >= 0 && y.TryGetValue(pair.Key, out pos) && pos >= 0)
                        left[pair.Value] = right[pos] = "+" + pair.Key;
                }
                if (score == Math.Min(h.LeftCount, h.RightCount)) break;
            }
            if (best == 0) return null;
            // Non-unique or missing identifiers must never act as equal anchors.
            for (int i = 0; i < left.Length; i++) if (left[i] == null) left[i] = "<";
            for (int i = 0; i < right.Length; i++) if (right[i] == null) right[i] = ">";
            return Diff.Compare(left, right, new DiffOptions(), token);
        }

        internal static DiffResult Compare(Sheet left, Sheet right, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var a = new Index(left, token);
            var b = new Index(right, token);
            var original = Diff.Compare(a.Keys, b.Keys, new DiffOptions(), token);
            var result = new DiffResult();
            int i = 0, j = 0;
            Action<bool, bool> add = delegate(bool takeA, bool takeB)
            {
                int at = result.Rows.Count, block = -1;
                if ((at & 1023) == 0) token.ThrowIfCancellationRequested();
                if (!takeA || !takeB || a.Keys[i] != b.Keys[j])
                {
                    if (at == 0 || result.Rows[at - 1].Block < 0)
                        result.Blocks.Add(new Hunk { LeftStart = i, RightStart = j, RowStart = at });
                    block = result.Blocks.Count - 1;
                    var h = result.Blocks[block];
                    h.RowCount++;
                    if (takeA) h.LeftCount++;
                    if (takeB) h.RightCount++;
                }
                result.Rows.Add(new DiffRow { Left = takeA ? a.Numbers[i++] : -1,
                                              Right = takeB ? b.Numbers[j++] : -1, Block = block });
            };
            for (int k = 0; k < original.Rows.Count; )
            {
                var row = original.Rows[k];
                if (row.Block < 0) { add(true, true); k++; continue; }
                var block = original.Blocks[row.Block];
                var aligned = AlignRecords(a, b, block, token);
                if (aligned == null)
                {
                    for (int n = 0; n < block.RowCount; n++)
                    {
                        row = original.Rows[k + n];
                        add(row.Left >= 0, row.Right >= 0);
                    }
                }
                else foreach (var r in aligned.Rows) add(r.Left >= 0, r.Right >= 0);
                k += block.RowCount;
            }
            return result;
        }
    }
}
