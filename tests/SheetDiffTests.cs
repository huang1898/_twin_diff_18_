using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace TwinDiff
{
    public static class SheetDiffTests
    {
        static int checks;
        static void Check(bool ok, string reason)
        {
            if (!ok) throw new Exception(reason);
            checks++;
        }

        static Sheet Make(params string[] values)
        {
            var sheet = new Sheet("Data");
            for (int i = 0; i < values.Length; i++)
                if (values[i] != null) sheet.Put(i + 1, 1, values[i]);
            return sheet;
        }

        static DiffResult Verify(Sheet a, Sheet b)
        {
            var result = SheetDiff.Compare(a, b, CancellationToken.None);
            Check(a.Rows.Keys.SequenceEqual(result.Rows.Where(r => r.Left != -1).Select(r => r.Left)), "Missing left rows");
            Check(b.Rows.Keys.SequenceEqual(result.Rows.Where(r => r.Right != -1).Select(r => r.Right)), "Missing right rows");
            int count = 0, left = 0, right = 0;
            for (int i = 0; i < result.Rows.Count; i++)
            {
                var r = result.Rows[i];
                Check(r.Left > 0 || r.Right > 0, "Empty row pair");
                bool equal = r.Left > 0 && r.Right > 0 && a.Rows[r.Left].SequenceEqual(b.Rows[r.Right]);
                Check((r.Block == -1) == equal, "Incorrect equality");
                if (!equal)
                {
                    var h = result.Blocks[r.Block];
                    if (i == 0 || result.Rows[i - 1].Block == -1)
                    {
                        Check(h.RowStart == i && h.LeftStart == left && h.RightStart == right, "Incorrect hunk start");
                        count++;
                    }
                    Check(r.Block == count - 1, "Non-contiguous hunk");
                    if (i + 1 == result.Rows.Count || result.Rows[i + 1].Block == -1)
                    {
                        Check(h.RowCount == i + 1 - h.RowStart, "Incorrect aligned count");
                        Check(h.LeftCount == left + (r.Left > 0 ? 1 : 0) - h.LeftStart, "Incorrect left count");
                        Check(h.RightCount == right + (r.Right > 0 ? 1 : 0) - h.RightStart, "Incorrect right count");
                    }
                }
                if (r.Left > 0) left++;
                if (r.Right > 0) right++;
            }
            Check(result.Blocks.Count == count, "Incorrect block count");
            return result;
        }

        static void Example(Sheet a, Sheet b, string expected)
        {
            var result = Verify(a, b);
            string pairs = String.Join(" ", result.Rows.Select(r =>
                (r.Left < 0 ? "-" : r.Left.ToString()) + (r.Block < 0 ? "=" : "!") +
                (r.Right < 0 ? "-" : r.Right.ToString())));
            Check(pairs == expected, "Expected " + expected + ", actual " + pairs);
        }

        static void RandomCases()
        {
            var random = new Random(4821);
            string[] values = { "1", "2", "3", "a", "b", "\u4e2d", "\n", "A1:1:B", "a|b" };
            Func<Sheet> make = delegate()
            {
                var sheet = Make();
                int rows = random.Next(25);
                for (int i = 0; i < rows; i++)
                {
                    int cells = random.Next(4);
                    for (int j = 0; j < cells; j++)
                        sheet.Put(i + 1, 3 * j + 1, values[random.Next(values.Length)]);
                }
                return sheet;
            };
            for (int n = 0; n < 500; n++) Verify(make(), make());
        }

        public static void Main()
        {
            Example(Make(), Make(), "");
            Example(Make("a"), Make(), "1!-");
            Example(Make(), Make(null, null, "b"), "-!3");
            Example(Make("a", "b", "c"), Make("a", "new", "b", "c"), "1=1 -!2 2=3 3=4");
            Example(Make("a", "b", "c", "d"), Make("a", "c", "d"), "1=1 2!- 3=2 4=3");
            Example(Make("a", null, "b", null, null, "z"), Make("a", "B", "z"), "1=1 3!2 6=3");
            Example(Make("a", "b", "b", "c"), Make("a", "b", "c"), "1=1 2=2 3!- 4=3");
            Example(Make("old", "anchor", "second"), Make("OLD", "anchor", "second "), "1!1 2=2 3!3");
            var a = Make("ID", "A01", "B02", "C03");
            var b = Make("ID", "New", "A01", "B02", "C03");
            a.Put(2, 4, "12"); b.Put(2, 4, "12"); b.Put(3, 4, "13");
            a.Put(3, 4, "14"); b.Put(4, 4, "15");
            Example(a, b, "1=1 -!2 2!3 3!4 4=5");
            Example(b, a, "1=1 2!- 3!2 4!3 5=4");
            a = Make("a:2:1:b", "A\tB", "same");
            b = Make("a", "A", "same");
            b.Put(1, 2, "b"); b.Put(2, 2, "B");
            a.Put(3, 4, "same data"); b.Put(3, 5, "same data");
            Example(a, b, "1!1 2!2 3!3");
            a = Make(); b = Make();
            a.Put(1048576, 16384, "last"); b.Put(99, 16384, "last");
            Example(a, b, "1048576=99");
            Check(SheetDiff.Compare(null, b, CancellationToken.None).Rows[0].Right == 99, "Missing worksheet");
            bool cancelled = false;
            try { SheetDiff.Compare(a, b, new CancellationToken(true)); }
            catch (OperationCanceledException) { cancelled = true; }
            Check(cancelled, "Cancellation");
            RandomCases();
            a = Make(); b = Make();
            b.Put(5001, 1, "inserted");
            for (int i = 1; i <= 10000; i++)
            {
                int j = i > 5000 ? i + 1 : i;
                a.Put(i, 1, "id-" + i); b.Put(j, 1, "id-" + i);
                a.Put(i, 2, "old"); b.Put(j, 2, "new");
            }
            var watch = Stopwatch.StartNew();
            var result = SheetDiff.Compare(a, b, CancellationToken.None);
            Check(result.Rows.Count == 10001 && result.Rows[5000].Left == -1 && result.Rows[5001].Left == 5001,
                "Inserted record misaligned changed rows");
            Console.WriteLine("SheetDiffTests: {0} checks passed. 10k shifted changed records: {1} ms", checks, watch.ElapsedMilliseconds);
        }
    }
}
