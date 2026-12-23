#nullable enable

using System;
using System.Globalization;
using System.Text;

namespace Cuvara.Hosting.Json
{
    public sealed class JsonReader
    {
        private enum ContainerKind
        {
            Object,
            Array
        }

        private enum ContainerState
        {
            ObjectPropertyOrEnd,
            ObjectPropertyAfterComma,
            ObjectColon,
            ObjectValueOrEnd,
            ArrayValueOrEnd,
            ArrayValueAfterComma,
            ArrayValueOrEndAfterValue
        }

        private struct Container
        {
            public ContainerKind Kind;
            public ContainerState State;
        }

        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);
        private readonly ReadOnlyMemory<byte> _utf8;
        private readonly Container[] _containers;
        private int _containerCount;
        private int _index;
        private readonly int _maxDepth;
        private bool _started;
        private bool _rootComplete;
        private string? _stringValue;
        private string? _rawNumber;

        public JsonReader(ReadOnlyMemory<byte> utf8, int maxDepth = 64)
        {
            if (maxDepth < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(maxDepth));
            }

            _utf8 = utf8;
            _maxDepth = maxDepth;
            _containers = new Container[maxDepth];
            TokenType = JsonTokenType.None;
        }

        public JsonReader(byte[] utf8, int maxDepth = 64)
            : this(new ReadOnlyMemory<byte>(utf8 ?? throw new ArgumentNullException(nameof(utf8))), maxDepth)
        {
        }

        public JsonTokenType TokenType { get; private set; }

        public int Depth { get; private set; }

        public long BytePosition { get; private set; }

        public bool Read()
        {
            _stringValue = null;
            _rawNumber = null;

            if (_rootComplete && _containerCount == 0)
            {
                SkipWhitespace();
                if (_index != _utf8.Length)
                {
                    throw Error("trailing data", _index);
                }

                TokenType = JsonTokenType.None;
                Depth = 0;
                BytePosition = _index;
                return false;
            }

            SkipWhitespace();
            if (_index >= _utf8.Length)
            {
                throw Error("incomplete JSON value", _index);
            }

            if (!_started)
            {
                _started = true;
                ParseValue();
                return true;
            }

            if (_containerCount == 0)
            {
                throw Error("trailing data", _index);
            }

            Container container = _containers[_containerCount - 1];
            if (container.Kind == ContainerKind.Object)
            {
                return ReadObject(container);
            }

            return ReadArray(container);
        }

        public string GetString()
        {
            if (TokenType != JsonTokenType.String && TokenType != JsonTokenType.PropertyName)
            {
                throw Error("current token is not a string", BytePosition);
            }

            return _stringValue ?? string.Empty;
        }

        public bool ValueTextEquals(string value)
        {
            if (value == null)
            {
                throw new ArgumentNullException(nameof(value));
            }

            return (TokenType == JsonTokenType.String || TokenType == JsonTokenType.PropertyName) &&
                   string.Equals(GetString(), value, StringComparison.Ordinal);
        }

        public long GetInt64()
        {
            EnsureNumber();
            if (!IsIntegerSyntax(_rawNumber!))
            {
                throw Error("number is not an integer", BytePosition);
            }

            long value;
            if (!long.TryParse(_rawNumber, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value))
            {
                throw Error("integer is out of range", BytePosition);
            }

            return value;
        }

        public int GetInt32()
        {
            EnsureNumber();
            if (!IsIntegerSyntax(_rawNumber!))
            {
                throw Error("number is not an integer", BytePosition);
            }

            int value;
            if (!int.TryParse(_rawNumber, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value))
            {
                throw Error("integer is out of range", BytePosition);
            }

            return value;
        }

        public double GetDouble()
        {
            EnsureNumber();
            double value;
            if (!double.TryParse(_rawNumber, NumberStyles.Float, CultureInfo.InvariantCulture, out value) ||
                double.IsNaN(value) || double.IsInfinity(value))
            {
                throw Error("number is out of range", BytePosition);
            }

            return value;
        }

        public decimal GetDecimal()
        {
            EnsureNumber();
            decimal value;
            if (!decimal.TryParse(_rawNumber, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
            {
                throw Error("number is out of range", BytePosition);
            }

            return value;
        }

        public bool TryGetInt64(out long value)
        {
            value = 0;
            if (TokenType != JsonTokenType.Number || _rawNumber == null || !IsIntegerSyntax(_rawNumber))
            {
                return false;
            }

            return long.TryParse(_rawNumber, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
        }

        public bool GetBoolean()
        {
            if (TokenType == JsonTokenType.True)
            {
                return true;
            }

            if (TokenType == JsonTokenType.False)
            {
                return false;
            }

            throw Error("current token is not a boolean", BytePosition);
        }

        public string GetRawNumber()
        {
            EnsureNumber();
            return _rawNumber!;
        }

        public void Skip()
        {
            if (TokenType == JsonTokenType.PropertyName)
            {
                if (!Read())
                {
                    throw Error("missing property value", _index);
                }
            }

            if (TokenType != JsonTokenType.StartObject && TokenType != JsonTokenType.StartArray)
            {
                return;
            }

            int startDepth = Depth;
            while (Read())
            {
                if ((TokenType == JsonTokenType.EndObject || TokenType == JsonTokenType.EndArray) && Depth == startDepth)
                {
                    return;
                }
            }

            throw Error("incomplete skipped value", _index);
        }

        public void Expect(JsonTokenType expected)
        {
            if (TokenType != expected)
            {
                throw Error("expected " + expected.ToString(), BytePosition);
            }
        }

        private bool ReadObject(Container container)
        {
            switch (container.State)
            {
                case ContainerState.ObjectPropertyOrEnd:
                    if (PeekByte() == (byte)'}')
                    {
                        return ReadEndObject();
                    }

                    if (PeekByte() != (byte)'\"')
                    {
                        throw Error("expected property name or end object", _index);
                    }

                    long propertyPosition = _index;
                    _stringValue = ParseString();
                    SetTopState(ContainerState.ObjectColon);
                    TokenType = JsonTokenType.PropertyName;
                    BytePosition = propertyPosition;
                    Depth = _containerCount;
                    return true;

                case ContainerState.ObjectPropertyAfterComma:
                    if (PeekByte() == (byte)'}')
                    {
                        throw Error("trailing comma in object", _index);
                    }

                    if (PeekByte() != (byte)'\"')
                    {
                        throw Error("expected property name after comma", _index);
                    }

                    long propertyAfterCommaPosition = _index;
                    _stringValue = ParseString();
                    SetTopState(ContainerState.ObjectColon);
                    TokenType = JsonTokenType.PropertyName;
                    BytePosition = propertyAfterCommaPosition;
                    Depth = _containerCount;
                    return true;

                case ContainerState.ObjectColon:
                    if (PeekByte() != (byte)':')
                    {
                        throw Error("expected colon", _index);
                    }

                    _index++;
                    SetTopState(ContainerState.ObjectValueOrEnd);
                    SkipWhitespace();
                    if (_index >= _utf8.Length)
                    {
                        throw Error("missing property value", _index);
                    }

                    ParseValue();
                    return true;

                case ContainerState.ObjectValueOrEnd:
                    if (PeekByte() == (byte)',')
                    {
                        _index++;
                        SetTopState(ContainerState.ObjectPropertyAfterComma);
                        SkipWhitespace();
                        if (_index >= _utf8.Length)
                        {
                            throw Error("incomplete object", _index);
                        }

                        return Read();
                    }

                    if (PeekByte() == (byte)'}')
                    {
                        return ReadEndObject();
                    }

                    throw Error("expected comma or end object", _index);

                default:
                    throw Error("invalid object state", _index);
            }
        }

        private bool ReadArray(Container container)
        {
            if (container.State == ContainerState.ArrayValueOrEnd || container.State == ContainerState.ArrayValueAfterComma || container.State == ContainerState.ArrayValueOrEndAfterValue)
            {
                if (container.State == ContainerState.ArrayValueOrEndAfterValue)
                {
                    if (PeekByte() == (byte)',')
                    {
                        _index++;
                        SetTopState(ContainerState.ArrayValueAfterComma);
                        SkipWhitespace();
                        if (_index >= _utf8.Length)
                        {
                            throw Error("incomplete array", _index);
                        }

                        if (PeekByte() == (byte)']')
                        {
                            throw Error("trailing comma in array", _index);
                        }
                    }
                    else if (PeekByte() == (byte)']')
                    {
                        return ReadEndArray();
                    }
                    else
                    {
                        throw Error("expected comma or end array", _index);
                    }
                }

                if (PeekByte() == (byte)']')
                {
                    return ReadEndArray();
                }

                SetTopState(ContainerState.ArrayValueOrEndAfterValue);
                ParseValue();
                return true;
            }

            throw Error("invalid array state", _index);
        }

        private void ParseValue()
        {
            SkipWhitespace();
            if (_index >= _utf8.Length)
            {
                throw Error("missing value", _index);
            }

            long position = _index;
            byte current = PeekByte();
            switch (current)
            {
                case (byte)'{':
                    if (_containerCount >= _maxDepth)
                    {
                        throw Error("maximum depth exceeded", _index);
                    }

                    _index++;
                    _containers[_containerCount++] = new Container
                    {
                        Kind = ContainerKind.Object,
                        State = ContainerState.ObjectPropertyOrEnd
                    };
                    TokenType = JsonTokenType.StartObject;
                    Depth = _containerCount - 1;
                    BytePosition = position;
                    return;

                case (byte)'[':
                    if (_containerCount >= _maxDepth)
                    {
                        throw Error("maximum depth exceeded", _index);
                    }

                    _index++;
                    _containers[_containerCount++] = new Container
                    {
                        Kind = ContainerKind.Array,
                        State = ContainerState.ArrayValueOrEnd
                    };
                    TokenType = JsonTokenType.StartArray;
                    Depth = _containerCount - 1;
                    BytePosition = position;
                    return;

                case (byte)'\"':
                    _stringValue = ParseString();
                    TokenType = JsonTokenType.String;
                    Depth = _containerCount;
                    BytePosition = position;
                    CompleteScalarValue();
                    return;

                case (byte)'t':
                    ParseLiteral("true");
                    TokenType = JsonTokenType.True;
                    Depth = _containerCount;
                    BytePosition = position;
                    CompleteScalarValue();
                    return;

                case (byte)'f':
                    ParseLiteral("false");
                    TokenType = JsonTokenType.False;
                    Depth = _containerCount;
                    BytePosition = position;
                    CompleteScalarValue();
                    return;

                case (byte)'n':
                    ParseLiteral("null");
                    TokenType = JsonTokenType.Null;
                    Depth = _containerCount;
                    BytePosition = position;
                    CompleteScalarValue();
                    return;

                default:
                    if (current == (byte)'-' || IsDigit(current))
                    {
                        _rawNumber = ParseNumber();
                        TokenType = JsonTokenType.Number;
                        Depth = _containerCount;
                        BytePosition = position;
                        CompleteScalarValue();
                        return;
                    }

                    throw Error("unexpected token", _index);
            }
        }

        private string ParseString()
        {
            if (PeekByte() != (byte)'\"')
            {
                throw Error("expected string", _index);
            }

            _index++;
            int segmentStart = _index;
            StringBuilder? builder = null;
            while (_index < _utf8.Length)
            {
                byte current = PeekByte();
                if (current == (byte)'\"')
                {
                    AppendUtf8Segment(ref builder, segmentStart, _index);
                    _index++;
                    return builder == null ? string.Empty : builder.ToString();
                }

                if (current < 0x20)
                {
                    throw Error("control character in string", _index);
                }

                if (current != (byte)'\\')
                {
                    _index++;
                    continue;
                }

                AppendUtf8Segment(ref builder, segmentStart, _index);
                _index++;
                if (_index >= _utf8.Length)
                {
                    throw Error("unterminated escape", _index);
                }

                byte escape = PeekByte();
                switch (escape)
                {
                    case (byte)'\"':
                        AppendChar(ref builder, '\"');
                        _index++;
                        break;
                    case (byte)'\\':
                        AppendChar(ref builder, '\\');
                        _index++;
                        break;
                    case (byte)'/':
                        AppendChar(ref builder, '/');
                        _index++;
                        break;
                    case (byte)'b':
                        AppendChar(ref builder, '\b');
                        _index++;
                        break;
                    case (byte)'f':
                        AppendChar(ref builder, '\f');
                        _index++;
                        break;
                    case (byte)'n':
                        AppendChar(ref builder, '\n');
                        _index++;
                        break;
                    case (byte)'r':
                        AppendChar(ref builder, '\r');
                        _index++;
                        break;
                    case (byte)'t':
                        AppendChar(ref builder, '\t');
                        _index++;
                        break;
                    case (byte)'u':
                        AppendUnicodeEscape(ref builder);
                        break;
                    default:
                        throw Error("invalid escape", _index);
                }

                segmentStart = _index;
            }

            throw Error("unterminated string", _index);
        }

        private void AppendUnicodeEscape(ref StringBuilder? builder)
        {
            long position = _index;
            if (_index + 5 >= _utf8.Length)
            {
                throw Error("truncated unicode escape", _index);
            }

            int codeUnit = 0;
            for (int i = 1; i <= 4; i++)
            {
                int digit = HexValue(_utf8.Span[_index + i]);
                if (digit < 0)
                {
                    throw Error("invalid unicode escape", _index + i);
                }

                codeUnit = (codeUnit << 4) | digit;
            }

            _index += 5;
            if (codeUnit >= 0xD800 && codeUnit <= 0xDBFF)
            {
                if (_index + 5 >= _utf8.Length || PeekByte() != (byte)'\\' || _utf8.Span[_index + 1] != (byte)'u')
                {
                    throw Error("lone high surrogate", position);
                }

                int low = 0;
                for (int i = 2; i <= 5; i++)
                {
                    int digit = HexValue(_utf8.Span[_index + i]);
                    if (digit < 0)
                    {
                        throw Error("invalid unicode escape", _index + i);
                    }

                    low = (low << 4) | digit;
                }

                if (low < 0xDC00 || low > 0xDFFF)
                {
                    throw Error("invalid surrogate pair", _index);
                }

                AppendChar(ref builder, (char)codeUnit);
                AppendChar(ref builder, (char)low);
                _index += 6;
                return;
            }

            if (codeUnit >= 0xDC00 && codeUnit <= 0xDFFF)
            {
                throw Error("lone low surrogate", position);
            }

            AppendChar(ref builder, (char)codeUnit);
        }

        private void AppendUtf8Segment(ref StringBuilder? builder, int start, int end)
        {
            if (end <= start)
            {
                return;
            }

            string segment;
            try
            {
                segment = StrictUtf8.GetString(_utf8.Span.Slice(start, end - start));
            }
            catch (DecoderFallbackException)
            {
                throw Error("invalid UTF-8 string", start);
            }

            if (builder == null)
            {
                builder = new StringBuilder(segment.Length);
            }

            builder.Append(segment);
        }

        private static void AppendChar(ref StringBuilder? builder, char value)
        {
            if (builder == null)
            {
                builder = new StringBuilder();
            }

            builder.Append(value);
        }

        private string ParseNumber()
        {
            int start = _index;
            if (PeekByte() == (byte)'-')
            {
                _index++;
                if (_index >= _utf8.Length)
                {
                    throw Error("incomplete number", _index);
                }
            }

            if (PeekByte() == (byte)'0')
            {
                _index++;
                if (_index < _utf8.Length && IsDigit(PeekByte()))
                {
                    throw Error("leading zero", _index);
                }
            }
            else
            {
                if (_index >= _utf8.Length || PeekByte() < (byte)'1' || PeekByte() > (byte)'9')
                {
                    throw Error("invalid number", _index);
                }

                while (_index < _utf8.Length && IsDigit(PeekByte()))
                {
                    _index++;
                }
            }

            if (_index < _utf8.Length && PeekByte() == (byte)'.')
            {
                _index++;
                int fractionStart = _index;
                while (_index < _utf8.Length && IsDigit(PeekByte()))
                {
                    _index++;
                }

                if (_index == fractionStart)
                {
                    throw Error("fraction requires digits", _index);
                }
            }

            if (_index < _utf8.Length && (PeekByte() == (byte)'e' || PeekByte() == (byte)'E'))
            {
                _index++;
                if (_index < _utf8.Length && (PeekByte() == (byte)'+' || PeekByte() == (byte)'-'))
                {
                    _index++;
                }

                int exponentStart = _index;
                while (_index < _utf8.Length && IsDigit(PeekByte()))
                {
                    _index++;
                }

                if (_index == exponentStart)
                {
                    throw Error("exponent requires digits", _index);
                }
            }

            if (_index < _utf8.Length && !IsValueDelimiter(PeekByte()))
            {
                throw Error("invalid number terminator", _index);
            }

            return Encoding.ASCII.GetString(_utf8.Span.Slice(start, _index - start));
        }

        private void ParseLiteral(string literal)
        {
            if (_index + literal.Length > _utf8.Length)
            {
                throw Error("truncated literal", _index);
            }

            for (int i = 0; i < literal.Length; i++)
            {
                if (_utf8.Span[_index + i] != (byte)literal[i])
                {
                    throw Error("invalid literal", _index + i);
                }
            }

            _index += literal.Length;
            if (_index < _utf8.Length && !IsValueDelimiter(PeekByte()))
            {
                throw Error("invalid literal terminator", _index);
            }
        }

        private bool ReadEndObject()
        {
            long position = _index;
            _index++;
            _containerCount--;
            TokenType = JsonTokenType.EndObject;
            Depth = _containerCount;
            BytePosition = position;
            if (_containerCount == 0)
            {
                _rootComplete = true;
            }

            return true;
        }

        private bool ReadEndArray()
        {
            long position = _index;
            _index++;
            _containerCount--;
            TokenType = JsonTokenType.EndArray;
            Depth = _containerCount;
            BytePosition = position;
            if (_containerCount == 0)
            {
                _rootComplete = true;
            }

            return true;
        }

        private void CompleteScalarValue()
        {
            if (_containerCount == 0)
            {
                _rootComplete = true;
            }
        }

        private void SetTopState(ContainerState state)
        {
            Container container = _containers[_containerCount - 1];
            container.State = state;
            _containers[_containerCount - 1] = container;
        }

        private void EnsureNumber()
        {
            if (TokenType != JsonTokenType.Number || _rawNumber == null)
            {
                throw Error("current token is not a number", BytePosition);
            }
        }

        private void SkipWhitespace()
        {
            while (_index < _utf8.Length)
            {
                byte value = _utf8.Span[_index];
                if (value != (byte)' ' && value != (byte)'\t' && value != (byte)'\r' && value != (byte)'\n')
                {
                    return;
                }

                _index++;
            }
        }

        private byte PeekByte()
        {
            return _index < _utf8.Length ? _utf8.Span[_index] : (byte)0;
        }

        private static bool IsDigit(byte value)
        {
            return value >= (byte)'0' && value <= (byte)'9';
        }

        private static bool IsValueDelimiter(byte value)
        {
            return value == (byte)' ' || value == (byte)'\t' || value == (byte)'\r' || value == (byte)'\n' ||
                   value == (byte)',' || value == (byte)']' || value == (byte)'}';
        }

        private static bool IsIntegerSyntax(string value)
        {
            return value.IndexOf('.') < 0 && value.IndexOf('e') < 0 && value.IndexOf('E') < 0;
        }

        private static int HexValue(byte value)
        {
            if (value >= (byte)'0' && value <= (byte)'9')
            {
                return value - (byte)'0';
            }

            if (value >= (byte)'a' && value <= (byte)'f')
            {
                return value - (byte)'a' + 10;
            }

            if (value >= (byte)'A' && value <= (byte)'F')
            {
                return value - (byte)'A' + 10;
            }

            return -1;
        }

        private JsonException Error(string message, long position)
        {
            return new JsonException(message, position);
        }
    }
}
