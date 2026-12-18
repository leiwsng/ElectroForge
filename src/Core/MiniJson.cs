using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;

namespace ElectroForge.Core
{
    /// <summary>
    /// Lightweight, zero-dependency RFC-8259 JSON serializer/deserializer compatible with both
    /// .NET Framework 4.8.1 and modern .NET 8/10 (replaces System.Web.Extensions JavaScriptSerializer).
    /// Objects deserialize to Dictionary&lt;string, object&gt; and arrays deserialize to object[].
    /// </summary>
    public static class MiniJson
    {
        public static object DeserializeObject(string json)
        {
            if (json == null) throw new ArgumentNullException("json");
            var parser = new Parser(json);
            var val = parser.ParseValue();
            parser.SkipWhitespace();
            if (!parser.AtEnd)
                throw new InvalidDataException("JSON 解析失败：末尾存在多余字符（位置 " + parser.Pos + "）。");
            return val;
        }

        public static string Serialize(object value)
        {
            var sb = new StringBuilder(256);
            WriteValue(sb, value, 0);
            return sb.ToString();
        }

        private static void WriteValue(StringBuilder sb, object value, int depth)
        {
            if (depth > 64) throw new InvalidOperationException("JSON 序列化嵌套层数超过上限。");
            if (value == null)
            {
                sb.Append("null");
                return;
            }
            var s = value as string;
            if (s != null)
            {
                WriteString(sb, s);
                return;
            }
            if (value is bool)
            {
                sb.Append((bool)value ? "true" : "false");
                return;
            }
            if (value is char)
            {
                WriteString(sb, value.ToString());
                return;
            }
            if (value is int || value is long || value is short || value is byte || value is sbyte ||
                value is uint || value is ulong || value is ushort)
            {
                sb.Append(Convert.ToString(value, CultureInfo.InvariantCulture));
                return;
            }
            if (value is double)
            {
                var d = (double)value;
                if (double.IsNaN(d) || double.IsInfinity(d)) sb.Append("null");
                else sb.Append(d.ToString("R", CultureInfo.InvariantCulture));
                return;
            }
            if (value is float)
            {
                var f = (float)value;
                if (float.IsNaN(f) || float.IsInfinity(f)) sb.Append("null");
                else sb.Append(f.ToString("R", CultureInfo.InvariantCulture));
                return;
            }
            if (value is decimal)
            {
                sb.Append(((decimal)value).ToString(CultureInfo.InvariantCulture));
                return;
            }
            var dict = value as IDictionary;
            if (dict != null)
            {
                sb.Append('{');
                var first = true;
                foreach (DictionaryEntry entry in dict)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    WriteString(sb, Convert.ToString(entry.Key, CultureInfo.InvariantCulture) ?? "");
                    sb.Append(':');
                    WriteValue(sb, entry.Value, depth + 1);
                }
                sb.Append('}');
                return;
            }
            var seq = value as IEnumerable;
            if (seq != null)
            {
                sb.Append('[');
                var first = true;
                foreach (var item in seq)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    WriteValue(sb, item, depth + 1);
                }
                sb.Append(']');
                return;
            }
            if (value is Enum)
            {
                sb.Append(Convert.ToInt64(value, CultureInfo.InvariantCulture));
                return;
            }

            // Anonymous types / plain POCO objects
            sb.Append('{');
            var props = value.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance);
            var wrote = false;
            foreach (var p in props)
            {
                if (!p.CanRead || p.GetIndexParameters().Length > 0) continue;
                if (wrote) sb.Append(',');
                wrote = true;
                WriteString(sb, p.Name);
                sb.Append(':');
                WriteValue(sb, p.GetValue(value, null), depth + 1);
            }
            sb.Append('}');
        }

        private static void WriteString(StringBuilder sb, string s)
        {
            sb.Append('"');
            for (var i = 0; i < s.Length; i++)
            {
                var c = s[i];
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20)
                        {
                            sb.Append("\\u");
                            sb.Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        }
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }

        private sealed class Parser
        {
            private readonly string text;
            private int pos;
            private int depth;

            public int Pos { get { return pos; } }
            public bool AtEnd { get { return pos >= text.Length; } }

            public Parser(string json)
            {
                text = json;
                pos = 0;
                if (text.Length > 0 && text[0] == '\uFEFF') pos = 1;
            }

            public void SkipWhitespace()
            {
                while (pos < text.Length)
                {
                    var c = text[pos];
                    if (c == ' ' || c == '\t' || c == '\r' || c == '\n') pos++;
                    else break;
                }
            }

            public object ParseValue()
            {
                SkipWhitespace();
                if (AtEnd) throw new InvalidDataException("JSON 提前结束。");
                var c = text[pos];
                switch (c)
                {
                    case '{': return ParseObject();
                    case '[': return ParseArray();
                    case '"': return ParseString();
                    case 't': return ParseLiteral("true", true);
                    case 'f': return ParseLiteral("false", false);
                    case 'n': return ParseLiteral("null", null);
                    default:
                        if (c == '-' || (c >= '0' && c <= '9')) return ParseNumber();
                        throw new InvalidDataException("JSON 语法错误：意外字符 '" + c + "'（位置 " + pos + "）。");
                }
            }

            private object ParseLiteral(string literal, object value)
            {
                if (pos + literal.Length > text.Length ||
                    string.Compare(text, pos, literal, 0, literal.Length, StringComparison.Ordinal) != 0)
                    throw new InvalidDataException("JSON 语法错误：无效字面量（位置 " + pos + "）。");
                pos += literal.Length;
                return value;
            }

            private Dictionary<string, object> ParseObject()
            {
                if (++depth > 64) throw new InvalidDataException("JSON 嵌套层数超过上限。");
                pos++; // '{'
                var dict = new Dictionary<string, object>();
                SkipWhitespace();
                if (!AtEnd && text[pos] == '}')
                {
                    pos++;
                    depth--;
                    return dict;
                }
                while (true)
                {
                    SkipWhitespace();
                    if (AtEnd || text[pos] != '"')
                        throw new InvalidDataException("JSON 对象缺少属性名字符串（位置 " + pos + "）。");
                    var key = ParseString();
                    SkipWhitespace();
                    if (AtEnd || text[pos] != ':')
                        throw new InvalidDataException("JSON 对象缺少冒号（位置 " + pos + "）。");
                    pos++;
                    dict[key] = ParseValue();
                    SkipWhitespace();
                    if (AtEnd) throw new InvalidDataException("JSON 对象未闭合。");
                    if (text[pos] == '}') { pos++; depth--; return dict; }
                    if (text[pos] != ',') throw new InvalidDataException("JSON 对象缺少逗号（位置 " + pos + "）。");
                    pos++;
                }
            }

            private object[] ParseArray()
            {
                if (++depth > 64) throw new InvalidDataException("JSON 嵌套层数超过上限。");
                pos++; // '['
                var list = new List<object>();
                SkipWhitespace();
                if (!AtEnd && text[pos] == ']')
                {
                    pos++;
                    depth--;
                    return list.ToArray();
                }
                while (true)
                {
                    list.Add(ParseValue());
                    SkipWhitespace();
                    if (AtEnd) throw new InvalidDataException("JSON 数组未闭合。");
                    if (text[pos] == ']') { pos++; depth--; return list.ToArray(); }
                    if (text[pos] != ',') throw new InvalidDataException("JSON 数组缺少逗号（位置 " + pos + "）。");
                    pos++;
                }
            }

            private string ParseString()
            {
                pos++; // '"'
                var sb = new StringBuilder();
                while (pos < text.Length)
                {
                    var c = text[pos++];
                    if (c == '"') return sb.ToString();
                    if (c == '\\')
                    {
                        if (pos >= text.Length) throw new InvalidDataException("JSON 字符串转义未完成。");
                        var esc = text[pos++];
                        switch (esc)
                        {
                            case '"': sb.Append('"'); break;
                            case '\\': sb.Append('\\'); break;
                            case '/': sb.Append('/'); break;
                            case 'b': sb.Append('\b'); break;
                            case 'f': sb.Append('\f'); break;
                            case 'n': sb.Append('\n'); break;
                            case 'r': sb.Append('\r'); break;
                            case 't': sb.Append('\t'); break;
                            case 'u':
                                if (pos + 4 > text.Length) throw new InvalidDataException("JSON Unicode 转义不完整。");
                                int code;
                                if (!int.TryParse(text.Substring(pos, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code))
                                    throw new InvalidDataException("JSON Unicode 转义无效。");
                                pos += 4;
                                sb.Append((char)code);
                                break;
                            default:
                                throw new InvalidDataException("JSON 不支持的转义字符 \\" + esc + "。");
                        }
                    }
                    else sb.Append(c);
                }
                throw new InvalidDataException("JSON 字符串未闭合。");
            }

            private object ParseNumber()
            {
                var start = pos;
                if (text[pos] == '-') pos++;
                if (pos >= text.Length || text[pos] < '0' || text[pos] > '9')
                    throw new InvalidDataException("JSON 数字格式无效（位置 " + start + "）。");
                while (pos < text.Length && text[pos] >= '0' && text[pos] <= '9') pos++;
                var isFloat = false;
                if (pos < text.Length && text[pos] == '.')
                {
                    isFloat = true;
                    pos++;
                    if (pos >= text.Length || text[pos] < '0' || text[pos] > '9')
                        throw new InvalidDataException("JSON 小数部分无效（位置 " + start + "）。");
                    while (pos < text.Length && text[pos] >= '0' && text[pos] <= '9') pos++;
                }
                if (pos < text.Length && (text[pos] == 'e' || text[pos] == 'E'))
                {
                    isFloat = true;
                    pos++;
                    if (pos < text.Length && (text[pos] == '+' || text[pos] == '-')) pos++;
                    if (pos >= text.Length || text[pos] < '0' || text[pos] > '9')
                        throw new InvalidDataException("JSON 指数部分无效（位置 " + start + "）。");
                    while (pos < text.Length && text[pos] >= '0' && text[pos] <= '9') pos++;
                }
                var slice = text.Substring(start, pos - start);
                if (!isFloat)
                {
                    int i32;
                    if (int.TryParse(slice, NumberStyles.Integer, CultureInfo.InvariantCulture, out i32)) return i32;
                    long i64;
                    if (long.TryParse(slice, NumberStyles.Integer, CultureInfo.InvariantCulture, out i64)) return i64;
                }
                double d;
                if (!double.TryParse(slice, NumberStyles.Float, CultureInfo.InvariantCulture, out d))
                    throw new InvalidDataException("JSON 数值溢出：" + slice);
                return d;
            }
        }
    }
}
