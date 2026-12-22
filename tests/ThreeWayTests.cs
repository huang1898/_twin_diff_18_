using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace TwinDiff
{
    public static class ThreeWayTests
    {
        static int checks;

        static void Check(bool ok, string why)
        {
            if (!ok) throw new Exception(why);
            checks++;
        }

        static string[] Lines(string words)
        {
            return words == "" ? new string[0] : words.Split(' ');
        }

        static List<MergePart> Merge(string[] ancestor, string[] left, string[] right)
        {
            var parts = ThreeWay.Build(ancestor, left, right, CancellationToken.None);
            Check(parts.Count > 0, "No result");
            foreach (var p in parts)
            {
                if (!p.Conflict)
                    Check(p.Merged != null && p.Left == null && p.Right == null && p.Ancestor == null, "Invalid resolved part");
                else
                {
                    Check(p.Merged == null && p.Left != null && p.Right != null && p.Ancestor != null, "Incomplete conflict");
                    Check(!p.Left.SequenceEqual(p.Right), "Identical changes conflicted");
                }
            }
            return parts;
        }

        static string[] Resolved(List<MergePart> parts)
        {
            Check(parts.All(p => !p.Conflict), "Unexpected conflict");
            return parts.SelectMany(p => p.Merged).ToArray();
        }

        static void Auto(string ancestor, string left, string right, string expected)
        {
            var a = Lines(ancestor); var l = Lines(left); var r = Lines(right);
            Check(Resolved(Merge(a, l, r)).SequenceEqual(Lines(expected)), "Unexpected merge: " + expected);
            Check(Resolved(Merge(a, r, l)).SequenceEqual(Lines(expected)), "Unexpected reversed merge");
        }

        static void Conflict(string ancestor, string left, string right, string prefix,
                             string before, string first, string second, string suffix)
        {
            var parts = Merge(Lines(ancestor), Lines(left), Lines(right));
            var conflict = parts.Single(p => p.Conflict);
            Check(conflict.Ancestor.SequenceEqual(Lines(before)), "Incorrect ancestor");
            Check(conflict.Left.SequenceEqual(Lines(first)), "Incorrect left");
            Check(conflict.Right.SequenceEqual(Lines(second)), "Incorrect right");
            Check(parts.TakeWhile(p => !p.Conflict).SelectMany(p => p.Merged).SequenceEqual(Lines(prefix)), "Incorrect prefix");
            Check(parts.SkipWhile(p => !p.Conflict).Skip(1).SelectMany(p => p.Merged).SequenceEqual(Lines(suffix)), "Incorrect suffix");
        }

        static void RandomCases()
        {
            var random = new Random(37951);
            string[] alphabet = { "", "\t", " ", "a", "A", "b", "c", "d", "{" , "}", "\u6d4b\u8bd5" };
            Func<string[]> lines = () => Enumerable.Range(0, random.Next(25)).Select(i => alphabet[random.Next(alphabet.Length)]).ToArray();
            for (int n = 0; n < 1000; n++)
            {
                string[] a = lines(), l = lines(), r = lines();
                Check(Resolved(Merge(a, a, r)).SequenceEqual(r), "Unchanged left");
                Check(Resolved(Merge(a, l, a)).SequenceEqual(l), "Unchanged right");
                Check(Resolved(Merge(a, l, l)).SequenceEqual(l), "Identical edits");
                var forward = Merge(a, l, r);
                var reverse = Merge(a, r, l);
                Check(forward.Count == reverse.Count, "Mirror part count");
                for (int k = 0; k < forward.Count; k++)
                {
                    var f = forward[k]; var b = reverse[k];
                    Check(f.Conflict == b.Conflict, "Mirror conflict");
                    if (f.Conflict)
                        Check(f.Left.SequenceEqual(b.Right) && f.Right.SequenceEqual(b.Left) &&
                              f.Ancestor.SequenceEqual(b.Ancestor), "Mirror versions");
                    else Check(f.Merged.SequenceEqual(b.Merged), "Mirror merged lines");
                }
            }
            // Distinct anchor lines separate random changes, so expected outcomes are
            // known independently of the diff implementation, including empty edits.
            for (int n = 0; n < 250; n++)
            {
                var a = new List<string>(); var l = new List<string>(); var r = new List<string>();
                var expected = new List<string>();
                for (int k = 0; k < 25; k++)
                {
                    string pin = "anchor" + k;
                    a.Add(pin); l.Add(pin); r.Add(pin); expected.Add(pin);
                    int type = random.Next(3);
                    string[] old = Enumerable.Range(0, random.Next(4)).Select(i => "source" + k + "-" + i).ToArray();
                    string[] change = Enumerable.Range(0, random.Next(4)).Select(i => "change" + k + "-" + i).ToArray();
                    a.AddRange(old); l.AddRange(type == 0 ? old : change); r.AddRange(type == 1 ? old : change);
                    expected.AddRange(change);
                }
                Check(Resolved(Merge(a.ToArray(), l.ToArray(), r.ToArray())).SequenceEqual(expected), "Independent random patches");
            }
        }

        public static void Main()
        {
            Auto("", "", "", "");
            Auto("", "insert", "", "insert");
            Auto("", "same", "same", "same");
            Auto("a b", "", "", "");
            Auto("a b", "a", "b", "");
            Auto("a b c", "A b c", "a B c", "A B c");
            Auto("a b c", "a new c", "a new c", "a new c");
            Auto("a b c", "a b end c", "a replacement c", "a replacement end c");
            Auto("a b c d", "a before b c after d", "a replace d", "a before replace after d");
            Auto("a b c d", "a before b c after d", "a d", "a before after d");
            Auto("a b", "head a b tail", "replace", "head replace tail");
            Auto("a b c", "a b c x", "a B c x", "a B c x");
            Conflict("", "L", "R", "", "", "L", "R", "");
            Conflict("a b c", "a L b c", "a R b c", "a", "", "L", "R", "b c");
            Conflict("a b c", "a L c", "a R c", "a", "b", "L", "R", "c");
            Conflict("a b c", "a c", "a R c", "a", "b", "", "R", "c");
            Conflict("a b c d", "a b insert c d", "a replace d", "a", "b c", "b insert c", "replace", "d");
            Conflict("a b c d e f g", "a L1 d L2 g", "a b R f g", "a", "b c d e f", "L1 d L2", "b R f", "g");
            Conflict("a b c d e", "A b L d e", "a b R d E", "A b", "c", "L", "R", "d E");
            bool cancelled = false;
            try { ThreeWay.Build(Lines("a"), Lines("b"), Lines("c"), new CancellationToken(true)); }
            catch (OperationCanceledException) { cancelled = true; }
            Check(cancelled, "Cancellation");
            RandomCases();
            var many = Enumerable.Range(0, 100000).Select(i => "line" + i).ToArray();
            var left = (string[])many.Clone(); var right = (string[])many.Clone(); var target = (string[])many.Clone();
            for (int i = 0; i < many.Length; i += 4)
            {
                left[i] = target[i] = "L" + i;
                right[i + 1] = target[i + 1] = "R" + i;
            }
            var watch = Stopwatch.StartNew();
            Check(Resolved(Merge(many, left, right)).SequenceEqual(target), "Many adjacent edits");
            Console.WriteLine("ThreeWayTests: {0} checks passed. 50k edits in 100k lines: {1} ms", checks, watch.ElapsedMilliseconds);
        }
    }
}
