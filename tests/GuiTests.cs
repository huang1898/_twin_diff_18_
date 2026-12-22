using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace TwinDiff
{
    internal static class GuiTests
    {
        static readonly string Id="TwinDiff-Smoke-"+Guid.NewGuid().ToString("N");
        static readonly string Root=Path.Combine(Path.GetTempPath(),Id);
        static string shots;
        static int checks;
        static string sampleCopy;
        static void Check(bool ok,string reason)
        {
            if(!ok)throw new Exception(reason);
            Console.WriteLine("OK "+reason);checks++;
        }
        static void Pump()
        {
            for(int i=0;i<4;i++){Application.DoEvents();Thread.Sleep(15);}
        }
        static void Ready(ComparePage p)
        {
            var timeout=DateTime.UtcNow.AddSeconds(20);
            do {Pump();} while(p.Busy&&DateTime.UtcNow<timeout);
            if(p.Busy)throw new Exception("Timeout");
        }
        static void Render(Form f,string name)
        {
            if(shots==null)return;
            Directory.CreateDirectory(shots);
            Pump();
            using(var b=new Bitmap(f.Width,f.Height))
            {
                f.DrawToBitmap(b,new Rectangle(0,0,b.Width,b.Height));
                b.Save(Path.Combine(shots,name+".png"));
            }
        }
        static Bitmap Snapshot(Control c)
        {
            var b=new Bitmap(c.Width,c.Height);
            c.DrawToBitmap(b,c.ClientRectangle);
            return b;
        }
        static Point Pixel(Bitmap b,int rgb,bool right)
        {
            int start=right?b.Width/2:0;
            for(int y=0;y<b.Height;y++)
                for(int x=start;x<start+Ui.P(112);x++)
                    if((b.GetPixel(x,y).ToArgb()&0xFFFFFF)==rgb)return new Point(x,y);
            return Point.Empty;
        }
        // Hit the rendered yellow arrow, not the keyboard shortcut or the merge delegate.
        static void ClickArrow(TextPage p,bool right)
        {
            var v=p.View;
            Point pt;
            using(var frame=Snapshot(v))pt=Pixel(frame,0xFFD352,right);
            Check(pt!=Point.Empty,"Visible "+(right?"right-to-left":"left-to-right")+" arrow");
            typeof(CompareView).GetMethod("OnMouseDown",System.Reflection.BindingFlags.Instance|
                System.Reflection.BindingFlags.NonPublic).Invoke(v,new object[]{
                    new MouseEventArgs(MouseButtons.Left,1,pt.X,pt.Y,0)});
            Ready(p);
        }
        static void TestMarkers(MainForm f)
        {
            string left=Path.Combine(Root,Id+"-A.cpp"),right=Path.Combine(Root,Id+"-B.cpp");
            const string a="// header\n#ifdef VIEW\nint set_view(bool enabled)\n{\n    if (enabled)\n        return 0;\n}\n";
            const string b="// header\nvoid set_view(bool enabled)\n{\n    lock();\n    if (enabled)\n        return;\n}\n";
            File.WriteAllText(left,a);File.WriteAllText(right,b);
            f.Open(left,right);var page=(TextPage)f.Current;Ready(page);
            var buttons=page.Controls.OfType<PairBox>().Single().SaveButtons;
            Check(!buttons[0].Enabled&&!buttons[1].Enabled,"Both saves disabled before merge");
            Check(page.View.Result.Blocks.Count==3,"Three paired differences");
            ClickArrow(page,false);
            Check(page.View.Result.Blocks.Count==2&&buttons[1].Enabled&&!buttons[0].Enabled,"Only target is pending");
            Check(File.ReadAllText(right)==b&&File.ReadAllText(left)==a,"Click does not write files");
            Point pending;
            using(var frame=Snapshot(page.View))
            {
                pending=Pixel(frame,0xFFCE32,true);
                Check(pending!=Point.Empty&&Pixel(frame,0xFFCE32,false)==Point.Empty,"Yellow target margin only");
                Check((frame.GetPixel(pending.X,pending.Y+Ui.P(22)).ToArgb()&0xFFFFFF)==0xFFCE32,"Both replacement lines marked");
            }
            page.Command(Keys.Control|Keys.Z);Ready(page);
            using(var frame=Snapshot(page.View))
                Check(!buttons[1].Enabled&&Pixel(frame,0xFFCE32,true)==Point.Empty,"Undo clears pending indication");
            page.Command(Keys.Control|Keys.Y);Ready(page);
            ClickArrow(page,true);
            Check(buttons[0].Enabled&&buttons[1].Enabled,"Both sides can be edited independently");
            buttons[1].PerformClick();Ready(page);
            Check(buttons[0].Enabled&&!buttons[1].Enabled&&File.ReadAllText(left)==a,"Right save leaves left untouched");
            Check(File.ReadAllText(right)==b.Replace("void set_view(bool enabled)","#ifdef VIEW\nint set_view(bool enabled)"),"Exactly first block saved");
            using(var frame=Snapshot(page.View))
                Check(Pixel(frame,0x48BA68,true)==pending&&Pixel(frame,0xFFCE32,false)!=Point.Empty,"Green on saved side while other side is yellow");
            buttons[0].PerformClick();Ready(page);
            Check(buttons.All(x=>!x.Enabled)&&File.ReadAllText(left).Contains("lock();"),"Left arrow and independent left save");
            page.Command(Keys.Control|Keys.Z);Ready(page);
            Check(buttons[0].Enabled&&!buttons[1].Enabled,"Undo after save is a new pending edit");
            page.Command(Keys.Control|Keys.Y);Ready(page);
            using(var frame=Snapshot(page.View))
                Check(!buttons[0].Enabled&&Pixel(frame,0x48BA68,false)!=Point.Empty,"Redo back to saved content restores green");
            ClickArrow(page,false);
            using(var frame=Snapshot(page.View))
                Check(Pixel(frame,0x48BA68,true)!=Point.Empty&&Pixel(frame,0xFFCE32,true)!=Point.Empty,"Earlier green remains alongside new yellow");
            page.Command(Keys.Control|Keys.S);Ready(page);
            using(var frame=Snapshot(page.View))
                Check(Pixel(frame,0xFFCE32,true)==Point.Empty&&Pixel(frame,0x48BA68,true)!=Point.Empty,"Ctrl+S promotes yellow to green");
            page.Reload();Ready(page);
            using(var frame=Snapshot(page.View))
                Check(Pixel(frame,0x48BA68,false)==Point.Empty&&Pixel(frame,0x48BA68,true)==Point.Empty,"Reload clears session marks");
            f.ClosePage(page);
        }
        static void ResolveConflict(Form parent)
        {
            var parts=ThreeWay.Build(new[]{"keep","old","tail"},new[]{"keep","one","tail"},
                new[]{"keep","two","tail"},CancellationToken.None);
            using(var timer=new System.Windows.Forms.Timer {Interval=80})
            {
                int step=0;
                timer.Tick+=delegate {
                    var dialog=Application.OpenForms.Cast<Form>().FirstOrDefault(w=>w.Text.StartsWith("三方合并"));
                    if(dialog==null)return;
                    timer.Stop();
                    var buttons=dialog.Controls.OfType<Button>().ToArray();
                    if(step++==0)
                    {
                        var panes=dialog.Controls.OfType<RichTextBox>().Where(b=>b.Visible).Select(b=>b.Text).ToArray();
                        Check(panes.Length==3&&panes.Contains("one")&&panes.Contains("old")&&panes.Contains("two"),"Left, ancestor, right conflict content");
                        Check(!buttons.First(b=>b.Text.StartsWith("预览结果")).Enabled,"Conflict requires decision");
                        buttons.First(b=>b.Text.StartsWith("采用左侧")).PerformClick();
                        Render(dialog,"conflict");
                        buttons.First(b=>b.Text.StartsWith("预览结果")).PerformClick();
                        timer.Start();
                    }else{
                        Check(dialog.Controls.OfType<RichTextBox>().Single(b=>b.Visible).Text=="keep\none\ntail","Merged preview text");
                        Render(dialog,"resolved");
                        buttons.First(b=>b.Text=="应用到编辑区").PerformClick();
                    }
                };
                timer.Start();
                var lines=MergeDialog.Resolve(parent,parts,"base.cpp","left.cpp","right.cpp",true);
                Check(lines!=null&&lines.SequenceEqual(new[]{"keep","one","tail"}),"Three-way merged selection");
            }
        }
        [STAThread] public static void Main(string[] args)
        {
            Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
            Control.CheckForIllegalCrossThreadCalls=true;
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            ToolStripManager.Renderer=new ToolStripProfessionalRenderer(new Colors()){RoundedEdges=false};
            shots=args.Length>=1?args[0]:null;
            Directory.CreateDirectory(Root);
            using(var f=new MainForm(new string[0],true))
            using(var loop=new ApplicationContext(f))
            {
                f.ShowInTaskbar=false;
                f.WindowState=FormWindowState.Normal;
                f.StartPosition=FormStartPosition.Manual;
                f.Location=new Point(-16000,-16000);
                f.Size=new Size(Ui.P(1380),Ui.P(825));
                f.Shown+=delegate {f.BeginInvoke(new Action(()=>Exercise(f,args)));};
                Application.Run(loop);
            }
        }
        static void Exercise(MainForm f,string[] args)
        {
            try{
                Render(f,"home");
                TestMarkers(f);
                ResolveConflict(f);
                TestOffice(f);
                if(args.Length==4&&args[1]=="--excel")TestExcelSample(f,args[2],args[3]);
                else if(args.Length>=3)
                {
                    f.Open(args[1],args[2]);Ready(f.Current);
                    Check(f.Current is FolderPage,"Folder page");
                    Render(f,"folders");
                    f.Current.Command(Keys.F8);
                    Render(f,"selected");
                    var a=Path.Combine(args[1],"src","mcu_handle.cpp");
                    var b=Path.Combine(args[2],"src","mcu_handle.cpp");
                    if(File.Exists(a)&&File.Exists(b))
                    {
                        f.Open(a,b);Ready(f.Current);
                        var p=(TextPage)f.Current;
                        var sampleDiff=Diff.Compare(File.ReadAllLines(a),File.ReadAllLines(b),new DiffOptions(),CancellationToken.None);
                        Check(p.View.Result.Blocks.Count==sampleDiff.Blocks.Count,"Sample matches current source files");
                        Render(f,"text");
                        if(sampleDiff.Blocks.Count>=2)
                        {
                            p.Command(Keys.F8); Check(p.View.Block==1,"Next block");
                            p.Command(Keys.F7); Check(p.View.Block==0,"Previous block");
                        }
                        p.View.Filter(3,p.View.Row);Render(f,"context");
                        p.View.Filter(0,sampleDiff.Blocks.Count>=4?p.View.Result.Blocks[3].RowStart:0);Render(f,"mergedetail");
                        p.View.Filter(0,0);
                        p.Command(Keys.Control|Keys.End);
                        p.Command(Keys.Control|Keys.Home);
                        f.Size=new Size(Ui.P(960),Ui.P(620));Render(f,"small");
                        f.Size=new Size(Ui.P(1380),Ui.P(825));
                        f.ClosePage(p);
                        Check(f.Current is FolderPage,"Return to folders");
                        if(args.Length==4)TestSavedSample(f,a,b,args[3]);
                    }
                    f.ClosePage(f.Current);
                    Render(f,"recent");
                }
                var left=Path.Combine(Root,Id+"-左.txt");
                var right=Path.Combine(Root,Id+"-右.txt");
                File.WriteAllText(left,"标题\n左\n中间\nxyz\n",new UTF8Encoding(false));
                File.WriteAllText(right,"标题\n右\n中间\n",new UTF8Encoding(false));
                f.Open(left,right); var text=(TextPage)f.Current;Ready(text);
                Check(text.View.Result.Blocks.Count==2,"2 blocks");
                text.Command(Keys.Control|Keys.R); Ready(text);
                Check(text.IsDirty(right)&&!text.IsDirty(left)&&text.View.Result.Blocks.Count==1,"Merge right");
                Check(File.ReadAllText(right).Contains("右"),"In-memory before save");
                text.Command(Keys.Control|Keys.Z); Ready(text);
                Check(!text.IsDirty(null)&&text.View.Result.Blocks.Count==2,"Undo");
                text.Command(Keys.Control|Keys.Y);Ready(text);
                Check(text.IsDirty(right)&&text.View.Result.Blocks.Count==1,"Redo");
                text.Command(Keys.F8);
                text.Command(Keys.Control|Keys.R);Ready(text);
                Check(text.View.Result.Blocks.Count==0,"Merged all blocks");
                text.Command(Keys.Control|Keys.S); Ready(text);
                Check(!text.IsDirty(null)&&File.ReadAllBytes(left).SequenceEqual(File.ReadAllBytes(right)),"Saved exact file");
                text.Reload();Ready(text);Check(text.View.Result.Blocks.Count==0,"Reload");
                f.ClosePage(text);
                File.WriteAllText(left,"abc");File.WriteAllText(right,"abc\n");
                f.Open(left,right);text=(TextPage)f.Current;Ready(text);
                Check(text.View.Result.Blocks.Count==1,"EOF-only change");
                text.Command(Keys.Control|Keys.A);
                Check(text.View.SelectedText()=="abc","Excluded synthetic EOF from copied text");
                text.Command(Keys.Control|Keys.End);
                text.Command(Keys.Control|Keys.L);
                text.Command(Keys.Control|Keys.S);Ready(text);
                Console.WriteLine("Final newline bytes: "+BitConverter.ToString(File.ReadAllBytes(left)));
                Check(File.ReadAllText(left)=="abc\n","Saved final newline");
                f.ClosePage(text);
                string missing=Path.Combine(Root,"new","new.txt");
                f.Open(missing,right);text=(TextPage)f.Current;Ready(text);
                text.Command(Keys.Control|Keys.R);Ready(text);
                Check(!text.IsDirty(null),"Missing side cannot erase existing file");
                text.Command(Keys.Control|Keys.L);Ready(text);text.Command(Keys.Control|Keys.S);
                Check(File.ReadAllText(missing)=="abc\n","New file opposite missing side");
                f.ClosePage(text);
                File.WriteAllText(right,"");
                var blank=Path.Combine(Root,"new","blank.txt");
                f.Open(blank,right);text=(TextPage)f.Current;Ready(text);
                Check(text.View.Result.Blocks.Count==1,"Differentiate missing vs empty");
                text.Command(Keys.Control|Keys.L); Ready(text);
                Check(text.IsDirty(blank),"Empty file creation is pending");
                using(var frame=Snapshot(text.View))
                    Check(Pixel(frame,0xFFCE32,false)!=Point.Empty,"New empty file shows a yellow gap mark");
                text.Command(Keys.Control|Keys.Z);Ready(text);
                Check(!text.IsDirty(null),"Cancel empty file creation");
                text.Command(Keys.Control|Keys.Y);Ready(text);text.Command(Keys.Control|Keys.S);
                Check(File.Exists(blank)&&new FileInfo(blank).Length==0,"Create empty file on save");
                using(var frame=Snapshot(text.View))
                    Check(Pixel(frame,0x48BA68,false)!=Point.Empty,"Saved empty file shows a green gap mark");
                f.ClosePage(text);
                File.WriteAllText(left,"1\n2\n3\n4\n5\n");
                File.WriteAllText(right,"1\nB\nC\nD\n5\n");
                f.Open(left,right);text=(TextPage)f.Current;Ready(text);
                text.Command(Keys.Shift|Keys.Down);
                Check(text.View.HasSelection,"Multiple rows selected");
                text.Command(Keys.Control|Keys.R);Ready(text);text.Command(Keys.Control|Keys.S);
                Check(File.ReadAllText(right)=="1\n2\n3\nD\n5\n","Partial block merged");
                text.Command(Keys.Control|Keys.Shift|Keys.L);Ready(text);
                text.Command(Keys.Control|Keys.S);
                Check(File.ReadAllText(left)==File.ReadAllText(right),"Whole text to left");
                f.ClosePage(text);
                File.WriteAllBytes(right,new byte[]{0,1,2,3,4,0,8});
                f.Open(left,right);text=(TextPage)f.Current;Ready(text);
                Check(text.View.Binary,"Hex preview");Render(f,"hex");
                f.ClosePage(text);
                Console.WriteLine("GUI tests passed: "+checks);
            }catch(Exception ex){
                Console.WriteLine(ex.GetType().Name+" "+ex.Message);Console.WriteLine(ex.StackTrace);Environment.ExitCode=1;
            }finally{
                f.Dispose();Application.ExitThread();
                if(Directory.Exists(FileStore.BackupDirectory))
                {
                    foreach(var file in Directory.GetFiles(FileStore.BackupDirectory,"*"+Id+"*"))
                        File.Delete(file);
                    if(sampleCopy!=null)
                        foreach(var note in Directory.GetFiles(FileStore.BackupDirectory,"*-mcu_handle.cpp.bak.txt"))
                            if(File.ReadLines(note).FirstOrDefault()==sampleCopy)
                            {File.Delete(Path.ChangeExtension(note,null));File.Delete(note);}
                }
                Directory.Delete(Root,true);
            }
        }
        static void TestOffice(MainForm f)
        {
            var a=Path.Combine(Root,"原版.xls");var b=Path.Combine(Root,"修订.xls");
            using(var v=XlsTests.Container(XlsTests.Workbook("")))File.WriteAllBytes(a,v.ToArray());
            using(var v=XlsTests.Container(XlsTests.Workbook("1904")))File.WriteAllBytes(b,v.ToArray());
            f.Open(a,b);Ready(f.Current);
            var x=(WorkbookPage)f.Current;
            Check(x.Grid.Pair.Name=="清单"&&x.Grid.Row.Left==5&&x.Grid.Row.Right==5,"XLS hidden worksheet and date comparison");
            Check(x.Grid.Value(0)=="1900-03-01"&&x.Grid.Value(1)=="1904-03-02","XLS values directly readable");
            Check(!x.Command(Keys.Control|Keys.S)&&!x.Command(Keys.Control|Keys.R),"Excel page is read-only");
            x.SelectSheet(0,0);
            Check(x.Grid.Go("IV65536")&&x.Grid.Value(1)=="底部","Last legacy cell by address");
            f.ClosePage(x);
            b=Path.ChangeExtension(b,"xlsx");
            using(var v=XlsxTests.Fixture(false,""))File.WriteAllBytes(b,v.ToArray());
            f.Open(a,b);Ready(f.Current);x=(WorkbookPage)f.Current;
            Check(x.Data.Sheets.Any(p=>p.Sides[0]==null)&&x.Data.Sheets.Any(p=>p.Sides[1]==null),"Cross-format workbooks and one-sided sheets");
            f.ClosePage(x);
            var doc=Path.ChangeExtension(a,"doc");
            using(var v=WordTests.Doc(""))File.WriteAllBytes(doc,v.ToArray());
            var doc2=Path.ChangeExtension(b,"doc");
            using(var v=WordTests.Doc("zero"))File.WriteAllBytes(doc2,v.ToArray());
            f.Open(doc,doc2);Ready(f.Current);
            var w=(WordPage)f.Current;
            Check(w.Result!=null&&w.Result.Rows.Count==5&&w.Result.Blocks.Count==0,"DOC binary files compared by text");
            f.ClosePage(w);
            a=Path.ChangeExtension(a,"docx");b=Path.ChangeExtension(b,"docx");
            string body="<w:p><w:r><w:t>产品检验记录</w:t></w:r></w:p>"+
                "<w:p><w:r><w:t>第一批电机共 190 台，检验已完成。</w:t></w:r></w:p>"+
                "<w:p><w:r><w:t>整改计划</w:t></w:r></w:p>"+
                "<w:p><w:r><w:t>下周跟进供应商反馈。</w:t></w:r></w:p>";
            using(var v=WordTests.Docx(body))File.WriteAllBytes(a,v.ToArray());
            using(var v=WordTests.Docx(body.Replace("190","370").Replace("下周","周五前")))File.WriteAllBytes(b,v.ToArray());
            f.Open(a,b);Ready(f.Current);w=(WordPage)f.Current;
            Check(w.Result.Blocks.Count==2&&w.View.SelectedText().Contains("190"),"DOCX highlights changed Chinese paragraph");
            Check(w.View.Parent.Parent is SplitContainer&&((SplitContainer)w.View.Parent.Parent).Panel2.Height>=Ui.P(70),"Word detail area has room for wrapped text");
            Render(f,"word");
            w.Command(Keys.F8);Check(w.View.Block==1,"Word next difference");
            Check(!w.Command(Keys.Control|Keys.R)&&!w.Command(Keys.Control|Keys.S),"Word cannot merge or save");
            f.ClosePage(w);
            f.Open(doc,b);Ready(f.Current);
            Check(((WordPage)f.Current).Result.Blocks.Count>0,"Mixed DOC/DOCX");
            f.ClosePage(f.Current);
        }
        static void TestExcelSample(MainForm f,string a,string b)
        {
            f.Open(a,b);Ready(f.Current);
            var page=(WorkbookPage)f.Current;
            var grid=page.Grid;
            Check(page.Data.Sheets.Count==2&&page.Data.Sheets[0].Count==0,"Both worksheets loaded; design sheet unchanged");
            Check(grid.Pair.Name=="品质检验"&&grid.VisibleRows.Count==3,"Select changed worksheet and show three changed rows");
            Check(grid.Pair.Modified==1&&grid.Pair.Added==1&&grid.Pair.Removed==1,"One modified, one added, one removed");
            Check(grid.Row.Left==8&&grid.Column==2&&grid.Value(1).Contains("789"),"B8 change selected");
            Check(grid.Go("G30")&&grid.Side==1&&grid.Value(1)=="临时"&&grid.Mode==1,"G30 selects visible insertion instead of unrelated row");
            Check(grid.Go("D8")&&grid.Value(1).Contains("这是真的吗"),"D8 readable");
            using(var timer=new System.Windows.Forms.Timer{Interval=80})
            {
                bool inspected=false;
                timer.Tick+=delegate {
                    var dialog=Application.OpenForms.Cast<Form>().FirstOrDefault(w=>w.Text.Contains("单元格对照"));
                    if(dialog==null)return;
                    timer.Stop();
                    var text=dialog.Controls.OfType<TableLayoutPanel>().Single().Controls.OfType<Panel>()
                        .SelectMany(panel=>panel.Controls.OfType<RichTextBox>()).ToArray();
                    inspected=text.Length==2&&text.All(c=>c.ReadOnly)&&text.Any(c=>c.Text==grid.Value(1));
                    dialog.Close();
                };
                timer.Start();grid.Key(Keys.Enter);
                Check(inspected,"Excel full cell inspection is read-only");
            }
            Render(f,"excel");
            page.Command(Keys.F8);Check(grid.Row.Left==18&&grid.Row.Right<0,"Removed row 18");
            page.Command(Keys.F8);Check(grid.Row.Right==30&&grid.Row.Left<0,"Inserted row 30");
            Check(grid.Go("G30")&&grid.Value(1)=="临时"&&grid.Pair.Image(1,30,5)!=null,"G30 value and floating picture");
            Render(f,"added");
            var oldSize=f.Size;
            f.Size=new Size(Ui.P(970),Ui.P(625));Render(f,"narrow");
            f.Size=oldSize;
            grid.Filter(0);
            Check(grid.Column==7&&grid.Side==1&&grid.Value(1)=="临时","Preserve selected cell while switching filters");
            Check(grid.Go("B30")&&grid.Value(1)=="测试行","B30 value");
            Check(grid.Find("测试项",false)&&grid.Column==4&&grid.Row.Right==30,"Find inserted D30");
            Check(grid.Pair.Result.Rows.Any(r=>r.Left==30&&r.Right==29&&r.Block<0),"Row shift produces no false positives");
            Render(f,"allrows");
            page.SelectSheet(0,1);Check(grid.VisibleRows.Count==11&&grid.Mode==0,"Switch to identical worksheet");
            page.SelectSheet(1,1);page.Reload();Ready(page);Check(grid.VisibleRows.Count==3,"Refresh preserves sheet");
            f.ClosePage(page);
        }
        static void TestSavedSample(MainForm f,string left,string expected,string originalRight)
        {
            // The optional before/after fixture is always exercised on private copies.
            string a=Path.Combine(Root,"left","mcu_handle.cpp");
            sampleCopy=Path.Combine(Root,"right","mcu_handle.cpp");
            Directory.CreateDirectory(Path.GetDirectoryName(a));
            Directory.CreateDirectory(Path.GetDirectoryName(sampleCopy));
            File.Copy(left,a);File.Copy(originalRight,sampleCopy);
            f.Open(a,sampleCopy);var page=(TextPage)f.Current;Ready(page);
            var buttons=page.Controls.OfType<PairBox>().Single().SaveButtons;
            Check(page.View.Result.Blocks.Count==11,"Before merge: 11 differences");
            var block=page.View.Result.Blocks.Single(h=>h.LeftStart==1641);
            page.View.Filter(0,block.RowStart);Render(f,"before-merge");
            ClickArrow(page,false);
            Check(page.View.Result.Blocks.Count==10&&buttons[1].Enabled&&!buttons[0].Enabled,"After merge: 10 differences, only right pending");
            Check(File.ReadAllBytes(sampleCopy).SequenceEqual(File.ReadAllBytes(originalRight)),"Sample remains unchanged before save");
            Render(f,"after-merge");
            buttons[1].PerformClick();Ready(page);
            Check(!buttons[1].Enabled&&File.ReadAllBytes(sampleCopy).SequenceEqual(File.ReadAllBytes(expected)),"Right save matches reference byte for byte");
            Render(f,"after-save");f.ClosePage(page);
        }
    }
}
