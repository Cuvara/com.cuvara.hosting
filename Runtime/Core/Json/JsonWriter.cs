#nullable enable

using System;
using System.Globalization;
using System.Text;

namespace Cuvara.Hosting.Json
{
    public sealed class JsonWriter
    {
        private struct Container
        {
            public bool IsObject;
            public bool First;
            public bool ExpectingProperty;
        }

        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);
        private byte[] _buffer = new byte[256];
        private int _length;
        private Container[] _containers = new Container[8];
        private int _containerCount;
        private bool _rootWritten;

        public void WriteStartObject()
        {
            BeginValue();
            AppendByte((byte)'{');
            PushContainer(true);
        }

        public void WriteEndObject()
        {
            EnsureContainer(true);
            Container container = _containers[_containerCount - 1];
            if (!container.ExpectingProperty)
            {
                throw new InvalidOperationException("object property has no value");
            }

            AppendByte((byte)'}');
            _containerCount--;
            CompleteContainerValue();
        }

        public void WriteStartArray()
        {
            BeginValue();
            AppendByte((byte)'[');
            PushContainer(false);
        }

        public void WriteEndArray()
        {
            EnsureContainer(false);
            AppendByte((byte)']');
            _containerCount--;
            CompleteContainerValue();
        }

        public void WritePropertyName(string name)
        {
            if (name == null)
            {
                throw new ArgumentNullException(nameof(name));
            }

            EnsureContainer(true);
            Container container = _containers[_containerCount - 1];
            if (!container.ExpectingProperty)
            {
                throw new InvalidOperationException("object is waiting for a property value");
            }

            if (!container.First)
            {
                AppendByte((byte)',');
            }

            WriteEscapedString(name);
            AppendByte((byte)':');
            container.First = false;
            container.ExpectingProperty = false;
            _containers[_containerCount - 1] = container;
        }

        public void WriteString(string? value)
        {
            if (value == null)
            {
                WriteNull();
                return;
            }

            BeginValue();
            WriteEscapedString(value);
            CompleteScalarValue();
        }

        public void WriteString(string name, string? value)
        {
            WritePropertyName(name);
            WriteString(value);
        }

        public void WriteNumber(long value)
        {
            BeginValue();
            AppendAscii(value.ToString(CultureInfo.InvariantCulture));
            CompleteScalarValue();
        }

        public void WriteNumber(int value)
        {
            BeginValue();
            AppendAscii(value.ToString(CultureInfo.InvariantCulture));
            CompleteScalarValue();
        }

        public void WriteNumber(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
            {
                throw new ArgumentException("JSON numbers must be finite", nameof(value));
            }

            BeginValue();
            AppendAscii(FormatDouble(value));
            CompleteScalarValue();
        }

        public void WriteNumber(decimal value)
        {
            BeginValue();
            AppendAscii(value.ToString(CultureInfo.InvariantCulture));
            CompleteScalarValue();
        }

        public void WriteRawNumber(string value)
        {
            if (value == null)
            {
                throw new ArgumentNullException(nameof(value));
            }

            ValidateNumber(value);
            BeginValue();
            AppendAscii(value);
            CompleteScalarValue();
        }

        public void WriteRawNumber(string name, string value)
        {
            WritePropertyName(name);
            WriteRawNumber(value);
        }

        public void WriteBoolean(bool value)
        {
            BeginValue();
            AppendAscii(value ? "true" : "false");
            CompleteScalarValue();
        }

        public void WriteNull()
        {
            BeginValue();
            AppendAscii("null");
            CompleteScalarValue();
        }

        public void WriteBoolean(string name, bool value)
        {
            WritePropertyName(name);
            WriteBoolean(value);
        }

        public void WriteNumber(string name, long value)
        {
            WritePropertyName(name);
            WriteNumber(value);
        }

        public void WriteNumber(string name, int value)
        {
            WritePropertyName(name);
            WriteNumber(value);
        }

        public void WriteNumber(string name, double value)
        {
            WritePropertyName(name);
            WriteNumber(value);
        }

        public void WriteNumber(string name, decimal value)
        {
            WritePropertyName(name);
            WriteNumber(value);
        }

        public void WriteNull(string name)
        {
            WritePropertyName(name);
            WriteNull();
        }

        /// <summary>True when one complete root value has been written and no container is open.</summary>
        public bool IsComplete
        {
            get { return _rootWritten && _containerCount == 0; }
        }

        public byte[] ToArray()
        {
            EnsureComplete();
            byte[] result = new byte[_length];
            Buffer.BlockCopy(_buffer, 0, result, 0, _length);
            return result;
        }

        public ReadOnlyMemory<byte> WrittenMemory
        {
            get
            {
                EnsureComplete();
                return new ReadOnlyMemory<byte>(_buffer, 0, _length);
            }
        }

        public string ToUtf8String()
        {
            EnsureComplete();
            return StrictUtf8.GetString(_buffer, 0, _length);
        }

        private void EnsureComplete()
        {
            if (!IsComplete)
            {
                throw new InvalidOperationException("the JSON document is incomplete");
            }
        }

        private static string FormatDouble(double value)
        {
            // "R" does not always round-trip on .NET Framework and Mono (Unity); G17 always does.
            string text = value.ToString("R", CultureInfo.InvariantCulture);
            if (double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture).Equals(value))
            {
                return text;
            }

            return value.ToString("G17", CultureInfo.InvariantCulture);
        }

        private void BeginValue()
        {
            if (_containerCount == 0)
            {
                if (_rootWritten)
                {
                    throw new InvalidOperationException("a JSON writer can contain only one root value");
                }

                _rootWritten = true;
                return;
            }

            Container container = _containers[_containerCount - 1];
            if (container.IsObject)
            {
                if (container.ExpectingProperty)
                {
                    throw new InvalidOperationException("object value requires a property name");
                }

                return;
            }

            if (!container.First)
            {
                AppendByte((byte)',');
            }

            container.First = false;
            _containers[_containerCount - 1] = container;
        }

        private void CompleteScalarValue()
        {
            if (_containerCount > 0)
            {
                Container container = _containers[_containerCount - 1];
                if (container.IsObject)
                {
                    container.ExpectingProperty = true;
                    _containers[_containerCount - 1] = container;
                }
            }
        }

        private void CompleteContainerValue()
        {
            CompleteScalarValue();
        }

        private void PushContainer(bool objectContainer)
        {
            if (_containerCount == _containers.Length)
            {
                Container[] expanded = new Container[_containers.Length * 2];
                Array.Copy(_containers, expanded, _containers.Length);
                _containers = expanded;
            }

            _containers[_containerCount++] = new Container
            {
                IsObject = objectContainer,
                First = true,
                ExpectingProperty = objectContainer
            };
        }

        private void EnsureContainer(bool objectContainer)
        {
            if (_containerCount == 0 || _containers[_containerCount - 1].IsObject != objectContainer)
            {
                throw new InvalidOperationException(objectContainer ? "not inside an object" : "not inside an array");
            }
        }

        private void WriteEscapedString(string value)
        {
            AppendByte((byte)'\"');
            for (int i = 0; i < value.Length; i++)
            {
                int codePoint;
                char character = value[i];
                if (character >= 0xD800 && character <= 0xDBFF)
                {
                    if (i + 1 >= value.Length || value[i + 1] < 0xDC00 || value[i + 1] > 0xDFFF)
                    {
                        throw new ArgumentException("lone high surrogate", nameof(value));
                    }

                    codePoint = 0x10000 + ((character - 0xD800) << 10) + (value[++i] - 0xDC00);
                }
                else if (character >= 0xDC00 && character <= 0xDFFF)
                {
                    throw new ArgumentException("lone low surrogate", nameof(value));
                }
                else
                {
                    codePoint = character;
                }

                switch (codePoint)
                {
                    case 0x22:
                        AppendAscii("\\\"");
                        break;
                    case 0x5C:
                        AppendAscii("\\\\");
                        break;
                    case 0x08:
                        AppendAscii("\\b");
                        break;
                    case 0x0C:
                        AppendAscii("\\f");
                        break;
                    case 0x0A:
                        AppendAscii("\\n");
                        break;
                    case 0x0D:
                        AppendAscii("\\r");
                        break;
                    case 0x09:
                        AppendAscii("\\t");
                        break;
                    case 0x3C:
                    case 0x3E:
                    case 0x26:
                    case 0x27:
                    case 0x2028:
                    case 0x2029:
                        AppendUnicodeEscape(codePoint);
                        break;
                    default:
                        if (codePoint < 0x20)
                        {
                            AppendUnicodeEscape(codePoint);
                        }
                        else
                        {
                            AppendUtf8(codePoint);
                        }

                        break;
                }
            }

            AppendByte((byte)'\"');
        }

        private void AppendUnicodeEscape(int value)
        {
            const string hex = "0123456789ABCDEF";
            AppendAscii("\\u");
            AppendByte((byte)hex[(value >> 12) & 0xF]);
            AppendByte((byte)hex[(value >> 8) & 0xF]);
            AppendByte((byte)hex[(value >> 4) & 0xF]);
            AppendByte((byte)hex[value & 0xF]);
        }

        private void AppendUtf8(int codePoint)
        {
            if (codePoint <= 0x7F)
            {
                AppendByte((byte)codePoint);
            }
            else if (codePoint <= 0x7FF)
            {
                AppendByte((byte)(0xC0 | (codePoint >> 6)));
                AppendByte((byte)(0x80 | (codePoint & 0x3F)));
            }
            else if (codePoint <= 0xFFFF)
            {
                AppendByte((byte)(0xE0 | (codePoint >> 12)));
                AppendByte((byte)(0x80 | ((codePoint >> 6) & 0x3F)));
                AppendByte((byte)(0x80 | (codePoint & 0x3F)));
            }
            else
            {
                AppendByte((byte)(0xF0 | (codePoint >> 18)));
                AppendByte((byte)(0x80 | ((codePoint >> 12) & 0x3F)));
                AppendByte((byte)(0x80 | ((codePoint >> 6) & 0x3F)));
                AppendByte((byte)(0x80 | (codePoint & 0x3F)));
            }
        }

        private void AppendAscii(string value)
        {
            EnsureCapacity(value.Length);
            for (int i = 0; i < value.Length; i++)
            {
                _buffer[_length++] = (byte)value[i];
            }
        }

        private void AppendByte(byte value)
        {
            EnsureCapacity(1);
            _buffer[_length++] = value;
        }

        private void EnsureCapacity(int additional)
        {
            int required = _length + additional;
            if (required <= _buffer.Length)
            {
                return;
            }

            int size = _buffer.Length * 2;
            if (size < required)
            {
                size = required;
            }

            byte[] expanded = new byte[size];
            Buffer.BlockCopy(_buffer, 0, expanded, 0, _length);
            _buffer = expanded;
        }

        private static void ValidateNumber(string value)
        {
            int index = 0;
            if (value.Length == 0)
            {
                throw new ArgumentException("number is empty", nameof(value));
            }

            if (value[index] == '-')
            {
                index++;
                if (index == value.Length)
                {
                    throw new ArgumentException("invalid number", nameof(value));
                }
            }

            if (value[index] == '0')
            {
                index++;
                if (index < value.Length && value[index] >= '0' && value[index] <= '9')
                {
                    throw new ArgumentException("leading zero", nameof(value));
                }
            }
            else if (value[index] >= '1' && value[index] <= '9')
            {
                while (index < value.Length && value[index] >= '0' && value[index] <= '9')
                {
                    index++;
                }
            }
            else
            {
                throw new ArgumentException("invalid number", nameof(value));
            }

            if (index < value.Length && value[index] == '.')
            {
                index++;
                int start = index;
                while (index < value.Length && value[index] >= '0' && value[index] <= '9')
                {
                    index++;
                }

                if (index == start)
                {
                    throw new ArgumentException("fraction requires digits", nameof(value));
                }
            }

            if (index < value.Length && (value[index] == 'e' || value[index] == 'E'))
            {
                index++;
                if (index < value.Length && (value[index] == '+' || value[index] == '-'))
                {
                    index++;
                }

                int start = index;
                while (index < value.Length && value[index] >= '0' && value[index] <= '9')
                {
                    index++;
                }

                if (index == start)
                {
                    throw new ArgumentException("exponent requires digits", nameof(value));
                }
            }

            if (index != value.Length)
            {
                throw new ArgumentException("invalid number", nameof(value));
            }
        }
    }
}
