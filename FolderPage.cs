using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TwinDiff
{
    internal sealed class FolderPage : ComparePage
    {
        // Keep matching descendants in preorder even while collapsed, so F7/F8 can reveal them.
        sealed class Row
        {
            public Entry Item;
            public Row Parent;
            public int Depth, Index, End, Position;
        }

        sealed class TreeSurface : Control
        {
            public TreeSurface()
            {
                DoubleBuffered = true;
                ResizeRedraw = true;
                TabStop = true;
                BackColor = Ui.White;
                AccessibleName = "文件夹比较结果";
                AccessibleRole = AccessibleRole.Outline;
            }

            protected override bool IsInputKey(Keys keyData)
            {
                switch (keyData & Keys.KeyCode)
                {
                    case Keys.Up: case Keys.Down: case Keys.Left: case Keys.Right:
                    case Keys.PageUp: case Keys.PageDown: case Keys.Home: case Keys.End:
                    case Keys.Enter: case Keys.Space: return true;
                }
                return base.IsInputKey(keyData);
            }
        }

        readonly TreeSurface tree = new TreeSurface();
        readonly VScrollBar scroll = new VScrollBar();
        readonly ToolTip tip = new ToolTip { InitialDelay = 500, ReshowDelay = 100, AutoPopDelay = 10000 };
        readonly string[] labels = { "全部", "差别", "相同", "仅左", "仅右" };
        readonly int[] counts = new int[5];
        readonly ToolStripButton[] tabs = new ToolStripButton[5];
        readonly ToolStripButton stop, copyLeft, copyRight;
        readonly ToolStripTextBox filter = new ToolStripTextBox();
        readonly System.Windows.Forms.Timer debounce = new System.Windows.Forms.Timer { Interval = 220 };
        readonly List<Row> matches = new List<Row>(), rows = new List<Row>();
        readonly HashSet<string> expanded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<Entry> selected = new HashSet<Entry>();
        readonly ContextMenuStrip menu = new ContextMenuStrip { Font = Ui.Body };
        readonly int height = Ui.P(24), header = Ui.P(30), center = Ui.P(58);
        List<Entry> roots = new List<Entry>();
        CancellationTokenSource scan;
        int mode, cursor = -1, anchor = -1, side, hover = -1, sort, errors;
        bool loaded, descending;
        string mask = "*.*", empty = "正在读取文件夹…", elapsed = "";
        int Half { get { return Math.Max(1, (tree.Width - center) / 2); } }
        int PageSize { get { return Math.Max(1, (tree.Height - header) / height); } }
        int TimeWidth { get { return Ui.P(Half >= Ui.P(585) ? 157 : Half >= Ui.P(440) ? 129 : 85); } }
        int SizeWidth { get { return Ui.P(Half >= Ui.P(510) ? 103 : 77); } }
        int NameWidth { get { return Half - TimeWidth - SizeWidth; } }
        Row Current { get { return cursor >= 0 && cursor < rows.Count ? rows[cursor] : null; } }

        public FolderPage(MainForm host, string left, string right) : base(host, left, right, true)
        {
            var colors = new[] { Ui.Ink, Ui.Red, Ui.Muted, Ui.Blue, Ui.Purple };
            for (int i = 0; i < labels.Length; i++)
            {
                int id = i;
                tabs[i] = Tools.Add(labels[i], null, () => ChangeMode(id),
                    i == 1 ? "显示内容不同、单侧存在、冲突和错误的项目" : "显示" + labels[i] + "的项目", colors[i]);
            }
            tabs[0].Checked = true;
            Tools.Sep();
            copyLeft = Tools.Add("向左复制", "\uE72B", () => CopyFiles(false), "将右侧选中项目复制到左侧  Ctrl+L", Ui.Teal);
            copyRight = Tools.Add("向右复制", "\uE72A", () => CopyFiles(true), "将左侧选中项目复制到右侧  Ctrl+R", Ui.Teal);
            Tools.Sep();
            Tools.Add("展开", "\uE70D", () => OpenAll(true), "展开所有匹配的文件夹");
            Tools.Add("折叠", "\uE70E", () => OpenAll(false), "折叠所有文件夹");
            Tools.Sep();
            Tools.Items.Add(new ToolStripLabel("筛选") { ForeColor = Ui.Muted, Overflow = ToolStripItemOverflow.Never });
            filter.AutoSize = false;
            filter.Width = Ui.P(148);
            filter.Font = Ui.Body;
            filter.Text = mask;
            filter.BorderStyle = BorderStyle.FixedSingle;
            filter.Overflow = ToolStripItemOverflow.Never;
            filter.ToolTipText = "按文件名筛选  Ctrl+F\n示例  *.cpp;*.h;-bin/*\n排除条件以 - 开头，多个条件用分号分隔。";
            filter.AccessibleName = "文件名筛选";
            Tools.Items.Add(filter);
            filter.TextChanged += delegate { debounce.Stop(); debounce.Start(); };
            debounce.Tick += delegate { ApplyFilter(); };
            filter.KeyDown += delegate(object sender, KeyEventArgs e) {
                if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Escape)
                {
                    if (e.KeyCode == Keys.Escape) filter.Text = "*.*";
                    ApplyFilter();
                    tree.Focus();
                    e.SuppressKeyPress = true;
                }
            };
            Tools.Add("", "\uE711", delegate { filter.Text = "*.*"; ApplyFilter(); tree.Focus(); }, "清除筛选");
            Tools.Sep();
            Tools.Add("刷新", "\uE72C", Reload, "重新读取两个文件夹  F5");
            Tools.Add("交换", "\uE8AB", Host.Swap, "交换左右文件夹  Ctrl+U");
            stop = Tools.Add("停止", "\uE71A", Cancel, "停止比较  Esc", Ui.Red);
            stop.Visible = false;
            stop.Overflow = ToolStripItemOverflow.Never;
            tree.Dock = DockStyle.Fill;
            scroll.Dock = DockStyle.Right;
            scroll.Visible = false;
            Body.Controls.AddRange(new Control[] { tree, scroll });
            tree.Paint += DrawTree;
            tree.Resize += delegate { UpdateScroll(); };
            tree.MouseDown += MouseSelect;
            tree.MouseDoubleClick += delegate(object sender, MouseEventArgs e) {
                if (e.Button == MouseButtons.Left && RowAt(e.Y) >= 0 && !OnTwisty(Current, e.X)) OpenCurrent();
            };
            tree.MouseMove += Hover;
            tree.MouseLeave += delegate { hover = -1; tip.SetToolTip(tree, null); };
            tree.MouseWheel += delegate(object sender, MouseEventArgs e) {
                int steps = SystemInformation.MouseWheelScrollLines;
                ScrollTo(scroll.Value - e.Delta / 120 * (steps < 0 ? PageSize : steps));
            };
            scroll.ValueChanged += delegate { hover = -1; tip.SetToolTip(tree, null); tree.Invalidate(); };
            tree.KeyDown += TreeKey;
            tree.GotFocus += delegate { tree.Invalidate(); };
            tree.LostFocus += delegate { tree.Invalidate(); };
            menu.Items.Add(Ui.Item("打开文件 / 展开文件夹", OpenCurrent, "Enter"));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(Ui.Item("复制到左侧", () => CopyFiles(false), "Ctrl+L"));
            menu.Items.Add(Ui.Item("复制到右侧", () => CopyFiles(true), "Ctrl+R"));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(Ui.Item("复制左侧路径", () => CopyPaths(0)));
            menu.Items.Add(Ui.Item("复制右侧路径", () => CopyPaths(1)));
            menu.Items.Add(Ui.Item("复制相对路径", () => CopyPaths(2)));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(Ui.Item("全选", SelectAll, "Ctrl+A"));
            menu.Items.Add(Ui.Item("刷新", Reload, "F5"));
            menu.Opening += delegate {
                menu.Items[0].Enabled = Current != null;
                menu.Items[2].Enabled = copyLeft.Enabled;
                menu.Items[3].Enabled = copyRight.Enabled;
                for (int i = 5; i < 8; i++) menu.Items[i].Enabled = selected.Count != 0;
            };
            tree.ContextMenuStrip = menu;
            Disposed += delegate { Cancel(); debounce.Dispose(); tip.Dispose(); menu.Dispose(); };
            UpdateStatus();
        }

        public override void Cancel()
        {
            if (scan != null) scan.Cancel();
        }

        public override void OnSelected()
        {
            if (Visible && !filter.Focused) tree.Focus();
        }

        public override async void Reload()
        {
            if (IsDisposed) return;
            Cancel();
            var request = scan = new CancellationTokenSource();
            Busy = stop.Visible = true;
            copyLeft.Enabled = copyRight.Enabled = false;
            Status.Text = "正在按内容逐字节比较…    按 Esc 停止";
            empty = "正在比较两个文件夹…";
            tree.Invalidate();
            var clock = Stopwatch.StartNew();
            long previous = 0;
            IProgress<string> progress = new Progress<string>(message => {
                if (!IsDisposed && !Disposing && scan == request) Status.Text = message;
            });
            string left = Paths[0], right = Paths[1];
            try
            {
                var result = await Task.Run(() => FolderScan.Compare(left, right, request.Token, (n, path) => {
                    if (clock.ElapsedMilliseconds - previous < 125) return;
                    previous = clock.ElapsedMilliseconds;
                    progress.Report(String.Format("正在比较  {0:N0} 项    {1}", n, path));
                }));
                if (scan != request || IsDisposed || Disposing) return;
                request.Token.ThrowIfCancellationRequested();
                roots = result;
                elapsed = clock.Elapsed.TotalSeconds.ToString("0.00") + " 秒";
                empty = roots.Count == 0 ? "两个文件夹均为空" : "没有符合筛选条件的项目";
                if (sort != 0 || descending) SortEntries(roots);
                Rebuild(!loaded);
                loaded = true;
                if (Visible && !filter.Focused && !PathBar.ContainsFocus) tree.Focus();
            }
            catch (OperationCanceledException)
            {
                if (scan == request && !IsDisposed && !Disposing && !loaded)
                    empty = "比较已停止，按 F5 重新比较";
            }
            catch (Exception ex)
            {
                if (scan == request && !IsDisposed && !Disposing)
                {
                    roots.Clear();
                    loaded = false;
                    empty = "无法比较文件夹    " + ex.Message;
                    Rebuild(false);
                }
            }
            finally
            {
                if (scan == request)
                {
                    scan = null;
                    Busy = false;
                    if (!IsDisposed && !Disposing)
                    {
                        stop.Visible = false;
                        UpdateStatus();
                        if (!loaded) Status.Text = empty;
                        else if (request.IsCancellationRequested) Status.Text = "已停止比较，保留上次结果。";
                        tree.Invalidate();
                    }
                }
                request.Dispose();
            }
        }

        bool Accept(Entry item)
        {
            switch (mode)
            {
                case 1: return item.State != Match.Same;
                case 2: return item.State == Match.Same;
                case 3: return item.State == Match.LeftOnly;
                case 4: return item.State == Match.RightOnly;
                default: return true;
            }
        }

        void ChangeMode(int id)
        {
            mode = id;
            for (int i = 0; i < labels.Length; i++) tabs[i].Checked = i == id;
            Rebuild(true);
            tree.Focus();
        }

        void ApplyFilter()
        {
            debounce.Stop();
            string value = filter.Text.Trim();
            if (value == mask) return;
            mask = value;
            Rebuild(true);
        }

        void Collect(List<Entry> entries, Row parent)
        {
            foreach (Entry item in entries)
            {
                if (item.Children.Count == 0)
                {
                    if (!FolderScan.Fits(item.Relative, mask)) continue;
                    counts[0]++;
                    counts[item.State == Match.Same ? 2 : 1]++;
                    if (item.State == Match.LeftOnly) counts[3]++;
                    if (item.State == Match.RightOnly) counts[4]++;
                    if (item.State == Match.Error || item.State == Match.Conflict) errors++;
                    if (!Accept(item)) continue;
                }
                var row = new Row { Item = item, Parent = parent, Depth = parent == null ? 0 : parent.Depth + 1,
                                    Index = matches.Count };
                matches.Add(row);
                if (item.Children.Count != 0)
                {
                    Collect(item.Children, row);
                    if (matches.Count == row.Index + 1) { matches.RemoveAt(row.Index); continue; }
                }
                row.End = matches.Count;
            }
        }

        void Rebuild(bool expandSmall)
        {
            Array.Clear(counts, 0, counts.Length);
            errors = 0;
            matches.Clear();
            Collect(roots, null);
            for (int i = 0; i < counts.Length; i++) tabs[i].Text = labels[i] + " " + counts[i].ToString("N0");
            if (expandSmall && matches.Count < 700)
                foreach (var r in matches) if (r.Item.Children.Count > 0) expanded.Add(r.Item.Relative);
            RefreshRows();
        }

        void RefreshRows()
        {
            string current = Current == null ? null : Current.Item.Relative;
            var keep = new HashSet<string>(selected.Select(x => x.Relative), StringComparer.OrdinalIgnoreCase);
            selected.Clear();
            rows.Clear();
            cursor = -1;
            for (int i = 0; i < matches.Count;)
            {
                var row = matches[i];
                row.Position = rows.Count;
                rows.Add(row);
                if (keep.Contains(row.Item.Relative)) selected.Add(row.Item);
                if (row.Item.Relative == current) cursor = row.Position;
                i = expanded.Contains(row.Item.Relative) ? i + 1 : row.End;
            }
            anchor = cursor;
            hover = -1;
            tip.SetToolTip(tree, null);
            UpdateScroll();
            if (cursor >= 0) Reveal(cursor);
            UpdateStatus();
            tree.Invalidate();
        }

        void UpdateScroll()
        {
            scroll.Maximum = Math.Max(0, rows.Count - 1);
            scroll.LargeChange = PageSize;
            scroll.Visible = rows.Count > PageSize;
            ScrollTo(scroll.Value);
        }

        void ScrollTo(int value)
        {
            scroll.Value = Math.Max(0, Math.Min(value, rows.Count - PageSize));
        }

        void Reveal(int index)
        {
            if (index < scroll.Value) ScrollTo(index);
            else if (index >= scroll.Value + PageSize) ScrollTo(index - PageSize + 1);
        }

        void UpdateStatus()
        {
            copyLeft.Enabled = !Busy && selected.Any(x => x.HasRight && x.State != Match.Same);
            copyRight.Enabled = !Busy && selected.Any(x => x.HasLeft && x.State != Match.Same);
            if (Busy) return;
            if (Current != null && !String.IsNullOrEmpty(Current.Item.Error))
            {
                Status.Text = Current.Item.Relative + "    " + Current.Item.Error;
                return;
            }
            Status.Text = String.Format("显示 {0:N0} / {1:N0} 项     差别 {2:N0}     相同 {3:N0}     仅左 {4:N0}     仅右 {5:N0}",
                counts[mode], counts[0], counts[1], counts[2], counts[3], counts[4]) +
                (errors > 0 ? "     错误或冲突 " + errors : "") +
                (selected.Count == 0 ? "      " + elapsed + "     双击打开文件，F7 / F8 定位差别" :
                    "      已选 " + selected.Count + " 项    " + (Current == null ? "" : Current.Item.Relative));
        }

        void SelectRow(int index, bool range, bool toggle)
        {
            if (index < 0 || index >= rows.Count) return;
            if (!toggle) selected.Clear();
            if (range && anchor >= 0)
            {
                int first = Math.Min(index, anchor), last = Math.Max(index, anchor);
                // A selected folder recursively includes its children. Don't extend a range
                // past its last visible row by selecting a partially covered folder.
                int end = last + 1 < rows.Count ? rows[last + 1].Index : matches.Count;
                for (int i = first; i <= last; i++)
                {
                    if (rows[i].End <= end) selected.Add(rows[i].Item);
                    else selected.Remove(rows[i].Item);
                }
            }
            else
            {
                anchor = index;
                Row row = rows[index];
                if (!toggle || !selected.Remove(row.Item)) selected.Add(row.Item);
                else
                {
                    for (Row p = row.Parent; p != null; p = p.Parent) selected.Remove(p.Item);
                    for (int i = index + 1; i < rows.Count && rows[i].Index < row.End; i++)
                        selected.Remove(rows[i].Item);
                }
            }
            cursor = index;
            Reveal(index);
            UpdateStatus();
            tree.Invalidate();
        }

        void SelectAll()
        {
            selected.UnionWith(rows.Select(r => r.Item));
            if (cursor < 0 && rows.Count > 0) cursor = anchor = 0;
            UpdateStatus();
            tree.Invalidate();
        }

        void OpenAll(bool open)
        {
            if (open)
                foreach (var row in matches) { if (row.Item.Directory) expanded.Add(row.Item.Relative); }
            else expanded.Clear();
            RefreshRows();
            tree.Focus();
        }

        void OpenCurrent()
        {
            if (Current == null) return;
            Entry item = Current.Item;
            if (item.Children.Count > 0)
            {
                if (!expanded.Add(item.Relative)) expanded.Remove(item.Relative);
                RefreshRows();
            }
            else if (!String.IsNullOrEmpty(item.Error)) Ui.Error(this, item.Relative + "\n" + item.Error);
            else if (!item.Directory) Host.Open(item.LeftPath, item.RightPath);
        }

        void CopyFiles(bool toRight)
        {
            if (Busy) return;
            ApplyFilter();
            if (selected.Count == 0) { Notify("请先选择要复制的文件或文件夹。"); return; }
            if (CopyDialog.Run(this, Paths[0], Paths[1], rows.Where(r => selected.Contains(r.Item)).Select(r => r.Item),
                    toRight, mask, Accept, Host.IsDirty))
            {
                Host.FilesChanged(this);
                Reload();
            }
        }

        void CopyPaths(int source)
        {
            var paths = rows.Where(r => selected.Contains(r.Item)).Select(r => r.Item)
                .Where(item => source == 2 || (source == 0 ? item.HasLeft : item.HasRight))
                .Select(item => source == 2 ? item.Relative : source == 0 ? item.LeftPath : item.RightPath).ToArray();
            if (paths.Length == 0) { Notify("所选项目在这一侧没有路径。"); return; }
            try
            {
                Clipboard.SetText(String.Join(Environment.NewLine, paths));
                Notify("已复制 " + paths.Length + " 条路径");
            }
            catch (System.Runtime.InteropServices.ExternalException ex) { Ui.Error(this, ex.Message); }
        }

        void Navigate(int delta)
        {
            int n = matches.Count;
            int index = Current != null ? Current.Index : delta < 0 ? 0 : -1;
            for (int i = 0; i < n; i++)
            {
                index = (index + delta + n) % n;
                Row row = matches[index];
                if (row.Item.State == Match.Same || row.Item.Children.Count != 0) continue;
                bool changed = false;
                for (Row p = row.Parent; p != null; p = p.Parent) changed |= expanded.Add(p.Item.Relative);
                if (changed) RefreshRows();
                SelectRow(row.Position, false, false);
                tree.Focus();
                return;
            }
            Notify("当前筛选范围内没有差别。");
        }

        public override bool Command(Keys keys)
        {
            if (keys == Keys.Escape && Busy) { Cancel(); return true; }
            if (keys == (Keys.Control | Keys.F)) { filter.Focus(); filter.SelectAll(); return true; }
            if (filter.Focused || PathBar.ContainsFocus) return false;
            switch (keys)
            {
                case Keys.Control | Keys.A: SelectAll(); return true;
                case Keys.Control | Keys.C: CopyPaths(side); return true;
                case Keys.Control | Keys.L: CopyFiles(false); return true;
                case Keys.Control | Keys.R: CopyFiles(true); return true;
                case Keys.F7: Navigate(-1); return true;
                case Keys.F8: Navigate(1); return true;
                default: return false;
            }
        }

        void TreeKey(object sender, KeyEventArgs e)
        {
            int index = cursor;
            switch (e.KeyCode)
            {
                case Keys.Up: index--; break;
                case Keys.Down: index++; break;
                case Keys.PageUp: index -= PageSize; break;
                case Keys.PageDown: index += PageSize; break;
                case Keys.Home: index = 0; break;
                case Keys.End: index = rows.Count - 1; break;
                case Keys.Space: SelectRow(cursor, false, true); break;
                case Keys.Enter: OpenCurrent(); break;
                case Keys.Right:
                    if (Current != null && Current.Item.Children.Count > 0)
                    {
                        if (expanded.Contains(Current.Item.Relative)) index++;
                        else OpenCurrent();
                    }
                    break;
                case Keys.Left:
                    if (Current == null) break;
                    if (expanded.Contains(Current.Item.Relative) && Current.Item.Children.Count != 0) OpenCurrent();
                    else if (Current.Parent != null) index = Current.Parent.Position;
                    break;
                default: return;
            }
            if (index != cursor) SelectRow(Math.Max(0, Math.Min(index, rows.Count - 1)), e.Shift, false);
            e.SuppressKeyPress = true;
        }

        int RowAt(int y)
        {
            int index = (y - header) / height + scroll.Value;
            return y >= header && index < rows.Count ? index : -1;
        }

        int Indent(Row row) { return Math.Max(0, Math.Min(row.Depth * Ui.P(17), NameWidth - Ui.P(95))); }
        bool OnTwisty(Row row, int x)
        {
            if (row == null || row.Item.Children.Count == 0) return false;
            if (x >= Half + center) x -= Half + center;
            return x >= Indent(row) && x < Indent(row) + Ui.P(21);
        }

        void MouseSelect(object sender, MouseEventArgs e)
        {
            tree.Focus();
            if (e.X < Half) side = 0;
            if (e.X >= Half + center) side = 1;
            if (e.Y < header && e.Button == MouseButtons.Left)
            {
                int x = e.X - (side == 1 ? Half + center : 0);
                if (x < 0 || x >= Half) return;
                int key = x < NameWidth ? 0 : (x < Half - TimeWidth ? 1 : 2) + side * 2;
                descending = key == sort && !descending;
                sort = key;
                SortEntries(roots);
                Rebuild(false);
                return;
            }
            int index = RowAt(e.Y);
            if (index < 0) return;
            var row = rows[index];
            if (e.Button == MouseButtons.Right && selected.Contains(row.Item))
            {
                cursor = index;
                UpdateStatus();
                tree.Invalidate();
                return;
            }
            if (e.Button == MouseButtons.Left && e.Clicks > 1 && OnTwisty(row, e.X)) return;
            SelectRow(index, (ModifierKeys & Keys.Shift) != 0, (ModifierKeys & Keys.Control) != 0);
            if (e.Button == MouseButtons.Left && OnTwisty(row, e.X)) OpenCurrent();
        }

        void Hover(object sender, MouseEventArgs e)
        {
            int index = RowAt(e.Y);
            tree.Cursor = e.Y < header || (index >= 0 && OnTwisty(rows[index], e.X)) ? Cursors.Hand : Cursors.Default;
            if (index == hover) return;
            hover = index;
            if (index < 0) { tip.SetToolTip(tree, null); return; }
            Entry item = rows[index].Item;
            tip.SetToolTip(tree, item.Relative + (String.IsNullOrEmpty(item.Error) ? "" : "\n" + item.Error) +
                (item.HasLeft ? "\n左    " + item.LeftSize.ToString("N0") + " 字节    " + item.LeftTime : "") +
                (item.HasRight ? "\n右    " + item.RightSize.ToString("N0") + " 字节    " + item.RightTime : ""));
        }

        void SortEntries(List<Entry> entries)
        {
            entries.Sort(delegate(Entry a, Entry b) {
                if (a.Directory != b.Directory) return a.Directory ? -1 : 1;
                int order;
                switch (sort)
                {
                    case 1: order = a.LeftSize.CompareTo(b.LeftSize); break;
                    case 2: order = a.LeftTime.CompareTo(b.LeftTime); break;
                    case 3: order = a.RightSize.CompareTo(b.RightSize); break;
                    case 4: order = a.RightTime.CompareTo(b.RightTime); break;
                    default: order = 0; break;
                }
                if (order == 0) order = StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name);
                return descending ? -order : order;
            });
            foreach (var item in entries) if (item.Children.Count != 0) SortEntries(item.Children);
        }

        string Suffix(int id) { return sort == id ? descending ? "  ▾" : "  ▴" : ""; }
        void DrawTree(object sender, PaintEventArgs e)
        {
            var g = e.Graphics;
            int half = Half, gap = Ui.P(8);
            Ui.Fill(g, Ui.Surface, 0, 0, tree.Width, header);
            for (int i = 0; i < 2; i++)
            {
                int x = i * (half + center);
                Ui.Draw(g, "名称" + Suffix(0), Ui.Body, Ui.Muted, x + gap * 2, 0, NameWidth - gap * 2, header);
                Ui.Draw(g, "大小" + Suffix(1 + i * 2), Ui.Body, Ui.Muted, x + NameWidth, 0, SizeWidth - gap, header, 2);
                Ui.Draw(g, "修改时间" + Suffix(2 + i * 2), Ui.Body, Ui.Muted, x + half - TimeWidth, 0, TimeWidth - gap, header, 2);
                Ui.Fill(g, Ui.Border, x + NameWidth, gap, 1, header - 2 * gap);
                Ui.Fill(g, Ui.Border, x + half - TimeWidth, gap, 1, header - 2 * gap);
            }
            Ui.Draw(g, "状态", Ui.Small, Ui.Muted, half, 0, center, header, 1);
            Ui.Fill(g, Ui.Border, 0, header - 1, tree.Width, 1);
            if (rows.Count == 0)
            {
                Ui.Draw(g, empty, Ui.Body, Ui.Muted, gap, header + Ui.P(50), tree.Width - 2 * gap, Ui.P(40), 1);
                return;
            }
            int y = header;
            for (int i = scroll.Value; i < rows.Count && y < tree.Height; i++, y += height)
            {
                Row row = rows[i];
                Entry item = row.Item;
                bool active = selected.Contains(item);
                Color color;
                string state;
                switch (item.State)
                {
                    case Match.Same: color = Ui.Muted; state = "="; break;
                    case Match.Different: color = Ui.Red; state = "≠"; break;
                    case Match.LeftOnly: color = Ui.Blue; state = "仅左"; break;
                    case Match.RightOnly: color = Ui.Purple; state = "仅右"; break;
                    case Match.Conflict: color = Ui.Red; state = "冲突"; break;
                    default: color = Ui.Red; state = "错误"; break;
                }
                if (active || i % 2 != 0)
                    Ui.Fill(g, active ? Ui.Active : Ui.C(0xF8FAFC), 0, y, tree.Width, height);
                if (!active && item.State != Match.Same)
                    Ui.Fill(g, color == Ui.Red ? Ui.Rose : color == Ui.Blue ? Ui.C(0xECF3FF) : Ui.C(0xF5F0FC),
                        half, y, center, height);
                if (active) Ui.Fill(g, Ui.Teal, 0, y, Ui.P(3), height);
                if (i == cursor && tree.Focused)
                    Ui.Fill(g, Ui.Teal, 0, y + height - 1, tree.Width, 1);
                Ui.Draw(g, state, state.Length == 1 ? Ui.Bold : Ui.Small, color, half, y, center, height, 1);
                if (item.HasLeft) DrawSide(g, row, 0, y, color, true);
                if (item.HasRight) DrawSide(g, row, half + center, y, color, false);
            }
            Ui.Fill(g, Ui.Border, half, 0, 1, Math.Min(y, tree.Height));
            Ui.Fill(g, Ui.Border, half + center - 1, 0, 1, Math.Min(y, tree.Height));
        }

        void DrawSide(Graphics g, Row row, int x, int y, Color color, bool left)
        {
            Entry item = row.Item;
            int gap = Ui.P(8), indent = x + Indent(row);
            if (item.Children.Count > 0)
                Ui.Draw(g, expanded.Contains(item.Relative) ? "\uE70D" : "\uE76C", Ui.Icon, Ui.Muted,
                    indent + Ui.P(3), y, Ui.P(17), height, 1);
            string name = Path.GetFileName(left ? item.LeftPath : item.RightPath);
            int start = indent + Ui.P(21);
            Ui.Draw(g, item.Directory ? "\uED25" : "\uE7C3", Ui.Icon,
                item.Directory && item.State == Match.Same ? Ui.C(0xA57723) : color, start, y, Ui.P(19), height, 1);
            start += Ui.P(23);
            Ui.Draw(g, name, item.Directory ? Ui.Bold : Ui.Body, item.State == Match.Same ? Ui.Ink : color,
                start, y, x + NameWidth - start - gap, height);
            long size = left ? item.LeftSize : item.RightSize;
            DateTime date = left ? item.LeftTime : item.RightTime;
            if (date == default(DateTime)) return;
            string format = Half >= Ui.P(585) ? "yyyy-MM-dd HH:mm:ss" : Half >= Ui.P(440) ? "yyyy-MM-dd HH:mm" : "yyyy-MM-dd";
            string bytes = size.ToString("N0");
            if (bytes.Length > (SizeWidth > Ui.P(90) ? 12 : 9))
                bytes = size >= 1073741824 ? (size / 1073741824.0).ToString("0.0") + " GB" : (size / 1048576.0).ToString("0.0") + " MB";
            Ui.Draw(g, bytes, Ui.Small, color, x + NameWidth, y, SizeWidth - gap, height, 2);
            Ui.Draw(g, date.ToString(format), Ui.Small, color, x + Half - TimeWidth, y, TimeWidth - gap, height, 2);
        }
    }
}
