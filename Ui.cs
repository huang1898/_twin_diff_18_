using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace TwinDiff
{
    internal static class Ui
    {
        static readonly float scale = Dpi();
        static float Dpi() { using (var g = Graphics.FromHwnd(IntPtr.Zero)) return g.DpiX / 96f; }
        public static int P(int n) { return (int)Math.Round(scale * n); }
        public static readonly Font Body = new Font("Microsoft YaHei UI", 9f);
        public static readonly Font Bold = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
        public static readonly Font Small = new Font("Microsoft YaHei UI", 8.5f);
        public static readonly Font Icon = new Font("Segoe MDL2 Assets", 11f);
        public static readonly Font Title = new Font("Microsoft YaHei UI", 15f, FontStyle.Bold);
        public static readonly Color Ink = C(0x20334C), Muted = C(0x607389), Border = C(0xD8E0EA),
            Surface = C(0xF4F7FA), Active = C(0xDCF3EF), Teal = C(0x087D74), Red = C(0xBA3546),
            Blue = C(0x215FBA), Purple = C(0x7148AC), Rose = C(0xFFF0EF), White = Color.White;
        public static Color C(int v) { return Color.FromArgb(255,Color.FromArgb(v)); }
        public static void Fill(Graphics g, Color color, int x, int y, int w, int h)
        {
            if (w <= 0 || h <= 0) return;
            using (var b = new SolidBrush(color)) g.FillRectangle(b,x,y,w,h);
        }
        public static void Draw(Graphics g, string s, Font font, Color c, int x, int y, int w, int h, int align=0)
        {
            if (w <= 0 || String.IsNullOrEmpty(s)) return;
            TextRenderer.DrawText(g,s,font,new Rectangle(x,y,w,h),c,TextFormatFlags.NoPrefix |
                TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
                TextFormatFlags.EndEllipsis | (align==1 ? TextFormatFlags.HorizontalCenter : align==2 ? TextFormatFlags.Right : TextFormatFlags.Left));
        }
        public static Bitmap Glyph(string code,Color color)
        {
            var image = new Bitmap(P(20),P(20));
            using (var g=Graphics.FromImage(image))
            using (var font=new Font(Icon.FontFamily,P(15),GraphicsUnit.Pixel))
            using (var b=new SolidBrush(color))
            using (var fmt=new StringFormat {Alignment=StringAlignment.Center, LineAlignment=StringAlignment.Center})
            {
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                g.DrawString(code,font,b,new RectangleF(0,0,image.Width,image.Height),fmt);
            }
            return image;
        }
        public static Button Button(string text, Action run, bool primary=false)
        {
            var b=new Button {Text=text,Font=primary ? Bold : Body,BackColor=primary?Teal:White,
                ForeColor=primary?White:Ink,FlatStyle=FlatStyle.Flat,Cursor=Cursors.Hand,Height=P(34),Width=P(100)};
            b.FlatAppearance.BorderColor=primary?Teal:Border;
            b.FlatAppearance.MouseOverBackColor=primary?C(0x066B62):Surface;
            b.Click+=delegate { run(); };
            return b;
        }
        public static ToolStripMenuItem Item(string title, Action run, string hint="")
        {
            var item=new ToolStripMenuItem(title) { ShortcutKeyDisplayString=hint };
            item.Click+=delegate {run();};
            return item;
        }
        public static bool SamePath(string a,string b)
        {
            return a!=null && b!=null && String.Equals(a.TrimEnd('\\'),b.TrimEnd('\\'),StringComparison.OrdinalIgnoreCase);
        }
        public static string Leaf(string path)
        {
            string name=Path.GetFileName(path.TrimEnd('\\'));
            return String.IsNullOrEmpty(name)?path:name;
        }
        public static string Pick(IWin32Window owner,bool folder,string path,string title)
        {
            if (folder)
            {
                using(var d=new FolderBrowserDialog {Description=title,ShowNewFolderButton=true})
                {
                    if(Directory.Exists(path)) d.SelectedPath=path;
                    return d.ShowDialog(owner)==DialogResult.OK?d.SelectedPath:null;
                }
            }
            using(var d=new OpenFileDialog {Title=title,Filter="所有文件 (*.*)|*.*|Excel 工作簿 (*.xlsx, *.xls)|*.xlsx;*.xls|Word 文档 (*.docx, *.doc)|*.docx;*.doc",CheckFileExists=true})
            {
                if(File.Exists(path)) d.FileName=path;
                return d.ShowDialog(owner)==DialogResult.OK?d.FileName:null;
            }
        }
        public static void Error(IWin32Window owner,string message)
        {
            MessageBox.Show(owner,message,"TwinDiff",MessageBoxButtons.OK,MessageBoxIcon.Warning);
        }
        public static string[] Drop(DragEventArgs e)
        {
            return e.Data.GetData(DataFormats.FileDrop) as string[] ?? new string[0];
        }
        public static void Drag(object sender,DragEventArgs e)
        {
            if(e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect=DragDropEffects.Copy;
        }
    }

    internal sealed class Colors : ProfessionalColorTable
    {
        public override Color ToolStripGradientBegin { get { return Ui.White; } }
        public override Color ToolStripGradientMiddle { get { return Ui.White; } }
        public override Color ToolStripGradientEnd { get { return Ui.White; } }
        public override Color ToolStripBorder { get { return Ui.Border; } }
        public override Color ButtonSelectedHighlight { get { return Ui.Surface; } }
        public override Color ButtonSelectedGradientBegin { get { return Ui.Surface; } }
        public override Color ButtonSelectedGradientEnd { get { return Ui.Surface; } }
        public override Color ButtonSelectedGradientMiddle { get { return Ui.Surface; } }
        public override Color ButtonSelectedBorder { get { return Ui.Border; } }
        public override Color ButtonCheckedGradientBegin { get { return Ui.Active; } }
        public override Color ButtonCheckedGradientEnd { get { return Ui.Active; } }
        public override Color ButtonCheckedGradientMiddle { get { return Ui.Active; } }
        public override Color ButtonCheckedHighlightBorder { get { return Ui.Teal; } }
        public override Color ButtonPressedBorder { get { return Ui.Teal; } }
        public override Color MenuItemSelected { get { return Ui.Active; } }
        public override Color MenuItemBorder { get { return Ui.Border; } }
        public override Color MenuStripGradientBegin { get { return Ui.White; } }
        public override Color MenuStripGradientEnd { get { return Ui.White; } }
    }

    internal class Bar : ToolStrip
    {
        public Bar()
        {
            GripStyle=ToolStripGripStyle.Hidden;
            AutoSize=false; Height=Ui.P(43); BackColor=Ui.White; ForeColor=Ui.Ink; Font=Ui.Body;
            Padding=new Padding(Ui.P(8),Ui.P(4),Ui.P(8),Ui.P(5));
            ImageScalingSize=new Size(Ui.P(18),Ui.P(18));
        }
        public ToolStripButton Add(string text, string icon,Action action,string help="",Color? color=null)
        {
            var b=new ToolStripButton(text,icon==null?null:Ui.Glyph(icon,color??Ui.Muted))
            { Padding=new Padding(Ui.P(4),0,Ui.P(4),0),Margin=new Padding(1,0,1,0),
                ToolTipText=help==""?text:help,ForeColor=color??Ui.Ink,AutoToolTip=false };
            b.Click+=delegate {action();};
            Items.Add(b); return b;
        }
        public void Sep() { Items.Add(new ToolStripSeparator {Margin=new Padding(Ui.P(4),Ui.P(4),Ui.P(4),Ui.P(4))}); }
    }

    internal sealed class PairBox : Panel
    {
        public readonly TextBox[] Paths = new TextBox[2];
        internal readonly Button[] SaveButtons = new Button[2];
        readonly ToolTip saveTips;
        readonly Button[] pick=new Button[2];
        readonly Label[] tags=new Label[2];
        readonly bool folder;
        readonly Action<string,string> open;
        bool hideSave;
        internal void HideSaveButtons()
        {
            hideSave=true;
            foreach(var button in SaveButtons)if(button!=null)button.Visible=false;
            PerformLayout();
        }
        public PairBox(bool folder, Action<string,string> open)
        {
            this.folder=folder; this.open=open;
            Height=Ui.P(44); BackColor=Ui.Surface; DoubleBuffered=true;
            if(!folder)saveTips=new ToolTip();
            for(int i=0;i<2;i++)
            {
                int side=i;
                tags[i]=new Label {Text=i==0?"左":"右",TextAlign=ContentAlignment.MiddleCenter,
                    ForeColor=i==0?Ui.Blue:Ui.Purple,Font=Ui.Bold,BackColor=i==0?Ui.C(0xE6EFFF):Ui.C(0xEEE9FA)};
                Paths[i]=new TextBox {BorderStyle=BorderStyle.None,Font=Ui.Body,ForeColor=Ui.Ink,
                    AllowDrop=true,AutoCompleteMode=AutoCompleteMode.Suggest,AutoCompleteSource=AutoCompleteSource.FileSystem};
                Paths[i].KeyDown+=(s,e)=>{ if(e.KeyCode==Keys.Enter){ e.SuppressKeyPress=true; Go(); } };
                Paths[i].DragEnter+=Ui.Drag;
                Paths[i].DragDrop+=(s,e)=> {
                    string[] names=Ui.Drop(e);
                    if(names.Length==2) open(names[0],names[1]);
                    else if(names.Length==1){Paths[side].Text=names[0]; Go();}
                };
                pick[i]=Ui.Button("",delegate {
                    string path=Ui.Pick(this,this.folder,Paths[side].Text,"选择"+tags[side].Text+"侧"+(this.folder?"文件夹":"文件"));
                    if(path!=null){Paths[side].Text=path; Go();}
                });
                pick[i].Image=Ui.Glyph("\uED25",Ui.Muted);
                pick[i].AccessibleName="浏览"+tags[i].Text+"侧路径";
                Paths[i].AccessibleName=tags[i].Text+"侧路径";
                if(!folder)
                {
                    var save=SaveButtons[i]=new Button {Enabled=false,FlatStyle=FlatStyle.Flat,
                        AccessibleName="仅保存"+tags[i].Text+"侧文件",BackColor=Ui.Surface};
                    save.FlatAppearance.BorderColor=Ui.Border;
                    save.FlatAppearance.MouseOverBackColor=Ui.C(0x066B62);
                    save.FlatAppearance.MouseDownBackColor=Ui.C(0x055D56);
                    save.EnabledChanged+=delegate {
                        save.BackColor=save.Enabled?Ui.Teal:Ui.Surface;
                        save.FlatAppearance.BorderColor=save.Enabled?Ui.Teal:Ui.Border;
                        save.Cursor=save.Enabled?Cursors.Hand:Cursors.Default;
                    };
                    save.Paint+=(sender,e)=>Ui.Draw(e.Graphics,"\uE74E",Ui.Icon,
                        save.Enabled?Ui.White:Ui.C(0x9CA9B8),0,0,save.Width,save.Height,1);
                    saveTips.SetToolTip(save,save.AccessibleName);
                }
                Controls.AddRange(new Control[]{tags[i],Paths[i],pick[i]});
                if(!folder)Controls.Add(SaveButtons[i]);
            }
        }
        void Go() { open(Paths[0].Text,Paths[1].Text); }
        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if(pick[1]==null)return;
            int w=Width/2,saveSpace=folder||hideSave?0:Ui.P(36);
            for(int i=0;i<2;i++)
            {
                int x=i*w+Ui.P(10),h=Ui.P(30);
                tags[i].SetBounds(x,Ui.P(7),Ui.P(30),h);
                Paths[i].SetBounds(x+Ui.P(38),(Height-Paths[i].PreferredHeight)/2,
                    Math.Max(10,w-Ui.P(101)-saveSpace),Paths[i].PreferredHeight);
                pick[i].SetBounds(x+w-Ui.P(53)-saveSpace,Ui.P(7),Ui.P(33),h);
                if(!folder)SaveButtons[i].SetBounds(x+w-Ui.P(53),Ui.P(7),Ui.P(33),h);
            }
        }
        protected override void Dispose(bool disposing)
        {
            if(disposing)
            {
                if(saveTips!=null)saveTips.Dispose();
                foreach(var button in pick)
                    if(button!=null&&button.Image!=null){button.Image.Dispose();button.Image=null;}
            }
            base.Dispose(disposing);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            for(int i=0;i<2;i++)
            {
                int x=i*Width/2+Ui.P(10);
                Ui.Fill(e.Graphics,Ui.Border,x,Ui.P(7),Width/2-Ui.P(20),Ui.P(30));
                Ui.Fill(e.Graphics,Ui.White,x+1,Ui.P(7)+1,Width/2-Ui.P(20)-2,Ui.P(30)-2);
            }
        }
    }
}

