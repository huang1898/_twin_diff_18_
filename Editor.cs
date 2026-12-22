using System;
using System.Drawing;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace TwinDiff
{
    public static class Editor
    {
        public static bool Edit(IWin32Window owner, Document doc, int line)
        {
            if (doc == null) throw new ArgumentNullException("doc");
            if (doc.Binary) throw new InvalidOperationException("无法编辑二进制文件或超大文件。");
            using (var window = new EditWindow(doc, line))
                return window.ShowDialog(owner) == DialogResult.OK;
        }

        sealed class EditWindow : Form
        {
            static readonly Color Teal = Color.FromArgb(8, 125, 116);
            static readonly Color Navy = Color.FromArgb(32, 51, 76);
            static readonly string[] Endings = { "\r\n", "\n", "\r" };
            readonly Document doc;
            readonly RichTextBox code = new RichTextBox();
            readonly TextBox query = new TextBox(), replacement = new TextBox();
            readonly CheckBox matchCase = new CheckBox(), final = new CheckBox();
            readonly ComboBox encoding = new ComboBox(), eol = new ComboBox();
            readonly Label position = new Label(), info = new Label();
            readonly string original;
            readonly float scale;
            readonly Font uiFont = new Font("Microsoft YaHei UI", 9);
            readonly Font codeFont = new Font("Consolas", 11);
            bool syncing, applied;
            Button undo, redo;

            public EditWindow(Document document, int line)
            {
                doc = document;
                original = String.Join("\n", doc.Lines) + (doc.FinalNewline ? "\n" : "");
                Text = "编辑文本  ·  " + Path.GetFileName(doc.Path) + "  —  TwinDiff";
                StartPosition = FormStartPosition.CenterParent;
                ShowInTaskbar = false;
                ShowIcon = false;
                AutoScaleMode = AutoScaleMode.None;
                Font = uiFont;
                ForeColor = Navy;
                BackColor = Color.FromArgb(244, 247, 250);
                using (var graphics = CreateGraphics()) scale = graphics.DpiX / 96f;
                var area = Screen.FromControl(this).WorkingArea;
                MinimumSize = new Size(Math.Min(Px(690), area.Width), Math.Min(Px(440), area.Height));
                Size = new Size(Math.Min(Px(1120), area.Width * 95 / 100),
                                Math.Min(Px(780), area.Height * 93 / 100));
                Padding = new Padding(Px(12), Px(6), Px(12), Px(8));
                var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5 };
                layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                for (int i = 0; i < 5; i++)
                    layout.RowStyles.Add(i == 2 ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.AutoSize));
                Controls.Add(layout);

                var header = new Label { Text = doc.Path, AutoEllipsis = true, Dock = DockStyle.Fill,
                    MinimumSize = new Size(0, Px(28)), UseMnemonic = false, TextAlign = ContentAlignment.MiddleLeft };
                layout.Controls.Add(header, 0, 0);
                var bar = Bar();
                layout.Controls.Add(bar, 0, 1);
                undo = Command("撤销", delegate { code.Undo(); code.Focus(); });
                redo = Command("重做", delegate { code.Redo(); code.Focus(); });
                bar.Controls.AddRange(new Control[] {
                    undo, redo, Caption("查找"), Input(query), Command("下一个", delegate { Search(false); }),
                    Caption("替换为"), Input(replacement), Command("替换", ReplaceOne),
                    Command("全部替换", ReplaceAll), Option(matchCase, "区分大小写")
                });

                code.Dock = DockStyle.Fill;
                code.BackColor = Color.White;
                code.ForeColor = Navy;
                code.BorderStyle = BorderStyle.FixedSingle;
                code.Font = codeFont;
                code.WordWrap = false;
                code.AcceptsTab = true;
                code.DetectUrls = false;
                code.HideSelection = false;
                code.MaxLength = Int32.MaxValue;
                code.ScrollBars = RichTextBoxScrollBars.Both;
                code.Margin = new Padding(0, Px(5), 0, Px(5));
                layout.Controls.Add(code, 0, 2);
                code.Text = original;
                code.CreateControl();
                code.ClearUndo();
                if (code.Text != original)
                    throw new IOException("编辑器无法完整显示这个文件，已取消编辑。");

                var format = Bar();
                layout.Controls.Add(format, 0, 3);
                encoding.Items.AddRange(new object[] { "UTF-8", "UTF-8 BOM", "GB18030", "UTF-16 LE BOM",
                    "UTF-16 BE BOM", "UTF-16 LE", "UTF-16 BE", "UTF-32 LE BOM", "UTF-32 BE BOM", "Windows-1252" });
                encoding.SelectedItem = doc.EncodingName;
                eol.Items.AddRange(new object[] { "CRLF (Windows)", "LF (Unix)", "CR (Mac)" });
                eol.SelectedIndex = Array.IndexOf(Endings, doc.Eol);
                if (doc.MixedEol && doc.Eol == doc.OriginalEol)
                    eol.Items[eol.SelectedIndex] = "混合（保留）";
                format.Controls.AddRange(new Control[] {
                    Caption("保存编码"), Choice(encoding), Caption("换行符"), Choice(eol),
                    Option(final, "末尾换行"), Caption(position, ""), Caption(info, "")
                });
                info.ForeColor = Teal;
                var footer = Bar();
                footer.FlowDirection = FlowDirection.RightToLeft;
                layout.Controls.Add(footer, 0, 4);
                var ok = Command("应用修改  Ctrl+Enter", Apply);
                ok.BackColor = Teal;
                ok.ForeColor = Color.White;
                ok.FlatAppearance.BorderColor = Teal;
                footer.Controls.AddRange(new Control[] {
                    ok, Command("取消", Close), Caption("应用后返回比较视图，保存时才写入磁盘。")
                });
                final.CheckedChanged += delegate { SetEnding(); };
                code.SelectionChanged += delegate { UpdateStatus(); };
                code.TextChanged += delegate { info.Text = ""; UpdateStatus(); };
                Shown += delegate {
                    int offset = code.GetFirstCharIndexFromLine(Math.Max(0, Math.Min(line, doc.Lines.Length - 1)));
                    code.Focus();
                    code.Select(Math.Max(0, offset), 0);
                    code.ScrollToCaret();
                    UpdateStatus();
                };
                FormClosing += delegate(object sender, FormClosingEventArgs args) {
                    if (!applied && Changed() && MessageBox.Show(this, "放弃本次编辑的修改？", "取消编辑",
                            MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                        args.Cancel = true;
                };
            }

            protected override void Dispose(bool disposing)
            {
                base.Dispose(disposing);
                if (disposing) { uiFont.Dispose(); codeFont.Dispose(); }
            }

            int Px(int value) { return (int)Math.Round(value * scale); }
            FlowLayoutPanel Bar()
            {
                return new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Margin = Padding.Empty,
                                             Padding = new Padding(0, Px(2), 0, Px(2)) };
            }
            Button Command(string text, Action action)
            {
                var button = new Button { Text = text, AutoSize = true, FlatStyle = FlatStyle.Flat,
                    AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = Color.White,
                    Padding = new Padding(Px(5), 0, Px(5), 0), Margin = new Padding(Px(3)) };
                button.FlatAppearance.BorderColor = Color.FromArgb(198, 209, 221);
                button.Click += delegate { action(); };
                return button;
            }
            Label Caption(string text) { return Caption(new Label(), text); }
            Label Caption(Label label, string text)
            {
                label.Text = text;
                label.AutoSize = true;
                label.Anchor = AnchorStyles.Left;
                label.Margin = new Padding(Px(9), 0, Px(3), 0);
                return label;
            }
            CheckBox Option(CheckBox box, string title)
            {
                box.AutoSize = true;
                box.Text = title;
                box.Anchor = AnchorStyles.Left;
                box.Margin = new Padding(Px(10), 0, Px(6), 0);
                return box;
            }
            ComboBox Choice(ComboBox box)
            {
                box.DropDownStyle = ComboBoxStyle.DropDownList;
                box.Anchor = AnchorStyles.Left;
                box.Width = Px(148);
                return box;
            }
            TextBox Input(TextBox box)
            {
                box.Anchor = AnchorStyles.Left;
                box.Width = Px(158);
                return box;
            }

            void UpdateStatus()
            {
                int cursor = code.SelectionStart, line = code.GetLineFromCharIndex(cursor);
                position.Text = String.Format("行 {0:N0}    列 {1:N0}", line + 1, cursor - code.GetFirstCharIndexFromLine(line) + 1);
                undo.Enabled = code.CanUndo;
                redo.Enabled = code.CanRedo;
                int length = code.TextLength;
                syncing = true;
                final.Checked = length != 0 && code.GetFirstCharIndexFromLine(code.GetLineFromCharIndex(length)) == length;
                syncing = false;
            }

            void SetEnding()
            {
                if (syncing) return;
                int start = code.SelectionStart, length = code.SelectionLength;
                bool add = final.Checked;
                code.Select(code.TextLength - (add ? 0 : 1), add ? 0 : 1);
                code.SelectedText = add ? "\n" : "";
                code.Select(Math.Min(start, code.TextLength), Math.Min(length, Math.Max(0, code.TextLength - start)));
                UpdateStatus();
            }

            bool Changed()
            {
                return (string)encoding.SelectedItem != doc.EncodingName ||
                    Endings[eol.SelectedIndex] != doc.Eol || code.Text != original;
            }

            void Apply()
            {
                if (!Changed()) { Close(); return; }
                string text = code.Text;
                bool trailing = text.EndsWith("\n", StringComparison.Ordinal);
                string[] lines = text.Length == 0 ? new string[0] :
                    (trailing ? text.Substring(0, text.Length - 1) : text).Split('\n');
                doc.Lines = lines;
                doc.FinalNewline = trailing;
                doc.Eol = Endings[eol.SelectedIndex];
                doc.EncodingName = (string)encoding.SelectedItem;
                applied = true;
                DialogResult = DialogResult.OK;
            }

            StringComparison Comparison
            {
                get { return matchCase.Checked ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase; }
            }

            bool HasQuery()
            {
                if (query.TextLength != 0) return true;
                info.Text = "请先输入查找内容";
                query.Focus();
                return false;
            }

            void Search(bool backward)
            {
                if (!HasQuery()) return;
                string text = code.Text, term = query.Text;
                int start = code.SelectionStart;
                int hit;
                if (backward)
                {
                    hit = start == 0 ? -1 : text.LastIndexOf(term, start - 1, Comparison);
                    if (hit == -1) hit = text.LastIndexOf(term, Comparison);
                }
                else
                {
                    hit = text.IndexOf(term, start + code.SelectionLength, Comparison);
                    if (hit == -1) hit = text.IndexOf(term, Comparison);
                }
                info.Text = hit < 0 ? "未找到匹配内容" : "";
                if (hit < 0) return;
                code.Select(hit, term.Length);
                code.ScrollToCaret();
            }

            void ReplaceOne()
            {
                if (!HasQuery()) return;
                if (String.Equals(code.SelectedText, query.Text, Comparison))
                {
                    code.SelectedText = replacement.Text;
                    UpdateStatus();
                }
                Search(false);
            }

            void ReplaceAll()
            {
                if (!HasQuery()) return;
                string text = code.Text, term = query.Text, value = replacement.Text;
                var result = new StringBuilder(text.Length);
                int start = 0, count = 0, found;
                while ((found = text.IndexOf(term, start, Comparison)) >= 0)
                {
                    if ((long)result.Length + found - start + value.Length > FileStore.MaxTextBytes)
                    {
                        info.Text = "替换后的文本过大";
                        return;
                    }
                    result.Append(text, start, found - start).Append(value);
                    start = found + term.Length;
                    count++;
                }
                if (count == 0) { info.Text = "未找到匹配内容"; return; }
                result.Append(text, start, text.Length - start);
                int cursor = code.SelectionStart;
                code.SelectAll();
                code.SelectedText = result.ToString();
                code.Select(Math.Min(cursor, code.TextLength), 0);
                code.ScrollToCaret();
                info.Text = String.Format("已替换 {0:N0} 处", count);
                UpdateStatus();
            }

            protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
            {
                switch (keyData)
                {
                    case Keys.Control | Keys.Enter: Apply(); return true;
                    case Keys.Escape:
                        if (eol.DroppedDown || encoding.DroppedDown) break;
                        Close(); return true;
                    case Keys.Control | Keys.H:
                    case Keys.Control | Keys.F:
                        if (code.SelectionLength > 0 && code.SelectionLength < 1024 && !code.SelectedText.Contains("\n"))
                            query.Text = code.SelectedText;
                        var target = keyData == (Keys.Control | Keys.H) && query.TextLength != 0 ? replacement : query;
                        target.Focus();
                        target.SelectAll();
                        return true;
                    case Keys.F3: Search(false); return true;
                    case Keys.Shift | Keys.F3: Search(true); return true;
                    case Keys.Enter:
                        if (query.Focused) { Search(false); return true; }
                        if (replacement.Focused) { ReplaceOne(); return true; }
                        break;
                    case Keys.Control | Keys.Z:
                        if (code.Focused) { code.Undo(); UpdateStatus(); return true; }
                        break;
                    case Keys.Control | Keys.Y:
                        if (code.Focused) { code.Redo(); UpdateStatus(); return true; }
                        break;
                    case Keys.Control | Keys.V:
                    case Keys.Shift | Keys.Insert:
                        if (code.Focused)
                        {
                            var plain = DataFormats.GetFormat(DataFormats.UnicodeText);
                            if (code.CanPaste(plain)) code.Paste(plain);
                            return true;
                        }
                        break;
                }
                return base.ProcessCmdKey(ref msg, keyData);
            }
        }
    }
}
