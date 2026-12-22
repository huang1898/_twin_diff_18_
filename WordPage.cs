using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TwinDiff
{
    // RichEdit does not include its text in WM_PRINT. Use its formatted
    // printing path so both Office views retain wrapped, highlighted text.
    internal sealed class ParagraphBox : RichTextBox
    {
        [StructLayout(LayoutKind.Sequential)]
        struct FormatRange
        {
            public IntPtr Hdc, Target;
            public Rectangle Bounds, Page;
            public int First, Last;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr SendMessage(IntPtr window, int message, IntPtr draw, ref FormatRange range);

        protected override void WndProc(ref Message m)
        {
            const int Print = 0x0317, PrintClient = 0x0318, Format = 0x0439;
            if ((m.Msg != Print && m.Msg != PrintClient) || m.WParam == IntPtr.Zero || TextLength == 0)
            {
                base.WndProc(ref m);
                return;
            }
            Rectangle bounds;
            using (var g = Graphics.FromHdc(m.WParam))
            {
                g.FillRectangle(Brushes.White, ClientRectangle);
                bounds = new Rectangle(0, 0, (int)(ClientSize.Width * 1440f / g.DpiX),
                    (int)(ClientSize.Height * 1440f / g.DpiY));
            }
            var range = new FormatRange {
                Hdc = m.WParam, Target = m.WParam, Bounds = bounds, Page = bounds,
                First = GetCharIndexFromPosition(Point.Empty), Last = -1
            };
            SendMessage(Handle, Format, new IntPtr(1), ref range);
            var release = Message.Create(Handle, Format, IntPtr.Zero, IntPtr.Zero);
            base.WndProc(ref release);
            m.Result = IntPtr.Zero;
        }
    }

    internal sealed class WordPage : ComparePage
    {
        sealed class Comparison
        {
            internal readonly string[][] Text = new string[2][];
            internal readonly bool[] Missing = new bool[2];
            internal DiffResult Result;
        }

        internal readonly CompareView View = new CompareView(true) { Syntax = false };
        internal DiffResult Result { get { return View.Result; } }
        readonly ToolStripButton[] filters = new ToolStripButton[4];
        readonly ToolStripButton previous, next, stop;
        readonly Bar search = new Bar { Dock = DockStyle.Top, Visible = false };
        readonly ToolStripTextBox query = new ToolStripTextBox { Font = Ui.Body, AutoSize = false, Width = Ui.P(265) };
        readonly ToolStripLabel message = new ToolStripLabel { ForeColor = Ui.Red };
        readonly Label[] labels = new Label[2];
        readonly RichTextBox[] paragraphs = new RichTextBox[2];
        readonly Font reading = new Font("Microsoft YaHei UI", 11f);
        readonly SplitContainer split = new SplitContainer {
            Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, BackColor = Ui.Border,
            FixedPanel = FixedPanel.Panel2, SplitterWidth = Ui.P(5), TabStop = false
        };
        CancellationTokenSource job;
        Comparison data;
        int displayed = -2;
        string displayedQuery = "";
        bool Ready { get { return !Busy && data != null; } }

        public WordPage(MainForm host, string left, string right) : base(host, left, right, false)
        {
            string[] titles = { "全部", "差别", "相同", "上下文" };
            for (int i = 0; i < filters.Length; i++)
            {
                int mode = i;
                filters[i] = Tools.Add(titles[i], null, delegate {
                    View.Filter(mode, View.Row);
                    View.Focus();
                }, i == 3 ? "差异和前后 3 段" : titles[i], i == 1 ? Ui.Red : Ui.Ink);
            }
            Tools.Sep();
            previous = Tools.Add("上一处", "\uE74A", () => View.Navigate(-1), "上一处差异   F7");
            next = Tools.Add("下一处", "\uE74B", () => View.Navigate(1), "下一处差异   F8");
            Tools.Sep();
            Tools.Add("查找", "\uE721", ShowSearch, "查找正文   Ctrl+F");
            Tools.Add("复制段落", "\uE8C8", View.Copy, "复制当前侧所选段落   Ctrl+C", Ui.Teal);
            Tools.Add("交换", "\uE8AB", Host.Swap, "交换左右   Ctrl+U");
            Tools.Add("重载", "\uE72C", Reload, "重新读取文档   F5");
            stop = Tools.Add("停止", "\uE711", Cancel, "停止读取和比较");
            Tools.Sep();
            Tools.Items.Add(new ToolStripLabel("Word 正文  ·  只读") { ForeColor = Ui.Muted });

            search.Items.Add(new ToolStripLabel("查找  "));
            search.Items.Add(query);
            search.Add("上一个", "\uE70E", () => Find(true), "Shift+F3");
            search.Add("下一个", "\uE70D", () => Find(false), "F3");
            search.Add("关闭", "\uE711", HideSearch, "Esc");
            search.Items.Add(message);
            query.TextChanged += delegate { View.Search = query.Text; View.Invalidate(); message.Text = ""; };
            query.KeyDown += (s, e) => {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Find(e.Shift); }
                if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; HideSearch(); }
            };

            var detail = new TableLayoutPanel {
                Dock = DockStyle.Fill, BackColor = Ui.Border, ColumnCount = 2, RowCount = 1
            };
            for (int i = 0; i < 2; i++)
            {
                detail.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
                var panel = new Panel {
                    Dock = DockStyle.Fill, BackColor = Ui.White, Margin = new Padding(i, 0, 0, 0),
                    Padding = new Padding(Ui.P(14), 0, Ui.P(12), Ui.P(9))
                };
                labels[i] = new Label {
                    Dock = DockStyle.Top, Height = Ui.P(34), ForeColor = i == 0 ? Ui.Blue : Ui.Purple,
                    Font = Ui.Bold, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true
                };
                paragraphs[i] = new ParagraphBox {
                    Dock = DockStyle.Fill, ReadOnly = true, DetectUrls = false, BorderStyle = BorderStyle.None,
                    WordWrap = true, BackColor = Ui.White, ForeColor = Ui.Ink, Font = reading,
                    ScrollBars = RichTextBoxScrollBars.Vertical, AccessibleName = (i == 0 ? "左" : "右") + "侧段落全文"
                };
                panel.Controls.AddRange(new Control[] { paragraphs[i], labels[i] });
                detail.Controls.Add(panel, i, 0);
            }
            split.Panel1.Controls.Add(View);
            split.Panel2.Controls.Add(detail);
            Body.Controls.AddRange(new Control[] { split, search });
            View.Changed = UpdateView;
            UpdateView();
        }

        void SizeDetails()
        {
            int h = split.ClientSize.Height - split.SplitterWidth;
            if (h >= Ui.P(190))
            {
                split.SplitterDistance = h - Math.Min(Ui.P(186), h / 3);
                split.Panel1MinSize = Ui.P(90);
                split.Panel2MinSize = Ui.P(60);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { Cancel(); reading.Dispose(); }
            base.Dispose(disposing);
        }

        public override void Cancel() { if (job != null) job.Cancel(); }
        public override void OnSelected() { if (Ready) View.Focus(); }

        static Comparison Read(string[] paths, CancellationToken token)
        {
            var d = new Comparison();
            for (int i = 0; i < 2; i++)
            {
                token.ThrowIfCancellationRequested();
                bool doc = String.Equals(Path.GetExtension(paths[i]), ".doc", StringComparison.OrdinalIgnoreCase);
                d.Text[i] = Office.Read<string[]>(paths[i], stream =>
                    doc ? WordReader.ReadDoc(stream, token) : WordReader.ReadDocx(stream, token), null);
                d.Missing[i] = d.Text[i] == null;
                if (d.Missing[i]) d.Text[i] = new string[0];
            }
            if (d.Missing[0] && d.Missing[1]) throw new IOException("两侧 Word 文档均不存在。");
            d.Result = Diff.Compare(d.Text[0], d.Text[1], new DiffOptions(), token);
            return d;
        }

        public override async void Reload()
        {
            Cancel();
            var request = job = new CancellationTokenSource();
            Stale=false;
            Busy = true;
            UpdateView();
            Notify("正在提取 Word 正文并比较段落…");
            try
            {
                var comparison = await Task.Run(() => Read(Paths, request.Token));
                if (IsDisposed || job != request) return;
                request.Token.ThrowIfCancellationRequested();
                if(data==null)SizeDetails();
                data = comparison;
                displayed = -2;
                Busy = false;
                View.SetData(data.Text[0], data.Text[1], data.Result, false, -1, false, false, false, false);
                if (Visible && Host.Current == this && !query.Focused) View.Focus();
                if(Stale&&Host.Current==this)Reload();
            }
            catch (Exception ex)
            {
                if (IsDisposed || job != request) return;
                Busy = false;
                UpdateView();
                bool stopped = ex is OperationCanceledException;
                Notify((stopped ? "已停止比较" : "读取失败    " + ex.Message) +
                    (data == null ? "" : "    |    仍显示上一次结果") + "    |    按 F5 重载");
                if (!stopped && Visible) Ui.Error(this, ex.Message);
            }
            finally
            {
                if (job == request) job = null;
                request.Dispose();
            }
        }

        void UpdateView()
        {
            stop.Enabled = Busy;
            View.Enabled = Ready;
            previous.Enabled = next.Enabled = Ready && Result.Blocks.Count > 0;
            for (int i = 0; i < filters.Length; i++)
            {
                filters[i].Enabled = Ready;
                filters[i].Checked = View.Mode == i;
            }
            if (!Ready) return;
            int row = View.Row;
            if (displayed != row || displayedQuery != View.Search)
            {
                displayed = row;
                displayedQuery = View.Search;
                var item = row < 0 ? null : Result.Rows[row];
                List<int[]> spans = item != null && item.Block >= 0 && item.Left >= 0 && item.Right >= 0
                    ? Diff.Highlights(data.Text[0][item.Left], data.Text[1][item.Right]) : null;
                Display(0, item == null ? -1 : item.Left, spans);
                Display(1, item == null ? -1 : item.Right, spans);
            }
            string status = Result.Blocks.Count == 0 ? "正文相同" :
                (View.Block < 0 ? Result.Blocks.Count + " 个差异区段" :
                    "第 " + (View.Block + 1) + " / " + Result.Blocks.Count + " 个差异区段");
            if (data.Missing[0] || data.Missing[1]) status = (data.Missing[0] ? "左" : "右") + "侧文档不存在";
            Notify(status + "    |    左侧 " + data.Text[0].Length.ToString("N0") + " 段    ·    右侧 " +
                data.Text[1].Length.ToString("N0") + " 段    |    只比较正文文字，不比较排版或图片    |    F7 / F8 跳转差异");
        }

        void Display(int side, int line, List<int[]> spans)
        {
            var box = paragraphs[side];
            string label = side == 0 ? "左侧" : "右侧";
            labels[side].Text = label + "    ·    " + (data.Missing[side] ? "文档不存在" :
                View.Row < 0 ? "没有可显示的段落" : line < 0 ? "此处没有对应段落" : "第 " + (line + 1) + " 段");
            string text = line < 0 ? "" : data.Text[side][line];
            box.Clear();
            box.ForeColor = line >= 0 && View.Block >= 0 && spans == null ? Ui.Red : Ui.Ink;
            box.Text = text;
            if (text.Length == 0) return;
            int focus = 0, offset = side * 2;
            if (spans != null)
            {
                if (spans.Count > 0) focus = spans[0][offset];
                foreach (var span in spans)
                {
                    if (span[offset + 1] == 0) continue;
                    box.Select(span[offset], span[offset + 1]);
                    box.SelectionBackColor = Ui.C(0xFFC9C8);
                    box.SelectionColor = Ui.C(0xAB2737);
                }
            }
            if (View.Search.Length != 0)
            {
                int hit = text.IndexOf(View.Search, StringComparison.OrdinalIgnoreCase);
                if (hit >= 0)
                {
                    focus = hit;
                    box.Select(hit, View.Search.Length);
                    box.SelectionBackColor = Ui.C(0xFFE47C);
                }
            }
            box.Select(focus, 0);
            box.ScrollToCaret();
        }

        void ShowSearch()
        {
            search.Visible = true;
            View.Search = query.Text;
            View.Invalidate();
            query.Focus();
            query.SelectAll();
        }
        void HideSearch()
        {
            search.Visible = false;
            View.Search = "";
            View.Invalidate();
            UpdateView();
            View.Focus();
        }
        void Find(bool back)
        {
            if (!Ready) return;
            if (query.TextLength == 0) { ShowSearch(); return; }
            search.Visible = true;
            message.Text = View.Find(query.Text, back) ? "" : "当前视图未找到匹配段落";
        }

        void GoTo()
        {
            if (!Ready) return;
            int side = View.Side;
            int count = data.Text[side].Length;
            if (count == 0) { Notify("当前侧没有可定位的段落。"); return; }
            using (var dialog = new Form {
                Text = "转到" + (side == 0 ? "左" : "右") + "侧段落", Font = Ui.Body,
                StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false,
                ClientSize = new Size(Ui.P(284), Ui.P(72)), AutoScaleMode = AutoScaleMode.None
            })
            {
                var number = new NumericUpDown { Minimum = 1, Maximum = count, Value = Math.Min(View.CurrentLine + 1, count) };
                number.SetBounds(Ui.P(18), Ui.P(23), Ui.P(135), Ui.P(26));
                var go = Ui.Button("转到", () => dialog.DialogResult = DialogResult.OK, true);
                go.Location = new Point(Ui.P(168), Ui.P(18));
                dialog.Controls.AddRange(new Control[] { number, go });
                dialog.AcceptButton = go;
                number.Select(0, number.Text.Length);
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                int row = Result.Rows.FindIndex(r => (side == 0 ? r.Left : r.Right) == (int)number.Value - 1);
                View.Filter(0, row);
                View.Focus();
            }
        }

        public override bool Command(Keys keys)
        {
            const Keys c = Keys.Control;
            switch (keys)
            {
                case c | Keys.F: ShowSearch(); return true;
                case c | Keys.G: GoTo(); return true;
                case Keys.Escape: if (search.Visible) HideSearch(); else if (Busy) Cancel(); else return false; return true;
                case Keys.F3: case Keys.Shift | Keys.F3: Find(keys != Keys.F3); return true;
                case Keys.F7: case Keys.F8: if (Ready) View.Navigate(keys == Keys.F7 ? -1 : 1); return true;
                case c | Keys.Add: case c | Keys.Oemplus: View.Zoom(1); return true;
                case c | Keys.Subtract: case c | Keys.OemMinus: View.Zoom(-1); return true;
                case c | Keys.D0: View.Zoom(0); return true;
            }
            if (query.Focused || split.Panel2.ContainsFocus) return false;
            return Ready && View.Key(keys);
        }
    }
}
