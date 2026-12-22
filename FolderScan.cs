using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace TwinDiff
{
    public enum Match { Same, Different, LeftOnly, RightOnly, Error, Conflict }

    public class Entry
    {
        public string Name, Relative, LeftPath, RightPath, Error;
        public bool Directory, HasLeft, HasRight;
        public long LeftSize, RightSize;
        public DateTime LeftTime, RightTime;
        public Match State;
        public List<Entry> Children = new List<Entry>();
    }

    public static class FolderScan
    {
        public static List<Entry> Compare(string left, string right, CancellationToken token,
                                          Action<int, string> progress)
        {
            token.ThrowIfCancellationRequested();
            return new Scan(token, progress).Walk(Root(left), Root(right), "", true, true);
        }

        static string Root(string path)
        {
            if (String.IsNullOrWhiteSpace(path))
                throw new ArgumentException("请选择要比较的两个文件夹。");
            var root = new DirectoryInfo(Path.GetFullPath(path));
            for (var dir = root; dir != null; dir = dir.Parent)
            {
                var attrs = File.GetAttributes(dir.FullName);
                if ((attrs & FileAttributes.Directory) == 0)
                    throw new IOException("路径不是文件夹：" + dir.FullName);
                if ((attrs & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("已跳过链接或重解析点：" + dir.FullName);
            }
            return root.FullName;
        }

        sealed class Pair
        {
            public FileSystemInfo Left, Right;
            public bool Ambiguous;
        }

        sealed class Scan
        {
            readonly CancellationToken token;
            readonly Action<int, string> progress;
            readonly byte[] a = new byte[65536], b = new byte[65536];
            int completed;

            public Scan(CancellationToken token, Action<int, string> progress)
            {
                this.token = token;
                this.progress = progress;
            }

            void ReadDirectory(Dictionary<string, Pair> items, string path, bool left)
            {
                foreach (var info in new DirectoryInfo(path).EnumerateFileSystemInfos())
                {
                    token.ThrowIfCancellationRequested();
                    Pair pair;
                    if (!items.TryGetValue(info.Name, out pair))
                        items[info.Name] = pair = new Pair();
                    if ((left ? pair.Left : pair.Right) != null) pair.Ambiguous = true;
                    else if (left) pair.Left = info;
                    else pair.Right = info;
                }
            }

            public List<Entry> Walk(string left, string right, string relative, bool hasLeft, bool hasRight)
            {
                token.ThrowIfCancellationRequested();
                var pairs = new Dictionary<string, Pair>(StringComparer.OrdinalIgnoreCase);
                // Finish both listings first. A failed listing must never appear as an empty side.
                if (hasLeft) ReadDirectory(pairs, left, true);
                if (hasRight) ReadDirectory(pairs, right, false);
                var result = new List<Entry>(pairs.Count);
                foreach (var pair in pairs.Values)
                {
                    token.ThrowIfCancellationRequested();
                    string name = (pair.Left ?? pair.Right).Name;
                    var item = new Entry {
                        Name = name, Relative = Path.Combine(relative, name),
                        HasLeft = pair.Left != null, HasRight = pair.Right != null,
                        Directory = pair.Left is DirectoryInfo || pair.Right is DirectoryInfo,
                        LeftPath = pair.Left == null ? Path.Combine(left, name) : pair.Left.FullName,
                        RightPath = pair.Right == null ? Path.Combine(right, name) : pair.Right.FullName
                    };
                    try
                    {
                        Inspect(item, pair);
                    }
                    catch (Exception ex)
                    {
                        if (!(ex is IOException || ex is UnauthorizedAccessException ||
                              ex is System.Security.SecurityException || ex is NotSupportedException ||
                              ex is ArgumentException)) throw;
                        item.State = Match.Error;
                        item.Error = ex.Message;
                    }
                    result.Add(item);
                    if (progress != null) progress(++completed, item.Relative);
                }
                token.ThrowIfCancellationRequested();
                result.Sort(delegate(Entry x, Entry y) {
                    if (x.Directory != y.Directory) return x.Directory ? -1 : 1;
                    return StringComparer.OrdinalIgnoreCase.Compare(x.Name, y.Name);
                });
                return result;
            }

            static bool IsLink(FileSystemInfo info)
            {
                return info != null && (info.Attributes & FileAttributes.ReparsePoint) != 0;
            }

            void Inspect(Entry entry, Pair pair)
            {
                if (pair.Ambiguous) throw new IOException("有多个名称仅大小写不同的项目，无法安全配对。");
                if (IsLink(pair.Left) || IsLink(pair.Right))
                    throw new IOException("已跳过链接或重解析点。");
                if (entry.HasLeft) entry.LeftTime = pair.Left.LastWriteTime;
                if (entry.HasRight) entry.RightTime = pair.Right.LastWriteTime;
                if (pair.Left is FileInfo) entry.LeftSize = ((FileInfo)pair.Left).Length;
                if (pair.Right is FileInfo) entry.RightSize = ((FileInfo)pair.Right).Length;
                if (entry.HasLeft && entry.HasRight && (pair.Left is DirectoryInfo) != (pair.Right is DirectoryInfo))
                {
                    entry.State = Match.Conflict;
                    entry.Error = "同名项目分别为文件和文件夹。";
                    return;
                }

                entry.State = !entry.HasRight ? Match.LeftOnly : !entry.HasLeft ? Match.RightOnly : Match.Same;
                if (!entry.Directory)
                {
                    if (entry.State == Match.Same && (entry.LeftSize != entry.RightSize || !EqualBytes(entry)))
                        entry.State = Match.Different;
                    return;
                }
                entry.Children = Walk(entry.LeftPath, entry.RightPath, entry.Relative, entry.HasLeft, entry.HasRight);
                foreach (var child in entry.Children)
                {
                    entry.LeftSize += child.LeftSize;
                    entry.RightSize += child.RightSize;
                    if (child.State == Match.Error)
                    {
                        entry.State = Match.Error;
                        entry.Error = "部分子项目无法比较，请展开查看。";
                    }
                    else if (entry.State == Match.Same && child.State != Match.Same)
                        entry.State = Match.Different;
                }
            }

            bool EqualBytes(Entry entry)
            {
                // Editors such as WPS may keep an idle write handle on both saved files.
                var share=FileShare.Read;
                switch(Path.GetExtension(entry.Name).ToLowerInvariant())
                {
                    case ".xls":case ".xlsx":case ".doc":case ".docx":share=FileShare.ReadWrite;break;
                }
                using (var l = File.Open(entry.LeftPath, FileMode.Open, FileAccess.Read, share))
                using (var r = File.Open(entry.RightPath, FileMode.Open, FileAccess.Read, share))
                {
                    if (l.Length != entry.LeftSize || r.Length != entry.RightSize)
                        throw new IOException("文件大小已更改，请刷新。");
                    for (long remaining = l.Length; remaining > 0; remaining -= a.Length)
                    {
                        token.ThrowIfCancellationRequested();
                        int count = (int)Math.Min(remaining, a.Length);
                        ReadExactly(l, a, count);
                        ReadExactly(r, b, count);
                        for (int i = 0; i < count; i++)
                            if (a[i] != b[i]) return false;
                    }
                    if(share==FileShare.ReadWrite && (l.Length!=entry.LeftSize||r.Length!=entry.RightSize||
                        File.GetLastWriteTime(entry.LeftPath)!=entry.LeftTime || File.GetLastWriteTime(entry.RightPath)!=entry.RightTime))
                        throw new IOException("比较期间文件已更改，请刷新。");
                    return true;
                }
            }

            static void ReadExactly(Stream file, byte[] buffer, int count)
            {
                int offset = 0;
                while (offset < count)
                {
                    int read = file.Read(buffer, offset, count - offset);
                    if (read == 0) throw new EndOfStreamException("文件在比较时发生了变化。");
                    offset += read;
                }
            }
        }

        // A filter normally stays fixed for a whole tree. Cache just the current set per thread.
        [ThreadStatic] static string lastFilter;
        [ThreadStatic] static string[] patterns;

        public static bool Fits(string relative, string filter)
        {
            if (String.IsNullOrWhiteSpace(filter) || filter == "*" || filter == "*.*") return true;
            if (lastFilter != filter)
            {
                patterns = filter.Replace('\\', '/').Split(';');
                for (int i = 0; i < patterns.Length; i++)
                {
                    string p = patterns[i].Trim();
                    if (p == "*.*" || p == "-*.*" || p.EndsWith("/*.*", StringComparison.Ordinal))
                        p = p.Substring(0, p.Length - 2);
                    if (p.EndsWith("/", StringComparison.Ordinal)) p += "*";
                    patterns[i] = p;
                }
                lastFilter = filter;
            }
            string path = relative.Replace('\\', '/');
            string name = path.Substring(path.LastIndexOf('/') + 1);
            bool includes = false, found = false;
            foreach (string rule in patterns)
            {
                if (rule.Length == 0 || rule == "-") continue;
                bool exclude = rule[0] == '-';
                if (!exclude) includes = true;
                string value = rule.IndexOf('/') < 0 ? name : path;
                bool hit = Glob(value, rule, exclude ? 1 : 0);
                if (hit && exclude) return false;
                if (hit) found = true;
            }
            return !includes || found;
        }

        static bool Glob(string text, string pattern, int p)
        {
            int i = 0, star = -1, restart = 0;
            while (i < text.Length)
            {
                if (p < pattern.Length && pattern[p] == '*')
                {
                    star = p++;
                    restart = i;
                }
                else if (p < pattern.Length && ((pattern[p] == '?' && text[i] != '/') ||
                         Char.ToUpperInvariant(text[i]) == Char.ToUpperInvariant(pattern[p])))
                {
                    i++;
                    p++;
                }
                else if (star != -1)
                {
                    i = ++restart;
                    p = star + 1;
                }
                else return false;
            }
            while (p < pattern.Length && pattern[p] == '*') p++;
            return p == pattern.Length;
        }
    }
}
