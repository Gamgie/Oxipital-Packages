using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Oxipital.Live
{
    /// <summary>
    /// Minimal JSON parser: objects become Dictionary&lt;string, object&gt;, arrays List&lt;object&gt;, numbers double,
    /// plus string, bool and null. Used for incoming commands and preset files, never per frame.
    /// </summary>
    public static class LiveJson
    {
        public static object Parse(string json)
        {
            int i = 0;
            object value = ParseValue(json, ref i);
            SkipSpace(json, ref i);
            if (i < json.Length) throw new FormatException("JSON: unexpected text at " + i);
            return value;
        }

        static void SkipSpace(string s, ref int i)
        {
            while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
        }

        static object ParseValue(string s, ref int i)
        {
            SkipSpace(s, ref i);
            if (i >= s.Length) throw new FormatException("JSON: unexpected end");
            char c = s[i];
            switch (c)
            {
                case '{': return ParseObject(s, ref i);
                case '[': return ParseArray(s, ref i);
                case '"': return ParseString(s, ref i);
                case 't': Expect(s, ref i, "true"); return true;
                case 'f': Expect(s, ref i, "false"); return false;
                case 'n': Expect(s, ref i, "null"); return null;
                default: return ParseNumber(s, ref i);
            }
        }

        static void Expect(string s, ref int i, string word)
        {
            if (string.CompareOrdinal(s, i, word, 0, word.Length) != 0) throw new FormatException("JSON: expected " + word + " at " + i);
            i += word.Length;
        }

        static Dictionary<string, object> ParseObject(string s, ref int i)
        {
            var result = new Dictionary<string, object>();
            i++; // {
            SkipSpace(s, ref i);
            if (i < s.Length && s[i] == '}') { i++; return result; }
            while (true)
            {
                SkipSpace(s, ref i);
                if (i >= s.Length || s[i] != '"') throw new FormatException("JSON: expected a key at " + i);
                string key = ParseString(s, ref i);
                SkipSpace(s, ref i);
                if (i >= s.Length || s[i] != ':') throw new FormatException("JSON: expected ':' at " + i);
                i++;
                result[key] = ParseValue(s, ref i);
                SkipSpace(s, ref i);
                if (i >= s.Length) throw new FormatException("JSON: unexpected end");
                if (s[i] == ',') { i++; continue; }
                if (s[i] == '}') { i++; return result; }
                throw new FormatException("JSON: expected ',' or '}' at " + i);
            }
        }

        static List<object> ParseArray(string s, ref int i)
        {
            var result = new List<object>();
            i++; // [
            SkipSpace(s, ref i);
            if (i < s.Length && s[i] == ']') { i++; return result; }
            while (true)
            {
                result.Add(ParseValue(s, ref i));
                SkipSpace(s, ref i);
                if (i >= s.Length) throw new FormatException("JSON: unexpected end");
                if (s[i] == ',') { i++; continue; }
                if (s[i] == ']') { i++; return result; }
                throw new FormatException("JSON: expected ',' or ']' at " + i);
            }
        }

        static string ParseString(string s, ref int i)
        {
            i++; // "
            StringBuilder sb = null;
            int start = i;
            while (i < s.Length)
            {
                char c = s[i];
                if (c == '"')
                {
                    string result = sb == null ? s.Substring(start, i - start) : sb.Append(s, start, i - start).ToString();
                    i++;
                    return result;
                }
                if (c == '\\')
                {
                    if (sb == null) sb = new StringBuilder();
                    sb.Append(s, start, i - start);
                    i++;
                    if (i >= s.Length) break;
                    char e = s[i];
                    switch (e)
                    {
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'u':
                            if (i + 4 >= s.Length) throw new FormatException("JSON: bad \\u escape");
                            sb.Append((char)int.Parse(s.Substring(i + 1, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                            i += 4;
                            break;
                        default: sb.Append(e); break; // \" \\ \/
                    }
                    i++;
                    start = i;
                    continue;
                }
                i++;
            }
            throw new FormatException("JSON: unterminated string");
        }

        static double ParseNumber(string s, ref int i)
        {
            int start = i;
            while (i < s.Length && "+-0123456789.eE".IndexOf(s[i]) >= 0) i++;
            if (i == start) throw new FormatException("JSON: unexpected character '" + s[i] + "' at " + i);
            return double.Parse(s.Substring(start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        // Helpers to read parsed values
        public static string GetString(Dictionary<string, object> o, string key, string fallback = null)
            => o != null && o.TryGetValue(key, out object v) && v is string s ? s : fallback;

        public static float GetFloat(Dictionary<string, object> o, string key, float fallback = 0)
            => o != null && o.TryGetValue(key, out object v) && v is double d ? (float)d : fallback;

        public static bool GetBool(Dictionary<string, object> o, string key, bool fallback = false)
            => o != null && o.TryGetValue(key, out object v) && v is bool b ? b : fallback;
    }
}
