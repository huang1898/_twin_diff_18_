using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace TwinDiff
{
    public static class LineChangesTests
    {
        static int checks;

        static void Check(bool ok, string message)
        {
            if (!ok) throw new Exception(message);
            checks++;
        }

        static void Expect(LineChanges changes, string lines, string gaps)
        {
            string actualLines = String.Concat(changes.Lines.Select(b => b ? "1" : "0"));
            string actualGaps = String.Concat(changes.Gaps.Select(b => b ? "1" : "0"));
            Check(lines == actualLines, "Line marks " + actualLines + ", expected " + lines);
            Check(gaps == actualGaps, "Deletion marks " + actualGaps + ", expected " + gaps);
        }

        static LineChanges Between(string[] before, string[] now, bool wasFinal = false, bool isFinal = false)
        {
            return LineChanges.Between(before, wasFinal, now, isFinal, CancellationToken.None);
        }

        static void RandomCases()
        {
            string[] pool = { "a", "b", "c", "A", " a", " ", "", "\t", "\u4E2D" };
            var random = new Random(573);
            Func<string[]> lines = () => Enumerable.Range(0, random.Next(24)).Select(i => pool[random.Next(pool.Length)]).ToArray();
            for (int i = 0; i < 1000; i++)
            {
                var before = lines(); var after = lines();
                var changes = Between(before, after);
                var exact = Diff.Compare(before, after, new DiffOptions(), CancellationToken.None);
                bool[] changed = new bool[after.Length], removed = new bool[after.Length + 1];
                foreach (var row in exact.Rows)
                    if (row.Block >= 0 && row.Right >= 0) changed[row.Right] = true;
                foreach (var block in exact.Blocks)
                    if (block.RightCount == 0) removed[block.RightStart] = true;
                Check(changes.Lines.SequenceEqual(changed), "Line map disagrees with exact comparison");
                Check(changes.Gaps.SequenceEqual(removed), "Gap map disagrees with exact comparison");

                var saved = LineChanges.Empty(before.Length);
                for (int n = 0; n < saved.Lines.Length; n++) saved.Lines[n] = random.Next(2) == 0;
                for (int n = 0; n < saved.Gaps.Length; n++) saved.Gaps[n] = random.Next(2) == 0;
                var savedLines = (bool[])saved.Lines.Clone(); var savedGaps = (bool[])saved.Gaps.Clone();
                LineChanges cumulative;
                var pending = LineChanges.Between(before, false, after, false, CancellationToken.None, saved, out cumulative);
                Check(saved.Lines.SequenceEqual(savedLines) && saved.Gaps.SequenceEqual(savedGaps), "Saved map mutated");
                Check(pending.Lines.SequenceEqual(changed) && pending.Gaps.SequenceEqual(removed), "Pending map changed");
                int previous = 0;
                foreach (var row in exact.Rows)
                {
                    if (row.Block >= 0) continue;
                    if (saved.Lines[row.Left]) changed[row.Right] = true;
                    while (previous <= row.Left) if (saved.Gaps[previous++]) removed[row.Right] = true;
                }
                while (previous <= before.Length) if (saved.Gaps[previous++]) removed[after.Length] = true;
                Check(cumulative.Lines.SequenceEqual(changed), "Shifted saved lines");
                Check(cumulative.Gaps.SequenceEqual(removed), "Shifted saved gaps");
            }
        }

        static void SaveHistory()
        {
            var a = new[] { "a", "b", "c" };
            var b = new[] { "a", "B", "c" };
            var c = new[] { "insert", "a", "B", "C" };
            LineChanges first, second, reverted, afterSave, withDeletion, shifted, undone;
            var pending = LineChanges.Between(a, false, b, false, CancellationToken.None, null, out first);
            Expect(pending, "010", "0000"); Expect(first, "010", "0000");
            pending.Lines[1] = false;
            Expect(first, "010", "0000");
            Expect(LineChanges.Between(b, false, c, false, CancellationToken.None, first, out second), "1001", "00000");
            Expect(second, "1011", "00000");
            Expect(LineChanges.Between(b, false, a, false, CancellationToken.None, first, out reverted), "010", "0000");
            Expect(reverted, "010", "0000");
            Expect(LineChanges.Between(a, false, a, false, CancellationToken.None, reverted, out afterSave), "000", "0000");
            Expect(afterSave, "010", "0000");
            var ac = new[] { "a", "c" };
            Expect(LineChanges.Between(a, false, ac, false, CancellationToken.None, afterSave, out withDeletion), "00", "010");
            Expect(withDeletion, "00", "010");
            var acd = new[] { "insert", "a", "c", "d" };
            Expect(LineChanges.Between(ac, false, acd, false, CancellationToken.None, withDeletion, out shifted), "1001", "00000");
            Expect(shifted, "1001", "00100");
            Expect(LineChanges.Between(ac, false, a, false, CancellationToken.None, withDeletion, out undone), "010", "0000");
            Expect(undone, "010", "0010");
            LineChanges final;
            Expect(LineChanges.Between(a, false, a, true, CancellationToken.None, reverted, out final), "001", "0000");
            Expect(final, "011", "0000");
            Expect(reverted, "010", "0000");
        }

        public static void Main()
        {
            string[] none = new string[0];
            var abc = new[] { "a", "b", "c" };
            Expect(LineChanges.Empty(3), "000", "0000");
            Expect(Between(none, none), "", "0");
            Expect(Between(abc, abc), "000", "0000");
            Expect(Between(abc, (string[])abc.Clone()), "000", "0000");
            Expect(Between(abc, abc, false, true), "001", "0000");
            Expect(Between(abc, abc, true, false), "001", "0000");
            Expect(Between(none, none, true, false), "", "1");
            Expect(Between(none, abc), "111", "0000");
            Expect(Between(abc, none), "", "1");
            Expect(Between(abc, new[] { "b", "c" }), "00", "100");
            Expect(Between(abc, new[] { "a", "c" }), "00", "010");
            Expect(Between(abc, new[] { "a", "b" }), "00", "001");
            Expect(Between(abc, new[] { "a", "new" }), "01", "000");
            Expect(Between(abc, new[] { "a", "b", "c", "d" }), "0001", "00000");
            Expect(Between(abc, new[] { "A", "b ", "", "c" }), "1110", "00000");
            Expect(Between(new[] { "a", "b", "c", "d", "e", "f" },
                           new[] { "a", "insert", "b", "c", "e" }), "01000", "000011");
            var saved = new[] { "a", "B", "c" };
            var current = new[] { "new", "a", "B", "C" };
            Expect(Between(saved, current), "1001", "00000");
            Expect(Between(abc, current), "1011", "00000");
            Expect(Between(current, saved), "001", "1000");
            Expect(Between(saved, abc), "010", "0000");
            Expect(Between(abc, abc), "000", "0000");
            bool cancelled = false;
            try { LineChanges.Between(abc, false, abc, false, new CancellationToken(true)); }
            catch (OperationCanceledException) { cancelled = true; }
            Check(cancelled, "Pre-cancelled comparison ran");
            SaveHistory();
            RandomCases();
            var original = Enumerable.Range(0, 300000).Select(i => "line " + i).ToArray();
            var changed = (string[])original.Clone();
            changed[125000] = "new text";
            var watch = Stopwatch.StartNew();
            var marks = Between(original, changed);
            watch.Stop();
            Check(marks.Lines[125000] && marks.Lines.Count(b => b) == 1 && !marks.Gaps.Any(b => b), "Large edit");
            Console.WriteLine("LineChangesTests: {0} checks passed. Single edit in 300k lines: {1} ms", checks, watch.ElapsedMilliseconds);
        }
    }
}
