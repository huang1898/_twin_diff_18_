using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace TwinDiff
{
    internal static class MergeDialog
    {
        public static string[] Resolve(IWin32Window owner, List<MergePart> parts, string basePath,
            string leftPath, string rightPath, bool toRight)
        {
            using (var form = new Resolver(parts, basePath, leftPath, rightPath, toRight))
                return form.ShowDialog(owner) == DialogResult.OK ? form.Result : null;
        }

        sealed class Resolver : Form
        {
            readonly List<MergePart> parts;
            readonly List<MergePart> conflicts;
            readonly int[] choices;
            readonly Font code = new Font("Consolas", 10.5f);
            readonly ToolTip tips = new ToolTip();
            readonly Label title, target, status, note;
            readonly Label[] sources = new Label[3];
            readonly RichTextBox[] fragments = new RichTextBox[3];
            readonly Button[] buttons = new Button[4];
            readonly Button previous, next, back, proceed, cancel;
            readonly RichTextBox preview;
            int current, resolved;
            bool reviewing;
            internal string[] Result;

            internal Resolver(List<MergePart> parts, string basePath, string leftPath,
                string rightPath, bool toRight)
            {
                this.parts = parts;
                conflicts = parts.FindAll(p => p.Conflict);
                choices = new int[conflicts.Count];
                Text = "三方合并  ·  TwinDiff";
                ShowInTaskbar = ShowIcon = MinimizeBox = false;
                StartPosition = FormStartPosition.CenterParent;
                Font = Ui.Body;
                ForeColor = Ui.Ink;
                BackColor = Ui.Surface;
                AutoScaleMode = AutoScaleMode.None;
                DoubleBuffered = true;
                var area = Screen.FromControl(this).WorkingArea;
                MinimumSize = new Size(Math.Min(area.Width, Ui.P(770)), Math.Min(area.Height, Ui.P(440)));
                Size = new Size(Math.Min(area.Width * 95 / 100, Ui.P(1290)),
                    Math.Min(area.Height * 92 / 100, Ui.P(735)));
                SuspendLayout();
                title = Caption("", Ui.Ink, Ui.Title);
                target = Caption("将应用到" + (toRight ? "右侧    " + rightPath : "左侧    " + leftPath),
                    Ui.Teal, Ui.Bold);
                tips.SetToolTip(target, target.Text);
                status = Caption("", Ui.Muted, Ui.Bold);
                note = Caption("只应用到编辑区。检查结果后按 Ctrl+S 保存。", Ui.Muted, Ui.Body);
                previous = Ui.Button("← 上一处", () => Navigate(-1));
                next = Ui.Button("下一处 →", () => Navigate(1));
                tips.SetToolTip(previous, "上一个冲突  F7");
                tips.SetToolTip(next, "下一个冲突  F8");
                string[] paths = { leftPath, basePath, rightPath };
                string[] labels = { "左侧", "基准", "右侧" };
                Color[] colors = { Ui.Blue, Ui.Muted, Ui.Purple };
                for (int i = 0; i < 3; i++)
                {
                    sources[i] = Caption(labels[i] + "    " + paths[i], colors[i], Ui.Bold);
                    tips.SetToolTip(sources[i], paths[i]);
                    fragments[i] = CodeBox(labels[i] + "冲突内容");
                }
                string[] names = { "采用左侧", "采用基准", "采用右侧", "同时保留（先左后右）" };
                for (int i = 0; i < buttons.Length; i++)
                {
                    int choice = i + 1;
                    buttons[i] = Ui.Button(names[i], () => Pick(choice));
                    Controls.Add(buttons[i]);
                }
                tips.SetToolTip(buttons[3], "依次插入左侧、右侧的全部行，包括重复的行。");
                preview = CodeBox("完整合并结果");
                back = Ui.Button("返回冲突", ShowConflict);
                proceed = Ui.Button("预览结果", Continue, true);
                cancel = Ui.Button("取消", Close);
                CancelButton = cancel;
                Controls.AddRange(new Control[] { previous, next, back, proceed, cancel });
                if (conflicts.Count == 0) Review(); else ShowConflict();
                ResumeLayout(true);
            }

            Label Caption(string text, Color color, Font font)
            {
                var label = new Label { Text = text, ForeColor = color, Font = font,
                    TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false, AutoEllipsis = true };
                Controls.Add(label);
                return label;
            }

            RichTextBox CodeBox(string name)
            {
                var box = new RichTextBox {
                    AccessibleName = name, ReadOnly = true, DetectUrls = false, WordWrap = false,
                    BorderStyle = BorderStyle.None, Font = code, ForeColor = Ui.Ink, BackColor = Ui.White,
                    ScrollBars = RichTextBoxScrollBars.Both, MaxLength = Int32.MaxValue, HideSelection = false
                };
                Controls.Add(box);
                return box;
            }

            static void ShowLines(RichTextBox box, string[] lines)
            {
                box.ForeColor = lines.Length == 0 ? Ui.Muted : Ui.Ink;
                box.Text = lines.Length == 0 ? "（此处没有内容）" : String.Join("\n", lines);
                box.Select(0, 0);
                box.ScrollToCaret();
            }

            void Navigate(int step)
            {
                if (reviewing || current + step < 0 || current + step >= conflicts.Count) return;
                current += step;
                ShowConflict();
            }

            void Pick(int choice)
            {
                if (choices[current] == 0) resolved++;
                choices[current] = choice;
                UpdateChoice();
            }

            void UpdateChoice()
            {
                title.Text = String.Format("冲突 {0:N0} / {1:N0}", current + 1, conflicts.Count);
                int choice = choices[current];
                status.Text = String.Format("已解决 {0:N0} / {1:N0}    ·    {2}", resolved, conflicts.Count,
                    choice == 0 ? "请为此处选择保留的内容" : "当前选择    " + buttons[choice - 1].Text);
                status.ForeColor = choice == 0 ? Ui.Red : Ui.Teal;
                for (int i = 0; i < buttons.Length; i++)
                {
                    var button = buttons[i];
                    bool selected = choice == i + 1;
                    button.ForeColor = selected ? Ui.Teal : Ui.Ink;
                    button.BackColor = selected ? Ui.Active : Ui.White;
                    button.Font = selected ? Ui.Bold : Ui.Body;
                    button.FlatAppearance.BorderColor = selected ? Ui.Teal : Ui.Border;
                    button.FlatAppearance.MouseOverBackColor = selected ? Ui.Active : Ui.Surface;
                }
                proceed.Enabled = resolved == conflicts.Count;
            }

            void ShowConflict()
            {
                reviewing = false;
                Result = null;
                preview.Clear();
                preview.Visible = back.Visible = false;
                foreach (var button in buttons) button.Visible = true;
                next.Visible = previous.Visible = true;
                previous.Enabled = current > 0;
                next.Enabled = current + 1 < conflicts.Count;
                var part = conflicts[current];
                string[][] data = { part.Left, part.Ancestor, part.Right };
                string[] labels = { "采用左侧", "采用基准", "采用右侧" };
                for (int i = 0; i < data.Length; i++)
                {
                    fragments[i].Visible = true;
                    ShowLines(fragments[i], data[i]);
                    buttons[i].Text = String.Format("{0}  ·  {1:N0} 行", labels[i], data[i].Length);
                }
                proceed.Text = "预览结果 →";
                UpdateChoice();
                PerformLayout();
            }

            void Review()
            {
                if (resolved != conflicts.Count) return;
                var lines = new List<string>();
                int conflict = 0;
                foreach (var part in parts)
                {
                    if (!part.Conflict) { lines.AddRange(part.Merged); continue; }
                    switch (choices[conflict++])
                    {
                        case 1: lines.AddRange(part.Left); break;
                        case 2: lines.AddRange(part.Ancestor); break;
                        case 3: lines.AddRange(part.Right); break;
                        case 4: lines.AddRange(part.Left); lines.AddRange(part.Right); break;
                        default: throw new InvalidOperationException("仍有未解决的冲突。");
                    }
                }
                Result = lines.ToArray();
                reviewing = true;
                title.Text = "合并预览";
                status.Text = (conflicts.Count == 0 ? "自动合并完成，未发现冲突" :
                    "已解决全部 " + conflicts.Count.ToString("N0") + " 处冲突") +
                    "    ·    结果共 " + Result.Length.ToString("N0") + " 行";
                status.ForeColor = Ui.Teal;
                foreach (var box in fragments) box.Visible = false;
                foreach (var button in buttons) button.Visible = false;
                previous.Visible = next.Visible = false;
                back.Visible = conflicts.Count > 0;
                preview.Visible = true;
                ShowLines(preview, Result);
                proceed.Text = "应用到编辑区";
                proceed.Enabled = true;
                PerformLayout();
            }

            void Continue()
            {
                if (resolved != conflicts.Count) return;
                if (!reviewing) { Review(); preview.Focus(); return; }
                DialogResult = DialogResult.OK;
            }

            protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
            {
                if (keyData == Keys.F7 || keyData == Keys.F8)
                {
                    Navigate(keyData == Keys.F7 ? -1 : 1);
                    return true;
                }
                return base.ProcessCmdKey(ref msg, keyData);
            }

            protected override void OnLayout(LayoutEventArgs e)
            {
                base.OnLayout(e);
                if (cancel == null) return;
                int pad = Ui.P(18), gap = Ui.P(10), w = ClientSize.Width - pad * 2;
                int h = Ui.P(34), footer = ClientSize.Height - pad - h;
                title.SetBounds(pad, Ui.P(10), w - Ui.P(220), Ui.P(38));
                previous.SetBounds(pad + w - Ui.P(206), Ui.P(14), Ui.P(98), h);
                next.SetBounds(pad + w - Ui.P(98), Ui.P(14), Ui.P(98), h);
                target.SetBounds(pad, Ui.P(49), w, Ui.P(25));
                status.SetBounds(pad, Ui.P(76), reviewing ? w : w - Ui.P(205), Ui.P(26));
                int top = Ui.P(143), bottom = footer - Ui.P(16);
                for (int i = 0; i < 3; i++)
                {
                    int x = pad + i * (w + gap) / 3;
                    int width = pad + (i + 1) * (w + gap) / 3 - gap - x;
                    sources[i].SetBounds(x, top - Ui.P(35), width, Ui.P(29));
                    fragments[i].SetBounds(x + Ui.P(8), top + Ui.P(8),
                        width - Ui.P(16), bottom - top - h - gap - Ui.P(16));
                    buttons[i].SetBounds(x, bottom - h, width, h);
                }
                buttons[3].SetBounds(pad + w - Ui.P(195), Ui.P(73), Ui.P(195), Ui.P(30));
                preview.SetBounds(pad + Ui.P(8), top + Ui.P(8), w - Ui.P(16), bottom - top - Ui.P(16));
                cancel.SetBounds(pad + w - Ui.P(90), footer, Ui.P(90), h);
                proceed.SetBounds(cancel.Left - gap - Ui.P(140), footer, Ui.P(140), h);
                back.SetBounds(proceed.Left - gap - Ui.P(100), footer, Ui.P(100), h);
                note.SetBounds(pad, footer, (reviewing && conflicts.Count > 0 ? back.Left : proceed.Left) - pad - gap, h);
                Invalidate();
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                for (int i = 0; i < (reviewing ? 1 : 3); i++)
                {
                    var rect = (reviewing ? preview : fragments[i]).Bounds;
                    rect.Inflate(Ui.P(8), Ui.P(8));
                    Ui.Fill(e.Graphics, Ui.Border, rect.X, rect.Y, rect.Width, rect.Height);
                    Ui.Fill(e.Graphics, Ui.White, rect.X + 1, rect.Y + 1, rect.Width - 2, rect.Height - 2);
                    Ui.Fill(e.Graphics, reviewing ? Ui.Teal : sources[i].ForeColor,
                        rect.X, rect.Y, rect.Width, Ui.P(2));
                }
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing) { tips.Dispose(); code.Dispose(); }
                base.Dispose(disposing);
            }
        }
    }
}
