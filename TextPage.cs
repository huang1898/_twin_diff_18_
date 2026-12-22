using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TwinDiff
{
    internal sealed class TextPage : ComparePage
    {
        // Line arrays are immutable between edits. Undo stores references, not copies of the text.
        sealed class Snapshot
        {
            readonly string[] lines;
            readonly string encoding, eol;
            readonly bool final,create;
            public LineChanges Marks;
            public LineChanges Changes(Document d,CancellationToken token,out LineChanges cumulative)
            {
                var pending=LineChanges.Between(lines,final,d.Lines,d.FinalNewline,token,Marks,out cumulative);
                if(d.PendingCreation&&d.Lines.Length==0)pending.Gaps[0]=cumulative.Gaps[0]=true;
                return pending;
            }
            public Snapshot(Document d) { lines=d.Lines; encoding=d.EncodingName;eol=d.Eol;final=d.FinalNewline;create=d.PendingCreation; }
            public void Restore(Document d) { d.Lines=lines; d.EncodingName=encoding;d.Eol=eol;d.FinalNewline=final;d.PendingCreation=create&&!d.Exists; }
            public bool Same(Document d) { return (d.Exists||create==d.PendingCreation)&&encoding==d.EncodingName&&eol==d.Eol&&final==d.FinalNewline&&
                (lines==d.Lines||lines.SequenceEqual(d.Lines)); }
        }
        sealed class Revision
        {
            public int Side,Row;
            public Snapshot Before,After;
        }
        sealed class Data
        {
            public Document[] Docs;
            public string[] Left,Right;
            public DiffResult Result;
            public bool Binary,Marker;
            public long ByteAt;
            public readonly LineChanges[] Pending=new LineChanges[2],Cumulative=new LineChanges[2];
        }
        readonly List<Revision> undo=new List<Revision>(),redo=new List<Revision>();
        readonly Snapshot[] saved=new Snapshot[2];
        readonly bool[] dirty=new bool[2];
        readonly string[] encoding=new string[2];
        readonly ToolStripButton[] filters=new ToolStripButton[4];
        readonly ToolStripMenuItem[] rules=new ToolStripMenuItem[3];
        readonly ToolStripButton save,leftButton,rightButton,undoButton,redoButton,edit,previous,next;
        readonly ToolStripDropDownButton mergeMenu=new ToolStripDropDownButton("三方合并");
        readonly Button[] meta=new Button[2];
        readonly Bar search=new Bar { Dock=DockStyle.Top,Visible=false };
        readonly ToolStripTextBox query=new ToolStripTextBox { Font=Ui.Body,AutoSize=false,Width=Ui.P(265) };
        readonly ToolStripLabel message=new ToolStripLabel {ForeColor=Ui.Red};
        internal readonly CompareView View=new CompareView();
        Document[] docs;
        long byteAt;
        bool saveWhenReady, reloading;
        bool Ready {get{return docs!=null&&!Busy;}}
        CancellationTokenSource job;
        public override string Caption {get {
            return (IsDirty(null)?"●  ":"")+(Ui.Leaf(Paths[0])==Ui.Leaf(Paths[1])?Ui.Leaf(Paths[0]):base.Caption);
        }}
        public TextPage(MainForm host,string a,string b):base(host,a,b,false)
        {
            var names=new[]{"全部","差别","相同","上下文"};
            for(int i=0;i<names.Length;i++) {
                int mode=i;
                filters[i]=Tools.Add(names[i],null,()=>SetMode(mode),i==3?"仅保留差异和前后 3 行":names[i],i==1?Ui.Red:Ui.Ink);
            }
            filters[0].Checked=true;
            Tools.Sep();
            previous=Tools.Add("上一处","\uE74A",()=>View.Navigate(-1),"上一差异区段   F7");
            next=Tools.Add("下一处","\uE74B",()=>View.Navigate(1),"下一差异区段   F8");
            Tools.Sep();
            leftButton=Tools.Add("向左合并","\uE72B",()=>MergeCore(View.Block,false,false),"将右侧选中行或区段复制到左侧   Ctrl+L",Ui.Teal);
            rightButton=Tools.Add("向右合并","\uE72A",()=>MergeCore(View.Block,true,false),"将左侧选中行或区段复制到右侧   Ctrl+R",Ui.Teal);
            mergeMenu.DropDownItems.Add(Ui.Item("选择共同原版，合并到左侧…",()=>MergeWithBase(false)));
            mergeMenu.DropDownItems.Add(Ui.Item("选择共同原版，合并到右侧…",()=>MergeWithBase(true)));
            mergeMenu.ToolTipText="比较两个版本与共同原版，自动合并独立修改";
            Tools.Items.Add(mergeMenu);
            Tools.Sep();
            save=Tools.Add("全部保存","\uE74E",()=>SaveAll(),"保存当前标签两侧的修改   Ctrl+S",Ui.Teal);
            edit=Tools.Add("编辑","\uE70F",Edit,"编辑选中侧，设置编码和换行   Ctrl+E");
            undoButton=Tools.Add("","\uE7A7",()=>History(true),"撤销   Ctrl+Z");
            redoButton=Tools.Add("","\uE7A6",()=>History(false),"重做   Ctrl+Y");
            Tools.Sep();
            var options=new ToolStripDropDownButton("规则",Ui.Glyph("\uE713",Ui.Muted));
            Tools.Items.Add(options);
            var labels=new[]{"忽略空白字符","忽略大小写","忽略空行"};
            for(int i=0;i<3;i++){
                rules[i]=Ui.Item(labels[i],delegate { if(docs!=null&&!View.Binary)Compute(false,View.Row); });
                rules[i].CheckOnClick=true; options.DropDownItems.Add(rules[i]);
            }
            options.DropDownItems.Add(new ToolStripSeparator());
            var syntax=Ui.Item("代码着色",delegate {View.Syntax=!View.Syntax; View.Invalidate();});
            syntax.Checked=syntax.CheckOnClick=true;
            options.DropDownItems.Add(syntax);
            Tools.Add("查找","\uE721",ShowSearch,"查找   Ctrl+F");
            Tools.Add("交换","\uE8AB",()=>Host.Swap(),"交换左右   Ctrl+U");
            Tools.Add("重载","\uE72C",Reload,"重新加载磁盘内容   F5");

            search.Items.Add(new ToolStripLabel("查找  "));
            search.Items.Add(query);
            search.Add("上一个","\uE70E",()=>Find(true),"Shift+F3");
            search.Add("下一个","\uE70D",()=>Find(false),"F3");
            search.Add("关闭","\uE711",HideSearch,"Esc");
            search.Items.Add(message);
            query.KeyDown+=(s,e)=> {
                if(e.KeyCode==Keys.Enter){e.SuppressKeyPress=true;Find(e.Shift);}
                if(e.KeyCode==Keys.Escape){e.SuppressKeyPress=true;HideSearch();}
            };
            query.TextChanged+=delegate{View.Search=query.Text;View.Invalidate();message.Text="";};
            var info=new TableLayoutPanel {ColumnCount=2,RowCount=1,BackColor=Ui.White,Dock=DockStyle.Top,Height=Ui.P(30)};
            for(int i=0;i<2;i++)
            {
                int side=i;
                PathBar.Paths[i].TextChanged+=delegate { UpdateSaveButton(side); };
                PathBar.SaveButtons[i].Click+=delegate {
                    if(!Ready||!dirty[side])return;
                    if(Save(side))View.Focus();
                };
                info.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));
                meta[i]=Ui.Button("",()=>Metadata(side));
                meta[i].Font=Ui.Small;meta[i].Margin=Padding.Empty;meta[i].Dock=DockStyle.Fill;
                meta[i].FlatAppearance.BorderSize=0;meta[i].TextAlign=ContentAlignment.MiddleLeft;
                meta[i].Padding=new Padding(Ui.P(12),0,0,0);meta[i].AutoEllipsis=true;
                meta[i].ForeColor=Ui.Muted; info.Controls.Add(meta[i],i,0);
            }
            View.Changed=Summary; View.Merge=Merge; View.Edit=Edit;
            Body.Controls.AddRange(new Control[]{View,info,search});
            Summary();
        }
        public override bool IsDirty(string path)
        {
            return dirty!=null&&((dirty[0]&&(path==null||Ui.SamePath(path,Paths[0])))||
                (dirty[1]&&(path==null||Ui.SamePath(path,Paths[1]))));
        }
        public override bool CloseOK()
        {
            if(!IsDirty(null))return true;
            DialogResult result=MessageBox.Show(this,"保存以下文件的修改吗？\n\n"+
                String.Join("\n",Paths.Where((path,i)=>dirty[i]))+"\n\n选择“否”将放弃未保存的修改。",
                "尚未保存",MessageBoxButtons.YesNoCancel,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button1);
            return result==DialogResult.No||(result==DialogResult.Yes&&SaveAll());
        }
        public override void Cancel(){if(job!=null)job.Cancel();}
        public override void OnSelected(){View.Focus();}
        public override void Reload()
        {
            if(IsDirty(null)&&MessageBox.Show(this,"重新从磁盘读取会放弃两侧所有未保存的修改，继续吗？","重载",
                MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            Compute(true,-1);
        }
        void SetMode(int mode)
        {
            if(!Ready)return;
            View.Filter(mode,View.Row);View.Focus();
        }
        static Data Read(Document[] current,string[] paths,string[] enc,DiffOptions options,CancellationToken token)
        {
            var d=new Data {Docs=current??new[]{FileStore.Load(paths[0],enc[0]),FileStore.Load(paths[1],enc[1])}};
            token.ThrowIfCancellationRequested();
            var a=d.Docs[0];var b=d.Docs[1];
            if(!a.Exists&&!b.Exists)throw new IOException("两侧文件都不存在。");
            d.Binary=a.Binary||b.Binary;
            if(d.Binary)
            {
                d.ByteAt=Hex.FirstDifference(a,b,token);
                d.Left=Hex.Preview(a); d.Right=Hex.Preview(b);
                options=new DiffOptions();
            } else {
                d.Left=a.Lines;d.Right=b.Lines;
                if(!a.Exists&&current==null){a.EncodingName=b.EncodingName;a.Eol=b.Eol;}
                if(!b.Exists&&current==null){b.EncodingName=a.EncodingName;b.Eol=a.Eol;}
            }
            d.Result=Diff.Compare(d.Left,d.Right,options,token);
            bool emptyMissing=d.Left.Length==0&&d.Right.Length==0&&
                (a.Exists||a.PendingCreation)!=(b.Exists||b.PendingCreation);
            if(!d.Binary&&(a.FinalNewline!=b.FinalNewline||emptyMissing))
            {
                d.Marker=true;
                int row=d.Result.Rows.Count;
                if(row==0||d.Result.Rows[row-1].Block<0)
                    d.Result.Blocks.Add(new Hunk{RowStart=row,LeftStart=d.Left.Length,RightStart=d.Right.Length});
                d.Result.Blocks.Last().RowCount++;
                d.Result.Rows.Add(new DiffRow{Left=d.Left.Length,Right=d.Right.Length,Block=d.Result.Blocks.Count-1});
                d.Left=d.Left.Concat(new[]{emptyMissing?(a.Exists?"空文件":"文件不存在"):a.FinalNewline?"↵  文件末尾有换行":"∅  文件末尾无换行"}).ToArray();
                d.Right=d.Right.Concat(new[]{emptyMissing?(b.Exists?"空文件":"文件不存在"):b.FinalNewline?"↵  文件末尾有换行":"∅  文件末尾无换行"}).ToArray();
            }
            return d;
        }
        async void Compute(bool reload,int row,bool keepPosition=false)
        {
            Cancel(); var request=job=new CancellationTokenSource();
            reloading=reload;
            if(reload){Stale=false;saveWhenReady=false;}
            Busy=true; View.Enabled=false; Summary();Notify(reload?"正在读取并比较文件…":"正在重新对齐文本…");
            var opts=new DiffOptions{IgnoreWhiteSpace=rules[0].Checked,IgnoreCase=rules[1].Checked,IgnoreBlankLines=rules[2].Checked};
            var current=reload?null:docs; var enc=(string[])encoding.Clone();
            try {
                Data d=await Task.Run(()=>{
                    var data=Read(current,Paths,enc,opts,request.Token);
                    // Compare each buffer with its own last successful save, independently of
                    // the left/right alignment and the display's whitespace and case rules.
                    if(!reload&&!data.Binary)
                    {
                        for(int s=0;s<2;s++)
                        {
                            if(dirty[s])data.Pending[s]=saved[s].Changes(current[s],request.Token,out data.Cumulative[s]);
                            else data.Cumulative[s]=saved[s].Marks;
                        }
                    }
                    return data;
                });
                if(IsDisposed||job!=request)return;
                docs=d.Docs;byteAt=d.ByteAt;
                if(reload){
                    undo.Clear();redo.Clear();
                    for(int s=0;s<2;s++){saved[s]=new Snapshot(docs[s]);dirty[s]=false;}
                }
                Busy=false;
                View.Pending=d.Pending;View.Cumulative=d.Cumulative;
                View.SetData(d.Left,d.Right,d.Result,d.Binary,row,d.Marker,
                    docs[0].Exists||dirty[0],docs[1].Exists||dirty[1],keepPosition);
                View.Enabled=true;
                if(Visible&&Host.Current==this&&!query.Focused)View.Focus();
                UpdateMeta();Host.UpdateTitle();
                if(saveWhenReady){saveWhenReady=false;SaveAll();}
                if(Stale&&!IsDirty(null)&&Host.Current==this)Reload();
            }catch(OperationCanceledException){}
            catch(Exception ex){
                if(IsDisposed||job!=request)return;
                Busy=false;saveWhenReady=false;View.Enabled=docs!=null&&reload;Summary();
                Notify("比较失败    "+ex.Message+"    按 F5 重试");
                if(Visible)Ui.Error(this,ex.Message);
            }finally{
                if(job==request)job=null;
                request.Dispose();
            }
        }
        void UpdateMeta()
        {
            for(int i=0;i<2;i++)
            {
                Document d=docs[i];
                string format=View.Binary?"十六进制预览":d.EncodingName+"    ·    "+
                    (d.MixedEol&&d.OriginalEol==d.Eol?"混合":d.Eol=="\r\n"?"CRLF":d.Eol=="\n"?"LF":"CR")+
                    "    ·    "+d.Lines.Length.ToString("N0")+" 行";
                meta[i].Text=(dirty[i]?"●  待保存    ":d.Exists?"":"待新建    ")+format+
                    (d.Exists?"    ·    "+(dirty[i]?"磁盘 ":"")+d.Length.ToString("N0")+" 字节    ·    "+d.Modified.ToString("yyyy/MM/dd HH:mm:ss"):"")+"    ▾";
                meta[i].ForeColor=dirty[i]?Ui.Teal:Ui.Muted;
            }
            Summary();
        }
        void UpdateSaveButton(int side)
        {
            PathBar.SaveButtons[side].Enabled=Ready&&!View.Binary&&dirty[side]&&
                Ui.SamePath(PathBar.Paths[side].Text,Paths[side]);
        }
        void Summary()
        {
            bool text=Ready&&!View.Binary;
            mergeMenu.Enabled=text&&docs.All(d=>d.Exists);
            save.Enabled=text&&IsDirty(null);edit.Enabled=text;
            for(int i=0;i<2;i++)UpdateSaveButton(i);
            bool canMerge=Ready&&(View.Binary||View.Block>=0||View.HasSelection);
            leftButton.Enabled=canMerge&&(docs[1].Exists||dirty[1]);
            rightButton.Enabled=canMerge&&(docs[0].Exists||dirty[0]);
            leftButton.Text=View.Binary?"向左复制":"向左合并";
            rightButton.Text=View.Binary?"向右复制":"向右合并";
            undoButton.Enabled=text&&undo.Count>0;redoButton.Enabled=text&&redo.Count>0;
            previous.Enabled=next.Enabled=Ready&&View.Result.Blocks.Count>0;
            foreach(var r in rules)r.Enabled=text;
            for(int i=0;i<filters.Length;i++){filters[i].Enabled=Ready; filters[i].Checked=View.Mode==i;}
            if(!Ready)return;
            int n=View.Result.Blocks.Count;
            string summary=View.Binary?(byteAt<0?"文件完全相同":"首个差异偏移  0x"+byteAt.ToString("X"))+"    |    只读预览前 64 KiB，复制将写入整个文件":
                (n==0?(rules.Any(x=>x.Checked)?"按规则文本相同":"文本行相同"):
                (View.Block>=0?"第 "+(View.Block+1)+" / "+n+" 个差异区段":n+" 个差异区段"))+
                "    |    "+(View.Side==0?"左侧":"右侧")+(View.HasSelection?"  已选多行":View.HasMarker&&View.Row==View.Result.Rows.Count-1?"  文件末尾":"  第 "+(View.CurrentLine+1)+" 行")+
                (rules.Any(x=>x.Checked)?"    |    "+String.Join("、",rules.Where(x=>x.Checked).Select(x=>x.Text)):"")+
                (docs[0].Eol!=docs[1].Eol||docs[0].EncodingName!=docs[1].EncodingName||docs.Any(x=>x.MixedEol)?"    |    请留意编码或换行格式":"")+
                (IsDirty(null)?"    |    有未保存修改  Ctrl+S":"    |    F7 / F8 跳转差异    双击编辑");
            Notify(summary);
        }
        void Metadata(int side)
        {
            if(!Ready)return;
            View.Side=side;View.Invalidate();Summary();
            var menu=new ContextMenuStrip{Font=Ui.Body};
            if(!View.Binary){
                menu.Items.Add(Ui.Item("编辑文本、编码与换行…",Edit,"Ctrl+E"));
                var item=Ui.Item("仅保存这一侧",()=>Save(side));item.Enabled=dirty[side];menu.Items.Add(item);
                menu.Items.Add(Ui.Item("另存副本…",SaveAs,"Ctrl+Shift+S"));
                menu.Items.Add(new ToolStripSeparator());
            }
            var reopen=new ToolStripMenuItem("以指定编码重新载入") {Enabled=docs[side].Exists&&!IsDirty(null)};
            foreach(var name in new[]{"自动","UTF-8","GB18030","UTF-16 LE","UTF-16 BE","Windows-1252"})
                reopen.DropDownItems.Add(Ui.Item(name,()=>{encoding[side]=name;Reload();}));
            menu.Items.Add(reopen);
            menu.Items.Add(Ui.Item("复制完整路径",()=>Clipboard.SetText(Paths[side])));
            menu.Closed+=(s,e)=>menu.Dispose();
            menu.Show(meta[side],0,meta[side].Height);
        }
        void Edit()
        {
            if(!Ready||View.Binary)return;
            int side=View.Side;var d=docs[side];var before=new Snapshot(d);
            if(Editor.Edit(this,d,View.CurrentLine))Record(side,before,View.Row);
        }
        void Record(int side,Snapshot before,int row)
        {
            if(before.Same(docs[side]))return;
            undo.Add(new Revision{Side=side,Before=before,After=new Snapshot(docs[side]),Row=row});
            if(undo.Count>80)undo.RemoveAt(0);redo.Clear();
            Changed(side,row);
        }
        void Changed(int side,int row)
        {
            dirty[side]=!saved[side].Same(docs[side]);
            Host.UpdateTitle();View.Side=side;
            Compute(false,row,true);
        }
        void History(bool backward)
        {
            var from=backward?undo:redo;var to=backward?redo:undo;
            if(!Ready||from.Count==0)return;
            var r=from.Last();from.RemoveAt(from.Count-1);to.Add(r);
            (backward?r.Before:r.After).Restore(docs[r.Side]);Changed(r.Side,r.Row);
        }
        void Merge(int block,bool toRight){MergeCore(block,toRight,false,true);}
        async void MergeWithBase(bool toRight)
        {
            if(!Ready||View.Binary||docs.Any(d=>!d.Exists))return;
            string path=Ui.Pick(this,false,"","选择左右两份文件的共同原版");
            if(path==null)return;
            if(Paths.Any(p=>Ui.SamePath(p,path))||Host.IsDirty(path))
            {
                Ui.Error(this,"请选择左右文件以外、已保存的共同原版。");return;
            }
            var request=job=new CancellationTokenSource();
            var left=docs[0];var right=docs[1];
            Busy=true; reloading=true; Summary();Notify("正在对照共同原版进行三方合并…    Esc 取消");
            try {
                Document original=await Task.Run(()=>FileStore.Load(path));
                request.Token.ThrowIfCancellationRequested();
                if(!original.Exists||original.Binary)throw new IOException("原版必须是可读取的文本文件。");
                var parts=await Task.Run(()=>ThreeWay.Build(original.Lines,left.Lines,right.Lines,request.Token));
                request.Token.ThrowIfCancellationRequested();
                if(IsDisposed||job!=request)return;
                if(Host.Current!=this){Notify("已取消三方合并，请保持此标签为当前窗口。");return;}
                var lines=MergeDialog.Resolve(this,parts,path,Paths[0],Paths[1],toRight);
                if(lines==null)return;
                int side=toRight?1:0;
                var target=docs[side];var before=new Snapshot(target);
                if(lines.Length>FileStore.MaxTextLines)throw new IOException("结果超过 30 万行，未应用合并。");
                target.Lines=lines;
                target.FinalNewline=lines.Length!=0&&(original.FinalNewline==left.FinalNewline?right.FinalNewline:left.FinalNewline);
                if(!target.FinalNewline&&lines.Length!=0&&lines.Last()=="")target.FinalNewline=true;
                Busy=false;
                Record(side,before,View.Row);
            }catch(OperationCanceledException){}
            catch(Exception ex){if(!IsDisposed&&job==request)Ui.Error(this,ex.Message);}
            finally{
                if(job==request){job=null;Busy=false;if(!IsDisposed)Summary();}
                request.Dispose();
            }
        }
        void MergeCore(int block,bool toRight,bool all,bool arrow=false)
        {
            if(!Ready)return;
            int side=toRight?1:0;
            var source=docs[1-side];var target=docs[side];
            if(!source.Exists&&!dirty[1-side]){Notify("来源文件不存在，无法向这一侧合并。");return;}
            if(View.Binary)
            {
                if(Host.IsDirty(target.Path)||Host.IsDirty(source.Path)){Ui.Error(this,"来源或目标有尚未保存的修改。");return;}
                if(MessageBox.Show(this,"复制整个文件到磁盘？\n\n来源    "+source.Path+"\n目标    "+target.Path+
                    (target.Exists?"\n\n覆盖前将自动备份目标文件。":""),"整文件复制",MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
                try {
                    FileStore.CopyChecked(source.Path,target.Path,source.Length,source.Modified,target.Exists,target.Length,target.Modified);
                    Host.FilesChanged(this);Reload();
                }catch(Exception ex){Ui.Error(this,ex.Message);}
                return;
            }
            bool range=View.HasSelection&&!arrow;
            if(!range&&!all&&(block<0||block>=View.Result.Blocks.Count)) {Notify("请先选中差异区段，或按 F8 定位下一处差异。");return;}
            var before=new Snapshot(target);int row=View.Row;
            bool noEnding=target.Lines.Length<=1&&!target.FinalNewline;
            if(all)
            {
                target.Lines=source.Lines;target.FinalNewline=source.FinalNewline;
            } else if(range) {
                bool end;
                target.Lines=View.MergeSelection(toRight,out end);
                if(end)target.FinalNewline=source.FinalNewline;
            } else {
                var h=View.Result.Blocks[block];row=h.RowStart;
                target.Lines=Diff.Apply(source.Lines,target.Lines,h,toRight);
                if(h.RowStart+h.RowCount==View.Result.Rows.Count)target.FinalNewline=source.FinalNewline;
            }
            if(target.Lines.Length==0&&target.FinalNewline)target.Lines=new[]{""};
            if(!target.FinalNewline && target.Lines.Length!=0 && target.Lines.Last()=="")
            {
                target.Lines=target.Lines.Take(target.Lines.Length-1).ToArray();
                target.FinalNewline=target.Lines.Length>0;
            }
            if(noEnding&&(target.Lines.Length>1||target.FinalNewline))target.Eol=source.Eol;
            if(!target.Exists)target.PendingCreation=true;
            if(!target.Exists&&!dirty[side]){target.Eol=source.Eol;target.EncodingName=source.EncodingName;}
            Record(side,before,row);
        }
        bool Save(int i)
        {
            if(!Ready||View.Binary)return false;
            if(!dirty[i])return true;
            if(Host.Pages.Any(p=>p!=this&&p.IsDirty(Paths[i]))){Ui.Error(this,"另一标签中也修改了该文件，请先处理另一份修改。");return false;}
            try {
                FileStore.Save(docs[i]);
                saved[i]=new Snapshot(docs[i]) { Marks=View.Cumulative[i] };
                View.Pending[i]=null;dirty[i]=false;
                encoding[i]=docs[i].EncodingName;
                Host.FilesChanged(this,Paths[i]);UpdateMeta();View.Invalidate();return true;
            } catch(Exception ex){Ui.Error(this,"无法保存 "+Paths[i]+"\n\n"+ex.Message);return false;}
        }
        bool SaveAll()
        {
            if(!Ready)return false;
            if(!Save(0)||!Save(1))return false;
            Notify("已保存    覆盖前的文件可从“文件 → 打开备份文件夹”找回");return true;
        }
        void SaveAs()
        {
            if(!Ready||View.Binary)return;
            using(var dlg=new SaveFileDialog{Title="另存当前侧的副本",FileName=Ui.Leaf(Paths[View.Side]),Filter="所有文件|*.*",OverwritePrompt=true})
            {
                if(dlg.ShowDialog(this)!=DialogResult.OK)return;
                try {
                    if(Host.IsDirty(dlg.FileName)||Paths.Any(p=>Ui.SamePath(p,dlg.FileName)))throw new IOException("请选择当前两侧以外且没有待保存修改的文件。");
                    FileStore.SaveAs(docs[View.Side],dlg.FileName);Host.FilesChanged(this);Notify("已另存副本    "+dlg.FileName);
                }catch(Exception ex){Ui.Error(this,ex.Message);}
            }
        }
        void ShowSearch(){search.Visible=true;query.Focus();query.SelectAll();}
        void HideSearch(){search.Visible=false;View.Search="";View.Invalidate();View.Focus();}
        void Find(bool back)
        {
            if(query.TextLength==0){ShowSearch();return;}
            message.Text=View.Find(query.Text,back)?"":"当前视图未找到匹配行";
            search.Visible=true;
        }
        void GoTo()
        {
            if(!Ready)return;
            using(var dialog=new Form{Font=Ui.Body,AutoScaleMode=AutoScaleMode.None,Text="转到"+(View.Side==0?"左侧":"右侧")+"行",
                StartPosition=FormStartPosition.CenterParent,FormBorderStyle=FormBorderStyle.FixedDialog,MinimizeBox=false,MaximizeBox=false,
                ClientSize=new Size(Ui.P(284),Ui.P(72)),ShowInTaskbar=false})
            {
                var n=new NumericUpDown{Minimum=1,Maximum=Math.Max(1,View.Result.Rows.Count),Value=Math.Max(1,View.CurrentLine+1)};
                n.SetBounds(Ui.P(18),Ui.P(23),Ui.P(135),Ui.P(26));
                var go=Ui.Button("转到",()=>dialog.DialogResult=DialogResult.OK,true);go.Location=new Point(Ui.P(168),Ui.P(18));
                dialog.Controls.AddRange(new Control[]{n,go});dialog.AcceptButton=go;n.Select(0,n.Text.Length);
                if(dialog.ShowDialog(this)!=DialogResult.OK)return;
                int pos=View.Result.Rows.FindIndex(r=>(View.Side==0?r.Left:r.Right)==(int)n.Value-1);
                if(pos<0)Notify("行号超出范围");else View.Filter(0,pos);
            }
        }
        public override bool Command(Keys k)
        {
            const Keys c=Keys.Control;
            if(query.Focused&&k!=Keys.F3&&k!=(Keys.Shift|Keys.F3)&&k!=(c|Keys.F)&&k!=(c|Keys.S))return false;
            switch(k)
            {
                case c|Keys.F:ShowSearch();break;
                case Keys.Escape:if(Busy&&reloading&&docs!=null&&View.Enabled)Cancel();else HideSearch();break;
                case Keys.F3:case Keys.Shift|Keys.F3:Find(k!=Keys.F3);break;
                case c|Keys.G:GoTo();break;
                case c|Keys.E:Edit();break;
                case c|Keys.S:
                    if(Busy&&!reloading&&IsDirty(null)){saveWhenReady=true;Notify("正在对齐文本，完成后保存…");}
                    else SaveAll();
                    break;
                case c|Keys.Shift|Keys.S:SaveAs();break;
                case c|Keys.Z:case c|Keys.Y:History(k==(c|Keys.Z));break;
                case c|Keys.R:case c|Keys.L:case c|Keys.Shift|Keys.R:case c|Keys.Shift|Keys.L:
                    MergeCore(View.Block,(k&Keys.KeyCode)==Keys.R,(k&Keys.Shift)!=0);break;
                case Keys.F7:case Keys.F8:View.Navigate(k==Keys.F7?-1:1);break;
                case c|Keys.Add:case c|Keys.Oemplus:View.Zoom(1);break;
                case c|Keys.Subtract:case c|Keys.OemMinus:View.Zoom(-1);break;
                case c|Keys.D0:View.Zoom(0);break;
                default:return Ready&&View.Key(k);
            }
            return true;
        }
    }
}
