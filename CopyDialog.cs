using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TwinDiff
{
    public static class CopyDialog
    {
        internal sealed class Item
        {
            internal string Source, Destination, Relative;
            internal bool Directory, Overwrite;
            internal long Size, OldSize;
            internal DateTime Time, OldTime;
        }

        internal sealed class Plan
        {
            internal readonly List<Item> Items = new List<Item>();
            internal string SourceRoot, TargetRoot;
            internal int Overwrites, Skipped, Folders;
        }

        public static bool Run(IWin32Window owner, string leftRoot, string rightRoot,
            IEnumerable<Entry> selected, bool toRight, string filter,
            Predicate<Entry> visible, Func<string, bool> cannotOverwrite)
        {
            try
            {
                var plan = Build(leftRoot, rightRoot, selected, toRight, filter, visible, cannotOverwrite);
                if (plan.Items.Count == 0)
                {
                    MessageBox.Show(owner, "所选范围内没有可复制的项目。请检查复制方向和筛选条件。" +
                        (plan.Skipped == 0 ? "" : "\n已跳过 " + plan.Skipped + " 个冲突或无法读取的项目。"),
                        "复制预览", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return false;
                }
                using (var dialog = new Preview(plan, toRight))
                {
                    dialog.ShowDialog(owner);
                    return dialog.Changed;
                }
            }
            catch (Exception error)
            {
                MessageBox.Show(owner, error.Message, "无法复制", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
        }

        static string Root(string path)
        {
            if (String.IsNullOrWhiteSpace(path)) throw new IOException("请先选择两个文件夹。");
            return Path.GetFullPath(path).TrimEnd('\\') + "\\";
        }

        internal static Plan Build(string leftRoot, string rightRoot, IEnumerable<Entry> selected,
            bool toRight, string filter, Predicate<Entry> visible, Func<string, bool> cannotOverwrite)
        {
            var plan = new Plan {
                SourceRoot = Root(toRight ? leftRoot : rightRoot),
                TargetRoot = Root(toRight ? rightRoot : leftRoot)
            };
            if (plan.SourceRoot.StartsWith(plan.TargetRoot, StringComparison.OrdinalIgnoreCase) ||
                plan.TargetRoot.StartsWith(plan.SourceRoot, StringComparison.OrdinalIgnoreCase))
                throw new IOException("左右文件夹相同或互相包含，不能在它们之间复制。");

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var pending = new Queue<Entry>(selected);
            while (pending.Count != 0)
            {
                Entry entry = pending.Dequeue();
                if (!seen.Add(entry.Relative)) continue;
                // A parent can carry the error status of just one child.
                if (entry.Directory && entry.Children.Count != 0 && entry.State != Match.Conflict)
                {
                    foreach (var child in entry.Children) pending.Enqueue(child);
                    continue;
                }
                if (entry.State == Match.Conflict || entry.State == Match.Error)
                {
                    plan.Skipped++;
                    continue;
                }
                if (entry.State == Match.Same || !(toRight ? entry.HasLeft : entry.HasRight) ||
                    !FolderScan.Fits(entry.Relative, filter) || (visible != null && !visible(entry))) continue;
                var item = new Item {
                    Relative = entry.Relative, Directory = entry.Directory,
                    Source = Path.GetFullPath(toRight ? entry.LeftPath : entry.RightPath),
                    Destination = Path.GetFullPath(toRight ? entry.RightPath : entry.LeftPath),
                    Overwrite = toRight ? entry.HasRight : entry.HasLeft,
                    Size = toRight ? entry.LeftSize : entry.RightSize,
                    OldSize = toRight ? entry.RightSize : entry.LeftSize,
                    Time = toRight ? entry.LeftTime : entry.RightTime,
                    OldTime = toRight ? entry.RightTime : entry.LeftTime
                };
                if (!String.Equals(item.Source, plan.SourceRoot + item.Relative, StringComparison.OrdinalIgnoreCase) ||
                    !String.Equals(item.Destination, plan.TargetRoot + item.Relative, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("比较路径已更改，请先刷新。");
                if (cannotOverwrite != null && cannotOverwrite(item.Source))
                    throw new IOException("源文件有尚未保存的修改，请先处理后再复制。\n" + item.Source);
                if (cannotOverwrite != null && cannotOverwrite(item.Destination))
                    throw new IOException("目标文件有尚未保存的修改，请先处理后再复制。\n" + item.Destination);
                if (item.Overwrite) plan.Overwrites++;
                if (item.Directory) plan.Folders++;
                plan.Items.Add(item);
            }
            plan.Items.Sort((x, y) => StringComparer.OrdinalIgnoreCase.Compare(x.Relative, y.Relative));
            return plan;
        }

        static void Verify(string path, bool exists, bool directory, long size, DateTime time)
        {
            FileAttributes? attrs = null;
            try { attrs = File.GetAttributes(path); }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            if (exists == attrs.HasValue)
            {
                if (!exists) return;
                if ((attrs.Value & FileAttributes.ReparsePoint) == 0 &&
                    directory == ((attrs.Value & FileAttributes.Directory) != 0) &&
                    File.GetLastWriteTime(path) == time && (directory || new FileInfo(path).Length == size)) return;
            }
            throw new IOException("比较后项目已发生变化，请刷新后再复制。\n" + path);
        }

        internal static void Execute(Plan plan, CancellationToken token, Action<int, string> progress)
        {
            // Validate the entire selection first so a stale last item cannot cause a partial batch.
            token.ThrowIfCancellationRequested();
            if (!Directory.Exists(plan.SourceRoot) || !Directory.Exists(plan.TargetRoot))
                throw new IOException("源文件夹或目标文件夹已不存在，请刷新后再试。");
            foreach (Item item in plan.Items)
            {
                token.ThrowIfCancellationRequested();
                Verify(item.Source, true, item.Directory, item.Size, item.Time);
                Verify(item.Destination, item.Overwrite, item.Directory, item.OldSize, item.OldTime);
            }
            int completed = 0;
            foreach (Item item in plan.Items)
            {
                token.ThrowIfCancellationRequested();
                if (item.Directory)
                {
                    Verify(item.Source, true, true, item.Size, item.Time);
                    Verify(item.Destination, false, true, 0, default(DateTime));
                    FileStore.EnsureDirectory(item.Destination);
                }
                else FileStore.CopyChecked(item.Source, item.Destination, item.Size, item.Time,
                    item.Overwrite, item.OldSize, item.OldTime);
                completed++;
                if (progress != null) progress(completed, item.Relative);
            }
        }

        internal sealed class Preview : Form
        {
            readonly Plan plan;
            readonly Label summary, note;
            readonly Button start, cancel;
            readonly ProgressBar progress;
            readonly CancellationTokenSource stop = new CancellationTokenSource();
            bool running;
            int completed;
            internal bool Changed { get { return completed != 0; } }
            const AnchorStyles Across = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            const AnchorStyles BottomRight = AnchorStyles.Bottom | AnchorStyles.Right;

            internal Preview(Plan plan, bool toRight)
            {
                this.plan = plan;
                Text = "复制预览  ·  TwinDiff";
                Font = new Font("Microsoft YaHei UI", 9);
                AutoScaleDimensions = new SizeF(96, 96);
                AutoScaleMode = AutoScaleMode.Dpi;
                ForeColor = Color.FromArgb(32, 51, 76);
                BackColor = Color.White;
                ClientSize = new Size(704, 470);
                MinimumSize = new Size(600, 430);
                StartPosition = FormStartPosition.CenterParent;
                MinimizeBox = ShowInTaskbar = ShowIcon = false;
                summary = new Label {
                    Text = String.Format("{0}     新建 {1:N0} 个文件，覆盖 {2:N0} 个文件，创建 {3:N0} 个空文件夹",
                        toRight ? "左 → 右" : "右 → 左", plan.Items.Count - plan.Overwrites - plan.Folders,
                        plan.Overwrites, plan.Folders), Font = new Font(Font, FontStyle.Bold),
                    Bounds = new Rectangle(18, 14, 668, 24), AutoEllipsis = true, Anchor = Across
                };
                Controls.Add(summary);
                AddPath("来源", plan.SourceRoot, 41);
                AddPath("目标", plan.TargetRoot, 68);

                var list = new ListView {
                    View = View.Details, BorderStyle = BorderStyle.FixedSingle, FullRowSelect = true,
                    HeaderStyle = ColumnHeaderStyle.Nonclickable, HideSelection = false, ShowItemToolTips = true,
                    Bounds = new Rectangle(18, 100, 668, 251), Anchor = Across | AnchorStyles.Bottom,
                    VirtualMode = true, ForeColor = ForeColor
                };
                list.Columns.Add("操作", 100);
                list.Columns.Add("相对路径", 430);
                list.Columns.Add("源大小 (字节)", 116, HorizontalAlignment.Right);
                list.RetrieveVirtualItem += delegate(object sender, RetrieveVirtualItemEventArgs args) {
                    var item = plan.Items[args.ItemIndex];
                    args.Item = new ListViewItem(new[] { item.Directory ? "创建文件夹" : item.Overwrite ? "覆盖" : "新建",
                        item.Relative, item.Directory ? "—" : item.Size.ToString("N0") }) {
                        ToolTipText = item.Source + "\n→ " + item.Destination,
                        ForeColor = item.Overwrite ? Color.FromArgb(172, 72, 24) : ForeColor
                    };
                };
                list.VirtualListSize = plan.Items.Count;
                list.Resize += delegate { list.Columns[1].Width = Math.Max(120,
                    list.ClientSize.Width - list.Columns[0].Width - list.Columns[2].Width - SystemInformation.VerticalScrollBarWidth - 2); };
                Controls.Add(list);
                note = new Label {
                    Bounds = new Rectangle(18, 359, 668, 47), Anchor = BottomRight | AnchorStyles.Left,
                    BackColor = Color.FromArgb(244, 247, 250), Padding = new Padding(8, 4, 8, 4),
                    Text = (plan.Skipped == 0 ? "" : "已跳过 " + plan.Skipped + " 个冲突或无法读取的项目。") +
                        "仅复制以上项目，保留目标端的其他文件。\n覆盖前备份至 " + FileStore.BackupDirectory,
                    AutoEllipsis = true, UseMnemonic = false
                };
                progress = new ProgressBar { Bounds = new Rectangle(18, 427, 390, 14),
                    Maximum = plan.Items.Count, Visible = false, Anchor = BottomRight | AnchorStyles.Left };
                start = MakeButton(toRight ? "复制到右侧" : "复制到左侧", 454, true);
                cancel = MakeButton("取消", 576, false);
                Controls.AddRange(new Control[] { note, progress, start, cancel });
                // Keep the default on Cancel. Starting a batch always requires explicit confirmation.
                AcceptButton = CancelButton = cancel;
                cancel.DialogResult = DialogResult.None;
                cancel.Click += delegate { if (running) StopAfterCurrent(); else Close(); };
                start.Click += Start;
                FormClosing += delegate(object sender, FormClosingEventArgs e) {
                    if (running) { e.Cancel = true; StopAfterCurrent(); }
                };
                FormClosed += delegate { stop.Dispose(); };
            }

            void AddPath(string name, string path, int y)
            {
                Controls.Add(new Label { Text = name, Bounds = new Rectangle(18, y, 44, 23) });
                Controls.Add(new TextBox { Text = path, Bounds = new Rectangle(65, y, 620, 23),
                    Anchor = Across, ReadOnly = true, BorderStyle = BorderStyle.None, BackColor = Color.White,
                    ForeColor = ForeColor, TabStop = false });
            }

            Button MakeButton(string text, int x, bool primary)
            {
                var button = new Button {
                    Text = text, FlatStyle = FlatStyle.Flat, Anchor = BottomRight, Bounds = new Rectangle(x, 417, 110, 34),
                    BackColor = primary ? Color.FromArgb(8, 125, 116) : Color.White,
                    ForeColor = primary ? Color.White : ForeColor
                };
                button.FlatAppearance.BorderColor = primary ? button.BackColor : Color.FromArgb(191, 204, 218);
                return button;
            }

            void StopAfterCurrent()
            {
                stop.Cancel();
                cancel.Enabled = false;
                note.Text = "正在停止，将保留已完成的项目。";
            }

            async void Start(object sender, EventArgs args)
            {
                if (running) return;
                running = true;
                start.Enabled = false;
                cancel.Text = "停止复制";
                progress.Visible = true;
                note.Text = "正在检查文件是否有变化…";
                var clock = System.Diagnostics.Stopwatch.StartNew();
                try
                {
                    await Task.Run(() => Execute(plan, stop.Token, (n, name) => {
                        completed = n;
                        if (clock.ElapsedMilliseconds < 100 && n != plan.Items.Count) return;
                        clock.Restart();
                        BeginInvoke(new Action(delegate {
                            if (!running || stop.IsCancellationRequested) return;
                            progress.Value = n;
                            note.Text = String.Format("已复制 {0:N0} / {1:N0}\n{2}", n, plan.Items.Count, name);
                        }));
                    }));
                }
                catch (OperationCanceledException)
                {
                    MessageBox.Show(this, "已停止，已完成 " + completed + " 个项目。", Text,
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                catch (Exception error)
                {
                    MessageBox.Show(this, "复制中断，已完成 " + completed + " 个项目。\n" + error.Message,
                        Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
                finally { running = false; Close(); }
            }
        }
    }
}
