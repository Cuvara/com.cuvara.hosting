#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using Cuvara.Hosting.Json;

namespace Cuvara.Hosting.UnitTests.Contract
{
    /// <summary>
    /// Semantic JSON comparison on top of <see cref="JsonReader"/>: objects ignore key order,
    /// arrays are ordered, numbers compare by decimal value (raw text when not a decimal), strings are exact.
    /// </summary>
    internal static class SemanticJson
    {
        /// <summary>Returns null when both documents are semantically equal, otherwise a description of the first difference.</summary>
        public static string? Diff(byte[] expected, byte[] actual)
        {
            Node left = Parse(expected);
            Node right = Parse(actual);
            return Compare(left, right, "$");
        }

        private enum NodeKind
        {
            Null,
            Boolean,
            Number,
            String,
            Array,
            Object,
        }

        private sealed class Node
        {
            public NodeKind Kind;
            public bool Boolean;
            public string Text = string.Empty;
            public List<Node> Items = new List<Node>();
            public Dictionary<string, Node> Members = new Dictionary<string, Node>(StringComparer.Ordinal);
        }

        private static Node Parse(byte[] utf8)
        {
            var reader = new JsonReader(utf8);
            if (!reader.Read()) throw new JsonException("Empty JSON document.", 0);
            Node node = ReadValue(reader);
            if (reader.Read()) throw new JsonException("Unexpected data after the JSON value.", reader.BytePosition);
            return node;
        }

        private static Node ReadValue(JsonReader reader)
        {
            var node = new Node();
            switch (reader.TokenType)
            {
                case JsonTokenType.Null:
                    node.Kind = NodeKind.Null;
                    break;
                case JsonTokenType.True:
                case JsonTokenType.False:
                    node.Kind = NodeKind.Boolean;
                    node.Boolean = reader.GetBoolean();
                    break;
                case JsonTokenType.Number:
                    node.Kind = NodeKind.Number;
                    node.Text = reader.GetRawNumber();
                    break;
                case JsonTokenType.String:
                    node.Kind = NodeKind.String;
                    node.Text = reader.GetString();
                    break;
                case JsonTokenType.StartArray:
                    node.Kind = NodeKind.Array;
                    while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
                    {
                        node.Items.Add(ReadValue(reader));
                    }

                    break;
                case JsonTokenType.StartObject:
                    node.Kind = NodeKind.Object;
                    while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
                    {
                        string name = reader.GetString();
                        reader.Read();
                        node.Members[name] = ReadValue(reader);
                    }

                    break;
                default:
                    throw new JsonException("Unexpected token " + reader.TokenType + ".", reader.BytePosition);
            }

            return node;
        }

        private static string? Compare(Node left, Node right, string path)
        {
            if (left.Kind != right.Kind) return path + ": expected " + left.Kind + " but found " + right.Kind;
            switch (left.Kind)
            {
                case NodeKind.Null:
                    return null;
                case NodeKind.Boolean:
                    return left.Boolean == right.Boolean ? null : path + ": expected " + left.Boolean + " but found " + right.Boolean;
                case NodeKind.String:
                    return string.Equals(left.Text, right.Text, StringComparison.Ordinal)
                        ? null
                        : path + ": expected \"" + left.Text + "\" but found \"" + right.Text + "\"";
                case NodeKind.Number:
                    return NumbersEqual(left.Text, right.Text) ? null : path + ": expected " + left.Text + " but found " + right.Text;
                case NodeKind.Array:
                {
                    if (left.Items.Count != right.Items.Count)
                        return path + ": expected " + left.Items.Count + " items but found " + right.Items.Count;
                    for (int i = 0; i < left.Items.Count; i++)
                    {
                        string? difference = Compare(left.Items[i], right.Items[i], path + "[" + i.ToString(CultureInfo.InvariantCulture) + "]");
                        if (difference != null) return difference;
                    }

                    return null;
                }
                default:
                {
                    foreach (KeyValuePair<string, Node> member in left.Members)
                    {
                        if (!right.Members.TryGetValue(member.Key, out Node? other)) return path + "." + member.Key + ": missing in the actual document";
                        string? difference = Compare(member.Value, other, path + "." + member.Key);
                        if (difference != null) return difference;
                    }

                    foreach (string key in right.Members.Keys)
                    {
                        if (!left.Members.ContainsKey(key)) return path + "." + key + ": not present in the expected document";
                    }

                    return null;
                }
            }
        }

        private static bool NumbersEqual(string left, string right)
        {
            if (string.Equals(left, right, StringComparison.Ordinal)) return true;
            const NumberStyles styles = NumberStyles.Float;
            if (decimal.TryParse(left, styles, CultureInfo.InvariantCulture, out decimal a) &&
                decimal.TryParse(right, styles, CultureInfo.InvariantCulture, out decimal b))
                return a == b;
            if (double.TryParse(left, styles, CultureInfo.InvariantCulture, out double c) &&
                double.TryParse(right, styles, CultureInfo.InvariantCulture, out double d))
                return c.Equals(d);
            return false;
        }
    }
}
