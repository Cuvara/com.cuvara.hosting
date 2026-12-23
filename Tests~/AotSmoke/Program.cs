#nullable enable

using System;
using System.Text;
using Cuvara.Hosting.Json;

internal static class Program
{
    private static int Main()
    {
        try
        {
            const string message = "quote \" slash \\ snowman \u2603 <>&' \u2028 \u2029 \U0001F600";
            JsonWriter writer = new JsonWriter();
            writer.WriteStartObject();
            writer.WriteString("message", message);
            writer.WriteNumber("big", 9223372036854775807L);
            writer.WritePropertyName("nested");
            writer.WriteStartArray();
            writer.WriteBoolean(true);
            writer.WriteNull();
            writer.WriteEndArray();
            writer.WritePropertyName("unknown");
            writer.WriteStartObject();
            writer.WriteString("ignored", "value");
            writer.WriteEndObject();
            writer.WriteEndObject();

            JsonReader reader = new JsonReader(writer.WrittenMemory);
            Require(reader.Read() && reader.TokenType == JsonTokenType.StartObject, "start object");
            bool foundMessage = false;
            bool foundBig = false;
            bool foundNested = false;
            while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
            {
                Require(reader.TokenType == JsonTokenType.PropertyName, "property");
                if (reader.ValueTextEquals("message"))
                {
                    Require(reader.Read() && reader.GetString() == message, "message");
                    foundMessage = true;
                }
                else if (reader.ValueTextEquals("big"))
                {
                    Require(reader.Read() && reader.GetInt64() == long.MaxValue, "big number");
                    foundBig = true;
                }
                else if (reader.ValueTextEquals("nested"))
                {
                    Require(reader.Read() && reader.TokenType == JsonTokenType.StartArray, "nested array");
                    Require(reader.Read() && reader.GetBoolean(), "nested true");
                    Require(reader.Read() && reader.TokenType == JsonTokenType.Null, "nested null");
                    Require(reader.Read() && reader.TokenType == JsonTokenType.EndArray, "nested end");
                    foundNested = true;
                }
                else
                {
                    reader.Skip();
                }
            }

            Require(foundMessage && foundBig && foundNested, "all fields");
            Require(!reader.Read(), "end of document");
            JsonReader escapedPair = new JsonReader(Encoding.UTF8.GetBytes("\"\\uD83D\\uDE00!\""));
            Require(escapedPair.Read() && escapedPair.GetString() == "\U0001F600!", "escaped surrogate pair");
            Require(!escapedPair.Read(), "end of escaped string");
            string? generatedFailure = GeneratedSmoke.Run();
            Require(generatedFailure == null, "generated model: " + generatedFailure);
            try
            {
                JsonReader malformed = new JsonReader(Encoding.UTF8.GetBytes("{\"x\":}"));
                while (malformed.Read())
                {
                }

                return 1;
            }
            catch (JsonException)
            {
                return 0;
            }
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception.Message);
            return 1;
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
