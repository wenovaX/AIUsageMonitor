#if WINDOWS_PROJECTS || MAC_PERSONAL
using System.Collections.Immutable;
using System.Text.Json;

namespace AIUsageMonitor.Services;

internal static class CodexTurnPages
{
    internal static async Task<ImmutableArray<JsonElement>> ReadAsync(
        string turnId, Func<string?, CancellationToken, Task<JsonElement>> fetch,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(fetch);
        if (string.IsNullOrWhiteSpace(turnId))
            throw new InvalidDataException();

        var results = ImmutableArray.CreateBuilder<JsonElement>();
        var seenItemIds = new HashSet<string>(StringComparer.Ordinal);
        var seenCursors = new HashSet<string>(StringComparer.Ordinal);
        string? cursor = null;
        int pages = 0;

        while (true)
        {
            token.ThrowIfCancellationRequested();
            Task<JsonElement> pending = fetch(cursor, token) ?? throw new InvalidDataException();
            JsonElement page = await pending.ConfigureAwait(false);
            token.ThrowIfCancellationRequested();

            pages++;
            ParsePage(page, turnId, seenItemIds, seenCursors, results, out int pageItems, out string? nextCursor);

            if (nextCursor is null)
                break;

            if (pageItems == 0 || pages >= CodexContextLimits.MaxPagesPerTurn)
                throw new InvalidDataException();

            cursor = nextCursor;
        }

        token.ThrowIfCancellationRequested();
        return results.Count == 0 ? ImmutableArray<JsonElement>.Empty : results.ToImmutable();
    }

    private static void ParsePage(
        JsonElement page,
        string expectedTurnId,
        HashSet<string> seenItemIds,
        HashSet<string> seenCursors,
        ImmutableArray<JsonElement>.Builder results,
        out int pageItems,
        out string? nextCursor)
    {
        if (page.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException();

        bool hasData = false;
        bool hasNextCursor = false;
        JsonElement data = default;
        nextCursor = null;

        foreach (JsonProperty property in page.EnumerateObject())
        {
            if (property.NameEquals("data"))
            {
                if (hasData || property.Value.ValueKind != JsonValueKind.Array)
                    throw new InvalidDataException();
                hasData = true;
                data = property.Value;
            }
            else if (property.NameEquals("nextCursor"))
            {
                if (hasNextCursor)
                    throw new InvalidDataException();
                hasNextCursor = true;

                if (property.Value.ValueKind == JsonValueKind.Null)
                {
                    nextCursor = null;
                }
                else if (property.Value.ValueKind == JsonValueKind.String)
                {
                    string rawCursor = ReadNonEmptyString(property.Value);
                    if (!seenCursors.Add(rawCursor))
                        throw new InvalidDataException();
                    nextCursor = rawCursor;
                }
                else
                {
                    throw new InvalidDataException();
                }
            }
        }

        if (!hasData)
            throw new InvalidDataException();

        pageItems = 0;
        foreach (JsonElement entry in data.EnumerateArray())
        {
            if (results.Count >= CodexContextLimits.MaxItemsPerTurn)
                throw new InvalidDataException();

            ValidateEntry(entry, expectedTurnId, seenItemIds);
            results.Add(entry.Clone());
            pageItems++;
        }
    }

    private static void ValidateEntry(JsonElement entry, string expectedTurnId, HashSet<string> seenItemIds)
    {
        if (entry.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException();

        bool hasTurnId = false;
        bool hasItem = false;
        JsonElement item = default;

        foreach (JsonProperty property in entry.EnumerateObject())
        {
            if (property.NameEquals("turnId"))
            {
                if (hasTurnId || property.Value.ValueKind != JsonValueKind.String)
                    throw new InvalidDataException();
                hasTurnId = true;
                string actualTurnId = ReadNonEmptyString(property.Value);
                if (!string.Equals(actualTurnId, expectedTurnId, StringComparison.Ordinal))
                    throw new InvalidDataException();
            }
            else if (property.NameEquals("item"))
            {
                if (hasItem || property.Value.ValueKind != JsonValueKind.Object)
                    throw new InvalidDataException();
                hasItem = true;
                item = property.Value;
            }
        }

        if (!hasTurnId || !hasItem)
            throw new InvalidDataException();

        bool hasId = false;
        foreach (JsonProperty property in item.EnumerateObject())
        {
            if (property.NameEquals("id"))
            {
                if (hasId || property.Value.ValueKind != JsonValueKind.String)
                    throw new InvalidDataException();
                hasId = true;
                string itemId = ReadNonEmptyString(property.Value);
                if (!seenItemIds.Add(itemId))
                    throw new InvalidDataException();
            }
        }

        if (!hasId)
            throw new InvalidDataException();
    }

    private static string ReadNonEmptyString(JsonElement element)
    {
        string? value;
        try
        {
            value = element.GetString();
        }
        catch (InvalidOperationException)
        {
            throw new InvalidDataException();
        }

        if (string.IsNullOrWhiteSpace(value))
            throw new InvalidDataException();

        return value;
    }
}
#endif
