using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace TwinDiff
{
    public static class CodePaint
    {
        const TextFormatFlags Format = TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding |
            TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter |
            TextFormatFlags.PreserveGraphicsClipping | TextFormatFlags.PreserveGraphicsTranslateTransform;
        const byte Keyword = 1, Comment = 2, Directive = 3, Literal = 4, Error = 5, Change = 8, Hit = 16;
        static readonly Color[] Ink = {
            Color.FromArgb(32, 51, 76), Color.FromArgb(26, 89, 184), Color.FromArgb(76, 123, 95),
            Color.FromArgb(127, 69, 153), Color.FromArgb(151, 87, 19), Color.FromArgb(171, 39, 55)
        };
        static readonly HashSet<string> Keywords = new HashSet<string>((
            "abstract alignas alignof as asm async auto await base bool break byte case catch char class " +
            "const constexpr consteval constinit continue default delegate delete do double dynamic else " +
            "enum event explicit export extern false final finally fixed float for foreach friend from " +
            "get goto if implicit import in inline instanceof int interface internal is let lock long " +
            "mutable namespace new noexcept null nullptr object operator out override package params " +
            "partial private protected public readonly record ref register requires return sealed set " +
            "short signed sizeof static static_assert string struct switch template this throw throws " +
            "true try typedef typename uint union unsigned using var virtual void volatile while yield " +
            "function def None False True self elif or and not with lambda pass").Split(' '), StringComparer.Ordinal);

        // Keep individual GDI calls short even for generated or minified source.
        static int EndOfChunk(string text, int start)
        {
            int end = start + Math.Min(384, text.Length - start);
            if (end < text.Length && Char.IsHighSurrogate(text[end - 1])) end--;
            return end;
        }

        static string Expand(string part)
        {
            return part.IndexOf('\t') < 0 ? part : part.Replace("\t", "    ");
        }

        static int Measure(Graphics g, Font font, string expanded)
        {
            return TextRenderer.MeasureText(g, expanded, font, new Size(Int32.MaxValue, Int32.MaxValue), Format).Width;
        }

        public static int Width(Graphics g, Font font, string text)
        {
            if (String.IsNullOrEmpty(text)) return 0;
            long width = 0;
            for (int start = 0; start < text.Length; )
            {
                int end = EndOfChunk(text, start);
                width += Measure(g, font, Expand(text.Substring(start, end - start)));
                start = end;
            }
            return (int)Math.Min(Int32.MaxValue, width);
        }

        static void ColorCode(string text, int start, byte[] style)
        {
            int end = start + style.Length, i = start;
            while (i < end && Char.IsWhiteSpace(text[i])) i++;
            if (i < end && start == 0 && text[i] == '#')
            {
                do { style[i++ - start] = Directive; } while (i < end && Char.IsLetter(text[i]));
            }
            while (i < end)
            {
                int first = i;
                char c = text[i++];
                byte ink;
                if (c == '/' && i < end && text[i] == '/')
                {
                    ink = Comment;
                    i = end;
                }
                else if (c == '/' && i < end && text[i] == '*')
                {
                    ink = Comment;
                    i++;
                    int closing = text.IndexOf("*/", i, end - i, StringComparison.Ordinal);
                    i = closing < 0 ? end : closing + 2;
                }
                else if (c == '\'' || c == '"')
                {
                    ink = Literal;
                    while (i < end)
                    {
                        char next = text[i++];
                        if (next == '\\' && i < end) i++;
                        else if (next == c) break;
                    }
                }
                else if (Char.IsLetter(c) || c == '_')
                {
                    while (i < end && (Char.IsLetterOrDigit(text[i]) || text[i] == '_')) i++;
                    if (i - first > 13 || !Keywords.Contains(text.Substring(first, i - first))) continue;
                    ink = Keyword;
                }
                else continue;
                for (int j = first; j < i; j++) style[j - start] = ink;
            }
        }

        // Use original UTF-16 indices until painting, so tabs never displace match ranges.
        static void Mark(byte[] style, int start, int first, int count, byte bit)
        {
            int from = Math.Max(start, first), end = Math.Min(start + style.Length, first + count);
            for (int i = from; i < end; i++) style[i - start] |= bit;
        }

        public static void Line(Graphics g, Rectangle bounds, Font font, string text, int offset,
                                List<int[]> spans, bool right, bool changed, string search, bool syntax)
        {
            if (String.IsNullOrEmpty(text) || bounds.Width <= 0 || bounds.Height <= 0) return;
            GraphicsState state = g.Save();
            try
            {
                g.SetClip(bounds, CombineMode.Intersect);
                int x = bounds.Left - Math.Max(0, offset);
                for (int start = 0; start < text.Length && x < bounds.Right; )
                {
                    int end = EndOfChunk(text, start);
                    if (x < bounds.Left)
                    {
                        int width = Measure(g, font, Expand(text.Substring(start, end - start)));
                        if (x + width <= bounds.Left) { x += width; start = end; continue; }
                    }
                    byte[] style = new byte[end - start];
                    if (syntax) ColorCode(text, start, style);
                    if (changed && spans != null)
                    {
                        int k = right ? 2 : 0;
                        foreach (int[] span in spans) Mark(style, start, span[k], span[k + 1], Change);
                    }
                    if (!String.IsNullOrEmpty(search) && search.Length <= text.Length)
                    {
                        int pos = Math.Max(0, start - search.Length + 1);
                        int stop = end + Math.Min(text.Length - end, search.Length - 1);
                        while (pos < end)
                        {
                            int hit = text.IndexOf(search, pos, stop - pos, StringComparison.OrdinalIgnoreCase);
                            if (hit < 0) break;
                            Mark(style, start, hit, search.Length, Hit);
                            pos = hit + search.Length;
                        }
                    }
                    for (int i = start; i < end && x < bounds.Right; )
                    {
                        int first = i;
                        byte paint = style[i++ - start];
                        while (i < end && (style[i - start] == paint || Char.IsLowSurrogate(text[i]))) i++;
                        string run = Expand(text.Substring(first, i - first));
                        int width = Measure(g, font, run);
                        Rectangle rect = new Rectangle(x, bounds.Top, width, bounds.Height);
                        if (rect.Right > bounds.Left)
                        {
                            if ((paint & (Hit | Change)) != 0)
                            {
                                Color fill = (paint & Hit) != 0 ? Color.FromArgb(255, 228, 124) : Color.FromArgb(255, 201, 200);
                                using (var brush = new SolidBrush(fill)) g.FillRectangle(brush, rect);
                            }
                            int kind = (paint & Change) != 0 || (changed && spans == null) ? Error : paint & 7;
                            TextRenderer.DrawText(g, run, font, rect, Ink[kind], Format);
                        }
                        x += width;
                    }
                    start = end;
                }
            }
            finally { g.Restore(state); }
        }
    }
}
