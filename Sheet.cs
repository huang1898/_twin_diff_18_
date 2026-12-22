using System;
using System.Collections.Generic;
using System.IO;
using System.Globalization;

namespace TwinDiff
{
    internal enum Display { Numeric, Date, Time }

    // Keep the two Excel readers consistent when comparing the same values across formats.
    internal static class ExcelFormat
    {
        internal static string Number(double value, Display display, bool date1904)
        {
            if (value < 0 || value >= 2958466 || display == Display.Numeric)
                return value.ToString("G15", CultureInfo.InvariantCulture);
            // Excel's 1900 calendar includes a fictitious leap day; preserve its serial.
            bool leap = !date1904 && value >= 60 && value < 61;
            double serial = value + (date1904 ? 1462 : value < 60 ? 1 : 0);
            if (serial >= 2958466) return value.ToString("G15", CultureInfo.InvariantCulture);
            var date = DateTime.FromOADate(serial);
            string day = leap ? "1900-02-29" : date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            string time = date.ToString(date.Millisecond == 0 ? "HH:mm:ss" : "HH:mm:ss.fff", CultureInfo.InvariantCulture);
            if (display == Display.Time && value < 1) return time;
            return date.TimeOfDay == TimeSpan.Zero ? day : day + " " + time;
        }

        internal static Display BuiltIn(int id)
        {
            if ((id >= 18 && id <= 21) || id == 32 || id == 33 || (id >= 45 && id <= 47) ||
                id == 55 || id == 56) return Display.Time;
            if ((id >= 14 && id <= 22) || (id >= 27 && id <= 36) || (id >= 50 && id <= 58))
                return Display.Date;
            return Display.Numeric;
        }

        internal static Display ParseFormat(string code)
        {
            bool quoted = false, time = false, month = false;
            for (int i = 0; i < code.Length; i++)
            {
                char c = Char.ToLowerInvariant(code[i]);
                if (c == '"') { quoted = !quoted; continue; }
                if (quoted) continue;
                if (c == ';') break;
                if (c == '\\' || c == '_' || c == '*') { i++; continue; }
                if (c == '[')
                {
                    int end = code.IndexOf(']', i);
                    if (end < 0) break;
                    if (end > i + 1 && "hms".IndexOf(Char.ToLowerInvariant(code[i + 1])) >= 0) time = true;
                    i = end;
                }
                else if (c == 'y' || c == 'd') return Display.Date;
                else if (c == 'h' || c == 's') time = true;
                else if (c == 'm') month = true;
            }
            return time ? Display.Time : month ? Display.Date : Display.Numeric;
        }
    }

    // Sheet coordinates are one-based. Blank formatting alone never creates a row.
    internal sealed class Sheet
    {
        internal readonly string Name;
        internal readonly SortedDictionary<int,SortedDictionary<int,string>> Rows =
            new SortedDictionary<int,SortedDictionary<int,string>>();
        int cells;
        long characters;
        internal Sheet(string name) { Name=name; }

        internal void Put(int row,int col,string value)
        {
            if(String.IsNullOrEmpty(value))return;
            if(row<1||row>1048576||col<1||col>16384)
                throw new InvalidDataException("单元格坐标超出工作表范围。");
            SortedDictionary<int,string> line;
            if(!Rows.TryGetValue(row,out line))Rows[row]=line=new SortedDictionary<int,string>();
            if(++cells>1000000 || Rows.Count>300000 || (characters+=value.Length)>32000000)
                throw new InvalidDataException("工作表过大，无法完整比较。");
            line[col]=value;
        }
        internal string Get(int row,int col)
        {
            SortedDictionary<int,string> line;
            string value;
            return Rows.TryGetValue(row,out line)&&line.TryGetValue(col,out value)?value:"";
        }
        internal static string Column(int n)
        {
            string name="";
            while(n>0){n--;name=(char)('A'+n%26)+name;n/=26;}
            return name;
        }
    }
}
