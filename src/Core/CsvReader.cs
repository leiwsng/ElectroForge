using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace ElectroForge.Core
{
    /// <summary>
    /// Minimal RFC-4180 CSV reader compatible with .NET Framework 4.8.1 and modern .NET 8/10
    /// (replaces Microsoft.VisualBasic.FileIO.TextFieldParser).
    /// </summary>
    public sealed class CsvRow
    {
        public int LineNumber { get; set; }
        public string[] Fields { get; set; }
    }

    public static class CsvReader
    {
        public static List<CsvRow> ReadFile(string path, Encoding encoding = null)
        {
            using (var reader = new StreamReader(path, encoding ?? Encoding.UTF8, true))
                return Read(reader);
        }

        public static List<CsvRow> Read(TextReader reader)
        {
            var rows = new List<CsvRow>();
            var lineNo = 0;
            var currentLine = 1;
            var fields = new List<string>();
            var sb = new StringBuilder();
            var inQuotes = false;
            var atFieldStart = true;
            var rowHasContent = false;
            int ch;

            while ((ch = reader.Read()) != -1)
            {
                var c = (char)ch;
                if (lineNo == 0 && c == '\uFEFF') { lineNo = 1; continue; }
                if (lineNo == 0) lineNo = 1;

                if (inQuotes)
                {
                    if (c == '"')
                    {
                        if (reader.Peek() == '"')
                        {
                            reader.Read();
                            sb.Append('"');
                        }
                        else
                        {
                            inQuotes = false;
                        }
                    }
                    else
                    {
                        if (c == '\n') currentLine++;
                        sb.Append(c);
                    }
                }
                else
                {
                    if (c == '"' && atFieldStart)
                    {
                        inQuotes = true;
                        atFieldStart = false;
                        rowHasContent = true;
                    }
                    else if (c == ',')
                    {
                        fields.Add(sb.ToString());
                        sb.Length = 0;
                        atFieldStart = true;
                        rowHasContent = true;
                    }
                    else if (c == '\r' || c == '\n')
                    {
                        if (c == '\r' && reader.Peek() == '\n') reader.Read();
                        if (rowHasContent || fields.Count > 0 || sb.Length > 0)
                        {
                            fields.Add(sb.ToString());
                            rows.Add(new CsvRow { LineNumber = lineNo, Fields = fields.ToArray() });
                            fields.Clear();
                            sb.Length = 0;
                            rowHasContent = false;
                        }
                        currentLine++;
                        lineNo = currentLine;
                        atFieldStart = true;
                    }
                    else
                    {
                        sb.Append(c);
                        atFieldStart = false;
                        rowHasContent = true;
                    }
                }
            }

            if (rowHasContent || fields.Count > 0 || sb.Length > 0)
            {
                fields.Add(sb.ToString());
                rows.Add(new CsvRow { LineNumber = lineNo == 0 ? 1 : lineNo, Fields = fields.ToArray() });
            }

            return rows;
        }
    }
}
