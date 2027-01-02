#if WINDOWS_PROJECTS || MAC_PERSONAL
using System.Collections.Immutable;

namespace AIUsageMonitor.Services;

internal static class CodexContextWindow
{
    internal static ImmutableArray<CodexExchange> Select(
        IReadOnlyList<CodexExchange> newestFirst, int maxPairs, int maxUtf8Bytes)
    {
        ArgumentNullException.ThrowIfNull(newestFirst);
        if (maxPairs <= 0 || maxUtf8Bytes <= 0 || newestFirst.Count == 0)
        {
            return ImmutableArray<CodexExchange>.Empty;
        }

        int pairLimit = Math.Min(maxPairs, CodexContextLimits.MaxExchanges);
        int byteLimit = Math.Min(maxUtf8Bytes, CodexContextLimits.MaxUtf8Bytes);
        int count = Math.Min(newestFirst.Count, pairLimit);

        var selected = new CodexExchange[count];
        int taken = 0;
        int usedBytes = 0;
        for (int i = 0; i < count; i++)
        {
            var exchange = newestFirst[i];
            int length;
            try
            {
                length = exchange.Utf8Bytes;
            }
            catch (InvalidDataException)
            {
                break;
            }

            if (length > byteLimit - usedBytes)
            {
                break;
            }

            usedBytes += length;
            selected[taken++] = exchange;
            if (usedBytes == byteLimit)
            {
                break;
            }
        }

        if (taken == 0)
        {
            return ImmutableArray<CodexExchange>.Empty;
        }

        var oldestFirst = ImmutableArray.CreateBuilder<CodexExchange>(taken);
        for (int i = taken - 1; i >= 0; i--)
        {
            oldestFirst.Add(selected[i]);
        }

        return oldestFirst.MoveToImmutable();
    }
}
#endif
