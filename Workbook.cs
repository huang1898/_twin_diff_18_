using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;

namespace TwinDiff
{
    internal sealed class SheetPair
    {
        internal readonly Sheet[] Sides;
        internal readonly SheetPictures[] Pictures=new SheetPictures[2];
        internal readonly DiffResult Result;
        internal readonly int[] Columns,Widths;
        internal readonly string[] Headers;
        internal readonly string Name;
        internal readonly int Added,Removed,Modified;
        internal int Count {get{return Added+Removed+Modified;}}
        internal bool Different {get{return Count!=0||Sides[0]==null||Sides[1]==null;}}
        internal string Summary
        {
            get
            {
                if(Sides[0]==null)return "仅右侧有此表";
                if(Sides[1]==null)return "仅左侧有此表";
                return Count==0?"单元格内容相同":String.Format("修改 {0} 行     新增 {1} 行     删除 {2} 行",Modified,Added,Removed);
            }
        }
        internal SheetPair(Sheet left,Sheet right,Dictionary<Sheet,SheetPictures> pictures,CancellationToken token)
        {
            Sides=new[]{left,right};Name=(left??right).Name;
            Result=SheetDiff.Compare(left,right,token);
            foreach(var r in Result.Rows)
            {
                if(r.Left<0)Added++;else if(r.Right<0)Removed++;else if(r.Block>=0)Modified++;
            }
            var widths=new SortedDictionary<int,int>();
            for(int side=0;side<2;side++)
            {
                var sheet=Sides[side]; if(sheet==null)continue;
                pictures.TryGetValue(sheet,out Pictures[side]);
                foreach(var row in sheet.Rows)
                {
                    token.ThrowIfCancellationRequested();
                    foreach(var cell in row.Value)
                    {
                        int value=0,last;
                        if(widths.TryGetValue(cell.Key,out last)&&last>=25)continue;
                        foreach(char ch in cell.Value){value+=ch<128?1:2;if(value>=25)break;}
                        widths[cell.Key]=Math.Max(last,value);
                    }
                }
                if(Pictures[side]!=null)
                    foreach(int col in Pictures[side].Columns)
                        if(!widths.ContainsKey(col)||widths[col]<13)widths[col]=13;
            }
            Columns=widths.Keys.ToArray();
            Widths=widths.Values.Select(x=>x<=4?48:Math.Min(138,26+x*5)).ToArray();
            Headers=new string[Columns.Length];
            // Show short first-row labels as a convenience, while retaining row 1 as data.
            var first=Result.Rows.FirstOrDefault();
            if(first!=null&&first.Block<0&&first.Left==1&&first.Right==1&&left.Rows[1].Count>=2)
            {
                for(int i=0;i<Columns.Length;i++)
                {
                    string label=left.Get(1,Columns[i]);
                    if(label.Length<=18&&label.IndexOf('\n')<0&&label.Any(Char.IsLetter))Headers[i]=label;
                }
            }
        }
        internal string Value(int side,int index,int col)
        {
            var r=Result.Rows[index];
            return Sides[side]==null?"":Sides[side].Get(side==0?r.Left:r.Right,col);
        }
        internal int FirstDifference(int index)
        {
            var row=Result.Rows[index];
            if(row.Block<0)return 0;
            for(int i=0;i<Columns.Length;i++)
                if(Value(0,index,Columns[i])!=Value(1,index,Columns[i]))return i;
            return 0;
        }
        internal Bitmap Image(int side,int row,int col)
        {
            return Pictures[side]==null||row<1?null:Pictures[side].Get(row,col);
        }
    }

    internal sealed class Workbook : IDisposable
    {
        internal readonly List<SheetPair> Sheets=new List<SheetPair>();
        readonly Dictionary<Sheet,SheetPictures> pictures=new Dictionary<Sheet,SheetPictures>();
        internal static Workbook Compare(string a,string b,CancellationToken token)
        {
            var result=new Workbook();
            try
            {
                bool mixed=!String.Equals(Path.GetExtension(a),Path.GetExtension(b),StringComparison.OrdinalIgnoreCase);
                var left=result.Read(a,token,mixed);
                var right=result.Read(b,token,mixed);
                if(left.Count==0&&right.Count==0)throw new InvalidDataException("未找到可比较的工作表。");
                var remaining=right.ToDictionary(sheet=>sheet.Name,StringComparer.OrdinalIgnoreCase);
                foreach(var sheet in left)
                {
                    Sheet other; remaining.TryGetValue(sheet.Name,out other);
                    result.Sheets.Add(new SheetPair(sheet,other,result.pictures,token));
                    remaining.Remove(sheet.Name);
                }
                foreach(var sheet in right)
                    if(remaining.ContainsKey(sheet.Name))result.Sheets.Add(new SheetPair(null,sheet,result.pictures,token));
                return result;
            }
            catch {result.Dispose();throw;}
        }
        List<Sheet> Read(string path,CancellationToken token,bool mixed)
        {
            bool legacy=Path.GetExtension(path).Equals(".xls",StringComparison.OrdinalIgnoreCase);
            return Office.Read(path,stream=>{
                if(legacy)return XlsReader.Read(stream,token);
                return XlsxReader.Read(stream,token,(zip,part,sheet)=>{
                    token.ThrowIfCancellationRequested();
                    if(pictures.Count>=16)return;
                    var layer=new SheetPictures();
                    try {layer.Read(zip,part,token);}
                    catch {layer.Dispose();throw;}
                    if(layer.Columns.Count==0)layer.Dispose();
                    else pictures.Add(sheet,layer);
                },mixed);
            },new List<Sheet>());
        }
        public void Dispose()
        {
            foreach(var p in pictures.Values)p.Dispose();
            pictures.Clear();
        }
    }
}
