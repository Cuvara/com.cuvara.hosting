#nullable enable

using System;
using System.Globalization;
using System.Text;
using Cuvara.Hosting.Json;
using Xunit;

namespace Cuvara.Hosting.UnitTests.Json
{
    public sealed class JsonReaderWriterTests
    {
        [Fact]
        public void RoundTripsNestedDocumentAndUnknownFields()
        {
            JsonWriter writer = new JsonWriter();
            writer.WriteStartObject();
            writer.WriteString("name", "Cuvara");
            writer.WritePropertyName("items");
            writer.WriteStartArray();
            writer.WriteNumber(1);
            Assert.Throws<InvalidOperationException>(() => writer.WritePropertyName("not-valid"));
            writer.WriteEndArray();
            writer.WritePropertyName("nested");
            writer.WriteStartObject();
            writer.WriteString("ignored", "field");
            writer.WriteEndObject();
            writer.WriteEndObject();

            JsonReader reader = new JsonReader(writer.ToArray());
            Assert.True(reader.Read());
            reader.Expect(JsonTokenType.StartObject);
            Assert.True(reader.Read());
            Assert.True(reader.ValueTextEquals("name"));
            Assert.True(reader.Read());
            Assert.Equal("Cuvara", reader.GetString());
            Assert.True(reader.Read());
            Assert.True(reader.ValueTextEquals("items"));
            Assert.True(reader.Read());
            reader.Expect(JsonTokenType.StartArray);
            Assert.True(reader.Read());
            Assert.Equal(1, reader.GetInt32());
            Assert.True(reader.Read());
            reader.Expect(JsonTokenType.EndArray);
            Assert.True(reader.Read());
            Assert.True(reader.ValueTextEquals("nested"));
            reader.Skip();
            Assert.True(reader.Read());
            reader.Expect(JsonTokenType.EndObject);
            Assert.False(reader.Read());
        }

        [Fact]
        public void EscapesAndSurrogatePairsRoundTrip()
        {
            const string value = "\" \\ / \b \f \n \r \t < > & ' \u2028 \u2029 😀";
            JsonWriter writer = new JsonWriter();
            writer.WriteString(value);
            string json = writer.ToUtf8String();
            Assert.Contains("\\u2028", json, StringComparison.Ordinal);
            JsonReader reader = new JsonReader(writer.ToArray());
            Assert.True(reader.Read());
            Assert.Equal(value, reader.GetString());
            Assert.Throws<JsonException>(() => new JsonReader(Encoding.UTF8.GetBytes("\"\\uD800\"" )).Read());
            Assert.Throws<ArgumentException>(() => new JsonWriter().WriteString("\uD800"));
        }

        [Theory]
        [InlineData("\"\\u0000\"", "\0")]
        [InlineData("\"\\u0041tail\"", "Atail")]
        [InlineData("\"\\u0041\\u0042\"", "AB")]
        [InlineData("\"\\uD83D\\uDE00\"", "\U0001F600")]
        [InlineData("\"a\\uD83D\\uDE00b\\uD834\\uDD1Ec\"", "a\U0001F600b\U0001D11Ec")]
        [InlineData("\"\\\"\\\\\\/\\b\\f\\n\\r\\t\"", "\"\\/\b\f\n\r\t")]
        [InlineData("\"\\u2028\\u2029\\u003C\\u003E\\u0026\\u0027\"", "\u2028\u2029<>&'")]
        public void DecodesEscapesWithoutSkippingFollowingBytes(string input, string expected)
        {
            JsonReader reader = new JsonReader(Encoding.UTF8.GetBytes(input));
            Assert.True(reader.Read());
            reader.Expect(JsonTokenType.String);
            Assert.Equal(expected, reader.GetString());
            Assert.False(reader.Read());
        }

        [Fact]
        public void ReadsBigNumbersAndRawText()
        {
            JsonReader max = new JsonReader(Encoding.UTF8.GetBytes(long.MaxValue.ToString(CultureInfo.InvariantCulture)));
            Assert.True(max.Read());
            Assert.Equal(long.MaxValue, max.GetInt64());

            JsonReader min = new JsonReader(Encoding.UTF8.GetBytes(long.MinValue.ToString(CultureInfo.InvariantCulture)));
            Assert.True(min.Read());
            Assert.Equal(long.MinValue, min.GetInt64());

            JsonReader overflow = new JsonReader(Encoding.UTF8.GetBytes("9223372036854775808"));
            Assert.True(overflow.Read());
            Assert.Throws<JsonException>(() => overflow.GetInt64());

            const string decimalText = "1234567890123456789012345678";
            JsonReader decimalReader = new JsonReader(Encoding.UTF8.GetBytes(decimalText));
            Assert.True(decimalReader.Read());
            Assert.Equal(decimal.Parse(decimalText, CultureInfo.InvariantCulture), decimalReader.GetDecimal());

            JsonReader doubleReader = new JsonReader(Encoding.UTF8.GetBytes("0.10000000000000001"));
            Assert.True(doubleReader.Read());
            Assert.Equal(0.10000000000000001d, doubleReader.GetDouble());

            JsonReader huge = new JsonReader(Encoding.UTF8.GetBytes("1e400"));
            Assert.True(huge.Read());
            Assert.Equal("1e400", huge.GetRawNumber());
            Assert.Throws<JsonException>(() => huge.GetDouble());
        }

        [Fact]
        public void SkipsUnknownNestedValue()
        {
            JsonReader reader = new JsonReader(Encoding.UTF8.GetBytes("{\"unknown\":{\"deep\":[1,{\"x\":true}]},\"known\":42}"));
            Assert.True(reader.Read());
            Assert.True(reader.Read());
            Assert.True(reader.ValueTextEquals("unknown"));
            reader.Skip();
            Assert.True(reader.Read());
            Assert.True(reader.ValueTextEquals("known"));
            Assert.True(reader.Read());
            Assert.Equal(42, reader.GetInt32());
            Assert.True(reader.Read());
            Assert.Equal(JsonTokenType.EndObject, reader.TokenType);
        }

        [Theory]
        [InlineData("")]
        [InlineData("{")]
        [InlineData("[1,")]
        [InlineData("[01]")]
        [InlineData("word")]
        [InlineData("\"unterminated")]
        [InlineData("\"bad\u0001\"")]
        [InlineData("[1,]")]
        [InlineData("[1, \n ]")]
        [InlineData("{\"items\":[1,]}")]
        [InlineData("{\"x\":1,}")]
        [InlineData("1 2")]
        [InlineData("[[[]]]")]
        [InlineData("\"\\uD800\"")]
        [InlineData("\"\\uDC00\"")]
        [InlineData("\"\\uD800\\u0041\"")]
        [InlineData("\"\\uD800\\uD800\"")]
        public void RejectsMalformedInputs(string input)
        {
            JsonException exception = Assert.Throws<JsonException>(() =>
            {
                JsonReader reader = new JsonReader(Encoding.UTF8.GetBytes(input), 2);
                while (reader.Read())
                {
                }
            });
            Assert.True(exception.BytePosition >= 0);
        }

        [Fact]
        public void WriterValidatesStateAndRawNumbers()
        {
            JsonWriter writer = new JsonWriter();
            Assert.Throws<InvalidOperationException>(() => writer.WriteEndArray());
            Assert.Throws<ArgumentException>(() => writer.WriteRawNumber("01"));
            Assert.Throws<ArgumentException>(() => writer.WriteNumber(double.NaN));
            writer.WriteStartObject();
            Assert.Throws<InvalidOperationException>(() => writer.WriteString("value"));
            writer.WritePropertyName("value");
            writer.WriteNull();
            writer.WriteEndObject();
        }

        [Fact]
        public void IncompleteDocumentCannotBeRead()
        {
            JsonWriter writer = new JsonWriter();
            Assert.False(writer.IsComplete);
            Assert.Throws<InvalidOperationException>(() => writer.ToArray());
            writer.WriteStartObject();
            writer.WritePropertyName("items");
            writer.WriteStartArray();
            Assert.False(writer.IsComplete);
            Assert.Throws<InvalidOperationException>(() => writer.ToArray());
            Assert.Throws<InvalidOperationException>(() => writer.ToUtf8String());
            Assert.Throws<InvalidOperationException>(() => writer.WrittenMemory);
            writer.WriteEndArray();
            writer.WriteEndObject();
            Assert.True(writer.IsComplete);
            Assert.Equal("{\"items\":[]}", writer.ToUtf8String());
        }

        [Theory]
        [InlineData(0.1)]
        [InlineData(-0.0)]
        [InlineData(1.0 / 3.0)]
        [InlineData(double.MaxValue)]
        [InlineData(double.MinValue)]
        [InlineData(double.Epsilon)]
        [InlineData(2.2250738585072014E-308)]
        [InlineData(1.7976931348623157E+300)]
        [InlineData(0.30000000000000004)]
        public void DoublesRoundTripExactly(double value)
        {
            JsonWriter writer = new JsonWriter();
            writer.WriteNumber(value);
            JsonReader reader = new JsonReader(writer.ToArray());
            Assert.True(reader.Read());
            Assert.Equal(BitConverter.DoubleToInt64Bits(value), BitConverter.DoubleToInt64Bits(reader.GetDouble()));
        }
    }
}
