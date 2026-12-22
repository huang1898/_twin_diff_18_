using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace TwinDiff
{
    internal sealed class CompareView : Control
    {
        readonly VScrollBar scroll = new VScrollBar {TabStop=false};
        readonly HScrollBar horizontal = new HScrollBar {TabStop=false};
        internal readonly List<int> VisibleRows=new List<int>();
        internal DiffResult Result=new DiffResult();
        string[][] content={new string[0],new string[0]};
        readonly Dictionary<int,List<int[]>> spans=new Dictionary<int,List<int[]>>();
        readonly ContextMenuStrip popup=new ContextMenuStrip { Font=Ui.Body };
        readonly bool readOnly;
        internal Action<int,bool> Merge;
        internal Action Edit, Changed;
        readonly ToolTip arrowTip=new ToolTip { InitialDelay=350,ReshowDelay=100 };
        readonly bool[] sourceAvailable=new bool[2];
        internal LineChanges[] Pending=new LineChanges[2],Cumulative=new LineChanges[2];
        static readonly Color PendingColor=Ui.C(0xFFCE32), SavedColor=Ui.C(0x48BA68);
        int hovered=-1;
        internal bool Binary,HasMarker;
        internal bool Syntax=true;
        internal int Side, Mode;
        internal string Search="";
        int active=-1,anchor=-1,zoom=11,longest=0;
        Font code;
        bool dragging, mapDrag;
        int Mid {get{return (Width-scroll.Width+MapWidth)/2;}}
        int ArrowWidth {get{return Binary||readOnly?0:Ui.P(24);}}
        int Gutter {get{return Ui.P(50)+ArrowWidth;}}
        int Divider {get{return Ui.P(3);}}
        int PaneStart(int side){return side==0?MapWidth:Mid+Divider;}
        int MapWidth {get{return Ui.P(17);}}
        int LineHeight {get{return code==null?Ui.P(21):code.Height+Ui.P(4);}}
        int Page {get{return Math.Max(1,(Height-horizontal.Height)/Math.Max(1,LineHeight));}}
        internal int Row {get{return active<0||active>=VisibleRows.Count?-1:VisibleRows[active];}}
        internal int Block {get{return Row<0?-1:Result.Rows[Row].Block;}}
        internal bool HasSelection {get{return active>=0&&anchor>=0&&active!=anchor;}}
        // Walk the alignment only once. Filtered-out lines always retain the target's text.
        internal string[] MergeSelection(bool toRight,out bool includesEnd)
        {
            int first=Math.Min(active,anchor),last=Math.Max(active,anchor);
            includesEnd=VisibleRows[last]==Result.Rows.Count-1;
            var lines=new List<string>();
            int selected=first;
            for(int i=0;i<Result.Rows.Count-(HasMarker?1:0);i++)
            {
                var row=Result.Rows[i];
                bool useSource=selected<=last&&VisibleRows[selected]==i;
                if(useSource)selected++;
                bool useLeft=toRight==useSource;
                int n=useLeft?row.Left:row.Right;
                if(n>=0)lines.Add(content[useLeft?0:1][n]);
            }
            return lines.ToArray();
        }
        internal int CurrentLine
        {
            get {
                if(Row<0)return 0;
                var r=Result.Rows[Row];
                int line=Side==1?r.Right:r.Left;
                if(line>=0)return line;
                if(r.Block<0)return 0;
                return Side==1?Result.Blocks[r.Block].RightStart:Result.Blocks[r.Block].LeftStart;
            }
        }
        public CompareView() : this(false) {}
        internal CompareView(bool readOnly)
        {
            this.readOnly=readOnly;
            SetStyle(ControlStyles.Selectable|ControlStyles.AllPaintingInWmPaint|ControlStyles.UserPaint|
                ControlStyles.OptimizedDoubleBuffer|ControlStyles.ResizeRedraw,true);
            AccessibleName=readOnly?"Word 正文比较":"左右文本比较"; Dock=DockStyle.Fill; BackColor=Color.White;
            TabStop=true; Controls.AddRange(new Control[]{scroll,horizontal});
            scroll.ValueChanged+=delegate {Invalidate();};
            horizontal.ValueChanged+=delegate {Invalidate();};
            Zoom(0);
            popup.Items.Add(Ui.Item(readOnly?"复制所选段落":"复制所选行",Copy,"Ctrl+C"));
            if(!readOnly)
            {
                popup.Items.Add(Ui.Item("编辑这一侧…",()=>Edit(),"Ctrl+E"));
                popup.Items.Add(new ToolStripSeparator());
                popup.Items.Add(Ui.Item("复制整个差异区段到右侧",()=>Merge(Block,true)));
                popup.Items.Add(Ui.Item("复制整个差异区段到左侧",()=>Merge(Block,false)));
            }
            popup.Items.Add(new ToolStripSeparator());
            popup.Items.Add(Ui.Item("上一个差异",()=>Navigate(-1),"F7"));
            popup.Items.Add(Ui.Item("下一个差异",()=>Navigate(1),"F8"));
        }
        protected override void Dispose(bool disposing)
        {
            if(disposing) { if(code!=null)code.Dispose(); popup.Dispose(); arrowTip.Dispose(); }
            base.Dispose(disposing);
        }
        public void Zoom(int change)
        {
            zoom=change==0?11:Math.Max(7,Math.Min(24,zoom+change));
            if(code!=null)code.Dispose();
            code=new Font(readOnly?"Microsoft YaHei UI":"Consolas",zoom);
            Adjust(); Invalidate();
        }
        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e); if(scroll==null||horizontal==null)return; Adjust();
        }
        void Adjust()
        {
            scroll.SetBounds(Width-scroll.Width,0,scroll.Width,Math.Max(0,Height-horizontal.Height));
            horizontal.SetBounds(MapWidth,Height-horizontal.Height,Math.Max(0,Width-scroll.Width-MapWidth),horizontal.Height);
            scroll.LargeChange=Page; scroll.SmallChange=1;
            scroll.Maximum=Math.Max(0,VisibleRows.Count-1);
            scroll.Value=Math.Min(scroll.Value,Math.Max(0,VisibleRows.Count-Page));
            int space=Math.Max(1,Mid-MapWidth-Gutter-Divider-Ui.P(10));
            horizontal.LargeChange=space;horizontal.SmallChange=Ui.P(24);
            horizontal.Maximum=Math.Max(0,(int)Math.Min(Int32.MaxValue-1,(long)longest*code.Height+Ui.P(20)));
            horizontal.Value=Math.Min(horizontal.Value,Math.Max(0,horizontal.Maximum-space+1));
        }
        public void SetData(string[] left,string[] right,DiffResult result,bool binary,int initial,bool marker,
                            bool canCopyLeftSource,bool canCopyRightSource,bool keepPosition)
        {
            int oldTop=scroll.Value;
            HoverArrow(-1);
            sourceAvailable[0]=canCopyLeftSource;sourceAvailable[1]=canCopyRightSource;
            Binary=binary; HasMarker=marker; content=new[]{left,right}; Result=result; spans.Clear();longest=0;
            foreach(var lines in content)foreach(var line in lines)
            {
                if(line.Length*4<=longest)continue;
                int length=line.Length;
                foreach(char c in line)if(c=='\t')length+=3;
                longest=Math.Max(longest,length);
            }
            if(initial<0)horizontal.Value=0;
            Filter(Mode,initial<0?(result.Blocks.Count==0?0:result.Blocks[0].RowStart):initial);
            if(keepPosition&&Mode==0)ScrollTo(oldTop);
        }
        public void Filter(int mode,int row)
        {
            Mode=mode; VisibleRows.Clear();int before=-99,next=0;
            for(int i=0;i<Result.Rows.Count;i++)
            {
                bool change=Result.Rows[i].Block>=0;
                if(change)before=i;
                while(next<Result.Blocks.Count&&Result.Blocks[next].RowStart<i)next++;
                if(mode==0 || (mode==1&&change) || (mode==2&&!change) ||
                    (mode==3&&(i-before<=3||(next<Result.Blocks.Count&&Result.Blocks[next].RowStart<=i+3))))
                    VisibleRows.Add(i);
            }
            UpdateMap(); Adjust(); GoToRow(row,true);
        }
        public void GoToRow(int row,bool center)
        {
            int i=VisibleRows.BinarySearch(row);
            SelectLine(i>=0?i:~i,false,center);
        }
        void SelectLine(int pos,bool extend,bool center)
        {
            active=Math.Min(VisibleRows.Count-1,Math.Max(0,pos));
            if(!extend||anchor<0)anchor=active;
            if(center)ScrollTo(active-Page/3);
            else if(active<scroll.Value)ScrollTo(active);
            else if(active>=scroll.Value+Page)ScrollTo(active-Page+1);
            Invalidate(); if(Changed!=null)Changed();
        }
        void ScrollTo(int index)
        {
            scroll.Value=Math.Max(0,Math.Min(VisibleRows.Count-Page,index));
        }
        public void Navigate(int delta)
        {
            var blocks=Result.Blocks;
            if(blocks.Count==0)return;
            int row=Row;
            if(Mode==2)Filter(0,row);
            int block=Block;
            if(block>=0)block=(block+delta+blocks.Count)%blocks.Count;
            else if(delta>0){block=blocks.FindIndex(h=>h.RowStart>row);if(block<0)block=0;}
            else {block=blocks.FindLastIndex(h=>h.RowStart<row);if(block<0)block=blocks.Count-1;}
            GoToRow(blocks[block].RowStart,true);Focus();
        }
        public bool Find(string value,bool back)
        {
            Search=value;
            if(value.Length==0){Invalidate();return false;}
            int count=VisibleRows.Count;
            for(int j=1;j<=count;j++)
            {
                int pos=(active+(back?-j:j)+count)%count;
                if(HasMarker&&VisibleRows[pos]==Result.Rows.Count-1)continue;
                var r=Result.Rows[VisibleRows[pos]];
                for(int t=0;t<2;t++)
                {
                    int s=(Side+t)%2,index=s==0?r.Left:r.Right;
                    if(index<0)continue;
                    string text=content[s][index];
                    int at=text.IndexOf(value,StringComparison.OrdinalIgnoreCase);
                    if(at<0)continue;
                    Side=s; SelectLine(pos,false,true);
                    using(var g=CreateGraphics())
                    {
                        int x=CodePaint.Width(g,code,text.Substring(0,at));
                        horizontal.Value=Math.Min(horizontal.Maximum,Math.Max(0,x-horizontal.LargeChange/3));
                    }
                    return true;
                }
            }
            Invalidate(); return false;
        }
        internal string SelectedText()
        {
            if(active<0)return "";
            var lines=new List<string>();
            for(int i=Math.Min(active,anchor);i<=Math.Max(active,anchor);i++)
            {
                if(HasMarker&&VisibleRows[i]==Result.Rows.Count-1)continue;
                var r=Result.Rows[VisibleRows[i]];int n=Side==0?r.Left:r.Right;
                if(n>=0)lines.Add(content[Side][n]);
            }
            return String.Join(Environment.NewLine,lines);
        }
        public void Copy()
        {
            var text=SelectedText();
            if(text.Length>0)Clipboard.SetText(text);
        }
        public bool Key(Keys keys)
        {
            bool shift=(keys&Keys.Shift)!=0;
            switch(keys&~Keys.Shift)
            {
                case Keys.Control|Keys.C:Copy();break;
                case Keys.Control|Keys.A:anchor=0;SelectLine(VisibleRows.Count-1,true,false);break;
                case Keys.Control|Keys.Home:SelectLine(0,shift,false);break;
                case Keys.Control|Keys.End:SelectLine(VisibleRows.Count-1,shift,false);break;
                case Keys.PageUp:SelectLine(active-Page,shift,false);break;
                case Keys.PageDown:SelectLine(active+Page,shift,false);break;
                case Keys.Up:SelectLine(active-1,shift,false);break;
                case Keys.Down:SelectLine(active+1,shift,false);break;
                case Keys.Left:case Keys.Right:case Keys.Tab:
                    Side=keys==Keys.Left?0:keys==Keys.Right?1:1-Side; Invalidate();Changed();break;
                case Keys.Enter:if(readOnly)return false;Edit();break;
                default:return false;
            }
            return true;
        }
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if((ModifierKeys&Keys.Control)!=0)Zoom(Math.Sign(e.Delta));
            else if((ModifierKeys&Keys.Shift)!=0)
                horizontal.Value=Math.Max(0,Math.Min(horizontal.Maximum-horizontal.LargeChange+1,horizontal.Value-e.Delta));
            else ScrollTo(scroll.Value-e.Delta/120*3);
        }
        int Position(int y){ return scroll.Value+(int)Math.Floor((double)y/LineHeight); }
        void MapTo(int y)
        {
            int index=(int)((long)Math.Max(0,y)*VisibleRows.Count/Math.Max(1,scroll.Height));
            ScrollTo(index-Page/2);
        }
        bool ArrowRow(int pos)
        {
            if(Binary||readOnly||pos<0||pos>=VisibleRows.Count)return false;
            int id=VisibleRows[pos],b=Result.Rows[id].Block;
            return b>=0&&(Result.Blocks[b].RowStart==id||pos==scroll.Value);
        }
        int ArrowAt(int x,int pos)
        {
            int side=x<Mid?0:1;
            int local=x-PaneStart(side);
            return local>=0&&local<ArrowWidth&&sourceAvailable[side]&&ArrowRow(pos)?side:-1;
        }
        void HoverArrow(int side)
        {
            if(hovered==side)return;
            hovered=side;
            arrowTip.SetToolTip(this,side<0?null:side==0?"将左侧这一处复制到右侧":"将右侧这一处复制到左侧");
        }
        protected override void OnMouseLeave(EventArgs e){HoverArrow(-1);base.OnMouseLeave(e);}
        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            if(e.X<MapWidth){ mapDrag=true;MapTo(e.Y);return; }
            int pos=Position(e.Y); if(pos<0||pos>=VisibleRows.Count)return;
            int origin=ArrowAt(e.X,pos);
            if(origin>=0&&e.Button==MouseButtons.Left)
            {
                if(e.Clicks==1)Merge(Result.Rows[VisibleRows[pos]].Block,origin==0);
                return;
            }
            Side=e.X>Mid?1:0;
            bool keep=e.Button==MouseButtons.Right&&pos>=Math.Min(anchor,active)&&pos<=Math.Max(anchor,active);
            if(!keep || Result.Rows[VisibleRows[pos]].Block!=Block)
                SelectLine(pos,(ModifierKeys&Keys.Shift)!=0,false);
            if(e.Button==MouseButtons.Right)
            {
                if(!readOnly)
                {
                    popup.Items[1].Enabled=!Binary;
                    popup.Items[3].Enabled=!Binary&&Block>=0&&sourceAvailable[0];
                    popup.Items[4].Enabled=!Binary&&Block>=0&&sourceAvailable[1];
                }
                popup.Show(this,e.Location);
            } else if(e.Clicks==2&&!Binary&&!readOnly&&e.X>=PaneStart(Side)+Gutter)Edit();
            else dragging=true;
        }
        protected override void OnMouseCaptureChanged(EventArgs e){dragging=false;mapDrag=false;}
        protected override void OnMouseUp(MouseEventArgs e){dragging=false;mapDrag=false;}
        protected override void OnMouseMove(MouseEventArgs e)
        {
            if(mapDrag)MapTo(e.Y);
            else if(dragging&&e.Button==MouseButtons.Left)SelectLine(Position(e.Y),true,false);
            HoverArrow(ArrowAt(e.X,Position(e.Y)));
            Cursor=e.X<MapWidth||hovered>=0?Cursors.Hand:Cursors.Default;
        }
        void DrawArrow(Graphics g,int side,int x,int y,int height)
        {
            int cx=x+ArrowWidth/2,cy=y+height/2,dir=side==0?1:-1;
            int tip=dir*Ui.P(8),neck=dir*Ui.P(1),head=Math.Min(Ui.P(6),height/2-1),tail=Ui.P(3);
            var shape=new[]{new Point(cx+tip,cy),new Point(cx+neck,cy-head),new Point(cx+neck,cy-tail),
                new Point(cx-tip,cy-tail),new Point(cx-tip,cy+tail),new Point(cx+neck,cy+tail),new Point(cx+neck,cy+head)};
            var old=g.SmoothingMode;
            g.SmoothingMode=SmoothingMode.AntiAlias;
            using(var brush=new SolidBrush(Ui.C(0xFFD352)))
            using(var pen=new Pen(Ui.C(0x926614),Math.Max(1,Ui.P(1))))
            {
                pen.LineJoin=LineJoin.Round;
                g.FillPolygon(brush,shape);g.DrawPolygon(pen,shape);
            }
            g.SmoothingMode=old;
        }
        void DrawChange(Graphics g,int side,int n,int x,int y,int height)
        {
            var all=Cumulative[side];var pending=Pending[side];
            if(all==null||n<0||n>=all.Lines.Length)return;
            int bar=Ui.P(6);
            if(all.Lines[n])
                Ui.Fill(g,pending!=null&&pending.Lines[n]?PendingColor:SavedColor,x-bar,y,bar,height);
            if(all.Gaps[n])DrawGap(g,pending,n,x,y);
            if(n==all.Lines.Length-1&&all.Gaps[n+1])DrawGap(g,pending,n+1,x,y+height-Ui.P(4));
        }
        static void DrawGap(Graphics g,LineChanges pending,int n,int x,int y)
        {
            Ui.Fill(g,pending!=null&&pending.Gaps[n]?PendingColor:SavedColor,x-Ui.P(10),y,Ui.P(18),Ui.P(4));
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g=e.Graphics;
            g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            int width=Width-scroll.Width,h=scroll.Height;
            int mid=Mid,band=Divider,lh=LineHeight;
            Ui.Fill(g,Ui.Surface,MapWidth,0,Gutter,h);
            Ui.Fill(g,Ui.Surface,mid+band,0,Gutter,h);
            Ui.Fill(g,Ui.C(0xF1F5F8),mid-band,0,band*2,h);
            Ui.Fill(g,Ui.Border,mid-band,0,1,h);
            Ui.Fill(g,Ui.Border,mid+band-1,0,1,h);
            if(VisibleRows.Count==0)
                Ui.Draw(g,Mode==0?"没有可显示的文本行":"当前筛选条件下没有文本行",Ui.Body,Ui.Muted,MapWidth,Ui.P(48),width,Ui.P(38),1);
            if(spans.Count>2000)spans.Clear();
            using(var hatch=new HatchBrush(HatchStyle.LightUpwardDiagonal,Ui.C(0xE0E6EB),Ui.C(0xF8FAFB)))
            for(int pos=scroll.Value;pos<VisibleRows.Count&&pos<=scroll.Value+Page;pos++)
            {
                int row=VisibleRows[pos],y=(pos-scroll.Value)*lh;
                DiffRow r=Result.Rows[row];bool change=r.Block>=0;
                bool selected=pos>=Math.Min(anchor,active)&&pos<=Math.Max(anchor,active);
                List<int[]> highlight=null;
                if(change&&r.Left>=0&&r.Right>=0&&!spans.TryGetValue(row,out highlight))
                    spans[row]=highlight=Diff.Highlights(content[0][r.Left],content[1][r.Right]);
                for(int s=0;s<2;s++)
                {
                    int x=PaneStart(s),end=s==0?mid-band:width;
                    int n=s==0?r.Left:r.Right;
                    if(end<=x+Gutter)continue;
                    bool focus=selected&&Side==s;
                    if(focus)Ui.Fill(g,Ui.Active,x,y,Gutter,lh);
                    if(n<0)g.FillRectangle(hatch,x+Gutter,y,end-x-Gutter,lh);
                    else {
                        if(change||focus)Ui.Fill(g,focus?Ui.C(0xE4F4F2):Ui.Rose,x+Gutter,y,end-x-Gutter,lh);
                        Ui.Draw(g,HasMarker&&row==Result.Rows.Count-1?"·":(n+1).ToString(),Ui.Small,focus?Ui.Teal:change?Ui.Red:Ui.Muted,x+ArrowWidth,y,Gutter-ArrowWidth-Ui.P(10),lh,2);
                        var bounds=new Rectangle(x+Gutter+Ui.P(6),y,end-x-Gutter-Ui.P(9),lh);
                        CodePaint.Line(g,bounds,code,content[s][n],horizontal.Value,highlight,s==1,change,Search,!Binary&&Syntax);
                    }
                    if(pos>0&&row>VisibleRows[pos-1]+1)Ui.Fill(g,Ui.Border,x,y,end-x,1);
                    DrawChange(g,s,n,x+Gutter,y,lh);
                    if(change&&!Binary&&!readOnly&&sourceAvailable[s])
                    {
                        if(ArrowRow(pos))DrawArrow(g,s,x,y,lh);
                        else {
                            int line=x+ArrowWidth/2;
                            bool last=row+1==Result.Rows.Count||Result.Rows[row+1].Block!=r.Block;
                            Ui.Fill(g,Ui.Muted,line,y,1,last?lh/2:lh);
                            if(last)Ui.Fill(g,Ui.Muted,line,y+lh/2,Ui.P(5),1);
                        }
                    }
                }
            }
            for(int s=0;s<2;s++)
            {
                var all=Cumulative[s];
                if(all!=null&&all.Lines.Length==0&&all.Gaps[0]&&scroll.Value==0)
                    DrawGap(g,Pending[s],0,PaneStart(s)+Gutter,1);
            }
            Ui.Fill(g,Ui.C(0xEAF0F5),0,0,MapWidth,h);
            int count=Math.Max(1,VisibleRows.Count);
            int top=(int)((long)scroll.Value*h/count),bottom=(int)Math.Min(h,(long)(scroll.Value+Page)*h/count);
            Ui.Fill(g,Ui.C(0xBED6E9),1,top,MapWidth-2,Math.Max(3,bottom-top));
            int previousEnd=-1;
            foreach(var mark in marks)
            {
                int start=(int)((long)mark[0]*h/count);
                int end=start+Math.Max(2,(int)((long)mark[1]*h/count));
                if(end<=previousEnd)continue;
                Ui.Fill(g,Ui.C(0xE46665),Ui.P(3),start,MapWidth-Ui.P(6),end-start);
                previousEnd=end;
            }
            if(active>=0)Ui.Fill(g,Ui.Teal,0,(int)((long)active*h/count),MapWidth,Ui.P(2));
            Ui.Fill(g,Ui.Border,0,0,width,1);
        }
        readonly List<int[]> marks=new List<int[]>();
        void UpdateMap()
        {
            marks.Clear(); int last=-1;
            for(int i=0;i<VisibleRows.Count;i++)
            {
                int id=Result.Rows[VisibleRows[i]].Block;
                if(id>=0) {
                    if(id==last)marks[marks.Count-1][1]++;
                    else marks.Add(new[]{i,1});
                }
                last=id;
            }
        }
    }
}
