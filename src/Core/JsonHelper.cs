using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Web.Script.Serialization;

namespace MarginDesktop.Core
{
    public static class JsonHelper
    {
        private static JavaScriptSerializer CreateSerializer()
        {
            var serializer = new JavaScriptSerializer();
            serializer.MaxJsonLength = int.MaxValue;
            serializer.RecursionLimit = 128;
            return serializer;
        }

        public static object Deserialize(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return null;
            }
            string cleaned = json.TrimStart('\uFEFF').Trim();
            if (cleaned.Length == 0)
            {
                return null;
            }
            return CreateSerializer().DeserializeObject(cleaned);
        }

        public static Dictionary<string, object> DeserializeObject(string json)
        {
            object raw = Deserialize(json);
            return AsDict(raw);
        }

        public static Dictionary<string, object> AsDict(object value)
        {
            if (value == null)
            {
                return null;
            }
            var dict = value as Dictionary<string, object>;
            if (dict != null)
            {
                return dict;
            }
            var generic = value as IDictionary;
            if (generic != null)
            {
                var copy = new Dictionary<string, object>(StringComparer.Ordinal);
                foreach (DictionaryEntry entry in generic)
                {
                    if (entry.Key != null)
                    {
                        copy[Convert.ToString(entry.Key, CultureInfo.InvariantCulture)] = entry.Value;
                    }
                }
                return copy;
            }
            return null;
        }

        public static List<object> AsList(object value)
        {
            if (value == null)
            {
                return null;
            }
            var objArray = value as object[];
            if (objArray != null)
            {
                return new List<object>(objArray);
            }
            var list = value as IList;
            if (list != null && !(value is string))
            {
                var result = new List<object>(list.Count);
                for (int i = 0; i < list.Count; i++)
                {
                    result.Add(list[i]);
                }
                return result;
            }
            return null;
        }

        public static string GetString(Dictionary<string, object> dict, string key, string fallback = "")
        {
            if (dict == null || key == null)
            {
                return fallback;
            }
            object val;
            if (!dict.TryGetValue(key, out val) || val == null)
            {
                return fallback;
            }
            var s = val as string;
            if (s != null)
            {
                return s;
            }
            if (val is IDictionary || (val is IList))
            {
                return fallback;
            }
            return Convert.ToString(val, CultureInfo.InvariantCulture) ?? fallback;
        }

        public static string GetNonEmptyString(Dictionary<string, object> dict, string key)
        {
            string s = GetString(dict, key, null);
            if (s == null)
            {
                return null;
            }
            string trimmed = s.Trim();
            return trimmed.Length > 0 ? trimmed : null;
        }

        public static bool GetBool(Dictionary<string, object> dict, string key, bool fallback = false)
        {
            if (dict == null || key == null)
            {
                return fallback;
            }
            object val;
            if (!dict.TryGetValue(key, out val) || val == null)
            {
                return fallback;
            }
            if (val is bool)
            {
                return (bool)val;
            }
            string s = Convert.ToString(val, CultureInfo.InvariantCulture);
            if (string.Equals(s, "true", StringComparison.OrdinalIgnoreCase) || s == "1")
            {
                return true;
            }
            if (string.Equals(s, "false", StringComparison.OrdinalIgnoreCase) || s == "0")
            {
                return false;
            }
            return fallback;
        }

        public static int GetInt(Dictionary<string, object> dict, string key, int fallback = 0)
        {
            if (dict == null || key == null)
            {
                return fallback;
            }
            object val;
            if (!dict.TryGetValue(key, out val) || val == null)
            {
                return fallback;
            }
            if (val is int)
            {
                return (int)val;
            }
            if (val is long)
            {
                long l = (long)val;
                if (l >= int.MinValue && l <= int.MaxValue)
                {
                    return (int)l;
                }
            }
            double d;
            if (TryGetDoubleValue(val, out d))
            {
                return (int)Math.Floor(d);
            }
            return fallback;
        }

        public static long GetLong(Dictionary<string, object> dict, string key, long fallback = 0L)
        {
            if (dict == null || key == null)
            {
                return fallback;
            }
            object val;
            if (!dict.TryGetValue(key, out val) || val == null)
            {
                return fallback;
            }
            if (val is long)
            {
                return (long)val;
            }
            if (val is int)
            {
                return (int)val;
            }
            long parsed;
            if (long.TryParse(Convert.ToString(val, CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed))
            {
                return parsed;
            }
            return fallback;
        }

        public static bool TryGetDoubleValue(object raw, out double result)
        {
            result = 0;
            if (raw == null)
            {
                return false;
            }
            if (raw is double)
            {
                result = (double)raw;
                return !double.IsNaN(result) && !double.IsInfinity(result);
            }
            if (raw is float)
            {
                result = (float)raw;
                return !double.IsNaN(result) && !double.IsInfinity(result);
            }
            if (raw is decimal)
            {
                result = (double)(decimal)raw;
                return true;
            }
            if (raw is int)
            {
                result = (int)raw;
                return true;
            }
            if (raw is long)
            {
                result = (long)raw;
                return true;
            }
            string s = Convert.ToString(raw, CultureInfo.InvariantCulture);
            if (string.IsNullOrWhiteSpace(s))
            {
                return false;
            }
            if (double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out result))
            {
                return !double.IsNaN(result) && !double.IsInfinity(result);
            }
            return false;
        }

        public static string SerializeCompact(object value)
        {
            var sb = new StringBuilder(256);
            WriteValue(sb, value, false, 0);
            return sb.ToString();
        }

        public static string SerializePretty(object value)
        {
            var sb = new StringBuilder(1024);
            WriteValue(sb, value, true, 0);
            return sb.ToString();
        }

        public static string EscapeJsonString(string value)
        {
            if (value == null)
            {
                return "null";
            }
            var sb = new StringBuilder(value.Length + 8);
            AppendEscapedString(sb, value);
            return sb.ToString();
        }

        private static void WriteValue(StringBuilder sb, object value, bool pretty, int depth)
        {
            if (value == null)
            {
                sb.Append("null");
                return;
            }
            var str = value as string;
            if (str != null)
            {
                AppendEscapedString(sb, str);
                return;
            }
            if (value is bool)
            {
                sb.Append(((bool)value) ? "true" : "false");
                return;
            }
            if (value is int || value is long || value is short || value is byte)
            {
                sb.Append(Convert.ToString(value, CultureInfo.InvariantCulture));
                return;
            }
            if (value is double || value is float || value is decimal)
            {
                double d = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                if (double.IsNaN(d) || double.IsInfinity(d))
                {
                    sb.Append("null");
                }
                else
                {
                    sb.Append(d.ToString("G15", CultureInfo.InvariantCulture));
                }
                return;
            }
            var dict = value as IDictionary;
            if (dict != null)
            {
                if (dict.Count == 0)
                {
                    sb.Append("{}");
                    return;
                }
                sb.Append('{');
                bool first = true;
                foreach (DictionaryEntry entry in dict)
                {
                    if (entry.Key == null)
                    {
                        continue;
                    }
                    if (!first)
                    {
                        sb.Append(',');
                    }
                    if (pretty)
                    {
                        sb.Append('\n');
                        AppendIndent(sb, depth + 1);
                    }
                    AppendEscapedString(sb, Convert.ToString(entry.Key, CultureInfo.InvariantCulture));
                    sb.Append(pretty ? ": " : ":");
                    WriteValue(sb, entry.Value, pretty, depth + 1);
                    first = false;
                }
                if (pretty && !first)
                {
                    sb.Append('\n');
                    AppendIndent(sb, depth);
                }
                sb.Append('}');
                return;
            }
            var enumerable = value as IEnumerable;
            if (enumerable != null)
            {
                sb.Append('[');
                bool first = true;
                foreach (object item in enumerable)
                {
                    if (!first)
                    {
                        sb.Append(',');
                    }
                    if (pretty)
                    {
                        sb.Append('\n');
                        AppendIndent(sb, depth + 1);
                    }
                    WriteValue(sb, item, pretty, depth + 1);
                    first = false;
                }
                if (pretty && !first)
                {
                    sb.Append('\n');
                    AppendIndent(sb, depth);
                }
                sb.Append(']');
                return;
            }
            AppendEscapedString(sb, Convert.ToString(value, CultureInfo.InvariantCulture));
        }

        private static void AppendIndent(StringBuilder sb, int depth)
        {
            sb.Append(' ', depth * 2);
        }

        private static void AppendEscapedString(StringBuilder sb, string s)
        {
            sb.Append('"');
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                switch (c)
                {
                    case '"':
                        sb.Append("\\\"");
                        break;
                    case '\\':
                        sb.Append("\\\\");
                        break;
                    case '\b':
                        sb.Append("\\b");
                        break;
                    case '\f':
                        sb.Append("\\f");
                        break;
                    case '\n':
                        sb.Append("\\n");
                        break;
                    case '\r':
                        sb.Append("\\r");
                        break;
                    case '\t':
                        sb.Append("\\t");
                        break;
                    default:
                        if (c < 0x20)
                        {
                            sb.Append("\\u");
                            sb.Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        }
                        else
                        {
                            sb.Append(c);
                        }
                        break;
                }
            }
            sb.Append('"');
        }
    }
}
