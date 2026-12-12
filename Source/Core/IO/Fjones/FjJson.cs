// Minimal JSON for Frankie Jones 3D level files. Objects keep their key order and
// numbers keep their kind (long or double), so that a file read and written
// back is the same text as Python's json.dumps(separators=(",", ":")).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace CodeImp.DoomBuilder.IO
{
	/// <summary>A JSON object that remembers the order of its keys.</summary>
	internal sealed class FjObject
	{
		private readonly List<string> keys = new List<string>();
		private readonly Dictionary<string, object> values = new Dictionary<string, object>(StringComparer.Ordinal);

		public IList<string> Keys { get { return keys; } }
		public int Count { get { return keys.Count; } }
		public bool Has(string key) { return values.ContainsKey(key); }

		public object this[string key]
		{
			get { object v; return values.TryGetValue(key, out v) ? v : null; }
			set
			{
				if(!values.ContainsKey(key)) keys.Add(key);
				values[key] = value;
			}
		}

		public void Remove(string key)
		{
			if(values.Remove(key)) keys.Remove(key);
		}
	}

	internal static class FjJson
	{
		private const int MAX_DEPTH = 64;

		#region ================== Reading

		public static object Parse(string text)
		{
			int pos = 0;
			object result = ParseValue(text, ref pos, 0);
			SkipSpace(text, ref pos);
			if(pos < text.Length) throw Error(text, pos, "unexpected text after the end");
			return result;
		}

		private static InvalidDataException Error(string text, int pos, string what)
		{
			int line = 1;
			for(int i = 0; i < pos && i < text.Length; i++)
				if(text[i] == '\n') line++;
			return new InvalidDataException("Invalid JSON at line " + line + ", character " + pos + ": " + what + ".");
		}

		private static void SkipSpace(string text, ref int pos)
		{
			while(pos < text.Length && (text[pos] == ' ' || text[pos] == '\t' || text[pos] == '\r' || text[pos] == '\n'))
				pos++;
		}

		private static void Expect(string text, ref int pos, char c)
		{
			SkipSpace(text, ref pos);
			if(pos >= text.Length || text[pos] != c) throw Error(text, pos, "expected '" + c + "'");
			pos++;
		}

		private static bool Take(string text, ref int pos, char c)
		{
			SkipSpace(text, ref pos);
			if(pos >= text.Length || text[pos] != c) return false;
			pos++;
			return true;
		}

		private static object ParseValue(string text, ref int pos, int depth)
		{
			if(depth > MAX_DEPTH) throw Error(text, pos, "nested too deeply");
			SkipSpace(text, ref pos);
			if(pos >= text.Length) throw Error(text, pos, "unexpected end");

			char c = text[pos];
			if(c == '{')
			{
				pos++;
				FjObject obj = new FjObject();
				if(Take(text, ref pos, '}')) return obj;
				do
				{
					SkipSpace(text, ref pos);
					string key = ParseString(text, ref pos);
					Expect(text, ref pos, ':');
					obj[key] = ParseValue(text, ref pos, depth + 1);
				}
				while(Take(text, ref pos, ','));
				Expect(text, ref pos, '}');
				return obj;
			}
			if(c == '[')
			{
				pos++;
				List<object> list = new List<object>();
				if(Take(text, ref pos, ']')) return list;
				do list.Add(ParseValue(text, ref pos, depth + 1));
				while(Take(text, ref pos, ','));
				Expect(text, ref pos, ']');
				return list;
			}
			if(c == '"') return ParseString(text, ref pos);
			if(string.CompareOrdinal(text, pos, "true", 0, 4) == 0) { pos += 4; return true; }
			if(string.CompareOrdinal(text, pos, "false", 0, 5) == 0) { pos += 5; return false; }
			if(string.CompareOrdinal(text, pos, "null", 0, 4) == 0) { pos += 4; return null; }

			int start = pos;
			while(pos < text.Length && "+-0123456789.eE".IndexOf(text[pos]) >= 0) pos++;
			string number = text.Substring(start, pos - start);
			long l;
			if(long.TryParse(number, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out l)) return l;
			double d;
			if(double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) return d;
			throw Error(text, start, "not a value");
		}

		private static string ParseString(string text, ref int pos)
		{
			if(pos >= text.Length || text[pos] != '"') throw Error(text, pos, "expected a string");
			pos++;
			StringBuilder result = new StringBuilder();
			while(true)
			{
				if(pos >= text.Length) throw Error(text, pos, "unterminated string");
				char c = text[pos++];
				if(c == '"') return result.ToString();
				if(c != '\\') { result.Append(c); continue; }
				if(pos >= text.Length) throw Error(text, pos, "unterminated string");
				char e = text[pos++];
				switch(e)
				{
					case 'n': result.Append('\n'); break;
					case 't': result.Append('\t'); break;
					case 'r': result.Append('\r'); break;
					case 'b': result.Append('\b'); break;
					case 'f': result.Append('\f'); break;
					case 'u':
						int code;
						if(pos + 4 > text.Length || !int.TryParse(text.Substring(pos, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code))
							throw Error(text, pos, "bad \\u escape");
						result.Append((char)code);
						pos += 4;
						break;
					default: result.Append(e); break;
				}
			}
		}

		#endregion

		#region ================== Writing

		public static string Write(object value)
		{
			StringBuilder result = new StringBuilder();
			WriteValue(result, value);
			return result.ToString();
		}

		private static void WriteValue(StringBuilder b, object value)
		{
			FjObject obj = value as FjObject;
			if(obj != null)
			{
				b.Append('{');
				for(int i = 0; i < obj.Count; i++)
				{
					if(i > 0) b.Append(',');
					WriteString(b, obj.Keys[i]);
					b.Append(':');
					WriteValue(b, obj[obj.Keys[i]]);
				}
				b.Append('}');
				return;
			}

			List<object> list = value as List<object>;
			if(list != null)
			{
				b.Append('[');
				for(int i = 0; i < list.Count; i++)
				{
					if(i > 0) b.Append(',');
					WriteValue(b, list[i]);
				}
				b.Append(']');
				return;
			}

			if(value == null) b.Append("null");
			else if(value is bool) b.Append((bool)value ? "true" : "false");
			else if(value is string) WriteString(b, (string)value);
			else if(value is double)
			{
				string s = ((double)value).ToString("R", CultureInfo.InvariantCulture);
				b.Append(s);
				if(s.IndexOf('.') < 0 && s.IndexOf('E') < 0) b.Append(".0");
			}
			else b.Append(Convert.ToInt64(value).ToString(CultureInfo.InvariantCulture));
		}

		private static void WriteString(StringBuilder b, string s)
		{
			b.Append('"');
			foreach(char c in s)
			{
				switch(c)
				{
					case '"': b.Append("\\\""); break;
					case '\\': b.Append("\\\\"); break;
					case '\n': b.Append("\\n"); break;
					case '\t': b.Append("\\t"); break;
					case '\r': b.Append("\\r"); break;
					case '\b': b.Append("\\b"); break;
					case '\f': b.Append("\\f"); break;
					default:
						if(c < 0x20 || c > 0x7E) b.Append("\\u").Append(((int)c).ToString("x4"));
						else b.Append(c);
						break;
				}
			}
			b.Append('"');
		}

		#endregion
	}
}
