using System;
using System.Text;

namespace Oxipital.Live
{
    /// <summary>
    /// Writes JSON into a reused char buffer, then UTF-8 bytes into a reused byte buffer: no allocation once the
    /// buffers are big enough (StringBuilder.Append(float) allocates a string per number under Unity's Mono).
    /// Numbers are written with at most 6 decimals, NaN and infinities as 0 (JSON has neither).
    /// </summary>
    public sealed class LiveJsonWriter
    {
        char[] chars = new char[4096];
        int length;
        bool needComma;
        static readonly UTF8Encoding utf8 = new UTF8Encoding(false);

        public int Length => length;

        public void Clear()
        {
            length = 0;
            needComma = false;
        }

        void Ensure(int extra)
        {
            if (length + extra <= chars.Length) return;
            int size = chars.Length * 2;
            while (size < length + extra) size *= 2;
            Array.Resize(ref chars, size);
        }

        public void Raw(char c)
        {
            Ensure(1);
            chars[length++] = c;
        }

        public void Raw(string s)
        {
            Ensure(s.Length);
            s.CopyTo(0, chars, length, s.Length);
            length += s.Length;
        }

        // Structure helpers: they insert the commas between values
        void Separator()
        {
            if (needComma) Raw(',');
            needComma = false;
        }

        /// <summary>Line break with indentation, for files read by people (presets): writes the pending comma first.</summary>
        public void Break(int indent)
        {
            Separator();
            Raw('\n');
            for (int i = 0; i < indent; i++) Raw("  ");
        }

        public void BeginObject() { Separator(); Raw('{'); }
        public void EndObject() { Raw('}'); needComma = true; }
        public void BeginArray() { Separator(); Raw('['); }
        public void EndArray() { Raw(']'); needComma = true; }

        public void Key(string key)
        {
            Separator();
            String(key);
            Raw(':');
            needComma = false;
        }

        public void Value(string s) { Separator(); if (s == null) Raw("null"); else String(s); needComma = true; }
        public void Value(float f) { Separator(); Number(f); needComma = true; }
        public void Value(double d) { Separator(); Number(d); needComma = true; }
        public void Value(int i) { Separator(); Integer(i); needComma = true; }
        public void Value(bool b) { Separator(); Raw(b ? "true" : "false"); needComma = true; }
        public void Null() { Separator(); Raw("null"); needComma = true; }

        /// <summary>Appends JSON already written elsewhere (e.g. a cached subtree) as one value.</summary>
        public void RawValue(string json) { Separator(); Raw(json); needComma = true; }

        void String(string s)
        {
            Ensure(s.Length + 2);
            chars[length++] = '"';
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                switch (c)
                {
                    case '"': Raw('\\'); Raw('"'); break;
                    case '\\': Raw('\\'); Raw('\\'); break;
                    case '\n': Raw('\\'); Raw('n'); break;
                    case '\r': Raw('\\'); Raw('r'); break;
                    case '\t': Raw('\\'); Raw('t'); break;
                    default:
                        if (c < 0x20)
                        {
                            Raw("\\u00");
                            Raw(Hex(c >> 4));
                            Raw(Hex(c & 15));
                        }
                        else Raw(c);
                        break;
                }
            }
            Raw('"');
        }

        static char Hex(int v) => (char)(v < 10 ? '0' + v : 'a' + v - 10);

        void Integer(long v)
        {
            if (v < 0)
            {
                Raw('-');
                if (v == long.MinValue) { Raw("9223372036854775808"); return; }
                v = -v;
            }
            Ensure(20);
            int start = length;
            do
            {
                chars[length++] = (char)('0' + v % 10);
                v /= 10;
            } while (v > 0);
            Array.Reverse(chars, start, length - start);
        }

        void Number(double d)
        {
            if (double.IsNaN(d) || double.IsInfinity(d)) { Raw('0'); return; }
            if (d < 0) { Raw('-'); d = -d; }
            if (d >= 9e18) { Integer(9000000000000000000); return; }
            long integer = (long)d;
            long fraction = (long)Math.Round((d - integer) * 1000000);
            if (fraction >= 1000000) { integer++; fraction -= 1000000; }
            Integer(integer);
            if (fraction == 0) return;
            Ensure(7);
            chars[length++] = '.';
            int digits = 6;
            while (fraction % 10 == 0) { fraction /= 10; digits--; }
            int end = length + digits;
            for (int i = end - 1; i >= length; i--)
            {
                chars[i] = (char)('0' + fraction % 10);
                fraction /= 10;
            }
            length = end;
        }

        /// <summary>UTF-8 size of the text written so far.</summary>
        public int ByteCount() => utf8.GetByteCount(chars, 0, length);

        /// <summary>Encodes the text into bytes at offset; the array must hold ByteCount() bytes from there.</summary>
        public int GetBytes(byte[] bytes, int offset) => utf8.GetBytes(chars, 0, length, bytes, offset);

        /// <summary>Allocates a string: for rare messages only (tree, preset files).</summary>
        public override string ToString() => new string(chars, 0, length);
    }
}
