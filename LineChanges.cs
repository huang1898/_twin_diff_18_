using System;
using System.Threading;

namespace TwinDiff
{
    internal sealed class LineChanges
    {
        internal readonly bool[] Lines;
        // Gaps[i] is just before current line i. Gaps[Lines.Length] is at EOF.
        internal readonly bool[] Gaps;

        LineChanges(int count)
        {
            Lines = new bool[count];
            Gaps = new bool[count + 1];
        }

        internal static LineChanges Empty(int count)
        {
            return new LineChanges(count);
        }

        static string[] Section(string[] text, int start, int end)
        {
            if (start == 0 && end == text.Length) return text;
            var middle = new string[end - start];
            Array.Copy(text, start, middle, 0, middle.Length);
            return middle;
        }

        void Mark(int start, int count, CancellationToken token)
        {
            if (count == 0) Gaps[start] = true;
            for (int i = start; i < start + count; i++)
            {
                if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
                Lines[i] = true;
            }
        }

        internal static LineChanges Between(string[] baseline, bool baseFinal, string[] now, bool nowFinal,
                                            CancellationToken token)
        {
            return Compute(baseline, baseFinal, now, nowFinal, token, null, null);
        }

        internal static LineChanges Between(string[] baseline, bool baseFinal, string[] now, bool nowFinal,
                                            CancellationToken token, LineChanges previouslySaved, out LineChanges cumulative)
        {
            token.ThrowIfCancellationRequested();
            if (previouslySaved != null && previouslySaved.Lines.Length != baseline.Length)
                throw new ArgumentException("Saved line map must match the baseline.", "previouslySaved");
            cumulative = Empty(now.Length);
            return Compute(baseline, baseFinal, now, nowFinal, token, previouslySaved, cumulative);
        }

        // Report exact edits in increasing order, using coordinates in the full arrays.
        static void VisitEdits(string[] baseline, string[] now, CancellationToken token,
                               Action<int, int, int, int> edit)
        {
            if (baseline == now) return;
            // Most interactive edits affect just a few lines. Avoid building a complete
            // alignment for the unchanged margins on each keystroke or hunk merge.
            int start = 0, oldEnd = baseline.Length, end = now.Length;
            while (start < oldEnd && start < end && baseline[start] == now[start])
            {
                if ((start & 4095) == 0) token.ThrowIfCancellationRequested();
                start++;
            }
            while (oldEnd > start && end > start && baseline[oldEnd - 1] == now[end - 1])
            {
                if ((end & 4095) == 0) token.ThrowIfCancellationRequested();
                oldEnd--; end--;
            }
            if (oldEnd == start && end == start) return;
            if (oldEnd == start || end == start || (oldEnd == start + 1 && end == start + 1))
            {
                edit(start, oldEnd - start, start, end - start);
                return;
            }

            var diff = Diff.Compare(Section(baseline, start, oldEnd), Section(now, start, end),
                                    new DiffOptions(), token);
            foreach (var block in diff.Blocks)
            {
                token.ThrowIfCancellationRequested();
                edit(start + block.LeftStart, block.LeftCount, start + block.RightStart, block.RightCount);
            }
        }

        static LineChanges Compute(string[] baseline, bool baseFinal, string[] now, bool nowFinal,
                                   CancellationToken token, LineChanges saved, LineChanges cumulative)
        {
            token.ThrowIfCancellationRequested();
            var changes = Empty(now.Length);
            int oldPos = 0, newPos = 0;
            VisitEdits(baseline, now, token, delegate(int oldStart, int removed, int start, int added)
            {
                changes.Mark(start, added, token);
                if (cumulative == null) return;
                cumulative.Mark(start, added, token);
                if (saved == null) return;
                saved.Carry(cumulative, oldPos, newPos, oldStart - oldPos);
                oldPos = oldStart + removed;
                newPos = start + added;
                // A saved gap is attached to the next surviving line. For deleted
                // anchors, move it to the far boundary of this edit instead.
                for (int i = oldStart; i < oldPos; i++)
                {
                    if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
                    if (saved.Gaps[i]) { cumulative.Gaps[newPos] = true; break; }
                }
            });
            if (saved != null)
            {
                saved.Carry(cumulative, oldPos, newPos, baseline.Length - oldPos);
                if (saved.Gaps[baseline.Length]) cumulative.Gaps[now.Length] = true;
            }
            if (baseFinal != nowFinal)
            {
                int count = Math.Min(1, now.Length);
                changes.Mark(now.Length - count, count, token);
                if (cumulative != null) cumulative.Mark(now.Length - count, count, token);
            }
            token.ThrowIfCancellationRequested();
            return changes;
        }

        void Carry(LineChanges destination, int oldPos, int newPos, int count)
        {
            if (count == 0) return;
            Array.Copy(Lines, oldPos, destination.Lines, newPos, count);
            // Preserve a deletion marker already placed at the start of this run.
            if (Gaps[oldPos]) destination.Gaps[newPos] = true;
            if (count > 1) Array.Copy(Gaps, oldPos + 1, destination.Gaps, newPos + 1, count - 1);
        }
    }
}
