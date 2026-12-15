using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace LiveTool.Core
{
    /// <summary>
    /// Bộ đọc/ghi JSON gọn nhẹ theo RFC 8259, không phụ thuộc System.Xml hay DataContractJsonSerializer.
    /// Giúp LiveEngine.exe và LiveWatchdog.exe giảm mạnh dung lượng bộ nhớ trên Windows 7+.
    /// </summary>
    public static class MiniJson
    {
        public static object Parse(string json)
        {
            if (json == null) throw new FormatException("JSON rỗng.");
            int i = 0;
            if (json.Length > 0 && json[0] == '\uFEFF') i = 1;
            var p = new Parser(json, i);
            var val = p.ReadValue();
            p.SkipWs();
            if (!p.End) throw new FormatException("Dữ liệu thừa ở cuối JSON.");
            return val;
        }

        public static Dictionary<string, object> ParseObject(string json)
        {
            var v = Parse(json) as Dictionary<string, object>;
            if (v == null) throw new FormatException("JSON gốc phải là object.");
            return v;
        }

        public static string Stringify(object value, bool indent = false)
        {
            var sb = new StringBuilder(256);
            WriteValue(sb, value, indent, 0);
            return sb.ToString();
        }

        // ---------- Typed helpers ----------

        public static string GetStr(Dictionary<string, object> d, string key, string def = "")
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null) return def;
            var s = v as string;
            return s != null ? s : Convert.ToString(v, CultureInfo.InvariantCulture);
        }

        public static int GetInt(Dictionary<string, object> d, string key, int def = 0)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null) return def;
            try
            {
                if (v is long) return unchecked((int)(long)v);
                if (v is int) return (int)v;
                if (v is double) return (int)(double)v;
                int parsed;
                return int.TryParse(Convert.ToString(v, CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed) ? parsed : def;
            }
            catch { return def; }
        }

        public static long GetLong(Dictionary<string, object> d, string key, long def = 0)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null) return def;
            try
            {
                if (v is long) return (long)v;
                if (v is int) return (int)v;
                if (v is double) return (long)(double)v;
                long parsed;
                return long.TryParse(Convert.ToString(v, CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed) ? parsed : def;
            }
            catch { return def; }
        }

        public static double GetDouble(Dictionary<string, object> d, string key, double def = 0)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null) return def;
            try
            {
                if (v is double) return (double)v;
                if (v is long) return (long)v;
                if (v is int) return (int)v;
                double parsed;
                return double.TryParse(Convert.ToString(v, CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out parsed) ? parsed : def;
            }
            catch { return def; }
        }

        public static bool GetBool(Dictionary<string, object> d, string key, bool def = false)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null) return def;
            if (v is bool) return (bool)v;
            bool b;
            return bool.TryParse(Convert.ToString(v, CultureInfo.InvariantCulture), out b) ? b : def;
        }

        public static Dictionary<string, object> GetDict(Dictionary<string, object> d, string key)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v)) return null;
            return v as Dictionary<string, object>;
        }

        public static List<object> GetList(Dictionary<string, object> d, string key)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v)) return null;
            return v as List<object>;
        }

        // ---------- Parser ----------

        sealed class Parser
        {
            const int MaxDepth = 64;
            readonly string _s;
            int _i;
            int _depth;

            public Parser(string s, int start)
            {
                _s = s;
                _i = start;
            }

            public bool End { get { return _i >= _s.Length; } }

            public void SkipWs()
            {
                while (_i < _s.Length)
                {
                    char c = _s[_i];
                    if (c == ' ' || c == '\t' || c == '\r' || c == '\n') _i++;
                    else break;
                }
            }

            char Peek()
            {
                if (_i >= _s.Length) throw new FormatException("JSON bị cắt cụt.");
                return _s[_i];
            }

            char Next()
            {
                if (_i >= _s.Length) throw new FormatException("JSON bị cắt cụt.");
                return _s[_i++];
            }

            public object ReadValue()
            {
                SkipWs();
                char c = Peek();
                if (c == '{') return ReadObject();
                if (c == '[') return ReadArray();
                if (c == '"') return ReadString();
                if (c == 't') { Expect("true"); return true; }
                if (c == 'f') { Expect("false"); return false; }
                if (c == 'n') { Expect("null"); return null; }
                if (c == '-' || (c >= '0' && c <= '9')) return ReadNumber();
                throw new FormatException("Ký tự không hợp lệ tại vị trí " + _i + ".");
            }

            void Expect(string literal)
            {
                if (_i + literal.Length > _s.Length || string.CompareOrdinal(_s, _i, literal, 0, literal.Length) != 0)
                    throw new FormatException("JSON không đúng cú pháp tại vị trí " + _i + ".");
                _i += literal.Length;
            }

            Dictionary<string, object> ReadObject()
            {
                if (++_depth > MaxDepth) throw new FormatException("JSON lồng quá sâu.");
                try
                {
                    Next(); // '{'
                    var d = new Dictionary<string, object>(StringComparer.Ordinal);
                    SkipWs();
                    if (Peek() == '}') { Next(); return d; }
                    while (true)
                    {
                        SkipWs();
                        if (Peek() != '"') throw new FormatException("Thiếu tên trường tại vị trí " + _i + ".");
                        string key = ReadString();
                        SkipWs();
                        if (Next() != ':') throw new FormatException("Thiếu dấu ':' tại vị trí " + _i + ".");
                        d[key] = ReadValue();
                        SkipWs();
                        char sep = Next();
                        if (sep == '}') return d;
                        if (sep != ',') throw new FormatException("Thiếu dấu ',' hoặc '}' tại vị trí " + _i + ".");
                    }
                }
                finally
                {
                    _depth--;
                }
            }

            List<object> ReadArray()
            {
                if (++_depth > MaxDepth) throw new FormatException("JSON lồng quá sâu.");
                try
                {
                    Next(); // '['
                    var list = new List<object>();
                    SkipWs();
                    if (Peek() == ']') { Next(); return list; }
                    while (true)
                    {
                        list.Add(ReadValue());
                        SkipWs();
                        char sep = Next();
                        if (sep == ']') return list;
                        if (sep != ',') throw new FormatException("Thiếu dấu ',' hoặc ']' tại vị trí " + _i + ".");
                    }
                }
                finally
                {
                    _depth--;
                }
            }

            string ReadString()
            {
                Next(); // '"'
                var sb = new StringBuilder();
                while (true)
                {
                    char c = Next();
                    if (c == '"') return sb.ToString();
                    if (c < 0x20) throw new FormatException("Ký tự điều khiển không hợp lệ trong chuỗi JSON.");
                    if (c != '\\') { sb.Append(c); continue; }
                    char esc = Next();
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
                            sb.Append(ReadHex4());
                            break;
                        default:
                            throw new FormatException("Ký tự escape không hợp lệ: \\" + esc);
                    }
                }
            }

            char ReadHex4()
            {
                if (_i + 4 > _s.Length) throw new FormatException("Mã \\uXXXX bị cắt cụt.");
                int val = 0;
                for (int k = 0; k < 4; k++)
                {
                    char ch = _s[_i++];
                    int d;
                    if (ch >= '0' && ch <= '9') d = ch - '0';
                    else if (ch >= 'a' && ch <= 'f') d = 10 + (ch - 'a');
                    else if (ch >= 'A' && ch <= 'F') d = 10 + (ch - 'A');
                    else throw new FormatException("Mã hex không hợp lệ trong \\uXXXX.");
                    val = (val << 4) | d;
                }
                return (char)val;
            }

            object ReadNumber()
            {
                int start = _i;
                if (_s[_i] == '-') _i++;
                if (_i >= _s.Length || _s[_i] < '0' || _s[_i] > '9')
                    throw new FormatException("Số không hợp lệ tại vị trí " + start + ".");
                if (_s[_i] == '0') _i++;
                else while (_i < _s.Length && _s[_i] >= '0' && _s[_i] <= '9') _i++;

                bool isFloat = false;
                if (_i < _s.Length && _s[_i] == '.')
                {
                    isFloat = true;
                    _i++;
                    if (_i >= _s.Length || _s[_i] < '0' || _s[_i] > '9')
                        throw new FormatException("Phần thập phân không hợp lệ tại vị trí " + start + ".");
                    while (_i < _s.Length && _s[_i] >= '0' && _s[_i] <= '9') _i++;
                }
                if (_i < _s.Length && (_s[_i] == 'e' || _s[_i] == 'E'))
                {
                    isFloat = true;
                    _i++;
                    if (_i < _s.Length && (_s[_i] == '+' || _s[_i] == '-')) _i++;
                    if (_i >= _s.Length || _s[_i] < '0' || _s[_i] > '9')
                        throw new FormatException("Số mũ không hợp lệ tại vị trí " + start + ".");
                    while (_i < _s.Length && _s[_i] >= '0' && _s[_i] <= '9') _i++;
                }

                string numStr = _s.Substring(start, _i - start);
                if (!isFloat)
                {
                    long l;
                    if (long.TryParse(numStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out l)) return l;
                }
                double d;
                if (!double.TryParse(numStr, NumberStyles.Float, CultureInfo.InvariantCulture, out d) || double.IsInfinity(d) || double.IsNaN(d))
                    throw new FormatException("Số vượt giới hạn tại vị trí " + start + ".");
                return d;
            }
        }

        // ---------- Serializer ----------

        static void WriteValue(StringBuilder sb, object value, bool indent, int depth)
        {
            if (value == null) { sb.Append("null"); return; }
            var str = value as string;
            if (str != null) { WriteString(sb, str); return; }
            if (value is bool) { sb.Append((bool)value ? "true" : "false"); return; }
            if (value is int || value is long || value is short || value is byte || value is uint || value is ulong)
            {
                sb.Append(Convert.ToString(value, CultureInfo.InvariantCulture));
                return;
            }
            if (value is double || value is float || value is decimal)
            {
                double dbl = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                if (double.IsNaN(dbl) || double.IsInfinity(dbl)) sb.Append("0");
                else sb.Append(dbl.ToString("G17", CultureInfo.InvariantCulture));
                return;
            }
            var dict = value as IDictionary;
            if (dict != null)
            {
                WriteDict(sb, dict, indent, depth);
                return;
            }
            var list = value as IEnumerable;
            if (list != null)
            {
                WriteList(sb, list, indent, depth);
                return;
            }
            WriteString(sb, Convert.ToString(value, CultureInfo.InvariantCulture));
        }

        static void WriteDict(StringBuilder sb, IDictionary dict, bool indent, int depth)
        {
            sb.Append('{');
            bool first = true;
            foreach (DictionaryEntry de in dict)
            {
                if (!first) sb.Append(',');
                first = false;
                if (indent) { sb.Append('\n'); sb.Append(' ', (depth + 1) * 2); }
                WriteString(sb, Convert.ToString(de.Key, CultureInfo.InvariantCulture) ?? "");
                sb.Append(indent ? ": " : ":");
                WriteValue(sb, de.Value, indent, depth + 1);
            }
            if (indent && !first) { sb.Append('\n'); sb.Append(' ', depth * 2); }
            sb.Append('}');
        }

        static void WriteList(StringBuilder sb, IEnumerable list, bool indent, int depth)
        {
            sb.Append('[');
            bool first = true;
            foreach (var item in list)
            {
                if (!first) sb.Append(',');
                first = false;
                if (indent) { sb.Append('\n'); sb.Append(' ', (depth + 1) * 2); }
                WriteValue(sb, item, indent, depth + 1);
            }
            if (indent && !first) { sb.Append('\n'); sb.Append(' ', depth * 2); }
            sb.Append(']');
        }

        static void WriteString(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (char c in s)
            {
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
                        if (c < 0x20) sb.AppendFormat(CultureInfo.InvariantCulture, "\\u{0:x4}", (int)c);
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }
    }
}
