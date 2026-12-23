#nullable enable

using System;

namespace Cuvara.Hosting.Json
{
    public sealed class JsonException : Exception
    {
        public JsonException(string message, long bytePosition)
            : base(message)
        {
            BytePosition = bytePosition;
        }

        public long BytePosition { get; }
    }
}
