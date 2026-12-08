#nullable disable

using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace SailwindHeraldChat.Core
{
    /// <summary>
    /// Compact, dependency-free JSON parser and serializer shared by the net46 client mod
    /// and net10.0 Dedicated Server plugin.
    /// </summary>
    public static class MiniJson
    {
        public static Dictionary<string, object> ParseObject(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
                return new Dictionary<string, object>(StringComparer.Ordinal);

            object parsed = ParseValue(json);
            return parsed is Dictionary<string, object> obj
                ? obj
                : new Dictionary<string, object>(StringComparer.Ordinal);
        }

        public static object ParseValue(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
                return null;
            var parser = new Parser(json);
            object val = parser.ReadValue(depth: 0);
            parser.EnsureEndOfInput();
            return val;
        }

        public static string SerializeObject(IDictionary<string, object> map, bool pretty = false)
        {
            var sb = new StringBuilder(256);
            WriteValue(sb, map, pretty, indent: 0);
            if (pretty)
                sb.Append('\n');
            return sb.ToString();
        }

        public static bool GetBool(IDictionary<string, object> map, string key, bool fallback)
        {
            if (map == null || !TryGetIgnoreCase(map, key, out object raw) || raw == null)
                return fallback;
            if (raw is bool b) return b;
            if (raw is string s && bool.TryParse(s, out bool parsed)) return parsed;
            return fallback;
        }

        public static int GetInt(IDictionary<string, object> map, string key, int fallback)
        {
            if (map == null || !TryGetIgnoreCase(map, key, out object raw) || raw == null)
                return fallback;
            if (raw is int i) return i;
            if (raw is long l)
            {
                if (l > int.MaxValue) return int.MaxValue;
                if (l < int.MinValue) return int.MinValue;
                return (int)l;
            }
            if (raw is double d && !double.IsNaN(d) && !double.IsInfinity(d))
            {
                if (d >= int.MaxValue) return int.MaxValue;
                if (d <= int.MinValue) return int.MinValue;
                return (int)d;
            }
            if (raw is string s && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
                return parsed;
            return fallback;
        }

        public static long GetLong(IDictionary<string, object> map, string key, long fallback)
        {
            if (map == null || !TryGetIgnoreCase(map, key, out object raw) || raw == null)
                return fallback;
            if (raw is long l) return l;
            if (raw is int i) return i;
            if (raw is double d && !double.IsNaN(d) && !double.IsInfinity(d))
            {
                if (d >= long.MaxValue) return long.MaxValue;
                if (d <= long.MinValue) return long.MinValue;
                return (long)d;
            }
            if (raw is string s && long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed))
                return parsed;
            return fallback;
        }

        public static double GetDouble(IDictionary<string, object> map, string key, double fallback)
        {
            if (map == null || !TryGetIgnoreCase(map, key, out object raw) || raw == null)
                return fallback;
            if (raw is double d) return !double.IsNaN(d) && !double.IsInfinity(d) ? d : fallback;
            if (raw is float f) return !float.IsNaN(f) && !float.IsInfinity(f) ? f : fallback;
            if (raw is long l) return l;
            if (raw is int i) return i;
            if (raw is string s &&
                double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) &&
                !double.IsNaN(parsed) && !double.IsInfinity(parsed))
            {
                return parsed;
            }
            return fallback;
        }

        public static string GetString(IDictionary<string, object> map, string key, string fallback)
        {
            if (map == null || !TryGetIgnoreCase(map, key, out object raw) || raw == null)
                return fallback;
            return raw is string s ? s : Convert.ToString(raw, CultureInfo.InvariantCulture) ?? fallback;
        }

        private static bool TryGetIgnoreCase(IDictionary<string, object> map, string key, out object value)
        {
            if (map.TryGetValue(key, out value))
                return true;
            foreach (KeyValuePair<string, object> kv in map)
            {
                if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase))
                {
                    value = kv.Value;
                    return true;
                }
            }
            value = null;
            return false;
        }

        private sealed class Parser
        {
            private const int MaxDepth = 64;
            private readonly string _src;
            private int _pos;

            public Parser(string src)
            {
                _src = src ?? "";
            }

            public void EnsureEndOfInput()
            {
                SkipWhitespace();
                if (_pos < _src.Length)
                    throw new InvalidDataException("Unexpected trailing characters in JSON.");
            }

            public object ReadValue(int depth)
            {
                if (depth > MaxDepth)
                    throw new InvalidDataException("JSON nesting depth exceeded limit.");
                SkipWhitespace();
                if (_pos >= _src.Length)
                    return null;

                char ch = _src[_pos];
                switch (ch)
                {
                    case '{': return ReadObject(depth + 1);
                    case '[': return ReadArray(depth + 1);
                    case '"': return ReadString();
                    case 't': return ReadLiteral("true", true);
                    case 'f': return ReadLiteral("false", false);
                    case 'n': return ReadLiteral("null", null);
                    default: return ReadNumber();
                }
            }

            private Dictionary<string, object> ReadObject(int depth)
            {
                var map = new Dictionary<string, object>(StringComparer.Ordinal);
                _pos++; // '{'
                SkipWhitespace();
                if (_pos < _src.Length && _src[_pos] == '}')
                {
                    _pos++;
                    return map;
                }

                while (_pos < _src.Length)
                {
                    SkipWhitespace();
                    if (_pos >= _src.Length || _src[_pos] != '"')
                        throw new InvalidDataException("Expected JSON object property name.");

                    string key = ReadString();
                    SkipWhitespace();
                    if (_pos >= _src.Length || _src[_pos] != ':')
                        throw new InvalidDataException("Expected ':' after JSON property name.");
                    _pos++;

                    object val = ReadValue(depth);
                    map[key] = val;

                    SkipWhitespace();
                    if (_pos >= _src.Length)
                        break;
                    if (_src[_pos] == ',')
                    {
                        _pos++;
                        continue;
                    }
                    if (_src[_pos] == '}')
                    {
                        _pos++;
                        return map;
                    }
                    throw new InvalidDataException("Expected ',' or '}' in JSON object.");
                }
                throw new InvalidDataException("Unterminated JSON object.");
            }

            private List<object> ReadArray(int depth)
            {
                var list = new List<object>();
                _pos++; // '['
                SkipWhitespace();
                if (_pos < _src.Length && _src[_pos] == ']')
                {
                    _pos++;
                    return list;
                }

                while (_pos < _src.Length)
                {
                    list.Add(ReadValue(depth));
                    SkipWhitespace();
                    if (_pos >= _src.Length)
                        break;
                    if (_src[_pos] == ',')
                    {
                        _pos++;
                        continue;
                    }
                    if (_src[_pos] == ']')
                    {
                        _pos++;
                        return list;
                    }
                    throw new InvalidDataException("Expected ',' or ']' in JSON array.");
                }
                throw new InvalidDataException("Unterminated JSON array.");
            }

            private string ReadString()
            {
                _pos++; // '"'
                var sb = new StringBuilder();
                while (_pos < _src.Length)
                {
                    char c = _src[_pos++];
                    if (c == '"')
                        return sb.ToString();
                    if (c != '\\')
                    {
                        sb.Append(c);
                        continue;
                    }
                    if (_pos >= _src.Length)
                        throw new InvalidDataException("Unterminated string escape.");
                    char esc = _src[_pos++];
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
                            if (_pos + 4 > _src.Length)
                                throw new InvalidDataException("Incomplete \\u escape in JSON string.");
                            string hex = _src.Substring(_pos, 4);
                            _pos += 4;
                            if (!ushort.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ushort code))
                                throw new InvalidDataException("Invalid \\u hex escape in JSON string.");
                            sb.Append((char)code);
                            break;
                        default:
                            throw new InvalidDataException("Invalid JSON escape '\\" + esc + "'.");
                    }
                }
                throw new InvalidDataException("Unterminated JSON string.");
            }

            private object ReadLiteral(string keyword, object result)
            {
                if (_pos + keyword.Length <= _src.Length &&
                    string.Compare(_src, _pos, keyword, 0, keyword.Length, StringComparison.Ordinal) == 0)
                {
                    _pos += keyword.Length;
                    return result;
                }
                throw new InvalidDataException("Invalid JSON literal.");
            }

            private object ReadNumber()
            {
                int start = _pos;
                bool isFloat = false;
                if (_pos < _src.Length && _src[_pos] == '-')
                    _pos++;
                while (_pos < _src.Length)
                {
                    char c = _src[_pos];
                    if (c >= '0' && c <= '9')
                    {
                        _pos++;
                    }
                    else if (c == '.' || c == 'e' || c == 'E' || c == '+' || c == '-')
                    {
                        isFloat = true;
                        _pos++;
                    }
                    else
                    {
                        break;
                    }
                }

                string token = _src.Substring(start, _pos - start);
                if (string.IsNullOrEmpty(token))
                    throw new InvalidDataException("Expected JSON number.");

                if (!isFloat && long.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out long l))
                    return l;
                if (double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) &&
                    !double.IsNaN(d) && !double.IsInfinity(d))
                {
                    return d;
                }
                throw new InvalidDataException("Invalid JSON number '" + token + "'.");
            }

            private void SkipWhitespace()
            {
                while (_pos < _src.Length && char.IsWhiteSpace(_src[_pos]))
                    _pos++;
            }
        }

        private static void WriteValue(StringBuilder sb, object val, bool pretty, int indent)
        {
            if (val == null)
            {
                sb.Append("null");
                return;
            }
            if (val is bool b)
            {
                sb.Append(b ? "true" : "false");
                return;
            }
            if (val is string s)
            {
                WriteString(sb, s);
                return;
            }
            if (val is byte || val is sbyte || val is short || val is ushort ||
                val is int || val is uint || val is long || val is ulong)
            {
                sb.Append(Convert.ToString(val, CultureInfo.InvariantCulture));
                return;
            }
            if (val is float f)
            {
                sb.Append(float.IsNaN(f) || float.IsInfinity(f) ? "0" : f.ToString("R", CultureInfo.InvariantCulture));
                return;
            }
            if (val is double d)
            {
                sb.Append(double.IsNaN(d) || double.IsInfinity(d) ? "0" : d.ToString("R", CultureInfo.InvariantCulture));
                return;
            }
            if (val is IDictionary<string, object> dict)
            {
                WriteObject(sb, dict, pretty, indent);
                return;
            }
            if (val is IList list)
            {
                WriteArray(sb, list, pretty, indent);
                return;
            }
            WriteString(sb, Convert.ToString(val, CultureInfo.InvariantCulture) ?? "");
        }

        private static void WriteObject(StringBuilder sb, IDictionary<string, object> dict, bool pretty, int indent)
        {
            sb.Append('{');
            if (dict.Count > 0)
            {
                bool first = true;
                foreach (KeyValuePair<string, object> kv in dict)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    if (pretty)
                    {
                        sb.Append('\n');
                        AppendIndent(sb, indent + 2);
                    }
                    WriteString(sb, kv.Key ?? "");
                    sb.Append(pretty ? ": " : ":");
                    WriteValue(sb, kv.Value, pretty, indent + 2);
                }
                if (pretty)
                {
                    sb.Append('\n');
                    AppendIndent(sb, indent);
                }
            }
            sb.Append('}');
        }

        private static void WriteArray(StringBuilder sb, IList list, bool pretty, int indent)
        {
            sb.Append('[');
            if (list.Count > 0)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    if (pretty)
                    {
                        sb.Append('\n');
                        AppendIndent(sb, indent + 2);
                    }
                    WriteValue(sb, list[i], pretty, indent + 2);
                }
                if (pretty)
                {
                    sb.Append('\n');
                    AppendIndent(sb, indent);
                }
            }
            sb.Append(']');
        }

        private static void AppendIndent(StringBuilder sb, int spaces)
        {
            for (int i = 0; i < spaces; i++)
                sb.Append(' ');
        }

        private static void WriteString(StringBuilder sb, string s)
        {
            sb.Append('"');
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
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
                        if (c < ' ')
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

    /// <summary>Atomic write-and-swap helper for config, status, and JSONL history files.</summary>
    public static class AtomicFile
    {
        public static void WriteAllBytes(string path, byte[] bytes, bool preserveBackup)
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new ArgumentException("Target path is empty.", nameof(path));
            if (bytes == null)
                bytes = Array.Empty<byte>();

            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            string tmpPath = path + ".tmp." + Guid.NewGuid().ToString("N");
            string bakPath = path + ".bak";
            bool tmpCreated = false;
            try
            {
                using (var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    fs.Write(bytes, 0, bytes.Length);
                    fs.Flush(flushToDisk: true);
                }
                tmpCreated = true;

                if (File.Exists(path))
                {
                    try
                    {
                        File.Replace(tmpPath, path, preserveBackup ? bakPath : null, ignoreMetadataErrors: true);
                        tmpCreated = false;
                    }
                    catch
                    {
                        if (preserveBackup)
                            File.Copy(path, bakPath, overwrite: true);

                        string rescuePath = path + ".old." + Guid.NewGuid().ToString("N");
                        File.Move(path, rescuePath);
                        try
                        {
                            File.Move(tmpPath, path);
                            tmpCreated = false;
                            try { File.Delete(rescuePath); } catch { }
                        }
                        catch
                        {
                            try
                            {
                                if (!File.Exists(path) && File.Exists(rescuePath))
                                    File.Move(rescuePath, path);
                            }
                            catch { }
                            throw;
                        }
                    }
                }
                else
                {
                    File.Move(tmpPath, path);
                    tmpCreated = false;
                }
            }
            finally
            {
                if (tmpCreated && File.Exists(tmpPath))
                {
                    try { File.Delete(tmpPath); } catch { }
                }
            }
        }
    }
}
