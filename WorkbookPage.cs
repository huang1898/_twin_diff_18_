using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TwinDiff
{
    internal sealed class WorkbookPage : ComparePage
    {
        internal readonly SheetGrid Grid=new SheetGrid();
        internal Workbook Data {get;private set;}
        readonly Bar sheets=new Bar {Dock=DockStyle.Top,Height=Ui.P(38)};
        readonly Bar search=new Bar {Dock=DockStyle.Top,Visible=false};
        readonly ToolStripTextBox query=new ToolStripTextBox{AutoSize=false,Width=Ui.P(240),Font=Ui.Body};
        readonly ToolStripLabel message=new ToolStripLabel {ForeColor=Ui.Red};
        readonly ToolStripLabel searchTitle=new ToolStripLabel();
        readonly ToolStripButton[] filters=new ToolStripButton[4];
        readonly ToolStripButton next,previous,stop,copy;
        readonly ToolStripLabel counts=new ToolStripLabel {ForeColor=Ui.Muted,Margin=new Padding(Ui.P(16),0,0,0)};
        readonly Label[] captions=new Label[2];
        readonly ParagraphBox[] values=new ParagraphBox[2];
        readonly Label overlay=new Label {Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleCenter,
            ForeColor=Ui.Muted,BackColor=Color.White,UseMnemonic=false,Padding=new Padding(Ui.P(25))};
        readonly TableLayoutPanel info=new TableLayoutPanel {Dock=DockStyle.Bottom,Height=Ui.P(104),BackColor=Ui.Border,
            ColumnCount=2,RowCount=1,Padding=new Padding(0,1,0,0)};
        CancellationTokenSource job;
        bool go;
        int sheet;
        bool Ready {get{return !Busy&&Data!=null;}}
        internal WorkbookPage(MainForm host,string left,string right):base(host,left,right,false)
        {
            string[] titles={"全部","差别","相同","上下文"};
            for(int i=0;i<titles.Length;i++)
            {
                int m=i;
                filters[i]=Tools.Add(titles[i],null,()=>{Grid.Filter(m);Grid.Focus();},
                    m==3?"差异及前后各一行":titles[i],m==1?Ui.Red:Ui.Ink);
            }
            Tools.Sep();
            previous=Tools.Add("上一处","\uE74A",()=>Navigate(-1),"上一差异行   F7");
            next=Tools.Add("下一处","\uE74B",()=>Navigate(1),"下一差异行   F8");
            Tools.Sep();
            Tools.Add("查找","\uE721",()=>Search(false),"在当前工作表两侧查找   Ctrl+F");
            Tools.Add("转到","\uE8A7",()=>Search(true),"转到行或单元格   Ctrl+G");
            copy=Tools.Add("复制值","\uE8C8",Grid.Copy,"复制选中的单元格内容   Ctrl+C",Ui.Teal);
            Tools.Add("交换","\uE8AB",Host.Swap,"交换左右   Ctrl+U");
            Tools.Add("重载","\uE72C",Reload,"重新读取磁盘上的版本   F5");
            stop=Tools.Add("停止","\uE711",Cancel,"停止比较   Esc",Ui.Red);
            Tools.Sep();
            Tools.Items.Add(new ToolStripLabel("Excel 工作簿  ·  只读"){ForeColor=Ui.Muted});
            search.Items.Add(searchTitle);search.Items.Add(query);
            search.Add("确定","\uE73E",()=>Find(false),"Enter");
            search.Add("关闭","\uE711",HideSearch,"Esc");
            search.Items.Add(message);
            query.KeyDown+=(s,e)=>{
                if(e.KeyCode==Keys.Enter){e.SuppressKeyPress=true;Find(e.Shift);}
                if(e.KeyCode==Keys.Escape){e.SuppressKeyPress=true;HideSearch();}
            };
            for(int i=0;i<2;i++)
            {
                info.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));
                var panel=new Panel{Dock=DockStyle.Fill,BackColor=Ui.White,Margin=new Padding(i,0,0,0),
                    Padding=new Padding(Ui.P(14),0,Ui.P(8),Ui.P(8))};
                captions[i]=new Label {Dock=DockStyle.Top,Height=Ui.P(35),Font=Ui.Bold,
                    ForeColor=i==0?Ui.Blue:Ui.Purple,TextAlign=ContentAlignment.MiddleLeft,UseMnemonic=false,AutoEllipsis=true};
                values[i]=new ParagraphBox{Dock=DockStyle.Fill,Multiline=true,WordWrap=true,ReadOnly=true,BorderStyle=BorderStyle.None,
                    BackColor=Color.White,ForeColor=Ui.Ink,Font=Ui.Body,ScrollBars=RichTextBoxScrollBars.Vertical,DetectUrls=false,
                    AccessibleName=(i==0?"左":"右")+"侧单元格全文"};
                panel.Controls.AddRange(new Control[]{values[i],captions[i]});info.Controls.Add(panel,i,0);
            }
            Grid.Changed=Summary;Grid.Inspect=Inspect;
            Body.Controls.AddRange(new Control[]{overlay,Grid,info,sheets,search});
            Summary();
        }
        public override void OnSelected(){if(Ready)Grid.Focus();}
        public override void Cancel(){if(job!=null)job.Cancel();}
        protected override void Dispose(bool disposing)
        {
            if(disposing){Cancel();if(Data!=null){Data.Dispose();Data=null;}}
            base.Dispose(disposing);
        }

        public override async void Reload()
        {
            Cancel();
            var request=job=new CancellationTokenSource();
            Stale=false;Busy=true;Summary();
            overlay.Text="正在读取工作表并对齐内容…";overlay.Visible=true;overlay.BringToFront();
            Notify("正在比较磁盘上的工作簿    ·    按 Esc 停止");
            Workbook result=null;
            try
            {
                result=await Task.Run(()=>Workbook.Compare(Paths[0],Paths[1],request.Token));
                if(job!=request||IsDisposed)return;
                request.Token.ThrowIfCancellationRequested();
                string name=Grid.Pair==null?null:Grid.Pair.Name;
                int index=result.Sheets.FindIndex(s=>s.Name==name);
                if(index<0)index=Math.Max(0,result.Sheets.FindIndex(s=>s.Different));
                int mode=name==null?(result.Sheets[index].Count>0?1:0):Grid.Mode;
                if(Data!=null)Data.Dispose();
                Data=result;result=null;Busy=false;
                sheets.Items.Remove(counts);
                while(sheets.Items.Count>0)sheets.Items[0].Dispose();
                for(int i=0;i<Data.Sheets.Count;i++)
                {
                    int n=i;
                    var pair=Data.Sheets[i];
                    string suffix=pair.Sides[0]==null?"  仅右":pair.Sides[1]==null?"  仅左":pair.Count>0?"   "+pair.Count:"  ✓";
                    var tab=sheets.Add(pair.Name.Replace("&","&&")+suffix,"\uE80A",
                        ()=>SelectSheet(n,Grid.Mode),pair.Name+"    "+pair.Summary,pair.Different?Ui.Teal:Ui.Muted);
                    tab.AccessibleName=pair.Name;
                }
                sheets.Items.Add(counts);overlay.Visible=false;
                SelectSheet(index,mode);
                if(Stale&&Host.Current==this)Reload();
            }
            catch(Exception ex)
            {
                if(IsDisposed||job!=request)return;
                Busy=false;Summary();
                var error=ex is OperationCanceledException?"已停止比较":"读取失败    "+ex.Message;
                overlay.Text=error+"\r\n\r\n按 F5 重新读取工作簿。";
                overlay.Visible=Data==null;
                Notify(error+(Data==null?"":"    |    仍显示上一次结果")+"    |    F5 重载");
            }
            finally
            {
                if(result!=null)result.Dispose();
                if(job==request)job=null;
                request.Dispose();
            }
        }
        internal void SelectSheet(int index,int mode)
        {
            if(!Ready)return;
            sheet=index;
            for(int i=0;i<Data.Sheets.Count;i++)((ToolStripButton)sheets.Items[i]).Checked=i==index;
            var pair=Data.Sheets[index];
            counts.Text=pair.Summary;
            Grid.SetPair(pair,pair.Count==0&&(mode==1||mode==3)?0:mode);
            if(Host.Current==this&&Visible)Grid.Focus();
        }
        void Navigate(int step)
        {
            if(!Ready)return;
            if(!Grid.Navigate(step))
            {
                for(int i=1;i<=Data.Sheets.Count;i++)
                {
                    int index=(sheet+step*i+Data.Sheets.Count)%Data.Sheets.Count;
                    var pair=Data.Sheets[index];
                    if(!pair.Different)continue;
                    SelectSheet(index,Grid.Mode==2?0:Grid.Mode);
                    if(step<0)Grid.SelectCell(Grid.VisibleRows.FindLastIndex(r=>pair.Result.Rows[r].Block>=0),-1,0);
                    break;
                }
            }
            Grid.Focus();
        }
        void Summary()
        {
            Grid.Enabled=sheets.Enabled=Ready;
            stop.Visible=Busy;
            previous.Enabled=next.Enabled=Ready&&Data.Sheets.Any(p=>p.Different);
            copy.Enabled=Ready&&Grid.Value(Grid.Side).Length!=0;
            for(int i=0;i<4;i++){filters[i].Enabled=Ready;filters[i].Checked=Grid.Mode==i;}
            if(!Ready||Grid.Pair==null)return;
            var pair=Grid.Pair;
            var row=Grid.Row;
            string address=Sheet.Column(Grid.Column);
            string heading=Grid.Column==0?"":pair.Headers[Grid.ColumnIndex];
            for(int side=0;side<2;side++)
            {
                int n=row==null?-1:side==0?row.Left:row.Right;
                string label=n<0?(row==null?"未选择单元格":"无对应行"):address+n;
                captions[side].Text=(side==0?"左侧":"右侧")+"    "+label+
                    (n>0&&!String.IsNullOrEmpty(heading)?"    ·    "+heading:"");
                string value=Grid.Value(side);
                if(n>0&&value.Length==0)value=pair.Image(side,n,Grid.Column)!=null?"（图片预览）":"（空白单元格）";
                values[side].Clear();
                values[side].Text=value;
            }
            Highlight(values);
            Notify(pair.Name+"    |    显示 "+Grid.VisibleRows.Count+" / "+pair.Result.Rows.Count+
                " 行    |    "+pair.Summary+"    |    F7 / F8 跳转差异    双击查看全文    |    图片仅预览，格式不参与比较");
        }
        void Search(bool address)
        {
            if(go!=address)query.Clear();
            go=address;search.Visible=true;message.Text="";
            searchTitle.Text=address?"行号或地址（如 G30）  ":"查找当前工作表  ";
            query.Focus();query.SelectAll();
        }
        void Find(bool back)
        {
            if(!Ready)return;
            if(query.TextLength==0){Search(go);return;}
            bool ok=go?Grid.Go(query.Text):Grid.Find(query.Text,back);
            message.Text=ok?"":go?"未找到此行或列":"当前工作表未找到匹配内容";
            if(ok&&go)HideSearch();
        }
        void HideSearch(){search.Visible=false;Grid.Focus();}
        void Highlight(RichTextBox[] boxes)
        {
            if(Grid.Value(0).Length==0||Grid.Value(1).Length==0)return;
            var left=boxes[0].Text;var right=boxes[1].Text;
            if(left==right)return;
            var changes=Diff.Highlights(left,right);
            for(int i=0;i<2;i++)
            {
                foreach(var span in changes)
                {
                    if(span[i*2+1]==0)continue;
                    boxes[i].Select(span[i*2],span[i*2+1]);
                    boxes[i].SelectionBackColor=i==0?Ui.C(0xFFD9D9):Ui.C(0xBDEFD6);
                }
                boxes[i].Select(changes.Count==0?0:changes[0][i*2],0);
                boxes[i].ScrollToCaret();
            }
        }
        void Inspect()
        {
            using(var dialog=new Form{Text=Grid.Pair.Name+"   ·   单元格对照",Font=Ui.Body,AutoScaleMode=AutoScaleMode.None,
                Size=new Size(Ui.P(850),Ui.P(430)),MinimumSize=new Size(Ui.P(490),Ui.P(240)),StartPosition=FormStartPosition.CenterParent,
                MinimizeBox=false,ShowInTaskbar=false,BackColor=Ui.Surface,Padding=new Padding(Ui.P(12))})
            {
                var split=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=1};
                var boxes=new RichTextBox[2];
                for(int i=0;i<2;i++)
                {
                    split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));
                    var panel=new Panel{Dock=DockStyle.Fill,BackColor=Ui.White,Padding=new Padding(Ui.P(12))};
                    var label=new Label{Text=captions[i].Text,ForeColor=captions[i].ForeColor,Dock=DockStyle.Top,
                        Height=Ui.P(32),Font=Ui.Bold,UseMnemonic=false};
                    var text=boxes[i]=new ParagraphBox{Text=values[i].Text,ReadOnly=true,DetectUrls=false,BorderStyle=BorderStyle.None,
                        BackColor=Color.White,ForeColor=Ui.Ink,Dock=DockStyle.Fill,WordWrap=true};
                    panel.Controls.AddRange(new Control[]{text,label});split.Controls.Add(panel,i,0);
                }
                dialog.Controls.Add(split);dialog.KeyPreview=true;
                dialog.Shown+=delegate {Highlight(boxes);};
                dialog.KeyDown+=(s,e)=>{if(e.KeyCode==Keys.Escape)dialog.Close();};
                dialog.ShowDialog(this);
            }
        }
        public override bool Command(Keys k)
        {
            const Keys c=Keys.Control;
            switch(k)
            {
                case Keys.F7:case Keys.F8:Navigate(k==Keys.F7?-1:1);return true;
                case c|Keys.F:Search(false);return true;
                case c|Keys.G:Search(true);return true;
                case Keys.F3:case Keys.Shift|Keys.F3:if(go||query.TextLength==0)Search(false);else Find(k!=Keys.F3);return true;
                case Keys.Escape:if(search.Visible)HideSearch();else if(Busy)Cancel();else return false;return true;
                case c|Keys.Oemplus:case c|Keys.Add:Grid.Zoom(1);return true;
                case c|Keys.OemMinus:case c|Keys.Subtract:Grid.Zoom(-1);return true;
                case c|Keys.D0:Grid.Zoom(0);return true;
            }
            return Ready&&!query.Focused&&!info.ContainsFocus&&Grid.Key(k);
        }
    }
}
