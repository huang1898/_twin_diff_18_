using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace TwinDiff
{
    // One drawing surface and one pair of scroll bars keep aligned rows and columns together.
    internal sealed class SheetGrid : Control
    {
        readonly VScrollBar vertical=new VScrollBar { TabStop=false };
        readonly HScrollBar horizontal=new HScrollBar { TabStop=false };
        internal readonly List<int> VisibleRows=new List<int>();
        internal SheetPair Pair;
        internal int Side,Mode,ColumnIndex;
        internal Action Changed;
        internal Action Inspect;
        int active=-1,zoom=9;
        Font cellFont;
        int[] offsets=new[]{0};
        static readonly Color green=Ui.C(0x08744F),added=Ui.C(0xE0F6EC),removed=Ui.C(0xFFECEE),
            modified=Ui.C(0xFFF0D6),amber=Ui.C(0x955100),grid=Ui.C(0xDDE5EC);
        int Header {get{return Ui.P(46);}}
        int NumberWidth {get{return Ui.P(47);}}
        int Band {get{return Ui.P(58);}}
        int Half {get{return Math.Max(1,(Width-vertical.Width-Band)/2);}}
        int Span {get{return Math.Max(1,Half-NumberWidth);}}
        int RowHeight {get{
            int h=Ui.P((Mode==1?98:66)+(zoom-9)*5);
            if(Mode==1&&VisibleRows.Count>0&&VisibleRows.Count<=4&&zoom==9)
                h=Math.Max(Ui.P(68),Math.Min(Ui.P(128),RowsHeight/VisibleRows.Count));
            return h;
        }}
        int RowsHeight {get{return Height-Header-(horizontal.Visible?horizontal.Height:0);}}
        int Page {get{return Math.Max(1,RowsHeight/RowHeight);}}
        int Start(int s){return s==0?0:Half+Band;}
        internal int Index {get{return active>=0&&active<VisibleRows.Count?VisibleRows[active]:-1;}}
        internal int Column {get{return Pair==null||Pair.Columns.Length==0?0:Pair.Columns[ColumnIndex];}}
        internal DiffRow Row {get{return Index<0?null:Pair.Result.Rows[Index];}}
        internal string Value(int side){return Index<0||Column==0?"":Pair.Value(side,Index,Column);}
        internal SheetGrid()
        {
            Dock=DockStyle.Fill;BackColor=Color.White;Font=Ui.Body;
            DoubleBuffered=ResizeRedraw=TabStop=true;AccessibleName="工作表左右对照";
            Controls.AddRange(new Control[]{vertical,horizontal});
            vertical.ValueChanged+=delegate {Invalidate();};horizontal.ValueChanged+=delegate {Invalidate();};
            cellFont=new Font(Ui.Body.FontFamily,zoom);
        }
        protected override void Dispose(bool disposing)
        {
            if(disposing&&cellFont!=null)cellFont.Dispose();
            base.Dispose(disposing);
        }
        internal void Zoom(int change)
        {
            zoom=change==0?9:Math.Max(8,Math.Min(16,zoom+change));
            cellFont.Dispose();cellFont=new Font(Ui.Body.FontFamily,zoom);
            Adjust();Reveal();Invalidate();
        }
        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if(vertical!=null){Adjust();Reveal();}
        }
        void Adjust()
        {
            int n=Pair==null?0:Pair.Columns.Length;
            offsets=new int[n+1];
            if(n>0)
            {
                // Keep a typical seven-column sheet fully visible even at 125–150% DPI.
                double factor=Math.Max(zoom/12.0,Span/(double)Pair.Widths.Sum()*96/Ui.P(96));
                int sum=0;
                for(int j=0;j<n;j++)
                {
                    sum+=Pair.Widths[j];
                    offsets[j+1]=(int)Math.Round(sum*factor*Ui.P(96)/96.0);
                }
            }
            int range=offsets[n];
            horizontal.Visible=range>Span;
            horizontal.SetBounds(0,Height-horizontal.Height,Math.Max(1,Width-vertical.Width),horizontal.Height);
            horizontal.Maximum=Math.Max(0,range-1);horizontal.SmallChange=Ui.P(40);horizontal.LargeChange=Span;
            horizontal.Value=Math.Min(horizontal.Value,Math.Max(0,range-Span));
            vertical.SetBounds(Width-vertical.Width,Header,vertical.Width,Math.Max(1,RowsHeight));
            vertical.Maximum=Math.Max(0,VisibleRows.Count-1);vertical.LargeChange=Page;
            vertical.Value=Math.Min(vertical.Value,Math.Max(0,VisibleRows.Count-Page));
            Invalidate();
        }
        internal void SetPair(SheetPair pair,int mode)
        {
            Pair=pair;Side=0;active=-1;ColumnIndex=0;
            horizontal.Value=vertical.Value=0;
            Filter(mode);
        }
        internal void Filter(int mode)
        {
            int old=Index;
            Mode=mode;VisibleRows.Clear();
            if(Pair!=null)
            {
                var rows=Pair.Result.Rows;
                for(int i=0;i<rows.Count;i++)
                {
                    bool different=rows[i].Block>=0;
                    if(mode==0||mode==1&&different||mode==2&&!different||
                        mode==3&&(different||i>0&&rows[i-1].Block>=0||i+1<rows.Count&&rows[i+1].Block>=0))
                        VisibleRows.Add(i);
                }
            }
            Adjust();
            int pos=VisibleRows.BinarySearch(old);
            if(pos>=0)SelectCell(pos,ColumnIndex,Side);
            else SelectCell(Math.Max(0,VisibleRows.FindIndex(i=>Pair.Result.Rows[i].Block>=0)),-1,0);
        }
        void Scroll(int y){vertical.Value=Math.Min(Math.Max(0,VisibleRows.Count-Page),Math.Max(0,y));}
        void Shift(int x){ horizontal.Value=Math.Min(Math.Max(0,offsets.Last()-Span),Math.Max(0,x)); }
        void Reveal()
        {
            if(Index<0||Column==0)return;
            if(active<vertical.Value)Scroll(active);else if(active>=vertical.Value+Page)Scroll(active-Page+1);
            if(offsets[ColumnIndex]<horizontal.Value)Shift(offsets[ColumnIndex]);
            else if(offsets[ColumnIndex+1]>horizontal.Value+Span)Shift(offsets[ColumnIndex+1]-Span);
        }
        internal void SelectCell(int pos,int col,int side)
        {
            active=Math.Min(VisibleRows.Count-1,Math.Max(0,pos));
            if(Index>=0)
            {
                ColumnIndex=col<0?Pair.FirstDifference(Index):Math.Min(col,Pair.Columns.Length-1);
                Side=Row.Left<0?1:Row.Right<0?0:side;
                Reveal();
            }
            Invalidate();if(Changed!=null)Changed();
        }
        internal bool Navigate(int direction)
        {
            if(Pair==null||Pair.Count==0)return false;
            int from=Index;
            if(Mode==2)Filter(0);
            int pos=direction>0?VisibleRows.FindIndex(i=>i>from&&Pair.Result.Rows[i].Block>=0):
                VisibleRows.FindLastIndex(i=>i<from&&Pair.Result.Rows[i].Block>=0);
            if(pos<0)return false;
            SelectCell(pos,-1,0);return true;
        }
        internal bool Find(string query,bool back)
        {
            if(Pair==null||String.IsNullOrEmpty(query))return false;
            int total=Pair.Result.Rows.Count;
            if(total==0)return false;
            int step=back?-1:1;
            int origin=Index<0?0:Index;
            for(int delta=0;delta<=total;delta++)
            {
                int at=(origin+delta*step+total)%total;
                var item=Pair.Result.Rows[at];
                int best=back?-1:Int32.MaxValue,side=0;
                for(int s=0;s<2;s++)
                {
                    int row=s==0?item.Left:item.Right;
                    if(row<0)continue;
                    foreach(var cell in Pair.Sides[s].Rows[row])
                    {
                        int rank=cell.Key*2+s;
                        if(delta==0&&Index>=0&&(rank-(Column*2+Side))*step<=0)continue;
                        if((back?rank>best:rank<best)&&cell.Value.IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0)
                        {best=rank;side=s;}
                    }
                }
                if(best<0||best==Int32.MaxValue)continue;
                if(VisibleRows.BinarySearch(at)<0)Filter(0);
                SelectCell(VisibleRows.BinarySearch(at),Array.BinarySearch(Pair.Columns,best/2),side);return true;
            }
            return false;
        }
        internal bool Go(string address)
        {
            if(Pair==null)return false;
            string s=address.Trim().ToUpperInvariant();int n=0,col=0,row;
            while(n<s.Length&&s[n]>='A'&&s[n]<='Z'&&n<3)col=26*col+s[n++]-'A'+1;
            if(!int.TryParse(s.Substring(n),out row)||row<=0)return false;
            int ci=col==0?ColumnIndex:Array.BinarySearch(Pair.Columns,col);
            if(ci<0)return false;
            // Prefer an address visible in the current filter. If rows shifted,
            // the same address on the other side can be an unrelated hidden row.
            for(int j=0;j<4;j++)
            {
                int side=(Side+j)%2;
                int i=Pair.Result.Rows.FindIndex(r=>(side==0?r.Left:r.Right)==row);
                if(i<0)continue;
                if(VisibleRows.BinarySearch(i)<0)
                {
                    if(j<2)continue;
                    Filter(0);
                }
                SelectCell(VisibleRows.BinarySearch(i),ci,side);return true;
            }
            return false;
        }
        internal void Copy()
        {
            string value=Value(Side);
            if(value.Length!=0)Clipboard.SetText(value);
        }
        internal bool Key(Keys k)
        {
            switch(k)
            {
                case Keys.Tab: SelectCell(active,ColumnIndex,1-Side);break;
                case Keys.Home:SelectCell(0,ColumnIndex,Side);break;
                case Keys.End:SelectCell(VisibleRows.Count-1,ColumnIndex,Side);break;
                case Keys.Up:case Keys.Down:case Keys.PageUp:case Keys.PageDown:
                    SelectCell(active+(k==Keys.Up?-1:k==Keys.Down?1:k==Keys.PageUp?-Page:Page),ColumnIndex,Side);break;
                case Keys.Left:case Keys.Right:SelectCell(active,Math.Max(0,ColumnIndex+(k==Keys.Left?-1:1)),Side);break;
                case Keys.Control|Keys.C:Copy();break;
                case Keys.Enter:if(Inspect!=null&&Index>=0)Inspect();break;
                default:return false;
            }
            return true;
        }
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if((ModifierKeys&Keys.Control)!=0)Zoom(Math.Sign(e.Delta));
            else if((ModifierKeys&Keys.Shift)!=0)Shift(horizontal.Value-e.Delta);
            else Scroll(vertical.Value-2*Math.Sign(e.Delta));
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            if(Pair==null||e.Y<Header)return;
            int pos=vertical.Value+(e.Y-Header)/RowHeight;
            if(pos>=VisibleRows.Count)return;
            int side=e.X>=Start(1)?1:0,dx=e.X-Start(side)-NumberWidth;
            int col=-1;
            if(dx>=0&&dx<Span)
            {
                int index=Array.BinarySearch(offsets,horizontal.Value+dx);
                col=index<0?(~index)-1:index;
            }
            SelectCell(pos,col,side);
            if(e.Clicks==2&&Inspect!=null)Inspect();
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g=e.Graphics;
            if(Pair==null)return;
            Ui.Fill(g,Ui.Surface,0,0,Width,Header);
            Ui.Draw(g,"变化",Ui.Small,Ui.Muted,Half,0,Band,Header,1);
            for(int s=0;s<2;s++)
            {
                int x=Start(s);
                Ui.Draw(g,"行号",Ui.Small,Ui.Muted,x,0,NumberWidth,Header,1);
                DrawCells(g,s,-1,0);
            }
            Ui.Fill(g,Ui.Border,0,Header-1,Width,1);
            if(VisibleRows.Count==0)
                Ui.Draw(g,Pair.Count==0?"当前工作表没有符合条件的内容":"此筛选下没有可显示的行",Ui.Body,Ui.Muted,0,Header+Ui.P(28),Width,Ui.P(32),1);
            for(int pos=vertical.Value;pos<VisibleRows.Count;pos++)
            {
                int y=Header+(pos-vertical.Value)*RowHeight;
                if(y>=Header+RowsHeight)break;
                int i=VisibleRows[pos];
                var row=Pair.Result.Rows[i];
                Color color=row.Left<0?green:row.Right<0?Ui.Red:row.Block>=0?amber:Ui.Muted;
                Color fill=row.Left<0?added:row.Right<0?removed:row.Block>=0?modified:Ui.Surface;
                Ui.Fill(g,fill,Half,y,Band,RowHeight);
                Ui.Draw(g,row.Left<0?"新增":row.Right<0?"删除":row.Block>=0?"修改":"=",Ui.Bold,color,Half,y,Band,RowHeight,1);
                for(int s=0;s<2;s++)
                {
                    int x=Start(s),n=s==0?row.Left:row.Right;
                    Ui.Fill(g,pos==active?Ui.Active:Ui.Surface,x,y,NumberWidth,RowHeight);
                    Ui.Draw(g,n<0?"—":n.ToString(),Ui.Small,pos==active?Ui.Teal:Ui.Muted,x,y,NumberWidth,RowHeight,1);
                    if(n<0)
                    {
                        Ui.Fill(g,Ui.C(0xF7F9FC),x+NumberWidth,y,Span,RowHeight);
                        Ui.Draw(g,"此侧无对应行",Ui.Body,Ui.Muted,x+NumberWidth,y,Span,RowHeight,1);
                    }
                    else DrawCells(g,s,i,y);
                }
                Ui.Fill(g,grid,0,y+RowHeight-1,Width,1);
            }
            Ui.Fill(g,grid,Half,0,1,Height);Ui.Fill(g,grid,Half+Band-1,0,1,Height);
        }
        void DrawCells(Graphics g,int side,int i,int y)
        {
            int start=Start(side)+NumberWidth,h=i<0?Header:RowHeight;
            var old=g.Save();
            g.SetClip(new Rectangle(start,y,Span,h),CombineMode.Intersect);
            int first=Array.BinarySearch(offsets,horizontal.Value);
            if(first<0)first=~first-1;
            for(int j=first;j<Pair.Columns.Length;j++)
            {
                int x=start+offsets[j]-horizontal.Value,w=offsets[j+1]-offsets[j];
                if(x>=start+Span)break;
                int col=Pair.Columns[j];
                if(i<0)
                {
                    bool label=!String.IsNullOrEmpty(Pair.Headers[j]);
                    if(j==ColumnIndex)Ui.Fill(g,Ui.Active,x,y,w,h);
                    HeaderText(g,Sheet.Column(col),Ui.Bold,j==ColumnIndex?Ui.Teal:Ui.Ink,x,0,w,label?h/2:h);
                    if(label)HeaderText(g,Pair.Headers[j],Ui.Small,Ui.Muted,x,h/2-Ui.P(2),w,h/2);
                }
                else
                {
                    var row=Pair.Result.Rows[i];
                    int no=side==0?row.Left:row.Right;
                    bool unique=row.Left<0||row.Right<0;
                    string val=Pair.Value(side,i,col);
                    bool changed=row.Block>=0&&(unique||val!=Pair.Value(1-side,i,col));
                    Color bg=changed?(side==0?removed:added):Ui.White;
                    Ui.Fill(g,bg,x,y,w,h);
                    var image=Pair.Image(side,no,col);
                    if(image!=null&&val.Length==0)
                    {
                        double scale=Math.Min((w-Ui.P(8))/(double)image.Width,(h-Ui.P(8))/(double)image.Height);
                        int iw=(int)(image.Width*scale),ih=(int)(image.Height*scale);
                        g.DrawImage(image,x+(w-iw)/2,y+(h-ih)/2,iw,ih);
                    }
                    else if(val.Length>0)
                    {
                        int margin=Ui.P(5);
                        var rect=new Rectangle(x+margin,y+margin,w-2*margin,h-2*margin);
                        var flags=TextFormatFlags.NoPadding|TextFormatFlags.NoPrefix|TextFormatFlags.WordBreak|
                            TextFormatFlags.EndEllipsis|TextFormatFlags.PreserveGraphicsClipping|TextFormatFlags.TextBoxControl;
                        if(val.Length<5)flags|=TextFormatFlags.HorizontalCenter;
                        string part=val.Length>512?val.Substring(0,512)+"…":val;
                        int th=TextRenderer.MeasureText(g,part,cellFont,new Size(rect.Width,Int32.MaxValue),flags).Height;
                        if(th<rect.Height){rect.Y+=(rect.Height-th)/2;rect.Height=th;}
                        TextRenderer.DrawText(g,part,cellFont,rect,changed?(side==0?Ui.Red:green):Ui.Ink,flags);
                    }
                }
                Ui.Fill(g,grid,x,y,1,h);
                if(i>=0&&i==Index&&j==ColumnIndex)
                {
                    int pad=Ui.P(1);
                    using(var pen=new Pen(side==Side?Ui.Teal:Ui.C(0x74B8AE),side==Side?Ui.P(2):1))
                        g.DrawRectangle(pen,x+pad,y+pad,w-2*pad,h-2*pad-1);
                }
            }
            g.Restore(old);
        }
        static void HeaderText(Graphics g,string text,Font font,Color color,int x,int y,int w,int h)
        {
            TextRenderer.DrawText(g,text,font,new Rectangle(x+2,y,w-4,h),color,TextFormatFlags.NoPrefix|
                TextFormatFlags.NoPadding|TextFormatFlags.SingleLine|TextFormatFlags.VerticalCenter|
                TextFormatFlags.HorizontalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.PreserveGraphicsClipping);
        }
    }
}
