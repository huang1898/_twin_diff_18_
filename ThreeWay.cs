using System;
using System.Collections.Generic;
using System.Threading;

namespace TwinDiff
{
    public class MergePart
    {
        public string[] Merged, Ancestor, Left, Right;
        public bool Conflict;
    }

    public static class ThreeWay
    {
        // In both edit streams, LeftStart and LeftCount refer to the common ancestor.
        static int End(Hunk edit) { return edit.LeftStart + edit.LeftCount; }

        static bool Before(Hunk a, Hunk b)
        {
            // Insertions exactly at either end of a changed range are independent.
            // Two insertions at the same position must instead be compared together.
            return End(a) <= b.LeftStart && (a.LeftStart != b.LeftStart || b.LeftCount != 0);
        }

        static void Append(List<string> output, string[] text, int start, int end, CancellationToken token)
        {
            for (int i = start; i < end; i++)
            {
                if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
                output.Add(text[i]);
            }
        }

        static string[] Slice(string[] text, int start, int end)
        {
            var part = new string[end - start];
            Array.Copy(text, start, part, 0, part.Length);
            return part;
        }

        static string[] Variant(string[] text, Hunk first, Hunk last, int start, int end)
        {
            // Between edits the two inputs advance by the same number of lines.
            // Include untouched margins of the overlapping region in each choice.
            int from = first.RightStart - (first.LeftStart - start);
            int until = last.RightStart + last.RightCount + (end - End(last));
            return Slice(text, from, until);
        }

        static bool Same(string[] a, string[] b, CancellationToken token)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
            {
                if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
                if (a[i] != b[i]) return false;
            }
            return true;
        }

        static void Flush(List<MergePart> parts, List<string> output)
        {
            parts.Add(new MergePart { Merged = output.ToArray() });
            output.Clear();
        }

        public static List<MergePart> Build(string[] ancestor, string[] left, string[] right, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var parts = new List<MergePart>();
            var output = new List<string>();
            var a = Diff.Compare(ancestor, left, new DiffOptions(), token).Blocks;
            var b = Diff.Compare(ancestor, right, new DiffOptions(), token).Blocks;
            int i = 0, j = 0, cursor = 0;
            while (i < a.Count || j < b.Count)
            {
                token.ThrowIfCancellationRequested();
                Hunk x = i < a.Count ? a[i] : null, y = j < b.Count ? b[j] : null;
                bool takeLeft = y == null || (x != null && Before(x, y));
                if (takeLeft || x == null || Before(y, x))
                {
                    Hunk edit = takeLeft ? x : y;
                    Append(output, ancestor, cursor, edit.LeftStart, token);
                    Append(output, takeLeft ? left : right, edit.RightStart, edit.RightStart + edit.RightCount, token);
                    cursor = End(edit);
                    if (takeLeft) i++; else j++;
                    continue;
                }

                int start = Math.Min(x.LeftStart, y.LeftStart), end = Math.Max(End(x), End(y));
                Append(output, ancestor, cursor, start, token);
                i++; j++;
                // Grow a connected group when an edit bridges several opposite-side changes.
                while ((i < a.Count && a[i].LeftStart < end) || (j < b.Count && b[j].LeftStart < end))
                {
                    token.ThrowIfCancellationRequested();
                    if (i < a.Count && a[i].LeftStart < end) end = Math.Max(end, End(a[i++]));
                    if (j < b.Count && b[j].LeftStart < end) end = Math.Max(end, End(b[j++]));
                }
                string[] l = Variant(left, x, a[i - 1], start, end);
                string[] r = Variant(right, y, b[j - 1], start, end);
                if (Same(l, r, token)) output.AddRange(l);
                else
                {
                    if (output.Count != 0) Flush(parts, output);
                    parts.Add(new MergePart { Conflict = true, Ancestor = Slice(ancestor, start, end), Left = l, Right = r });
                }
                cursor = end;
            }
            Append(output, ancestor, cursor, ancestor.Length, token);
            token.ThrowIfCancellationRequested();
            if (output.Count != 0 || parts.Count == 0) Flush(parts, output);
            return parts;
        }
    }
}
