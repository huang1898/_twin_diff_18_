using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace TwinDiff
{
    internal sealed class HomePage : UserControl
    {
        readonly MainForm host;
        readonly Button[] modes = new Button[2], browse = new Button[2];
        readonly TextBox[] paths = new TextBox[2];
        readonly string[,] saved = new string[2, 2];
        readonly Button swap, compare, clear;
        readonly RecentList recent;
        readonly ToolTip tips = new ToolTip();
        readonly Rectangle[] fields = new Rectangle[2];
        Rectangle card;
        bool folder;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr SendMessage(IntPtr handle, int message, IntPtr wParam, string text);

        public HomePage(MainForm host, bool folder, string initialPath)
        {
            this.host = host;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Ui.Surface;
            ForeColor = Ui.Ink;
            Font = Ui.Body;
            DoubleBuffered = true;
            ResizeRedraw = true;
            SuspendLayout();
            modes[0] = Ui.Button(" 文件夹比较", () => Switch(true));
            modes[1] = Ui.Button(" 文件比较", () => Switch(false));
            for (int i = 0; i < 2; i++)
            {
                int side = i;
                modes[i].TabIndex = 5 + i;
                modes[i].TextImageRelation = TextImageRelation.ImageBeforeText;
                var path = paths[i] = new TextBox {
                    Font = Ui.Body, BackColor = Ui.White, ForeColor = Ui.Ink,
                    BorderStyle = BorderStyle.None, AccessibleName = i == 0 ? "左侧路径" : "右侧路径",
                    TabIndex = i, AutoCompleteMode = AutoCompleteMode.Suggest,
                    AutoCompleteSource = AutoCompleteSource.FileSystem
                };
                path.HandleCreated += delegate { SetHint(side); };
                path.GotFocus += delegate { Invalidate(fields[side]); };
                path.LostFocus += delegate { Invalidate(fields[side]); };
                path.KeyDown += (s,e) => {
                    if (e.KeyData == Keys.Enter) { e.SuppressKeyPress = true; Compare(); }
                };
                browse[i] = Ui.Button("浏览…", () => Pick(side));
                browse[i].TabIndex = 3 + side;
                browse[i].AccessibleName = "浏览" + path.AccessibleName;
                browse[i].FlatAppearance.BorderSize = 0;
                browse[i].ForeColor = Ui.Teal;
                tips.SetToolTip(browse[i], i == 0 ? "选择左侧路径  Alt+←" : "选择右侧路径  Alt+→");
                Controls.AddRange(new Control[] { modes[i], path, browse[i] });
                EnableDrop(path, i);
                EnableDrop(browse[i], i);
            }
            swap = Ui.Button("交换", Swap);
            swap.TabIndex = 7;
            swap.Image = Ui.Glyph("\uE8AB", Ui.Muted);
            swap.TextImageRelation = TextImageRelation.ImageAboveText;
            tips.SetToolTip(swap, "交换左右两侧  Ctrl+U");
            compare = Ui.Button("开始比较   →", Compare, true);
            compare.TabIndex = 2;
            clear = Ui.Button("清空记录", host.ClearRecent);
            clear.FlatAppearance.BorderSize = 0;
            clear.BackColor = Ui.Surface;
            clear.ForeColor = Ui.Muted;
            clear.TabIndex = 9;
            clear.FlatAppearance.MouseOverBackColor = Ui.Border;
            recent = new RecentList { TabIndex = 8 };
            recent.MouseDoubleClick += (s,e) => {
                if (e.Button == MouseButtons.Left && recent.IndexFromPoint(e.Location) >= 0) OpenRecent();
            };
            recent.KeyDown += (s,e) => {
                if (e.KeyData == Keys.Enter) { e.SuppressKeyPress = true; OpenRecent(); }
            };
            Controls.AddRange(new Control[] { swap, compare, clear, recent });
            EnableDrop(this, -1);
            EnableDrop(recent, -1);
            Switch(folder);
            SetPaths(initialPath, "");
            RefreshRecent();
            ResumeLayout(true);
        }

        void EnableDrop(Control control, int side)
        {
            control.AllowDrop = true;
            control.DragEnter += Ui.Drag;
            control.DragDrop += (s,e) => {
                var names = Ui.Drop(e);
                if (names.Length == 0) return;
                if (names.Length > 2) { Ui.Error(this, "一次最多拖入两个文件或两个文件夹。"); return; }
                Switch(Directory.Exists(names[0]));
                if (names.Length == 2) { SetPaths(names[0], names[1]); Compare(); }
                else
                {
                    int at = side;
                    if (at < 0)
                    {
                        Point location = PointToClient(new Point(e.X, e.Y));
                        at = fields[1].Contains(location) || (!fields[0].Contains(location) &&
                            paths[0].TextLength > 0 && paths[1].TextLength == 0) ? 1 : 0;
                    }
                    paths[at].Text = names[0];
                    paths[1 - at].Focus();
                }
            };
        }

        void SetHint(int side)
        {
            if (paths[side].IsHandleCreated)
                SendMessage(paths[side].Handle, 0x1501, new IntPtr(1),
                    "输入或拖入" + (side == 0 ? "左侧" : "右侧") + (folder ? "文件夹路径" : "文件路径"));
        }

        void Switch(bool useFolders)
        {
            int old = folder ? 0 : 1;
            int active = useFolders ? 0 : 1;
            folder = useFolders;
            for (int i = 0; i < 2; i++)
            {
                if (old != active)
                {
                    saved[old,i] = paths[i].Text;
                    paths[i].Text = saved[active,i] ?? "";
                }
                SetHint(i);
                var b = modes[i];
                b.BackColor = i == active ? Ui.Active : Ui.White;
                b.ForeColor = i == active ? Ui.Teal : Ui.Muted;
                b.FlatAppearance.BorderColor = i == active ? Ui.Teal : Ui.Border;
                b.FlatAppearance.MouseOverBackColor = i == active ? Ui.Active : Ui.Surface;
                b.Font = i == active ? Ui.Bold : Ui.Body;
                if (b.Image != null) b.Image.Dispose();
                b.Image = Ui.Glyph(i == 0 ? "\uED25" : "\uE7C3", b.ForeColor);
            }
            Invalidate();
        }

        public void SetPaths(string left, string right)
        {
            string first = String.IsNullOrWhiteSpace(left) ? right : left;
            if (Directory.Exists(first)) Switch(true);
            else if (File.Exists(first)) Switch(false);
            paths[0].Text = left ?? "";
            paths[1].Text = right ?? "";
        }

        static string Clean(TextBox path) { return path.Text.Trim().Trim('"'); }

        void Compare()
        {
            string left = Clean(paths[0]), right = Clean(paths[1]);
            if (left.Length == 0 && right.Length == 0) { Choose(folder); return; }
            if (left.Length == 0 || right.Length == 0)
            {
                int side = left.Length == 0 ? 0 : 1;
                paths[side].Focus();
                if (Pick(side)) host.Open(Clean(paths[0]), Clean(paths[1]));
                return;
            }
            host.Open(left, right);
        }

        bool Pick(int side)
        {
            string path = Clean(paths[side]);
            if (path.Length == 0) path = Clean(paths[1 - side]);
            string choice = Ui.Pick(this, folder, path, "选择" + (side == 0 ? "左侧" : "右侧") +
                (folder ? "文件夹" : "文件"));
            if (choice == null) return false;
            paths[side].Text = choice;
            if (Clean(paths[1 - side]).Length == 0) paths[1 - side].Focus();
            else compare.Focus();
            return true;
        }

        public void Choose(bool folder)
        {
            Switch(folder);
            if (Pick(0) && Pick(1)) Compare();
        }

        void Swap()
        {
            string left = paths[0].Text;
            paths[0].Text = paths[1].Text;
            paths[1].Text = left;
        }

        public bool Command(Keys keys)
        {
            if (keys == (Keys.Alt | Keys.Left)) Pick(0);
            else if (keys == (Keys.Alt | Keys.Right)) Pick(1);
            else if (keys == (Keys.Control | Keys.U)) Swap();
            else if (keys == Keys.Enter && recent.Focused) OpenRecent();
            else if (keys == Keys.Enter && (paths[0].Focused || paths[1].Focused || compare.Focused)) Compare();
            else return false;
            return true;
        }

        public void RefreshRecent()
        {
            recent.BeginUpdate();
            recent.Items.Clear();
            foreach (var pair in host.Recent)
                if (pair != null && pair.Length >= 2 && !String.IsNullOrEmpty(pair[0]) && !String.IsNullOrEmpty(pair[1]))
                    recent.Items.Add(new Session(pair[0], pair[1]));
            recent.EndUpdate();
            recent.Visible = clear.Visible = recent.Items.Count > 0;
            PerformLayout();
            Invalidate();
        }

        void OpenRecent()
        {
            var session = recent.SelectedItem as Session;
            if (session != null) host.Open(session.Left, session.Right);
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (recent == null) return;
            int width = Math.Max(Ui.P(420), Math.Min(Ui.P(938), Width - Ui.P(74)));
            int x = (Width - width) / 2;
            int top = Math.Max(Ui.P(16), Math.Min(Ui.P(78), (Height - Ui.P(360)) / 7));
            int modeWidth = Ui.P(125);
            for (int i = 0; i < 2; i++)
                modes[i].SetBounds(x + width - (2 - i) * modeWidth + (i == 0 ? 0 : Ui.P(5)),
                    top, modeWidth - (i == 0 ? 0 : Ui.P(5)), Ui.P(36));
            card = new Rectangle(x, top + Ui.P(54), width, Ui.P(208));
            for (int i = 0; i < 2; i++)
            {
                var field = fields[i] = new Rectangle(x + Ui.P(24), card.Top + Ui.P(23 + 57 * i),
                    width - Ui.P(118), Ui.P(43));
                int h = paths[i].PreferredHeight;
                paths[i].SetBounds(field.X + Ui.P(70), field.Y + (field.Height - h) / 2,
                    field.Width - Ui.P(165), h);
                browse[i].SetBounds(field.Right - Ui.P(80), field.Top + 2, Ui.P(80) - 2, field.Height - 4);
            }
            swap.SetBounds(card.Right - Ui.P(82), fields[0].Top, Ui.P(58), fields[1].Bottom - fields[0].Top);
            compare.SetBounds(card.Right - Ui.P(174), card.Bottom - Ui.P(60), Ui.P(150), Ui.P(38));
            clear.SetBounds(card.Right - Ui.P(88), card.Bottom + Ui.P(21), Ui.P(88), Ui.P(30));
            int y = card.Bottom + Ui.P(60);
            int rows = Math.Max(1, Math.Min(recent.Items.Count, (Height - y - Ui.P(18)) / recent.ItemHeight));
            recent.SetBounds(x + 1, y, width - 2, rows * recent.ItemHeight);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            Ui.Draw(g, "新建比较", Ui.Title, Ui.Ink, card.Left, modes[0].Top, Ui.P(180), modes[0].Height);
            Ui.Fill(g, Ui.Border, card.X, card.Y, card.Width, card.Height);
            Ui.Fill(g, Ui.White, card.X + 1, card.Y + 1, card.Width - 2, card.Height - 2);
            for (int i = 0; i < 2; i++)
            {
                var f = fields[i];
                int border = paths[i].Focused ? Ui.P(2) : 1;
                Ui.Fill(g, paths[i].Focused ? Ui.Teal : Ui.Border, f.X, f.Y, f.Width, f.Height);
                Ui.Fill(g, Ui.White, f.X + border, f.Y + border, f.Width - 2 * border, f.Height - 2 * border);
                Ui.Fill(g, i == 0 ? Ui.C(0xEAF1FD) : Ui.C(0xF1EDFB),
                    f.X + border, f.Y + border, Ui.P(56) - border, f.Height - 2 * border);
                Ui.Draw(g, i == 0 ? "左侧" : "右侧", Ui.Bold, i == 0 ? Ui.Blue : Ui.Purple,
                    f.X, f.Y, Ui.P(56), f.Height, 1);
                Ui.Fill(g, Ui.Border, browse[i].Left - 1, f.Y + Ui.P(10), 1, f.Height - Ui.P(20));
            }
            Ui.Draw(g, "\uE896", Ui.Icon, Ui.Muted, fields[0].X, compare.Top, Ui.P(22), compare.Height, 1);
            Ui.Draw(g, "也可同时拖入两个" + (folder ? "文件夹" : "文件") + "，直接开始比较。",
                Ui.Body, Ui.Muted, fields[0].X + Ui.P(28), compare.Top, card.Width - Ui.P(240), compare.Height);
            bool hasRecent = recent.Items.Count > 0;
            Ui.Draw(g, hasRecent ? "最近比较" : "快捷键", Ui.Bold, Ui.Ink, card.X, clear.Top, Ui.P(80), clear.Height);
            if (hasRecent)
            {
                Ui.Draw(g, "双击重新打开", Ui.Small, Ui.Muted, card.X + Ui.P(72), clear.Top, Ui.P(180), clear.Height);
                Ui.Fill(g, Ui.Border, card.X, recent.Top - 1, card.Width, recent.Height + 2);
            }
            else
            {
                string[] keys = { "Alt + ←", "Alt + →", "Ctrl + U", "Enter" };
                string[] info = { "选择左侧", "选择右侧", "交换左右", "开始比较" };
                Ui.Fill(g, Ui.Border, card.X, recent.Top - 1, card.Width, 1);
                for (int i = 0; i < keys.Length; i++)
                {
                    int x = card.X + i * card.Width / 4, y = recent.Top + Ui.P(15);
                    Ui.Fill(g, Ui.Border, x, y, Ui.P(68), Ui.P(26));
                    Ui.Fill(g, Ui.White, x + 1, y + 1, Ui.P(68) - 2, Ui.P(26) - 2);
                    Ui.Draw(g, keys[i], Ui.Small, Ui.Ink, x, y, Ui.P(68), Ui.P(26), 1);
                    Ui.Draw(g, info[i], Ui.Body, Ui.Muted, x + Ui.P(78), y, Ui.P(90), Ui.P(26));
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && swap != null)
            {
                tips.Dispose();
                swap.Image.Dispose();
                foreach (var mode in modes) mode.Image.Dispose();
            }
            base.Dispose(disposing);
        }

        sealed class Session
        {
            internal readonly string Left, Right;
            internal readonly bool Folder;
            internal Session(string left, string right)
            {
                Left = left;
                Right = right;
                // Avoid accessing remote folders just to show an icon.
                Folder = left.StartsWith(@"\\") ? !Path.HasExtension(left) : Directory.Exists(left);
            }
            public override string ToString() { return Left + " ↔ " + Right; }
        }

        sealed class RecentList : ListBox
        {
            int hover = -1;
            internal RecentList()
            {
                AccessibleName = "最近比较";
                BorderStyle = BorderStyle.None;
                IntegralHeight = false;
                DrawMode = DrawMode.OwnerDrawFixed;
                ItemHeight = Ui.P(62);
                BackColor = Ui.White;
                Cursor = Cursors.Hand;
            }
            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                int index = IndexFromPoint(e.Location);
                if (hover != index) { hover = index; Invalidate(); }
            }
            protected override void OnMouseLeave(EventArgs e)
            {
                hover = -1;
                Invalidate();
                base.OnMouseLeave(e);
            }
            protected override void OnDrawItem(DrawItemEventArgs e)
            {
                if (e.Index < 0 || e.Index >= Items.Count) return;
                var pair = (Session)Items[e.Index];
                var r = e.Bounds;
                var g = e.Graphics;
                bool selected = (e.State & DrawItemState.Selected) != 0;
                Ui.Fill(g, selected ? Ui.Active : hover == e.Index ? Ui.C(0xF8FBFD) : Ui.White, r.X, r.Y, r.Width, r.Height);
                if (e.Index > 0) Ui.Fill(g, Ui.Border, r.X, r.Y, r.Width, 1);
                Ui.Draw(g, pair.Folder ? "\uED25" : "\uE7C3", Ui.Icon, pair.Folder ? Ui.Teal : Ui.Blue,
                    Ui.P(12), r.Top, Ui.P(32), r.Height, 1);
                int half = (r.Width - Ui.P(88)) / 2;
                for (int i = 0; i < 2; i++)
                {
                    int x = Ui.P(52) + i * half;
                    string path = i == 0 ? pair.Left : pair.Right;
                    Ui.Draw(g, Ui.Leaf(path), Ui.Bold, Ui.Ink, x, r.Top + Ui.P(8), half - Ui.P(46), Ui.P(22));
                    Ui.Draw(g, path, Ui.Small, Ui.Muted, x, r.Top + Ui.P(30), half - Ui.P(46), Ui.P(22));
                }
                Ui.Draw(g, "↔", Ui.Body, Ui.Muted, Ui.P(13) + half, r.Top, Ui.P(22), r.Height, 1);
                Ui.Draw(g, "\uE76C", Ui.Icon, Ui.Muted, r.Right - Ui.P(42), r.Top, Ui.P(32), r.Height, 1);
            }
        }
    }
}
