#if WINDOWS_PROJECTS || MAC_PERSONAL
using System.Collections.Immutable;
using System.Text;
using System.Text.Json;

namespace AIUsageMonitor.Services;

// A completed exchange is indivisible. Never carry arbitrary JSON or tool
// outputs across the boundary between an external and a managed Codex home.
internal readonly record struct CodexExchange(string User, string Assistant)
{
    private static readonly UTF8Encoding Strict = new(false, true);

    internal int Utf8Bytes
    {
        get
        {
            if (string.IsNullOrWhiteSpace(User) || string.IsNullOrWhiteSpace(Assistant))
                throw new InvalidDataException();
            try { return checked(Strict.GetByteCount(User) + Strict.GetByteCount(Assistant)); }
            catch (ArgumentException) { throw new InvalidDataException(); }
            catch (OverflowException) { throw new InvalidDataException(); }
        }
    }

    public override string ToString() => nameof(CodexExchange);
}

internal static class CodexContextLimits
{
    internal const int MaxExchanges = 12;
    internal const int MaxUtf8Bytes = 24 * 1024;
    internal const int MaxPagesPerTurn = 8;
    internal const int MaxItemsPerTurn = 256;
}

// Final guard at the writer, independent of the history selection policy.
internal sealed class CodexContextBatch
{
    private readonly ImmutableArray<CodexExchange> _oldestFirst;
    internal int Count => _oldestFirst.Length;
    internal int Utf8Bytes { get; }

    internal CodexContextBatch(ImmutableArray<CodexExchange> oldestFirst)
    {
        if (oldestFirst.IsDefaultOrEmpty || oldestFirst.Length > CodexContextLimits.MaxExchanges)
            throw new InvalidDataException();
        foreach (var exchange in oldestFirst)
        {
            int length = exchange.Utf8Bytes;
            if (length > CodexContextLimits.MaxUtf8Bytes - Utf8Bytes) throw new InvalidDataException();
            Utf8Bytes += length;
        }
        _oldestFirst = oldestFirst;
    }

    // Write the params object of thread/inject_items to the private RPC writer.
    // No transcript, role names or credentials are supplied on the command line.
    internal void WriteParameters(Utf8JsonWriter writer, Guid destination)
    {
        if (destination == Guid.Empty) throw new InvalidDataException();
        writer.WriteStartObject();
        writer.WriteString("threadId", destination);
        writer.WriteStartArray("items");
        foreach (var exchange in _oldestFirst)
        {
            WriteMessage("user", "input_text", exchange.User);
            WriteMessage("assistant", "output_text", exchange.Assistant);
        }
        writer.WriteEndArray();
        writer.WriteEndObject();

        void WriteMessage(string role, string type, string text)
        {
            writer.WriteStartObject();
            writer.WriteString("type", "message");
            writer.WriteString("role", role);
            writer.WriteStartArray("content");
            writer.WriteStartObject();
            writer.WriteString("type", type);
            writer.WriteString("text", text);
            writer.WriteEndObject();
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
    }
}
#endif
