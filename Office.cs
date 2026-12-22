using System;
using System.IO;

namespace TwinDiff
{
    internal static class Office
    {
        internal static bool Excel(string path)
        {
            var ext=Path.GetExtension(path).ToLowerInvariant();
            return ext==".xlsx" || ext==".xls";
        }
        internal static bool Word(string path)
        {
            var ext=Path.GetExtension(path).ToLowerInvariant();
            return ext==".docx" || ext==".doc";
        }
        internal static ComparePage Create(MainForm host,string a,string b)
        {
            if(Excel(a)&&Excel(b))return new WorkbookPage(host,a,b);
            if(Word(a)&&Word(b))return new WordPage(host,a,b);
            if(Excel(a)||Excel(b)||Word(a)||Word(b))
                throw new InvalidDataException("请选择两份 Excel 工作簿（.xls、.xlsx）或两份 Word 文档（.doc、.docx）。");
            return new TextPage(host,a,b);
        }

        // Office and WPS may hold an open write handle. Read the on-disk snapshot only.
        internal static T Read<T>(string path,Func<Stream,T> read,T missing)
        {
            FileStream stream;
            try { stream=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete); }
            catch(FileNotFoundException){return missing;}
            catch(DirectoryNotFoundException){return missing;}
            catch(IOException ex){throw new IOException("无法读取 "+Path.GetFileName(path)+"。请保存文件并关闭占用它的程序后按 F5 重试。",ex);}
            using(stream)
            {
                long size=stream.Length;
                var stamp=File.GetLastWriteTimeUtc(path);
                if(size==0)throw new InvalidDataException(Path.GetFileName(path)+" 是空文件。");
                if(Path.GetExtension(path).EndsWith("x",StringComparison.OrdinalIgnoreCase))
                {
                    int first=stream.ReadByte(),second=stream.ReadByte();
                    stream.Position=0;
                    if(first==0xD0&&second==0xCF)
                        throw new InvalidDataException(Path.GetFileName(path)+" 可能已加密或扩展名与格式不一致，请使用未加密的 Office 文件。");
                }
                T result;
                try {result=read(stream);}
                catch(InvalidDataException ex) {throw new InvalidDataException(Path.GetFileName(path)+"   "+ex.Message,ex);}
                var current=new FileInfo(path);
                if(!current.Exists||current.Length!=size||current.LastWriteTimeUtc!=stamp)
                    throw new IOException("读取期间文件已更改，请按 F5 重新比较。");
                return result;
            }
        }
    }
}
