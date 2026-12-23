#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Text;
using Cuvara.Hosting.Json;

namespace Cuvara.Hosting
{
    /// <summary>RFC 9457 members and unknown members represented as valid JSON text.</summary>
    public sealed class ProblemDetails
    {
        private ProblemDetails(string? type, string? title, int? status, string? detail, string? instance,
            IDictionary<string, string> extensions)
        {
            Type = type;
            Title = title;
            Status = status;
            Detail = detail;
            Instance = instance;
            Extensions = new ReadOnlyDictionary<string, string>(new Dictionary<string, string>(extensions, StringComparer.Ordinal));
        }

        public string? Type { get; }
        public string? Title { get; }
        public int? Status { get; }
        public string? Detail { get; }
        public string? Instance { get; }
        public IReadOnlyDictionary<string, string> Extensions { get; }

        public static ProblemDetails Parse(byte[] json)
        {
            if (json == null) throw new ArgumentNullException(nameof(json));
            var reader = new JsonReader(json);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
                throw InvalidProblem();
            string? type = null, title = null, detail = null, instance = null;
            int? status = null;
            var extensions = new Dictionary<string, string>(StringComparer.Ordinal);
            bool ended = false;
            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.EndObject) { ended = true; break; }
                if (reader.TokenType != JsonTokenType.PropertyName) throw InvalidProblem();
                string name = reader.GetString();
                if (!reader.Read()) throw InvalidProblem();
                switch (name)
                {
                    case "type": type = ReadNullableString(reader); break;
                    case "title": title = ReadNullableString(reader); break;
                    case "status": status = reader.TokenType == JsonTokenType.Null ? (int?)null : reader.GetInt32(); break;
                    case "detail": detail = ReadNullableString(reader); break;
                    case "instance": instance = ReadNullableString(reader); break;
                    default:
                        var raw = new StringBuilder();
                        AppendRawValue(reader, raw, 0);
                        extensions[name] = raw.ToString();
                        break;
                }
            }
            if (!ended || reader.Read()) throw InvalidProblem();
            return new ProblemDetails(type, title, status, detail, instance, extensions);
        }

        internal ProblemDetails Redact(Func<string?, string?> redact)
        {
            var extensions = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var item in Extensions)
                extensions[redact(item.Key) ?? string.Empty] = redact(item.Value) ?? string.Empty;
            return new ProblemDetails(redact(Type), redact(Title), Status, redact(Detail), redact(Instance), extensions);
        }

        private static string? ReadNullableString(JsonReader reader)
        {
            if (reader.TokenType == JsonTokenType.Null) return null;
            if (reader.TokenType != JsonTokenType.String) throw InvalidProblem();
            return reader.GetString();
        }

        // The reader validates syntax; the writer escapes strings. Preserve number lexemes so an
        // extension can contain a number larger than any CLR number without losing precision.
        private static void AppendRawValue(JsonReader reader, StringBuilder output, int depth)
        {
            if (depth > 128) throw InvalidProblem();
            switch (reader.TokenType)
            {
                case JsonTokenType.String: AppendString(output, reader.GetString()); return;
                case JsonTokenType.Number: output.Append(reader.GetRawNumber()); return;
                case JsonTokenType.True: output.Append("true"); return;
                case JsonTokenType.False: output.Append("false"); return;
                case JsonTokenType.Null: output.Append("null"); return;
                case JsonTokenType.StartObject:
                    output.Append('{');
                    bool firstProperty = true;
                    while (reader.Read())
                    {
                        if (reader.TokenType == JsonTokenType.EndObject) { output.Append('}'); return; }
                        if (reader.TokenType != JsonTokenType.PropertyName) throw InvalidProblem();
                        if (!firstProperty) output.Append(',');
                        firstProperty = false;
                        AppendString(output, reader.GetString());
                        output.Append(':');
                        if (!reader.Read()) throw InvalidProblem();
                        AppendRawValue(reader, output, depth + 1);
                    }
                    throw InvalidProblem();
                case JsonTokenType.StartArray:
                    output.Append('[');
                    bool firstElement = true;
                    while (reader.Read())
                    {
                        if (reader.TokenType == JsonTokenType.EndArray) { output.Append(']'); return; }
                        if (!firstElement) output.Append(',');
                        firstElement = false;
                        AppendRawValue(reader, output, depth + 1);
                    }
                    throw InvalidProblem();
                default: throw InvalidProblem();
            }
        }

        private static void AppendString(StringBuilder output, string value)
        {
            var writer = new JsonWriter();
            writer.WriteString(value);
            output.Append(Encoding.UTF8.GetString(writer.ToArray()));
        }

        private static JsonException InvalidProblem() => new JsonException("Invalid problem details JSON.", 0);
    }

    public sealed class HostingApiException : Exception
    {
        public HostingApiException(int statusCode, ProblemDetails? problem = null,
            string? requestId = null, string? responseBodyExcerpt = null)
            : base(BuildMessage(statusCode, problem))
        {
            StatusCode = statusCode;
            Problem = problem;
            RequestId = requestId;
            ResponseBodyExcerpt = responseBodyExcerpt == null ? null : Truncate(responseBodyExcerpt, 512);
        }

        public int StatusCode { get; }
        public ProblemDetails? Problem { get; }
        public string? RequestId { get; }
        public string? ResponseBodyExcerpt { get; }

        private static string Truncate(string value, int maxLength)
        {
            if (value.Length <= maxLength) return value;
            // Never cut between the halves of a surrogate pair.
            int length = char.IsHighSurrogate(value[maxLength - 1]) ? maxLength - 1 : maxLength;
            return value.Substring(0, length);
        }

        private static string BuildMessage(int statusCode, ProblemDetails? problem)
        {
            string message = "Hosting API returned HTTP " + statusCode + ".";
            if (!string.IsNullOrEmpty(problem?.Title)) message += " " + problem!.Title;
            if (!string.IsNullOrEmpty(problem?.Detail)) message += " " + problem!.Detail;
            return message;
        }
    }
}
