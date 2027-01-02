#if WINDOWS_PROJECTS || MAC_PERSONAL
using System.Collections.Immutable;
using System.Text;
using System.Text.Json;

namespace AIUsageMonitor.Services;

internal static class CodexTurnReader
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    internal static CodexExchange? Read(string turnId, ImmutableArray<JsonElement> entries)
    {
        if (string.IsNullOrWhiteSpace(turnId) || entries.IsDefaultOrEmpty)
            return null;

        try
        {
            var seenIds = new HashSet<string>(entries.Length, StringComparer.Ordinal);
            bool seenUser = false;
            string? userText = null;
            string? fallbackAnswer = null;
            int explicitFinalCount = 0;
            string? explicitFinalText = null;

            foreach (var entry in entries)
            {
                if (entry.ValueKind != JsonValueKind.Object)
                    return null;

                bool hasTurnId = false;
                bool hasItem = false;
                bool hasEntryDeferred = false;
                string? entryTurnId = null;
                JsonElement item = default;

                foreach (var property in entry.EnumerateObject())
                {
                    if (property.NameEquals("turnId"))
                    {
                        if (hasTurnId || property.Value.ValueKind != JsonValueKind.String)
                            return null;
                        hasTurnId = true;
                        entryTurnId = property.Value.GetString();
                    }
                    else if (property.NameEquals("item"))
                    {
                        if (hasItem || property.Value.ValueKind != JsonValueKind.Object)
                            return null;
                        hasItem = true;
                        item = property.Value;
                    }
                    else if (property.NameEquals("outputDeferred"))
                    {
                        if (hasEntryDeferred || IsDeferredOrInvalid(property.Value))
                            return null;
                        hasEntryDeferred = true;
                    }
                }

                if (!hasTurnId || !hasItem || !string.Equals(entryTurnId, turnId, StringComparison.Ordinal))
                    return null;

                bool hasId = false;
                bool hasType = false;
                bool hasContent = false;
                bool hasText = false;
                bool hasPhase = false;
                bool hasItemDeferred = false;
                bool duplicateContent = false;
                bool duplicateText = false;
                bool duplicatePhase = false;
                bool duplicateItemDeferred = false;
                string? itemId = null;
                string? itemType = null;
                JsonElement content = default;
                JsonElement textElement = default;
                JsonElement phaseElement = default;
                JsonElement itemDeferred = default;

                foreach (var property in item.EnumerateObject())
                {
                    if (property.NameEquals("id"))
                    {
                        if (hasId || property.Value.ValueKind != JsonValueKind.String)
                            return null;
                        hasId = true;
                        itemId = property.Value.GetString();
                    }
                    else if (property.NameEquals("type"))
                    {
                        if (hasType || property.Value.ValueKind != JsonValueKind.String)
                            return null;
                        hasType = true;
                        itemType = property.Value.GetString();
                    }
                    else if (property.NameEquals("content"))
                    {
                        if (hasContent)
                            duplicateContent = true;
                        else
                        {
                            hasContent = true;
                            content = property.Value;
                        }
                    }
                    else if (property.NameEquals("text"))
                    {
                        if (hasText)
                            duplicateText = true;
                        else
                        {
                            hasText = true;
                            textElement = property.Value;
                        }
                    }
                    else if (property.NameEquals("phase"))
                    {
                        if (hasPhase)
                            duplicatePhase = true;
                        else
                        {
                            hasPhase = true;
                            phaseElement = property.Value;
                        }
                    }
                    else if (property.NameEquals("outputDeferred"))
                    {
                        if (hasItemDeferred)
                            duplicateItemDeferred = true;
                        else
                        {
                            hasItemDeferred = true;
                            itemDeferred = property.Value;
                        }
                    }
                }

                if (!hasId || !hasType || string.IsNullOrWhiteSpace(itemId) || string.IsNullOrWhiteSpace(itemType))
                    return null;
                if (!seenIds.Add(itemId))
                    return null;

                if (string.Equals(itemType, "userMessage", StringComparison.Ordinal))
                {
                    if (seenUser || duplicateContent || duplicateItemDeferred || !hasContent || content.ValueKind != JsonValueKind.Array)
                        return null;
                    if (hasItemDeferred && IsDeferredOrInvalid(itemDeferred))
                        return null;

                    userText = ReadUserText(content);
                    if (userText is null)
                        return null;
                    seenUser = true;
                }
                else if (string.Equals(itemType, "agentMessage", StringComparison.Ordinal))
                {
                    if (!seenUser || duplicatePhase || duplicateText || duplicateItemDeferred)
                        return null;
                    if (hasItemDeferred && IsDeferredOrInvalid(itemDeferred))
                        return null;

                    bool isExplicitFinal = false;
                    if (hasPhase && phaseElement.ValueKind != JsonValueKind.Null)
                    {
                        if (phaseElement.ValueKind != JsonValueKind.String)
                            return null;

                        if (string.Equals(phaseElement.GetString(), "final_answer", StringComparison.Ordinal))
                        {
                            isExplicitFinal = true;
                        }
                        else
                        {
                            if (hasText && textElement.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
                                return null;
                            continue;
                        }
                    }

                    if (!hasText || textElement.ValueKind != JsonValueKind.String)
                        return null;

                    string? candidate = textElement.GetString();
                    if (isExplicitFinal)
                    {
                        if (++explicitFinalCount > 1 || string.IsNullOrWhiteSpace(candidate))
                            return null;
                        explicitFinalText = candidate;
                    }
                    else if (!string.IsNullOrWhiteSpace(candidate))
                    {
                        fallbackAnswer = candidate;
                    }
                }
            }

            if (!seenUser || userText is null)
                return null;

            string? assistantText = explicitFinalCount == 1 ? explicitFinalText : fallbackAnswer;
            if (assistantText is null || !IsValidUtf16(userText) || !IsValidUtf16(assistantText))
                return null;

            return new CodexExchange(userText, assistantText);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ObjectDisposedException)
        {
            return null;
        }
    }

    private static string? ReadUserText(JsonElement content)
    {
        string? first = null;
        StringBuilder? builder = null;

        foreach (var part in content.EnumerateArray())
        {
            if (part.ValueKind != JsonValueKind.Object)
                return null;

            bool hasType = false;
            bool hasText = false;
            bool hasDeferred = false;
            bool duplicateText = false;
            bool duplicateDeferred = false;
            string? partType = null;
            JsonElement textElement = default;
            JsonElement deferredElement = default;

            foreach (var property in part.EnumerateObject())
            {
                if (property.NameEquals("type"))
                {
                    if (hasType || property.Value.ValueKind != JsonValueKind.String)
                        return null;
                    hasType = true;
                    partType = property.Value.GetString();
                }
                else if (property.NameEquals("text"))
                {
                    if (hasText)
                        duplicateText = true;
                    else
                    {
                        hasText = true;
                        textElement = property.Value;
                    }
                }
                else if (property.NameEquals("outputDeferred"))
                {
                    if (hasDeferred)
                        duplicateDeferred = true;
                    else
                    {
                        hasDeferred = true;
                        deferredElement = property.Value;
                    }
                }
            }

            if (!hasType || string.IsNullOrWhiteSpace(partType))
                return null;
            if (!string.Equals(partType, "text", StringComparison.Ordinal))
                continue;

            if (duplicateText || duplicateDeferred || !hasText || textElement.ValueKind != JsonValueKind.String)
                return null;
            if (hasDeferred && IsDeferredOrInvalid(deferredElement))
                return null;

            string? value = textElement.GetString();
            if (string.IsNullOrWhiteSpace(value))
                continue;

            if (first is null)
                first = value;
            else
                (builder ??= new StringBuilder(first)).Append('\n').Append(value);
        }

        return builder?.ToString() ?? first;
    }

    private static bool IsDeferredOrInvalid(JsonElement value) =>
        value.ValueKind is not (JsonValueKind.False or JsonValueKind.Null);

    private static bool IsValidUtf16(string text)
    {
        try
        {
            _ = StrictUtf8.GetByteCount(text);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or OverflowException)
        {
            return false;
        }
    }
}
#endif
