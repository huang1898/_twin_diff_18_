using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using System.Reflection;

[assembly: AssemblyTitle("TwinDiff 双栏比较")]
[assembly: AssemblyDescription("Windows 文件夹与文本比较、合并")]
[assembly: AssemblyProduct("TwinDiff")]
[assembly: AssemblyVersion("1.2.0.0")]
namespace TwinDiff
{
    static class Program
    {
        [STAThread] public static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s,e)=>Ui.Error(Form.ActiveForm,e.Exception.Message);
            ToolStripManager.Renderer = new ToolStripProfessionalRenderer(new Colors()) { RoundedEdges=false };
            Application.Run(new MainForm(args));
        }
    }

    internal abstract class ComparePage : UserControl
    {
        protected readonly MainForm Host;
        protected readonly Bar Tools = new Bar { Dock=DockStyle.Top };
        protected readonly Panel Body = new Panel { Dock=DockStyle.Fill,BackColor=Color.White };
        protected readonly Label Status = new Label { Dock=DockStyle.Bottom,Height=Ui.P(29),BackColor=Ui.Surface,
            TextAlign=ContentAlignment.MiddleLeft,Padding=new Padding(Ui.P(12),0,0,0),ForeColor=Ui.Muted,
            Font=Ui.Small,AutoEllipsis=true, UseMnemonic=false };
        protected readonly PairBox PathBar;
        protected readonly string[] Paths;
        public bool Busy { get; protected set; }
        public bool Stale;
        internal bool Folder;
        internal string LeftPath {get {return Paths[0];}}
        internal string RightPath {get {return Paths[1];}}
        internal bool InPath {get {return PathBar.ContainsFocus;}}
        public virtual string Caption { get { return Ui.Leaf(Paths[0]) + "  ↔  " + Ui.Leaf(Paths[1]); } }
        public virtual bool IsDirty(string path) {return false;}
        public virtual bool CloseOK() {return true;}
        public virtual void Reload() {}
        public virtual bool Command(Keys keys) { return false; }
        public virtual void Cancel() {}
        public virtual void OnSelected() {}
        protected void Notify(string message) { Status.Text=message; }
        protected ComparePage(MainForm host,string left,string right,bool folder)
        {
            Font=Ui.Body; ForeColor=Ui.Ink; AutoScaleMode=AutoScaleMode.None; Dock=DockStyle.Fill;
            Host=host; Paths=new[]{left,right}; Folder=folder;
            PathBar=new PairBox(folder,delegate(string a,string b) {
                PathBar.Paths[0].Text=Paths[0]; PathBar.Paths[1].Text=Paths[1];
                Host.Open(a,b);
            }){Dock=DockStyle.Top};
            if(this is WorkbookPage||this is WordPage)PathBar.HideSaveButtons();
            PathBar.Paths[0].Text=left; PathBar.Paths[1].Text=right;
            // A path entry is a proposal for a new tab. It must not relabel the open files.
            PathBar.Leave+=delegate { ResetPaths(); };
            foreach(var path in PathBar.Paths)path.KeyDown+=(s,e)=>{
                if(e.KeyCode==Keys.Escape){e.SuppressKeyPress=true;ResetPaths();OnSelected();}
            };
            Controls.AddRange(new Control[]{Body,Status,PathBar,Tools});
        }
        void ResetPaths()
        {
            for(int i=0;i<2;i++)if(PathBar.Paths[i].Text!=Paths[i])PathBar.Paths[i].Text=Paths[i];
        }
    }

    internal sealed class TabLine : Control
    {
        readonly MainForm host;
        readonly List<Rectangle> slots = new List<Rectangle>();
        int start;
        public TabLine(MainForm form)
        {
            host=form; Dock=DockStyle.Top; Height=Ui.P(41); BackColor=Ui.Ink;
            DoubleBuffered=true; ResizeRedraw=true; Cursor=Cursors.Hand;
        }
        int MaxTabs {get {return Math.Max(1,(Width-Ui.P(170))/Ui.P(175));}}
        public void UpdateTabs()
        {
            int i=host.Pages.IndexOf(host.Current);
            if(i>=0) start=Math.Max(0, Math.Min(i, Math.Max(start,i-MaxTabs+1)));
            start=Math.Max(0,Math.Min(start,host.Pages.Count-MaxTabs)); Invalidate();
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e); var g=e.Graphics;
            int home=Ui.P(104);
            if(host.Current==null) Ui.Fill(g,Ui.White,Ui.P(6),Ui.P(4),home-Ui.P(6),Height);
            Color homeInk=host.Current==null?Ui.Teal:Ui.White;
            Ui.Draw(g,"\uE80F",Ui.Icon,homeInk,Ui.P(18),2,Ui.P(23),Height,1);
            Ui.Draw(g,"主页",Ui.Bold,homeInk,Ui.P(46),2,Ui.P(51),Height);
            slots.Clear();
            int width=Math.Min(Ui.P(307),(Width-home-Ui.P(52))/Math.Max(1,Math.Min(host.Pages.Count,MaxTabs)));
            for(int i=start; i<Math.Min(host.Pages.Count,start+MaxTabs); i++)
            {
                var page=host.Pages[i]; bool active=page==host.Current;
                int x=home+(i-start)*width;
                slots.Add(new Rectangle(x,0,width,Height));
                if(active) {
                    Ui.Fill(g,Ui.White,x,Ui.P(4),width,Height);
                    Ui.Fill(g,Ui.C(0x35C3B0),x,Ui.P(2),width,Ui.P(3));
                } else Ui.Fill(g,Ui.C(0x435570),x,Ui.P(11),1,Height-Ui.P(20));
                Ui.Draw(g,page.Folder?"\uED25":"\uE7C3",Ui.Icon,active?Ui.Teal:Ui.C(0xBBD2E9),x+Ui.P(10),2,Ui.P(22),Height,1);
                Ui.Draw(g,page.Caption,active?Ui.Bold:Ui.Body,active?Ui.Ink:Ui.C(0xEDF3FA),x+Ui.P(38),2,width-Ui.P(66),Height);
                Ui.Draw(g,"×",Ui.Body,active?Ui.Muted:Ui.White,x+width-Ui.P(27),2,Ui.P(23),Height,1);
            }
            Ui.Draw(g,"\uE70D",Ui.Icon,Ui.White,Width-Ui.P(44),0,Ui.P(38),Height,1);
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            if(e.X<Ui.P(104)){host.SelectPage(null);return;}
            for(int i=0;i<slots.Count && i+start<host.Pages.Count;i++)
                if(slots[i].Contains(e.Location))
                {
                    var p=host.Pages[i+start];
                    if(e.X>slots[i].Right-Ui.P(27)||e.Button==MouseButtons.Middle)host.ClosePage(p);
                    else host.SelectPage(p);
                    return;
                }
            var menu=new ContextMenuStrip {Font=Ui.Body};
            menu.Items.Add(Ui.Item("新比较",()=>host.SelectPage(null)));
            foreach(var p in host.Pages)menu.Items.Add(Ui.Item(p.Caption.Replace("&","&&"),()=>host.SelectPage(p)));
            menu.Closed+=(s,a)=>menu.Dispose();
            menu.Show(this,e.X,Height);
        }
    }

    internal sealed class MainForm : Form
    {
        internal readonly List<ComparePage> Pages=new List<ComparePage>();
        public readonly List<string[]> Recent=new List<string[]>();
        readonly string history=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"TwinDiff","recent.txt");
        readonly HomePage home;
        readonly TabLine tabs;
        readonly Panel center=new Panel {Dock=DockStyle.Fill};
        internal ComparePage Current;
        readonly bool privateSession;
        public MainForm(string[] args,bool privateSession=false)
        {
            this.privateSession=privateSession;
            AutoScaleMode=AutoScaleMode.None; Font=Ui.Body; ForeColor=Ui.Ink; BackColor=Ui.White;
            Icon=System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            Text="TwinDiff  ·  双栏比较"; StartPosition=FormStartPosition.CenterScreen;
            var area=Screen.PrimaryScreen.WorkingArea;
            MinimumSize=new Size(Math.Min(area.Width,Ui.P(935)),Math.Min(area.Height,Ui.P(580)));
            Size=new Size(Math.Min(area.Width*95/100,Ui.P(1510)),Math.Min(area.Height*94/100,Ui.P(945)));
            if (area.Width<=Ui.P(1440)) WindowState=FormWindowState.Maximized;
            try {
                if(!privateSession&&File.Exists(history)) Recent.AddRange(File.ReadAllLines(history).Select(l=>l.Split('\t')).Where(p=>p.Length==2).Take(20));
            } catch(IOException) {} catch(UnauthorizedAccessException) {}
            home=new HomePage(this,args.Length==0||Directory.Exists(args[0]),args.Length==1?args[0]:""){Dock=DockStyle.Fill};
            tabs=new TabLine(this);
            MainMenuStrip=BuildMenu();
            Controls.AddRange(new Control[]{center,tabs,MainMenuStrip});
            center.Controls.Add(home);
            AllowDrop=true; DragEnter+=Ui.Drag;
            DragDrop+=(s,e)=> {
                var names=Ui.Drop(e);
                if(names.Length==2)Open(names[0],names[1]);
                else if(names.Length==1){SelectPage(null);home.SetPaths(names[0],"");}
            };
            Shown+=delegate {
                for(int i=0;i+1<args.Length;i+=2)Open(args[i],args[i+1]);
                if(Pages.Count>1)SelectPage(Pages[0]);
            };
            FormClosing+=(s,e)=>{
                foreach(var p in Pages.ToArray())if(!p.CloseOK()){e.Cancel=true;SelectPage(p);return;}
                foreach(var p in Pages)p.Cancel();
            };
        }

        MenuStrip BuildMenu()
        {
            var strip=new MenuStrip {Font=Ui.Body,ForeColor=Ui.Ink,BackColor=Ui.White,GripStyle=ToolStripGripStyle.Hidden,
                Padding=new Padding(Ui.P(8),Ui.P(4),Ui.P(6),Ui.P(4))};
            var title=new ToolStripLabel(" TwinDiff   ") {Font=new Font("Segoe UI",11,FontStyle.Bold), ForeColor=Ui.Teal};
            if(Icon!=null)title.Image=Icon.ToBitmap();
            strip.Items.Add(title);
            var session=new ToolStripMenuItem("会话(&S)");
            var file=new ToolStripMenuItem("文件(&F)");
            var edit=new ToolStripMenuItem("编辑(&E)");
            var view=new ToolStripMenuItem("视图(&V)");
            var help=new ToolStripMenuItem("帮助(&H)");
            strip.Items.AddRange(new ToolStripItem[]{session,file,edit,view,help});
            const Keys c=Keys.Control;
            session.DropDownItems.AddRange(new ToolStripItem[]{
                KeyItem("新比较",c|Keys.N),KeyItem("选择两个文件…",c|Keys.O),KeyItem("选择两个文件夹…",c|Keys.Shift|Keys.O),
                new ToolStripSeparator(),KeyItem("切换标签",c|Keys.Tab), KeyItem("关闭当前标签",c|Keys.W),
                Ui.Item("退出",Close,"Alt+F4")});
            file.DropDownItems.AddRange(new ToolStripItem[]{
                KeyItem("保存修改",c|Keys.S),KeyItem("将当前侧另存为…",c|Keys.Shift|Keys.S),
                new ToolStripSeparator(),KeyItem("复制到右侧",c|Keys.R),KeyItem("复制到左侧",c|Keys.L),
                KeyItem("全文覆盖右侧（待保存）",c|Keys.Shift|Keys.R),KeyItem("全文覆盖左侧（待保存）",c|Keys.Shift|Keys.L),
                new ToolStripSeparator(),Ui.Item("打开备份文件夹",delegate {
                    try { FileStore.EnsureDirectory(FileStore.BackupDirectory);Process.Start("explorer.exe","\""+FileStore.BackupDirectory+"\""); }
                    catch(Exception ex){Ui.Error(this,ex.Message);}
                })});
            edit.DropDownItems.AddRange(new ToolStripItem[]{
                KeyItem("撤销",c|Keys.Z),KeyItem("重做",c|Keys.Y),KeyItem("复制所选内容",c|Keys.C),
                KeyItem("编辑当前侧…",c|Keys.E),new ToolStripSeparator(),KeyItem("查找",c|Keys.F),KeyItem("查找下一个",Keys.F3),
                KeyItem("转到行…",c|Keys.G)});
            view.DropDownItems.AddRange(new ToolStripItem[]{
                KeyItem("上一个差异",Keys.F7),KeyItem("下一个差异",Keys.F8),KeyItem("刷新 / 重载",Keys.F5),
                KeyItem("交换左右",c|Keys.U),new ToolStripSeparator(),KeyItem("放大文本",c|Keys.Oemplus,"Ctrl++"),
                KeyItem("缩小文本",c|Keys.OemMinus,"Ctrl+-"),KeyItem("恢复字号",c|Keys.D0)});
            help.DropDownItems.Add(Ui.Item("使用说明与快捷键",ShowHelp,"F1"));
            Action update=delegate {
                bool text=Current is TextPage;
                foreach(ToolStripItem item in file.DropDownItems)
                    if(item.Tag!=null)item.Enabled=text || (Current is FolderPage && ((Keys)item.Tag==(c|Keys.R)||(Keys)item.Tag==(c|Keys.L)));
                foreach(ToolStripItem item in edit.DropDownItems)
                    if(item.Tag!=null)item.Enabled=text || (Current!=null && ((Keys)item.Tag==(c|Keys.F)||(Keys)item.Tag==(c|Keys.C))) ||
                        ((Current is WordPage||Current is WorkbookPage) && ((Keys)item.Tag==Keys.F3 || (Keys)item.Tag==(c|Keys.G)));
                foreach(ToolStripItem item in view.DropDownItems)if(item.Tag!=null)item.Enabled=Current!=null;
            };
            foreach(var m in new[]{file,view,edit})m.DropDownOpening+=delegate {update();};
            return strip;
        }
        ToolStripMenuItem KeyItem(string label,Keys keys,string hint=null)
        {
            var item=Ui.Item(label,()=>Dispatch(keys),hint??new KeysConverter().ConvertToString(keys));
            item.Tag=keys; return item;
        }
        void ShowHelp()
        {
            MessageBox.Show(this,"TwinDiff   1.2   ·   本地文件比较与合并\n\n"+
                "Excel 按工作表对齐行并标出单元格差异，Word 对比正文和表格文字。Office 内容为只读。\n"+
                "将两个文件或文件夹拖到窗口，或按 Ctrl+O / Ctrl+Shift+O。\n"+
                "目录按字节比较。双击目录展开，双击文件进入文本比较。\n"+
                "可多选后按 Ctrl+R 向右复制，Ctrl+L 向左复制。目录复制先预览，再写入磁盘。\n\n"+
                "F7 / F8 跳转差异。点击左栏黄箭头向右合并，右栏黄箭头向左合并。\n"+
                "行首黄条表示未保存，绿条表示已保存。路径旁的磁盘按钮只保存该侧。\n"+
                "拖选多行后按 Ctrl+R / L 可合并选中行。三方合并需要另选共同原版。\n"+
                "Ctrl+Z / Y 撤销或重做。Ctrl+S 保存所有已修改侧，覆盖前自动备份。\n"+
                "Ctrl+F 查找，Ctrl+G 转到行，Ctrl+U 交换两侧，F5 重载，Ctrl+W 关闭标签。\n"+
                "普通二进制和超过 32 MiB 或 30 万行的纯文本文件预览前 64 KiB。\n\n"+
                "备份位置  "+FileStore.BackupDirectory,"TwinDiff 帮助",MessageBoxButtons.OK,MessageBoxIcon.Information);
        }
        void Remember(string a,string b)
        {
            Recent.RemoveAll(pair=>Ui.SamePath(a,pair[0])&&Ui.SamePath(b,pair[1]));
            Recent.Insert(0,new[]{a,b});if(Recent.Count>20)Recent.RemoveAt(20);
            SaveHistory();
        }
        public void ClearRecent() {Recent.Clear(); SaveHistory();home.RefreshRecent();}
        void SaveHistory()
        {
            if(privateSession)return;
            try {
                Directory.CreateDirectory(Path.GetDirectoryName(history));
                File.WriteAllLines(history,Recent.Select(p=>p[0]+"\t"+p[1]),Encoding.UTF8);
            } catch (IOException) {} catch (UnauthorizedAccessException) {}
        }
        public void Open(string left,string right)
        {
            try {
                if(String.IsNullOrWhiteSpace(left)||String.IsNullOrWhiteSpace(right))throw new ArgumentException("请填写左右两侧路径。");
                string a=Path.GetFullPath(left.Trim().Trim('"')),b=Path.GetFullPath(right.Trim().Trim('"'));
                bool folder=Directory.Exists(a);
                if(folder!=Directory.Exists(b))throw new IOException("请同时选择两个文件夹，或同时选择两个文件。");
                if(!folder&&!File.Exists(a)&&!File.Exists(b))throw new IOException("两侧均未找到文件，请核对路径。");
                if(Ui.SamePath(a,b))throw new IOException("左右路径相同，请选择不同的文件或文件夹。");
                foreach(var p in Pages)
                    if(Ui.SamePath(p.LeftPath,a)&&Ui.SamePath(p.RightPath,b)&&p.Folder==folder) {SelectPage(p);return;}
                ComparePage page=folder?(ComparePage)new FolderPage(this,a,b):Office.Create(this,a,b);
                Pages.Add(page); center.Controls.Add(page);
                Remember(a,b); SelectPage(page); page.Reload();
            } catch(Exception ex){ Ui.Error(this,ex.Message); }
        }
        public bool IsDirty(string path){return Pages.Any(p=>p.IsDirty(path));}
        public void FilesChanged(ComparePage origin,string path=null)
        {
            foreach(var p in Pages)
                if(p!=origin&&(p.Folder||path==null||Ui.SamePath(p.LeftPath,path)||Ui.SamePath(p.RightPath,path)))
                    p.Stale=true;
            UpdateTitle();
        }
        public void UpdateTitle()
        {
            tabs.UpdateTabs();
            Text=(Current==null?"文件与文件夹比较":Current.Caption)+"  —  TwinDiff";
        }
        internal void SelectPage(ComparePage page)
        {
            Current=page;
            Control selected=page==null?(Control)home:page;
            selected.Visible=true; selected.BringToFront();
            foreach(Control p in center.Controls)if(p!=selected)p.Visible=false;
            if(page==null) home.RefreshRecent();
            else {
                if(page.Stale&&!page.Busy&&!page.IsDirty(null)){page.Stale=false;page.Reload();}
                page.OnSelected();
            }
            UpdateTitle();
        }
        internal void ClosePage(ComparePage page)
        {
            if(page==null||!page.CloseOK())return;
            int i=Pages.IndexOf(page); page.Cancel();Pages.Remove(page);
            center.Controls.Remove(page);page.Dispose();
            if(Current==page)SelectPage(Pages.Count==0?null:Pages[Math.Min(i,Pages.Count-1)]);
            else UpdateTitle();
        }
        public void Swap() { Dispatch(Keys.Control|Keys.U); }
        bool Dispatch(Keys k)
        {
            const Keys ctrl=Keys.Control;
            switch(k) {
                case Keys.F1:ShowHelp();return true;
                case ctrl|Keys.N:SelectPage(null);return true;
                case ctrl|Keys.O:case ctrl|Keys.Shift|Keys.O:SelectPage(null);home.Choose((k&Keys.Shift)!=0);return true;
                case ctrl|Keys.W:ClosePage(Current);return true;
                case ctrl|Keys.Tab:case ctrl|Keys.Shift|Keys.Tab:
                    int n=Pages.Count+1, i=(Pages.IndexOf(Current)+1+((k&Keys.Shift)!=0?-1:1)+n)%n;
                    SelectPage(i==0?null:Pages[i-1]);return true;
            }
            if(Current==null)return home.Command(k);
            if(k==Keys.F5){Current.Reload();return true;}
            if(k==(ctrl|Keys.U)){
                var old=Current;
                if(old.IsDirty(null)){Ui.Error(this,"请先保存修改再交换左右。");return true;}
                Open(old.RightPath,old.LeftPath);
                if(Current!=old)ClosePage(old);
                return true;
            }
            return Current.Command(k);
        }
        protected override bool ProcessCmdKey(ref Message msg,Keys keyData)
        {
            if(Current!=null&&Current.InPath&&keyData!=Keys.F5&&keyData!=(Keys.Control|Keys.W))
                return base.ProcessCmdKey(ref msg,keyData);
            return Dispatch(keyData)||base.ProcessCmdKey(ref msg,keyData);
        }
    }
}

