using System.Globalization;
using System.Text;

namespace CodexUsage.Parsing;

/// <summary>Raised for every input on which the Rust <c>serde_json</c> parse returns <c>Err</c>.</summary>
internal sealed class SerdeJsonException : Exception
{
    public SerdeJsonException(string message) : base(message) { }
}

internal enum JsonTok
{
    Null,
    True,
    False,
    /// <summary>A positive integer that fits u64 (serde <c>visit_u64</c>).</summary>
    U64,
    /// <summary>Any other number (serde <c>visit_i64</c> / <c>visit_f64</c>); finite.</summary>
    Num,
    Str,
    /// <summary>Array start: '[' consumed, recursion depth entered.</summary>
    Arr,
    /// <summary>Object start: '{' consumed, recursion depth entered.</summary>
    Obj,
}

/// <summary>
/// Port of adapters/common/src/json.rs: <c>JsonText::parse</c> semantics, i.e. <c>serde_json::from_slice</c>
/// behaviour for string-reading targets (serde_json 1.0.154): UTF-8 is validated only in strings that are
/// parsed (keys and values read as str), never in strings that are skipped with <c>IgnoredAny</c>; skipped
/// strings keep lone surrogate escapes; trailing characters after the value are an error; nesting of
/// parsed containers is limited to 127 levels (<c>remaining_depth</c> 128).
/// This class is the cursor over the bytes; the record visitors live in Wire.cs.
/// </summary>
internal sealed class JsonText
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    private readonly byte[] _bytes;
    private int _pos;
    private int _depth;

    private JsonText(byte[] bytes)
    {
        _bytes = bytes;
    }

    /// <summary>
    /// Port of json.rs: <c>JsonText::new(bytes).parse::&lt;T&gt;()</c>. <paramref name="body"/> is the serde
    /// <c>Deserialize</c> impl; returns false when serde would return <c>Err</c>.
    /// </summary>
    public static bool TryParse<T>(ReadOnlySpan<byte> bytes, Func<JsonText, T> body, out T? value)
    {
        var text = new JsonText(bytes.ToArray());
        try
        {
            value = body(text);
            text.End();
            return true;
        }
        catch (SerdeJsonException)
        {
            value = default;
            return false;
        }
    }

    private static SerdeJsonException Err(string message) => new(message);

    // serde_json Deserializer::end
    private void End()
    {
        if (PeekWs() >= 0)
        {
            throw Err("trailing characters");
        }
    }

    /// <summary>Skips JSON whitespace and returns the next byte without consuming it, or -1 at EOF.</summary>
    public int PeekWs()
    {
        while (_pos < _bytes.Length)
        {
            byte b = _bytes[_pos];
            if (b == (byte)' ' || b == (byte)'\n' || b == (byte)'\t' || b == (byte)'\r')
            {
                _pos++;
                continue;
            }
            return b;
        }
        return -1;
    }

    // check_recursion!
    private void Enter()
    {
        _depth++;
        if (_depth >= 128)
        {
            throw Err("recursion limit exceeded");
        }
    }

    // ---------------------------------------------------------------- containers

    /// <summary>serde <c>deserialize_map</c>: the next value must be an object; consumes '{' and enters.</summary>
    public void BeginMapStrict()
    {
        if (PeekWs() != '{')
        {
            throw Err("invalid type: expected a Codex record");
        }
        _pos++;
        Enter();
    }

    /// <summary>serde MapAccess::next_key: false at '}' (not consumed). Otherwise reads the key (a str parsed strictly)
    /// and the following colon.</summary>
    public bool NextKey(ref bool first, out string key)
    {
        key = "";
        int c = PeekWs();
        if (c < 0)
        {
            throw Err("EOF while parsing an object");
        }
        if (c == '}')
        {
            return false;
        }
        if (c == ',' && !first)
        {
            _pos++;
            c = PeekWs();
            if (c == '}')
            {
                throw Err("trailing comma");
            }
        }
        else if (first)
        {
            first = false;
        }
        else
        {
            throw Err("expected `,` or `}`");
        }
        if (c != '"')
        {
            throw Err("key must be a string");
        }
        _pos++;
        key = ReadStrictString();
        if (PeekWs() != ':')
        {
            throw Err("expected `:`");
        }
        _pos++;
        return true;
    }

    /// <summary>serde end_map: consumes the closing '}' and leaves the depth.</summary>
    public void EndMap()
    {
        if (PeekWs() != '}')
        {
            throw Err("trailing characters");
        }
        _pos++;
        _depth--;
    }

    /// <summary>serde SeqAccess::next_element: false at ']' (not consumed).</summary>
    public bool NextElement(ref bool first)
    {
        int c = PeekWs();
        if (c < 0)
        {
            throw Err("EOF while parsing a list");
        }
        if (c == ']')
        {
            return false;
        }
        if (c == ',' && !first)
        {
            _pos++;
            c = PeekWs();
            if (c == ']')
            {
                throw Err("trailing comma");
            }
            if (c < 0)
            {
                throw Err("EOF while parsing a value");
            }
        }
        else if (first)
        {
            first = false;
        }
        else
        {
            throw Err("expected `,` or `]`");
        }
        return true;
    }

    /// <summary>serde end_seq: consumes the closing ']' and leaves the depth.</summary>
    public void EndSeq()
    {
        if (PeekWs() != ']')
        {
            throw Err("trailing characters");
        }
        _pos++;
        _depth--;
    }

    // ---------------------------------------------------------------- deserialize_any

    /// <summary>
    /// serde <c>deserialize_any</c>: classifies the next value, fully parsing (and validating) scalars.
    /// For containers the opening bracket is consumed and the depth entered; the caller drains them and then
    /// calls <see cref="EndMap"/> / <see cref="EndSeq"/>.
    /// </summary>
    public JsonTok NextAny(out ulong number, out string? text)
    {
        number = 0;
        text = null;
        int c = PeekWs();
        switch (c)
        {
            case -1:
                throw Err("EOF while parsing a value");
            case 'n':
                _pos++;
                ParseIdent("ull");
                return JsonTok.Null;
            case 't':
                _pos++;
                ParseIdent("rue");
                return JsonTok.True;
            case 'f':
                _pos++;
                ParseIdent("alse");
                return JsonTok.False;
            case '-':
                return ParseNumber(out number);
            case >= '0' and <= '9':
                return ParseNumber(out number);
            case '"':
                _pos++;
                text = ReadStrictString();
                return JsonTok.Str;
            case '[':
                _pos++;
                Enter();
                return JsonTok.Arr;
            case '{':
                _pos++;
                Enter();
                return JsonTok.Obj;
            default:
                throw Err("expected value");
        }
    }

    private void ParseIdent(string rest)
    {
        foreach (char ch in rest)
        {
            if (_pos >= _bytes.Length)
            {
                throw Err("EOF while parsing a value");
            }
            if (_bytes[_pos] != ch)
            {
                throw Err("expected ident");
            }
            _pos++;
        }
    }

    private bool PeekIsDigit() => _pos < _bytes.Length && _bytes[_pos] >= (byte)'0' && _bytes[_pos] <= (byte)'9';

    // Shared number grammar (serde_json parse_integer / parse_decimal / parse_exponent and the ignore_* twins).
    // Returns true when the token is a plain unsigned integer without sign, fraction or exponent.
    private bool ScanNumber(out int start)
    {
        start = _pos;
        bool negative = false;
        if (_bytes[_pos] == (byte)'-')
        {
            negative = true;
            _pos++;
        }
        if (_pos >= _bytes.Length)
        {
            throw Err("EOF while parsing a value");
        }
        byte first = _bytes[_pos];
        if (first == (byte)'0')
        {
            _pos++;
            if (PeekIsDigit())
            {
                throw Err("invalid number");
            }
        }
        else if (first >= (byte)'1' && first <= (byte)'9')
        {
            _pos++;
            while (PeekIsDigit())
            {
                _pos++;
            }
        }
        else
        {
            throw Err("invalid number");
        }
        bool plain = !negative;
        if (_pos < _bytes.Length && _bytes[_pos] == (byte)'.')
        {
            plain = false;
            _pos++;
            if (!PeekIsDigit())
            {
                throw Err("invalid number");
            }
            while (PeekIsDigit())
            {
                _pos++;
            }
        }
        if (_pos < _bytes.Length && (_bytes[_pos] == (byte)'e' || _bytes[_pos] == (byte)'E'))
        {
            plain = false;
            _pos++;
            if (_pos < _bytes.Length && (_bytes[_pos] == (byte)'+' || _bytes[_pos] == (byte)'-'))
            {
                _pos++;
            }
            if (!PeekIsDigit())
            {
                throw Err("invalid number");
            }
            while (PeekIsDigit())
            {
                _pos++;
            }
        }
        return plain;
    }

    private JsonTok ParseNumber(out ulong number)
    {
        number = 0;
        bool plain = ScanNumber(out int start);
        var span = _bytes.AsSpan(start, _pos - start);
        if (plain && ulong.TryParse(span, NumberStyles.None, CultureInfo.InvariantCulture, out ulong u))
        {
            number = u;
            return JsonTok.U64;
        }
        // Everything else becomes f64; an infinite result is serde_json's "number out of range".
        double d = double.Parse(span, NumberStyles.Float, CultureInfo.InvariantCulture);
        if (double.IsInfinity(d))
        {
            throw Err("number out of range");
        }
        return JsonTok.Num;
    }

    // ---------------------------------------------------------------- strings

    // Rust std::str::from_utf8 validity == a throwing UTF8Encoding.
    private string DecodeUtf8(int start, int end)
    {
        try
        {
            return StrictUtf8.GetString(_bytes, start, end - start);
        }
        catch (ArgumentException)
        {
            throw Err("invalid unicode code point");
        }
    }

    private int DecodeHexEscape()
    {
        int n = 0;
        for (int i = 0; i < 4; i++)
        {
            if (_pos >= _bytes.Length)
            {
                throw Err("EOF while parsing a string");
            }
            byte b = _bytes[_pos++];
            int digit;
            if (b >= (byte)'0' && b <= (byte)'9')
            {
                digit = b - '0';
            }
            else if (b >= (byte)'a' && b <= (byte)'f')
            {
                digit = b - 'a' + 10;
            }
            else if (b >= (byte)'A' && b <= (byte)'F')
            {
                digit = b - 'A' + 10;
            }
            else
            {
                throw Err("invalid escape");
            }
            n = (n << 4) | digit;
        }
        return n;
    }

    /// <summary>serde_json parse_str (validate = true): the opening quote is already consumed.</summary>
    private string ReadStrictString()
    {
        StringBuilder? sb = null;
        int chunkStart = _pos;
        while (true)
        {
            if (_pos >= _bytes.Length)
            {
                throw Err("EOF while parsing a string");
            }
            byte b = _bytes[_pos];
            if (b == (byte)'"')
            {
                string tail = DecodeUtf8(chunkStart, _pos);
                _pos++;
                if (sb is null)
                {
                    return tail;
                }
                return sb.Append(tail).ToString();
            }
            if (b == (byte)'\\')
            {
                sb ??= new StringBuilder();
                sb.Append(DecodeUtf8(chunkStart, _pos));
                _pos++;
                ParseEscape(sb);
                chunkStart = _pos;
                continue;
            }
            if (b < 0x20)
            {
                throw Err("control character while parsing a string");
            }
            _pos++;
        }
    }

    // serde_json parse_escape(validate = true)
    private void ParseEscape(StringBuilder sb)
    {
        if (_pos >= _bytes.Length)
        {
            throw Err("EOF while parsing a string");
        }
        byte ch = _bytes[_pos++];
        switch (ch)
        {
            case (byte)'"': sb.Append('"'); break;
            case (byte)'\\': sb.Append('\\'); break;
            case (byte)'/': sb.Append('/'); break;
            case (byte)'b': sb.Append('\b'); break;
            case (byte)'f': sb.Append('\f'); break;
            case (byte)'n': sb.Append('\n'); break;
            case (byte)'r': sb.Append('\r'); break;
            case (byte)'t': sb.Append('\t'); break;
            case (byte)'u':
            {
                int n = DecodeHexEscape();
                if (n >= 0xDC00 && n <= 0xDFFF)
                {
                    throw Err("lone leading surrogate in hex escape");
                }
                if (n >= 0xD800 && n <= 0xDBFF)
                {
                    if (_pos >= _bytes.Length || _bytes[_pos] != (byte)'\\')
                    {
                        throw Err("unexpected end of hex escape");
                    }
                    _pos++;
                    if (_pos >= _bytes.Length || _bytes[_pos] != (byte)'u')
                    {
                        throw Err("unexpected end of hex escape");
                    }
                    _pos++;
                    int n2 = DecodeHexEscape();
                    if (n2 < 0xDC00 || n2 > 0xDFFF)
                    {
                        throw Err("lone leading surrogate in hex escape");
                    }
                    sb.Append((char)n).Append((char)n2);
                }
                else
                {
                    sb.Append((char)n);
                }
                break;
            }
            default:
                throw Err("invalid escape");
        }
    }

    // serde_json ignore_str: no UTF-8 check, escapes only need valid syntax (lone surrogates pass).
    private void IgnoreStr()
    {
        while (true)
        {
            if (_pos >= _bytes.Length)
            {
                throw Err("EOF while parsing a string");
            }
            byte b = _bytes[_pos++];
            if (b == (byte)'"')
            {
                return;
            }
            if (b == (byte)'\\')
            {
                if (_pos >= _bytes.Length)
                {
                    throw Err("EOF while parsing a string");
                }
                byte e = _bytes[_pos++];
                switch (e)
                {
                    case (byte)'"':
                    case (byte)'\\':
                    case (byte)'/':
                    case (byte)'b':
                    case (byte)'f':
                    case (byte)'n':
                    case (byte)'r':
                    case (byte)'t':
                        break;
                    case (byte)'u':
                        DecodeHexEscape();
                        break;
                    default:
                        throw Err("invalid escape");
                }
            }
            else if (b < 0x20)
            {
                throw Err("control character while parsing a string");
            }
        }
    }

    // ---------------------------------------------------------------- IgnoredAny

    /// <summary>
    /// serde <c>IgnoredAny</c> read straight from the deserializer (<c>deserialize_ignored_any</c> ->
    /// <c>ignore_value</c>): syntax is checked, numbers are not range-checked, strings (keys included) are not
    /// UTF-8 checked, and nesting is not limited.
    /// </summary>
    public void IgnoreValue()
    {
        var frames = new List<byte>();
        while (true)
        {
            int c = PeekWs();
            switch (c)
            {
                case -1:
                    throw Err("EOF while parsing a value");
                case 'n':
                    _pos++;
                    ParseIdent("ull");
                    break;
                case 't':
                    _pos++;
                    ParseIdent("rue");
                    break;
                case 'f':
                    _pos++;
                    ParseIdent("alse");
                    break;
                case '-':
                case >= '0' and <= '9':
                    ScanNumber(out _);
                    break;
                case '"':
                    _pos++;
                    IgnoreStr();
                    break;
                case '[':
                    _pos++;
                    if (PeekWs() == ']')
                    {
                        _pos++;
                        break;
                    }
                    frames.Add((byte)'[');
                    continue;
                case '{':
                    _pos++;
                    if (PeekWs() == '}')
                    {
                        _pos++;
                        break;
                    }
                    frames.Add((byte)'{');
                    IgnoreKeyAndColon();
                    continue;
                default:
                    throw Err("expected value");
            }
            // A value completed: close finished containers or move on to the next element.
            while (true)
            {
                if (frames.Count == 0)
                {
                    return;
                }
                byte frame = frames[^1];
                int d = PeekWs();
                if (d < 0)
                {
                    throw Err("EOF while parsing");
                }
                if (d == ',')
                {
                    _pos++;
                    if (frame == (byte)'{')
                    {
                        IgnoreKeyAndColon();
                    }
                    break;
                }
                if ((d == ']' && frame == (byte)'[') || (d == '}' && frame == (byte)'{'))
                {
                    _pos++;
                    frames.RemoveAt(frames.Count - 1);
                    continue;
                }
                throw Err(frame == (byte)'[' ? "expected `,` or `]`" : "expected `,` or `}`");
            }
        }
    }

    private void IgnoreKeyAndColon()
    {
        if (PeekWs() != '"')
        {
            throw Err("key must be a string");
        }
        _pos++;
        IgnoreStr();
        if (PeekWs() != ':')
        {
            throw Err("expected `:`");
        }
        _pos++;
    }

    /// <summary>
    /// <c>IgnoredAny::deserialize(MapAccessDeserializer)</c> after <see cref="NextAny"/> returned Obj: keys are
    /// parsed strictly (MapKey reads str), values are skipped with <see cref="IgnoreValue"/>. Consumes the '}'.
    /// </summary>
    public void DrainObjectIgnoring()
    {
        bool first = true;
        while (NextKey(ref first, out _))
        {
            IgnoreValue();
        }
        EndMap();
    }

    /// <summary><c>IgnoredAny</c> over a sequence after <see cref="NextAny"/> returned Arr. Consumes the ']'.</summary>
    public void DrainArrayIgnoring()
    {
        bool first = true;
        while (NextElement(ref first))
        {
            IgnoreValue();
        }
        EndSeq();
    }

    // ---------------------------------------------------------------- CheckedAny

    /// <summary>
    /// Port of wire.rs: <c>CheckedAny::deserialize</c> -- decodes like a <c>serde_json::Value</c>: every number is
    /// range-checked, every string and key is UTF-8/escape checked, nesting is limited.
    /// </summary>
    public void CheckAny()
    {
        var tok = NextAny(out _, out _);
        switch (tok)
        {
            case JsonTok.Arr:
                CheckArrayRest();
                break;
            case JsonTok.Obj:
                CheckObjectRest();
                break;
        }
    }

    /// <summary>CheckedAny <c>visit_seq</c> after <see cref="NextAny"/> returned Arr.</summary>
    public void CheckArrayRest()
    {
        bool first = true;
        while (NextElement(ref first))
        {
            CheckAny();
        }
        EndSeq();
    }

    /// <summary>CheckedAny <c>visit_map</c> after <see cref="NextAny"/> returned Obj.</summary>
    public void CheckObjectRest()
    {
        bool first = true;
        while (NextKey(ref first, out _))
        {
            CheckAny();
        }
        EndMap();
    }
}
