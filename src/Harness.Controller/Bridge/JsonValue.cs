using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace RimWorldAutoTestHarness.Controller.Bridge
{
    /// <summary>
    /// Minimal JSON value model used by the Runtime Agent client.
    /// The model is intentionally dependency-free: it preserves raw number text
    /// and does not perform date conversion, so tool payloads round-trip exactly.
    /// </summary>
    internal abstract class JsonValue
    {
        public static readonly JsonValue Null = new JsonNull();
        public static readonly JsonValue True = new JsonBool(true);
        public static readonly JsonValue False = new JsonBool(false);

        public virtual bool IsNull { get { return false; } }

        public virtual bool IsObject { get { return false; } }

        public virtual bool IsArray { get { return false; } }

        public virtual bool IsString { get { return false; } }

        public virtual bool IsNumber { get { return false; } }

        public virtual bool IsBool { get { return false; } }

        public virtual JsonObject AsObject()
        {
            throw new InvalidOperationException("JSON value is not an object.");
        }

        public virtual JsonArray AsArray()
        {
            throw new InvalidOperationException("JSON value is not an array.");
        }

        public virtual string AsString()
        {
            throw new InvalidOperationException("JSON value is not a string.");
        }

        public virtual bool AsBool()
        {
            throw new InvalidOperationException("JSON value is not a boolean.");
        }

        public virtual string ToJsonString()
        {
            return "null";
        }

        public static JsonValue Parse(string json)
        {
            return Parse(json, int.MaxValue);
        }

        public static JsonValue Parse(string json, int maxDepth)
        {
            if (json == null)
            {
                throw new ArgumentNullException("json");
            }

            Parser parser = new Parser(json);
            JsonValue value = parser.ParseValue(maxDepth);
            parser.SkipWhitespace();
            if (!parser.AtEnd)
            {
                throw new FormatException("Unexpected trailing JSON content at offset " + parser.Offset + ".");
            }

            return value;
        }

        public static string Serialize(JsonValue value)
        {
            if (value == null)
            {
                return "null";
            }

            return value.ToJsonString();
        }

        public static JsonValue FromObject(object value)
        {
            if (value == null)
            {
                return Null;
            }

            if (value is JsonValue)
            {
                return (JsonValue)value;
            }

            if (value is string)
            {
                return new JsonString((string)value);
            }

            if (value is bool)
            {
                return (bool)value ? True : False;
            }

            if (value is int)
            {
                return new JsonNumber(((int)value).ToString(CultureInfo.InvariantCulture));
            }

            if (value is long)
            {
                return new JsonNumber(((long)value).ToString(CultureInfo.InvariantCulture));
            }

            if (value is double)
            {
                double d = (double)value;
                if (double.IsNaN(d) || double.IsInfinity(d))
                {
                    throw new ArgumentException("JSON cannot represent NaN or Infinity.");
                }

                return new JsonNumber(d.ToString("R", CultureInfo.InvariantCulture));
            }

            if (value is IDictionary<string, object>)
            {
                JsonObject obj = new JsonObject();
                foreach (KeyValuePair<string, object> pair in (IDictionary<string, object>)value)
                {
                    obj.Add(pair.Key, FromObject(pair.Value));
                }

                return obj;
            }

            if (value is System.Collections.IEnumerable)
            {
                JsonArray array = new JsonArray();
                foreach (object item in (System.Collections.IEnumerable)value)
                {
                    array.Add(FromObject(item));
                }

                return array;
            }

            throw new ArgumentException("Unsupported JSON source type: " + value.GetType().FullName);
        }

        private sealed class Parser
        {
            private readonly string text;
            private int offset;

            public Parser(string text)
            {
                this.text = text;
            }

            public int Offset
            {
                get { return offset; }
            }

            public bool AtEnd
            {
                get { return offset >= text.Length; }
            }

            public JsonValue ParseValue(int remainingDepth)
            {
                if (remainingDepth < 0)
                {
                    throw new FormatException("JSON nesting exceeds the depth limit.");
                }
                SkipWhitespace();
                if (AtEnd)
                {
                    throw new FormatException("Unexpected end of JSON input.");
                }

                char c = text[offset];
                switch (c)
                {
                    case '{':
                        return ParseObject(remainingDepth);
                    case '[':
                        return ParseArray(remainingDepth);
                    case '"':
                        return new JsonString(ParseString());
                    case 't':
                        ExpectLiteral("true");
                        return True;
                    case 'f':
                        ExpectLiteral("false");
                        return False;
                    case 'n':
                        ExpectLiteral("null");
                        return Null;
                    default:
                        if (c == '-' || (c >= '0' && c <= '9'))
                        {
                            return ParseNumber();
                        }

                        throw new FormatException("Unexpected JSON character '" + c + "' at offset " + offset + ".");
                }
            }

            public void SkipWhitespace()
            {
                while (!AtEnd)
                {
                    char c = text[offset];
                    if (c != ' ' && c != '\t' && c != '\r' && c != '\n')
                    {
                        break;
                    }

                    offset++;
                }
            }

            private JsonObject ParseObject(int remainingDepth)
            {
                offset++;
                JsonObject obj = new JsonObject();
                SkipWhitespace();

                if (!AtEnd && text[offset] == '}')
                {
                    offset++;
                    return obj;
                }

                while (true)
                {
                    SkipWhitespace();
                    if (AtEnd || text[offset] != '"')
                    {
                        throw new FormatException("Expected object member name at offset " + offset + ".");
                    }

                    string name = ParseString();
                    SkipWhitespace();
                    if (AtEnd || text[offset] != ':')
                    {
                        throw new FormatException("Expected ':' after object member name at offset " + offset + ".");
                    }

                    offset++;
                    JsonValue value = ParseValue(remainingDepth - 1);
                    obj.Add(name, value);
                    SkipWhitespace();

                    if (AtEnd)
                    {
                        throw new FormatException("Unterminated JSON object.");
                    }

                    char separator = text[offset];
                    offset++;
                    if (separator == '}')
                    {
                        return obj;
                    }

                    if (separator != ',')
                    {
                        throw new FormatException("Expected ',' or '}' at offset " + (offset - 1) + ".");
                    }
                }
            }

            private JsonArray ParseArray(int remainingDepth)
            {
                offset++;
                JsonArray array = new JsonArray();
                SkipWhitespace();

                if (!AtEnd && text[offset] == ']')
                {
                    offset++;
                    return array;
                }

                while (true)
                {
                    array.Add(ParseValue(remainingDepth - 1));
                    SkipWhitespace();
                    if (AtEnd)
                    {
                        throw new FormatException("Unterminated JSON array.");
                    }

                    char separator = text[offset];
                    offset++;
                    if (separator == ']')
                    {
                        return array;
                    }

                    if (separator != ',')
                    {
                        throw new FormatException("Expected ',' or ']' at offset " + (offset - 1) + ".");
                    }
                }
            }

            private string ParseString()
            {
                if (AtEnd || text[offset] != '"')
                {
                    throw new FormatException("Expected string at offset " + offset + ".");
                }

                offset++;
                StringBuilder sb = new StringBuilder();

                while (true)
                {
                    if (AtEnd)
                    {
                        throw new FormatException("Unterminated JSON string.");
                    }

                    char c = text[offset];
                    offset++;

                    if (c == '"')
                    {
                        return sb.ToString();
                    }

                    if (c == '\\')
                    {
                        if (AtEnd)
                        {
                            throw new FormatException("Unterminated JSON escape sequence.");
                        }

                        char escaped = text[offset];
                        offset++;
                        switch (escaped)
                        {
                            case '"':
                                sb.Append('"');
                                break;
                            case '\\':
                                sb.Append('\\');
                                break;
                            case '/':
                                sb.Append('/');
                                break;
                            case 'b':
                                sb.Append('\b');
                                break;
                            case 'f':
                                sb.Append('\f');
                                break;
                            case 'n':
                                sb.Append('\n');
                                break;
                            case 'r':
                                sb.Append('\r');
                                break;
                            case 't':
                                sb.Append('\t');
                                break;
                            case 'u':
                                sb.Append((char)ParseHex4());
                                break;
                            default:
                                throw new FormatException("Invalid JSON escape '\\" + escaped + "' at offset " + (offset - 1) + ".");
                        }
                    }
                    else if (c < 0x20)
                    {
                        throw new FormatException("Unescaped control character in JSON string at offset " + (offset - 1) + ".");
                    }
                    else
                    {
                        sb.Append(c);
                    }
                }
            }

            private int ParseHex4()
            {
                if (offset + 4 > text.Length)
                {
                    throw new FormatException("Truncated JSON \\u escape.");
                }

                int value = 0;
                for (int i = 0; i < 4; i++)
                {
                    char c = text[offset + i];
                    int digit;
                    if (c >= '0' && c <= '9')
                    {
                        digit = c - '0';
                    }
                    else if (c >= 'a' && c <= 'f')
                    {
                        digit = c - 'a' + 10;
                    }
                    else if (c >= 'A' && c <= 'F')
                    {
                        digit = c - 'A' + 10;
                    }
                    else
                    {
                        throw new FormatException("Invalid JSON \\u escape at offset " + offset + ".");
                    }

                    value = (value << 4) | digit;
                }

                offset += 4;
                return value;
            }

            private JsonNumber ParseNumber()
            {
                int start = offset;

                if (!AtEnd && text[offset] == '-')
                {
                    offset++;
                }

                if (AtEnd || text[offset] < '0' || text[offset] > '9')
                {
                    throw new FormatException("Invalid JSON number at offset " + start + ".");
                }

                if (text[offset] == '0')
                {
                    offset++;
                }
                else
                {
                    while (!AtEnd && text[offset] >= '0' && text[offset] <= '9')
                    {
                        offset++;
                    }
                }

                if (!AtEnd && text[offset] == '.')
                {
                    offset++;
                    if (AtEnd || text[offset] < '0' || text[offset] > '9')
                    {
                        throw new FormatException("Invalid JSON fraction at offset " + offset + ".");
                    }

                    while (!AtEnd && text[offset] >= '0' && text[offset] <= '9')
                    {
                        offset++;
                    }
                }

                if (!AtEnd && (text[offset] == 'e' || text[offset] == 'E'))
                {
                    offset++;
                    if (!AtEnd && (text[offset] == '+' || text[offset] == '-'))
                    {
                        offset++;
                    }

                    if (AtEnd || text[offset] < '0' || text[offset] > '9')
                    {
                        throw new FormatException("Invalid JSON exponent at offset " + offset + ".");
                    }

                    while (!AtEnd && text[offset] >= '0' && text[offset] <= '9')
                    {
                        offset++;
                    }
                }

                return new JsonNumber(text.Substring(start, offset - start));
            }

            private void ExpectLiteral(string literal)
            {
                if (offset + literal.Length > text.Length ||
                    string.CompareOrdinal(text, offset, literal, 0, literal.Length) != 0)
                {
                    throw new FormatException("Invalid JSON literal at offset " + offset + ".");
                }

                offset += literal.Length;
            }
        }

        private static string EscapeString(string value)
        {
            StringBuilder sb = new StringBuilder(value.Length + 8);
            sb.Append('"');
            foreach (char c in value)
            {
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
                        // JSON permits escaped UTF-16 code units. Re-escape all
                        // surrogates so an unpaired value can never reach stdout's
                        // UTF-8 encoder and corrupt the surrounding JSON framing.
                        if (c < 0x20 || char.IsSurrogate(c))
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
            return sb.ToString();
        }

        internal static string Quote(string value)
        {
            return EscapeString(value);
        }
    }

    internal sealed class JsonNull : JsonValue
    {
        public override bool IsNull
        {
            get { return true; }
        }

        public override string ToJsonString()
        {
            return "null";
        }
    }

    internal sealed class JsonBool : JsonValue
    {
        private readonly bool value;

        public JsonBool(bool value)
        {
            this.value = value;
        }

        public override bool IsBool
        {
            get { return true; }
        }

        public override bool AsBool()
        {
            return value;
        }

        public override string ToJsonString()
        {
            return value ? "true" : "false";
        }
    }

    internal sealed class JsonNumber : JsonValue
    {
        private readonly string raw;

        public JsonNumber(string raw)
        {
            this.raw = raw;
        }

        public override bool IsNumber
        {
            get { return true; }
        }

        public string Raw
        {
            get { return raw; }
        }

        public bool TryGetInt64(out long value)
        {
            return long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
        }

        public override string ToJsonString()
        {
            return raw;
        }

        public override string ToString()
        {
            return raw;
        }
    }

    internal sealed class JsonString : JsonValue
    {
        private readonly string value;

        public JsonString(string value)
        {
            this.value = value;
        }

        public override bool IsString
        {
            get { return true; }
        }

        public string Value
        {
            get { return value; }
        }

        public override string AsString()
        {
            return value;
        }

        public override string ToJsonString()
        {
            return JsonValue.Quote(value);
        }

        public override string ToString()
        {
            return value;
        }
    }

    internal sealed class JsonArray : JsonValue
    {
        private readonly List<JsonValue> items = new List<JsonValue>();

        public override bool IsArray
        {
            get { return true; }
        }

        public int Count
        {
            get { return items.Count; }
        }

        public JsonValue this[int index]
        {
            get { return items[index]; }
        }

        public void Add(JsonValue item)
        {
            items.Add(item);
        }

        public override JsonArray AsArray()
        {
            return this;
        }

        public override string ToJsonString()
        {
            StringBuilder sb = new StringBuilder();
            sb.Append('[');
            for (int i = 0; i < items.Count; i++)
            {
                if (i > 0)
                {
                    sb.Append(',');
                }

                sb.Append(items[i].ToJsonString());
            }

            sb.Append(']');
            return sb.ToString();
        }
    }

    internal sealed class JsonObject : JsonValue
    {
        private readonly List<KeyValuePair<string, JsonValue>> members =
            new List<KeyValuePair<string, JsonValue>>();

        public override bool IsObject
        {
            get { return true; }
        }

        public int Count
        {
            get { return members.Count; }
        }

        public IEnumerable<KeyValuePair<string, JsonValue>> Members
        {
            get { return members; }
        }

        public string FirstDuplicateName()
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var member in members)
                if (!seen.Add(member.Key)) return member.Key;
            return null;
        }

        public void Add(string name, JsonValue value)
        {
            if (name == null)
            {
                throw new ArgumentNullException("name");
            }

            members.Add(new KeyValuePair<string, JsonValue>(name, value));
        }

        public void Add(string name, string value)
        {
            Add(name, value == null ? (JsonValue)JsonValue.Null : new JsonString(value));
        }

        public void Add(string name, bool value)
        {
            Add(name, value ? JsonValue.True : JsonValue.False);
        }

        public void Add(string name, long value)
        {
            Add(name, new JsonNumber(value.ToString(CultureInfo.InvariantCulture)));
        }

        public void Add(string name, int value)
        {
            Add(name, new JsonNumber(value.ToString(CultureInfo.InvariantCulture)));
        }

        public void Remove(string name)
        {
            members.RemoveAll(member => string.Equals(member.Key, name, StringComparison.Ordinal));
        }

        public bool TryGet(string name, out JsonValue value)
        {
            for (int i = 0; i < members.Count; i++)
            {
                if (string.Equals(members[i].Key, name, StringComparison.Ordinal))
                {
                    value = members[i].Value;
                    return true;
                }
            }

            value = null;
            return false;
        }

        public bool TryGetString(string name, out string value)
        {
            JsonValue raw;
            if (TryGet(name, out raw) && raw.IsString)
            {
                value = raw.AsString();
                return true;
            }

            value = null;
            return false;
        }

        public bool TryGetInt64(string name, out long value)
        {
            JsonValue raw;
            if (TryGet(name, out raw) && raw.IsNumber)
            {
                return ((JsonNumber)raw).TryGetInt64(out value);
            }

            value = 0;
            return false;
        }

        public bool TryGetBool(string name, out bool value)
        {
            JsonValue raw;
            if (TryGet(name, out raw) && raw.IsBool)
            {
                value = raw.AsBool();
                return true;
            }

            value = false;
            return false;
        }

        public override JsonObject AsObject()
        {
            return this;
        }

        public override string ToJsonString()
        {
            StringBuilder sb = new StringBuilder();
            sb.Append('{');
            for (int i = 0; i < members.Count; i++)
            {
                if (i > 0)
                {
                    sb.Append(',');
                }

                sb.Append(JsonValue.Quote(members[i].Key));
                sb.Append(':');
                sb.Append(members[i].Value.ToJsonString());
            }

            sb.Append('}');
            return sb.ToString();
        }
    }
}
