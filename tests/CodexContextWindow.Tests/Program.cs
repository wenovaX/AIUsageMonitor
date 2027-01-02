using System.Collections;
using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using AIUsageMonitor.Services;

static void Assert(bool condition, string message)
{
    if (!condition)
    {
        throw new Exception(message);
    }
}

static void AssertEmpty(ImmutableArray<CodexExchange> actual, string message)
{
    Assert(!actual.IsDefault && actual.IsEmpty && actual.Length == 0, message);
}

static void AssertSequence(
    ImmutableArray<CodexExchange> actual,
    ReadOnlySpan<CodexExchange> expected,
    int expectedBytes,
    string message)
{
    Assert(!actual.IsDefault && actual.Length == expected.Length, $"{message}: length mismatch");
    for (int i = 0; i < expected.Length; i++)
    {
        Assert(actual[i] == expected[i], $"{message}: element {i} mismatch");
    }

    if (actual.Length > 0)
    {
        var batch = new CodexContextBatch(actual);
        Assert(batch.Count == actual.Length, $"{message}: batch count mismatch");
        Assert(batch.Utf8Bytes == expectedBytes, $"{message}: batch bytes mismatch ({batch.Utf8Bytes} != {expectedBytes})");
    }
}

static void AssertThrows<T>(Action action, string message) where T : Exception
{
    try
    {
        action();
    }
    catch (T)
    {
        return;
    }

    throw new Exception($"{message}: expected {typeof(T).Name}");
}

static int RawUtf8Bytes(CodexExchange exchange) =>
    Encoding.UTF8.GetByteCount(exchange.User) + Encoding.UTF8.GetByteCount(exchange.Assistant);

// 1. Null input throws ArgumentNullException regardless of budget.
AssertThrows<ArgumentNullException>(() => _ = CodexContextWindow.Select(null!, 3, 100), "null normal");
AssertThrows<ArgumentNullException>(() => _ = CodexContextWindow.Select(null!, 0, 100), "null zero pairs");
AssertThrows<ArgumentNullException>(() => _ = CodexContextWindow.Select(null!, 3, 0), "null zero bytes");
AssertThrows<ArgumentNullException>(() => _ = CodexContextWindow.Select(null!, int.MinValue, int.MinValue), "null min budgets");

// 2. Empty input and non-positive budgets return initialized empty arrays without reading items.
var pairHangulEmoji = new CodexExchange("가", "🙂"); // 3 + 4 = 7 bytes
var pairXY = new CodexExchange("x", "y");             // 1 + 1 = 2 bytes
var pairPQ = new CodexExchange("p", "q");             // 1 + 1 = 2 bytes

AssertEmpty(CodexContextWindow.Select([], 3, 100), "empty list");
foreach (int bad in new[] { 0, -1, int.MinValue })
{
    var zeroReadPairs = new TrackingList([pairXY], maxAllowedIndexExclusive: 0);
    AssertEmpty(CodexContextWindow.Select(zeroReadPairs, bad, 100), $"non-positive maxPairs {bad}");
    Assert(zeroReadPairs.Reads == 0, $"maxPairs {bad} should not read items");

    var zeroReadBytes = new TrackingList([pairXY], maxAllowedIndexExclusive: 0);
    AssertEmpty(CodexContextWindow.Select(zeroReadBytes, 3, bad), $"non-positive maxUtf8Bytes {bad}");
    Assert(zeroReadBytes.Reads == 0, $"maxUtf8Bytes {bad} should not read items");
}

// 3. Specification table cases, exact boundary, and no backfilling.
var specInput1 = new[] { pairHangulEmoji, pairXY, pairPQ };
var specResult1 = CodexContextWindow.Select(specInput1, 3, 9);
AssertSequence(specResult1, [pairXY, pairHangulEmoji], 9, "spec case 1 (exact 9 bytes)");
AssertEmpty(CodexContextWindow.Select(specInput1, 3, 6), "spec case 2 (6 bytes < 7 bytes)");
AssertSequence(CodexContextWindow.Select(specInput1, 3, 8), [pairHangulEmoji], 7, "8 bytes accepts only newest");

var noBackfill = new TrackingList([pairXY, pairHangulEmoji, pairPQ], maxAllowedIndexExclusive: 2);
AssertSequence(CodexContextWindow.Select(noBackfill, 3, 5), [pairXY], 2, "spec case 3 (no backfill)");
Assert(noBackfill.Reads == 2 && noBackfill.LastIndex == 1, "must stop at first item that exceeds budget");

// 4. Raw UTF-8 length excludes JSON syntax and escape expansion; batch writer keeps oldest-first order.
var escaped = new CodexExchange("\"\\\n\t\u0001", "é"); // 5 + 2 = 7 bytes in UTF-8 (far larger as JSON)
var zwj = new CodexExchange("한글", "👨‍👩‍👧");           // 6 + 18 = 24 bytes
int escapedBytes = RawUtf8Bytes(escaped);
int zwjBytes = RawUtf8Bytes(zwj);
Assert(escapedBytes == 7, "escaped UTF-8 byte count");
Assert(zwjBytes == 24, "ZWJ emoji UTF-8 byte count");

var rawBudgetResult = CodexContextWindow.Select([escaped, zwj], 2, escapedBytes + zwjBytes);
AssertSequence(rawBudgetResult, [zwj, escaped], 31, "raw UTF-8 excludes JSON escaping");
AssertSequence(CodexContextWindow.Select([escaped, zwj], 2, escapedBytes + zwjBytes - 1), [escaped], 7, "one byte short excludes second");

var batchCheck = new CodexContextBatch(rawBudgetResult);
using (var stream = new MemoryStream())
{
    using (var writer = new Utf8JsonWriter(stream))
    {
        batchCheck.WriteParameters(writer, Guid.NewGuid());
    }

    using var doc = JsonDocument.Parse(stream.ToArray());
    var items = doc.RootElement.GetProperty("items");
    Assert(items.GetArrayLength() == 4, "batch JSON item count");
    Assert(items[0].GetProperty("content")[0].GetProperty("text").GetString() == zwj.User, "oldest user first");
    Assert(items[1].GetProperty("content")[0].GetProperty("text").GetString() == zwj.Assistant, "oldest assistant second");
    Assert(items[2].GetProperty("content")[0].GetProperty("text").GetString() == escaped.User, "newest user third");
    Assert(items[3].GetProperty("content")[0].GetProperty("text").GetString() == escaped.Assistant, "newest assistant fourth");
}

// 5. Clamping to CodexContextLimits.MaxExchanges and MaxUtf8Bytes, overflow safety, and read limits.
var twentyPairs = Enumerable.Range(0, 20)
    .Select(i => new CodexExchange($"u{i:D2}", $"a{i:D2}"))
    .ToArray();
var trackedMaxPairs = new TrackingList(twentyPairs, maxAllowedIndexExclusive: CodexContextLimits.MaxExchanges);
var maxPairsResult = CodexContextWindow.Select(trackedMaxPairs, int.MaxValue, int.MaxValue);
var expectedTwelve = twentyPairs.Take(CodexContextLimits.MaxExchanges).Reverse().ToArray();
AssertSequence(maxPairsResult, expectedTwelve, expectedTwelve.Sum(RawUtf8Bytes), "clamped to MaxExchanges");
Assert(trackedMaxPairs.Reads == CodexContextLimits.MaxExchanges &&
    trackedMaxPairs.LastIndex == CodexContextLimits.MaxExchanges - 1,
    "must not read beyond MaxExchanges");

var trackedSmallPairs = new TrackingList(twentyPairs, maxAllowedIndexExclusive: 2);
var smallPairsResult = CodexContextWindow.Select(trackedSmallPairs, 2, 1024);
AssertSequence(smallPairsResult, [twentyPairs[1], twentyPairs[0]],
    RawUtf8Bytes(twentyPairs[0]) + RawUtf8Bytes(twentyPairs[1]), "caller maxPairs stops reads");
Assert(trackedSmallPairs.Reads == 2 && trackedSmallPairs.LastIndex == 1, "must not read beyond caller maxPairs");

var trackedExactFull = new TrackingList([pairXY, pairPQ], maxAllowedIndexExclusive: 1);
AssertSequence(CodexContextWindow.Select(trackedExactFull, 2, 2), [pairXY], 2, "exact byte budget stops immediately");
Assert(trackedExactFull.Reads == 1 && trackedExactFull.LastIndex == 0, "must not read past exhausted byte budget");

var exactMaxBytesSingle = new CodexExchange("한", new string('a', CodexContextLimits.MaxUtf8Bytes - 3));
var overMaxBytesSingle = new CodexExchange("한", new string('a', CodexContextLimits.MaxUtf8Bytes - 2));
AssertSequence(CodexContextWindow.Select([exactMaxBytesSingle, pairXY], 5, int.MaxValue),
    [exactMaxBytesSingle], CodexContextLimits.MaxUtf8Bytes, "exact MaxUtf8Bytes single pair included");
AssertEmpty(CodexContextWindow.Select([overMaxBytesSingle, pairXY], 5, int.MaxValue),
    "MaxUtf8Bytes + 1 single pair rejected");
AssertEmpty(CodexContextWindow.Select([overMaxBytesSingle, pairXY], 5, CodexContextLimits.MaxUtf8Bytes),
    "MaxUtf8Bytes + 1 with explicit limit rejected");

int chunkAssistantLength = (CodexContextLimits.MaxUtf8Bytes / CodexContextLimits.MaxExchanges) - 1;
var fullChunk = new CodexExchange("u", new string('b', chunkAssistantLength)); // 2048 bytes
var twelveFull = Enumerable.Repeat(fullChunk, CodexContextLimits.MaxExchanges + 2).ToArray();
var trackedFullChunks = new TrackingList(twelveFull, maxAllowedIndexExclusive: CodexContextLimits.MaxExchanges);
var exactAll = CodexContextWindow.Select(trackedFullChunks, 50, 100_000);
AssertSequence(exactAll, Enumerable.Repeat(fullChunk, CodexContextLimits.MaxExchanges).ToArray(),
    CodexContextLimits.MaxUtf8Bytes, "12 x 2048 exact MaxExchanges and MaxUtf8Bytes");
Assert(trackedFullChunks.Reads == CodexContextLimits.MaxExchanges, "full chunks read only 12");

var elevenPlusOverflow = Enumerable.Repeat(fullChunk, 11)
    .Append(new CodexExchange("u", new string('b', chunkAssistantLength + 1))) // 2049 bytes
    .Append(pairXY)
    .ToArray();
var trackedEleven = new TrackingList(elevenPlusOverflow, maxAllowedIndexExclusive: 12);
AssertSequence(CodexContextWindow.Select(trackedEleven, 20, int.MaxValue),
    Enumerable.Repeat(fullChunk, 11).ToArray(),
    11 * 2048, "stops at 12th chunk overflowing MaxUtf8Bytes");
Assert(trackedEleven.Reads == 12, "stops without reading 13th item");

// 6. Duplicate exchanges are preserved verbatim.
var duplicateResult = CodexContextWindow.Select([pairXY, pairXY, pairXY], 4, 6);
AssertSequence(duplicateResult, [pairXY, pairXY, pairXY], 6, "duplicates preserved");
AssertSequence(CodexContextWindow.Select([pairXY, pairXY, pairXY], 2, 100), [pairXY, pairXY], 4, "duplicates capped by maxPairs");

// 7. Invalid/incomplete exchanges terminate at that index without skipping or failing earlier pairs.
var invalidCases = new CodexExchange[]
{
    default,
    new("", "ok"),
    new("ok", ""),
    new(" \t\r\n", "ok"),
    new("ok", "\u3000"),
    new("\ud800", "ok"),
    new("ok", "\udc00"),
    new("\udc00\ud800", "ok"),
    new("a\ud83d", "b")
};

foreach (var invalid in invalidCases)
{
    var headInvalid = new TrackingList([invalid, pairXY], maxAllowedIndexExclusive: 1);
    AssertEmpty(CodexContextWindow.Select(headInvalid, 5, 500), "invalid at head yields empty");
    Assert(headInvalid.Reads == 1, "must not read past invalid head");

    var midInvalid = new TrackingList([pairHangulEmoji, invalid, pairXY], maxAllowedIndexExclusive: 2);
    AssertSequence(CodexContextWindow.Select(midInvalid, 5, 500), [pairHangulEmoji], 7, "invalid mid preserves earlier");
    Assert(midInvalid.Reads == 2, "must not read past invalid mid");
}

// 8. Input array/list mutation before or after Select causes no aliasing or side effects.
var mutableArray = new[] { pairHangulEmoji, pairXY, pairPQ };
var snapshot = CodexContextWindow.Select(mutableArray, 3, 9);
Assert(mutableArray[0] == pairHangulEmoji && mutableArray[1] == pairXY && mutableArray[2] == pairPQ,
    "Select must not mutate input array");
mutableArray[0] = pairPQ;
mutableArray[1] = default;
AssertSequence(snapshot, [pairXY, pairHangulEmoji], 9, "mutating input array after Select cannot affect result");

var mutableList = new List<CodexExchange> { pairHangulEmoji, pairXY, pairPQ };
var listSnapshot = CodexContextWindow.Select(mutableList, 3, 9);
mutableList.Clear();
mutableList.Add(default);
AssertSequence(listSnapshot, [pairXY, pairHangulEmoji], 9, "mutating input list after Select cannot affect result");

// 9. Recovery and stateless behavior: failures and edge calls never poison subsequent valid calls.
AssertThrows<ArgumentNullException>(() => _ = CodexContextWindow.Select(null!, 3, 9), "recovery prelude null");
AssertEmpty(CodexContextWindow.Select([new("\ud800", "bad")], 3, 100), "recovery prelude lone surrogate");
AssertEmpty(CodexContextWindow.Select([overMaxBytesSingle], 3, int.MaxValue), "recovery prelude oversized");
AssertEmpty(CodexContextWindow.Select([pairXY], -3, 100), "recovery prelude negative pairs");
AssertSequence(CodexContextWindow.Select([pairHangulEmoji, pairXY, pairPQ], 3, 9),
    [pairXY, pairHangulEmoji], 9, "recovery normal call after failures");

var reuseInput = new[] { pairHangulEmoji, pairXY, pairPQ };
AssertSequence(CodexContextWindow.Select(reuseInput, 1, 100), [pairHangulEmoji], 7, "reuse small pairs");
AssertSequence(CodexContextWindow.Select(reuseInput, 3, 11), [pairPQ, pairXY, pairHangulEmoji], 11, "reuse larger budget");
AssertEmpty(CodexContextWindow.Select(reuseInput, 3, 0), "reuse zero bytes");
AssertSequence(CodexContextWindow.Select(reuseInput, 2, 9), [pairXY, pairHangulEmoji], 9, "reuse exact budget");

Console.WriteLine("PASS CodexContextWindow.Tests");

sealed class TrackingList(IReadOnlyList<CodexExchange> items, int maxAllowedIndexExclusive) : IReadOnlyList<CodexExchange>
{
    public int Reads { get; private set; }
    public int LastIndex { get; private set; } = -1;
    public int Count => items.Count;

    public CodexExchange this[int index]
    {
        get
        {
            if (index >= maxAllowedIndexExclusive)
            {
                throw new InvalidOperationException($"Unexpected read at index {index}");
            }

            if (index != Reads)
            {
                throw new InvalidOperationException($"Expected sequential read {Reads}, got {index}");
            }

            Reads++;
            LastIndex = index;
            return items[index];
        }
    }

    public IEnumerator<CodexExchange> GetEnumerator() =>
        throw new InvalidOperationException("Lazy enumeration is forbidden");

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
