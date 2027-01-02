using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using AIUsageMonitor.Services;

static void Check(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException(message);
}

static async Task<TException> ExpectThrowsAsync<TException>(
    Func<Task> action,
    string context,
    params string[] forbiddenSubstrings) where TException : Exception
{
    try
    {
        await action().ConfigureAwait(false);
    }
    catch (TException ex)
    {
        string dump = ex.ToString();
        foreach (string forbidden in forbiddenSubstrings)
        {
            if (!string.IsNullOrEmpty(forbidden) && dump.Contains(forbidden, StringComparison.Ordinal))
                throw new InvalidOperationException($"{context}: exception leaked sensitive token.");
        }
        return ex;
    }
    catch (Exception other)
    {
        throw new InvalidOperationException($"{context}: expected {typeof(TException).Name}, got {other.GetType().Name}.");
    }

    throw new InvalidOperationException($"{context}: expected {typeof(TException).Name}, but call succeeded.");
}

static string BuildPageJson(string turnId, IEnumerable<string> itemIds, string? nextCursorLiteral, string? extraRootProperty = null)
{
    var sb = new StringBuilder();
    sb.Append("{\"data\":[");
    bool first = true;
    foreach (string id in itemIds)
    {
        if (!first) sb.Append(',');
        first = false;
        sb.Append("{\"turnId\":\"").Append(turnId)
          .Append("\",\"item\":{\"id\":\"").Append(id)
          .Append("\",\"type\":\"agentMessage\",\"text\":\"synthetic\"}}");
    }
    sb.Append(']');
    if (nextCursorLiteral is not null)
        sb.Append(",\"nextCursor\":").Append(nextCursorLiteral);
    if (extraRootProperty is not null)
        sb.Append(',').Append(extraRootProperty);
    sb.Append('}');
    return sb.ToString();
}

static string ItemId(JsonElement entry) =>
    entry.GetProperty("item").GetProperty("id").GetString() ?? throw new InvalidOperationException("Missing cloned item.id");

try
{
    // 1. Reference cursor chain (null -> c==), chronological u -> a order, backwardsCursor ignore, and JsonDocument disposal safety.
    {
        string[] pages =
        [
            "{\"data\":[{\"turnId\":\"t\",\"item\":{\"id\":\"u\",\"type\":\"userMessage\",\"content\":[]}}],\"nextCursor\":\"c==\",\"backwardsCursor\":\"ignored-back==\"}",
            "{\"data\":[{\"turnId\":\"t\",\"item\":{\"id\":\"a\",\"type\":\"agentMessage\",\"text\":\"ok\"}}],\"nextCursor\":null,\"backwardsCursor\":\"ignored-back-2==\"}",
        ];

        var seenCursors = new List<string?>();
        JsonDocument? activeDoc = null;
        int inFlight = 0;
        int maxInFlight = 0;

        async Task<JsonElement> FetchDisposingPrevious(string? cursor, CancellationToken ct)
        {
            int now = Interlocked.Increment(ref inFlight);
            if (now > maxInFlight) maxInFlight = now;
            try
            {
                await Task.Yield();
                activeDoc?.Dispose();
                activeDoc = null;

                int index = seenCursors.Count;
                seenCursors.Add(cursor);
                Check(index < pages.Length, "Unexpected extra page fetch");
                activeDoc = JsonDocument.Parse(pages[index]);
                return activeDoc.RootElement;
            }
            finally
            {
                Interlocked.Decrement(ref inFlight);
            }
        }

        ImmutableArray<JsonElement> entries = await CodexTurnPages.ReadAsync("t", FetchDisposingPrevious, CancellationToken.None);
        activeDoc?.Dispose();
        activeDoc = null;

        Check(maxInFlight == 1, $"Expected single in-flight fetch, observed {maxInFlight}");
        Check(seenCursors.Count == 2 && seenCursors[0] is null && seenCursors[1] == "c==",
            "Cursor sequence must be null -> c==");
        Check(!entries.IsDefault && entries.Length == 2, $"Expected 2 entries, got {entries.Length}");
        Check(entries[0].GetProperty("turnId").GetString() == "t" && ItemId(entries[0]) == "u",
            "First entry must survive document disposal as item 'u'");
        Check(entries[1].GetProperty("turnId").GetString() == "t" && ItemId(entries[1]) == "a" &&
              entries[1].GetProperty("item").GetProperty("text").GetString() == "ok",
            "Second entry must survive document disposal as item 'a'");

        // Verbatim cursor preservation (padded cursor not trimmed) and omitted nextCursor termination.
        var verbatimCursors = new List<string?>();
        ImmutableArray<JsonElement> verbatimResult = await CodexTurnPages.ReadAsync("t", (cursor, _) =>
        {
            verbatimCursors.Add(cursor);
            string json = verbatimCursors.Count == 1
                ? "{\"data\":[{\"turnId\":\"t\",\"item\":{\"id\":\"u1\",\"type\":\"tool\"}}],\"nextCursor\":\"  c/2+==  \"}"
                : "{\"data\":[{\"turnId\":\"t\",\"item\":{\"id\":\"a1\",\"type\":\"agentMessage\"}}]}";
            using var doc = JsonDocument.Parse(json);
            return Task.FromResult(doc.RootElement.Clone());
        }, CancellationToken.None);

        Check(verbatimCursors.Count == 2 && verbatimCursors[0] is null && verbatimCursors[1] == "  c/2+==  ",
            "nextCursor must be passed verbatim without trimming");
        Check(verbatimResult.Select(ItemId).SequenceEqual(["u1", "a1"]), "Omitted nextCursor must end pagination");

        Console.WriteLine("PASS cursor chain (null -> c==), chronological u -> a, document disposal clone safety, and backwardsCursor ignore");
    }

    // 2. Empty result, trailing empty page allowed, empty page with nextCursor rejected immediately.
    {
        foreach (string emptyJson in new[] { "{\"data\":[]}", "{\"data\":[],\"nextCursor\":null}" })
        {
            int calls = 0;
            var empty = await CodexTurnPages.ReadAsync("t", (cursor, _) =>
            {
                calls++;
                Check(cursor is null, "First call cursor must be null");
                using var doc = JsonDocument.Parse(emptyJson);
                return Task.FromResult(doc.RootElement.Clone());
            }, CancellationToken.None);
            Check(calls == 1 && !empty.IsDefault && empty.IsEmpty, "Single empty terminal page must return ImmutableArray.Empty");
        }

        // Page 1 has items, Page 2 is empty with nextCursor: null -> allowed.
        {
            int calls = 0;
            var trailingEmpty = await CodexTurnPages.ReadAsync("t", (_, _) =>
            {
                calls++;
                string json = calls == 1
                    ? BuildPageJson("t", ["u", "a"], "\"tail-cursor\"")
                    : "{\"data\":[],\"nextCursor\":null}";
                using var doc = JsonDocument.Parse(json);
                return Task.FromResult(doc.RootElement.Clone());
            }, CancellationToken.None);
            Check(calls == 2 && trailingEmpty.Select(ItemId).SequenceEqual(["u", "a"]),
                "Empty final page after populated page must succeed");
        }

        // Empty page 1 with nextCursor -> rejected immediately without fetching page 2.
        {
            int calls = 0;
            await ExpectThrowsAsync<InvalidDataException>(() => CodexTurnPages.ReadAsync("CANARY_TURN", (_, _) =>
            {
                calls++;
                using var doc = JsonDocument.Parse("{\"data\":[],\"nextCursor\":\"CANARY_NEXT\"}");
                return Task.FromResult(doc.RootElement.Clone());
            }, CancellationToken.None), "Empty first page with cursor", "CANARY_TURN", "CANARY_NEXT");
            Check(calls == 1, $"Empty page with cursor must stop immediately without fetching next page (calls={calls})");
        }

        // Non-empty page 1 followed by empty page 2 that still has nextCursor -> rejected on page 2 without fetching page 3.
        {
            int calls = 0;
            await ExpectThrowsAsync<InvalidDataException>(() => CodexTurnPages.ReadAsync("CANARY_TURN", (_, _) =>
            {
                calls++;
                string json = calls == 1
                    ? BuildPageJson("CANARY_TURN", ["CANARY_ITEM"], "\"c1\"")
                    : "{\"data\":[],\"nextCursor\":\"CANARY_CURSOR_2\"}";
                using var doc = JsonDocument.Parse(json);
                return Task.FromResult(doc.RootElement.Clone());
            }, CancellationToken.None), "Empty middle page with cursor", "CANARY_TURN", "CANARY_ITEM", "CANARY_CURSOR_2");
            Check(calls == 2, $"Empty second page with cursor must stop at call 2 (calls={calls})");
        }

        Console.WriteLine("PASS empty results, trailing empty page allowance, and empty-with-nextCursor rejection");
    }

    // 3. Turn/item/cursor/structure validation & exception message hygiene (no raw JSON, IDs, or cursors leaked).
    {
        foreach (string? badTurn in new string?[] { null, "", "   ", "\t\r\n" })
        {
            int calls = 0;
            await ExpectThrowsAsync<InvalidDataException>(() => CodexTurnPages.ReadAsync(badTurn!, (_, _) =>
            {
                calls++;
                throw new InvalidOperationException("fetch must not be called for invalid turnId");
            }, CancellationToken.None), "Blank turnId");
            Check(calls == 0, "Invalid turnId must fail before fetch");
        }

        await ExpectThrowsAsync<ArgumentNullException>(
            () => CodexTurnPages.ReadAsync("t", null!, CancellationToken.None), "Null fetch");

        const string turnCanary = "TURN_CANARY_ALPHA";
        const string itemCanary = "ITEM_CANARY_BRAVO";
        const string cursorCanary = "CURSOR_CANARY_CHARLIE";
        const string bodyCanary = "BODY_CANARY_DELTA";

        string[] malformedSinglePages =
        [
            "null",
            "[]",
            "\"string-root\"",
            "123",
            "{}",
            "{\"data\":null}",
            "{\"data\":{}}",
            "{\"data\":\"not-array\"}",
            "{\"data\":[],\"data\":[]}",
            "{\"data\":[null]}",
            "{\"data\":[42]}",
            $"{{\"data\":[{{\"item\":{{\"id\":\"{itemCanary}\"}}}}]}}",
            $"{{\"data\":[{{\"turnId\":null,\"item\":{{\"id\":\"{itemCanary}\"}}}}]}}",
            $"{{\"data\":[{{\"turnId\":\"\",\"item\":{{\"id\":\"{itemCanary}\"}}}}]}}",
            $"{{\"data\":[{{\"turnId\":\"   \",\"item\":{{\"id\":\"{itemCanary}\"}}}}]}}",
            $"{{\"data\":[{{\"turnId\":\"turn_canary_alpha\",\"item\":{{\"id\":\"{itemCanary}\"}}}}]}}",
            $"{{\"data\":[{{\"turnId\":\"{turnCanary} \",\"item\":{{\"id\":\"{itemCanary}\"}}}}]}}",
            $"{{\"data\":[{{\"turnId\":\"OTHER_TURN\",\"item\":{{\"id\":\"{itemCanary}\",\"text\":\"{bodyCanary}\"}}}}]}}",
            $"{{\"data\":[{{\"turnId\":\"OTHER\",\"turnId\":\"{turnCanary}\",\"item\":{{\"id\":\"{itemCanary}\"}}}}]}}",
            $"{{\"data\":[{{\"turnId\":\"{turnCanary}\"}}]}}",
            $"{{\"data\":[{{\"turnId\":\"{turnCanary}\",\"item\":null}}]}}",
            $"{{\"data\":[{{\"turnId\":\"{turnCanary}\",\"item\":[]}}]}}",
            $"{{\"data\":[{{\"turnId\":\"{turnCanary}\",\"item\":{{}}}}]}}",
            $"{{\"data\":[{{\"turnId\":\"{turnCanary}\",\"item\":{{\"id\":null}}}}]}}",
            $"{{\"data\":[{{\"turnId\":\"{turnCanary}\",\"item\":{{\"id\":123}}}}]}}",
            $"{{\"data\":[{{\"turnId\":\"{turnCanary}\",\"item\":{{\"id\":\"\"}}}}]}}",
            $"{{\"data\":[{{\"turnId\":\"{turnCanary}\",\"item\":{{\"id\":\"   \"}}}}]}}",
            $"{{\"data\":[{{\"turnId\":\"{turnCanary}\",\"item\":{{\"id\":\"a\",\"id\":\"{itemCanary}\"}}}}]}}",
            $"{{\"data\":[{{\"turnId\":\"{turnCanary}\",\"item\":{{\"id\":\"{itemCanary}\"}}}},{{\"turnId\":\"{turnCanary}\",\"item\":{{\"id\":\"{itemCanary}\"}}}}]}}",
            $"{{\"data\":[{{\"turnId\":\"{turnCanary}\",\"item\":{{\"id\":\"{itemCanary}\"}}}}],\"nextCursor\":\"\"}}",
            $"{{\"data\":[{{\"turnId\":\"{turnCanary}\",\"item\":{{\"id\":\"{itemCanary}\"}}}}],\"nextCursor\":\"   \"}}",
            $"{{\"data\":[{{\"turnId\":\"{turnCanary}\",\"item\":{{\"id\":\"{itemCanary}\"}}}}],\"nextCursor\":123}}",
            $"{{\"data\":[{{\"turnId\":\"{turnCanary}\",\"item\":{{\"id\":\"{itemCanary}\"}}}}],\"nextCursor\":true}}",
            $"{{\"data\":[{{\"turnId\":\"{turnCanary}\",\"item\":{{\"id\":\"{itemCanary}\"}}}}],\"nextCursor\":{{}}}}",
            $"{{\"data\":[{{\"turnId\":\"{turnCanary}\",\"item\":{{\"id\":\"{itemCanary}\"}}}}],\"nextCursor\":\"{cursorCanary}\",\"nextCursor\":null}}",
            $"{{\"data\":[{{\"turnId\":\"{turnCanary}\",\"item\":{{\"id\":\"\\uD800\"}}}}]}}",
        ];

        foreach (string badJson in malformedSinglePages)
        {
            await ExpectThrowsAsync<InvalidDataException>(() => CodexTurnPages.ReadAsync(turnCanary, (_, _) =>
            {
                using var doc = JsonDocument.Parse(badJson);
                return Task.FromResult(doc.RootElement.Clone());
            }, CancellationToken.None), "Malformed single page", turnCanary, itemCanary, cursorCanary, bodyCanary);
        }

        // Cross-page duplicate item.id must fail on page 2 without fetching page 3.
        {
            int calls = 0;
            await ExpectThrowsAsync<InvalidDataException>(() => CodexTurnPages.ReadAsync(turnCanary, (_, _) =>
            {
                calls++;
                string json = calls == 1
                    ? BuildPageJson(turnCanary, [itemCanary], $"\"{cursorCanary}\"")
                    : BuildPageJson(turnCanary, [itemCanary], "\"c2\"");
                using var doc = JsonDocument.Parse(json);
                return Task.FromResult(doc.RootElement.Clone());
            }, CancellationToken.None), "Cross-page duplicate item.id", turnCanary, itemCanary, cursorCanary);
            Check(calls == 2, $"Duplicate item.id on page 2 must stop before page 3 (calls={calls})");
        }

        // Repeated cursor cycle (c1 -> c2 -> c1) must fail on page 3 without fetching page 4.
        {
            int calls = 0;
            await ExpectThrowsAsync<InvalidDataException>(() => CodexTurnPages.ReadAsync(turnCanary, (_, _) =>
            {
                calls++;
                string json = calls switch
                {
                    1 => BuildPageJson(turnCanary, ["i1"], $"\"{cursorCanary}\""),
                    2 => BuildPageJson(turnCanary, ["i2"], "\"c2\""),
                    _ => BuildPageJson(turnCanary, ["i3"], $"\"{cursorCanary}\""),
                };
                using var doc = JsonDocument.Parse(json);
                return Task.FromResult(doc.RootElement.Clone());
            }, CancellationToken.None), "Cursor cycle c1 -> c2 -> c1", turnCanary, cursorCanary);
            Check(calls == 3, $"Cursor cycle on page 3 must stop without fetching page 4 (calls={calls})");
        }

        // Case-distinct item IDs ("u" vs "U") are valid under Ordinal comparison.
        {
            var ordinalItems = await CodexTurnPages.ReadAsync("t", (_, _) =>
            {
                using var doc = JsonDocument.Parse(BuildPageJson("t", ["u", "U"], "null"));
                return Task.FromResult(doc.RootElement.Clone());
            }, CancellationToken.None);
            Check(ordinalItems.Select(ItemId).SequenceEqual(["u", "U"]), "Case-distinct item IDs must be accepted");
        }

        Console.WriteLine("PASS boundary/structure/cursor counterexamples and zero-leak exception hygiene");
    }

    // 4. MaxPagesPerTurn (7, 8, 8+cursor) and MaxItemsPerTurn (255, 256, 256+trailing empty, 257).
    {
        int maxPages = CodexContextLimits.MaxPagesPerTurn;
        int maxItems = CodexContextLimits.MaxItemsPerTurn;

        foreach (int pageTotal in new[] { maxPages - 1, maxPages })
        {
            int calls = 0;
            var entries = await CodexTurnPages.ReadAsync("t", (cursor, _) =>
            {
                calls++;
                Check(calls == 1 ? cursor is null : cursor == $"p{calls}", "Unexpected cursor in page-limit test");
                string next = calls < pageTotal ? $"\"p{calls + 1}\"" : "null";
                using var doc = JsonDocument.Parse(BuildPageJson("t", [$"item-{calls}"], next));
                return Task.FromResult(doc.RootElement.Clone());
            }, CancellationToken.None);
            Check(calls == pageTotal && entries.Length == pageTotal &&
                  ItemId(entries[0]) == "item-1" && ItemId(entries[^1]) == $"item-{pageTotal}",
                $"Expected {pageTotal} pages to succeed in order");
        }

        // MaxPagesPerTurn with non-null nextCursor on final allowed page -> rejected immediately without page 9 fetch!
        {
            int calls = 0;
            await ExpectThrowsAsync<InvalidDataException>(() => CodexTurnPages.ReadAsync("t", (_, _) =>
            {
                calls++;
                string next = $"\"CUR_OVER_{calls + 1}\"";
                using var doc = JsonDocument.Parse(BuildPageJson("t", [$"item-{calls}"], next));
                return Task.FromResult(doc.RootElement.Clone());
            }, CancellationToken.None), "MaxPagesPerTurn overflow", "CUR_OVER_9");
            Check(calls == maxPages, $"Must not fetch beyond MaxPagesPerTurn ({maxPages}), actual calls={calls}");
        }

        // MaxItemsPerTurn - 1 (255) and MaxItemsPerTurn (256), including 256 followed by empty terminal page 2.
        foreach (var (itemTotal, trailingEmptyPage) in new[] { (maxItems - 1, false), (maxItems, false), (maxItems, true) })
        {
            int calls = 0;
            var entries = await CodexTurnPages.ReadAsync("t", (_, _) =>
            {
                calls++;
                string json;
                if (calls == 1)
                {
                    var ids = Enumerable.Range(0, itemTotal).Select(i => $"id-{i:D3}");
                    json = BuildPageJson("t", ids, trailingEmptyPage ? "\"after-max\"" : "null");
                }
                else
                {
                    json = "{\"data\":[],\"nextCursor\":null}";
                }
                using var doc = JsonDocument.Parse(json);
                return Task.FromResult(doc.RootElement.Clone());
            }, CancellationToken.None);
            Check(entries.Length == itemTotal && ItemId(entries[0]) == "id-000" &&
                  ItemId(entries[^1]) == $"id-{itemTotal - 1:D3}",
                $"Expected {itemTotal} items (trailingEmpty={trailingEmptyPage}) to succeed");
        }

        // MaxItemsPerTurn + 1 (257 items across 2 pages, where page 2 also advertises page 3) -> fails on page 2 without fetching page 3.
        {
            int calls = 0;
            await ExpectThrowsAsync<InvalidDataException>(() => CodexTurnPages.ReadAsync("t", (_, _) =>
            {
                calls++;
                string json = calls == 1
                    ? BuildPageJson("t", Enumerable.Range(0, maxItems).Select(i => $"id-{i:D3}"), "\"to-p2\"")
                    : BuildPageJson("t", ["OVERFLOW_ITEM_257"], "\"to-p3\"");
                using var doc = JsonDocument.Parse(json);
                return Task.FromResult(doc.RootElement.Clone());
            }, CancellationToken.None), "MaxItemsPerTurn overflow", "OVERFLOW_ITEM_257", "to-p3");
            Check(calls == 2, $"Must reject on page 2 without fetching page 3 (calls={calls})");
        }

        Console.WriteLine("PASS MaxPagesPerTurn and MaxItemsPerTurn exact boundaries and immediate overflow rejection");
    }

    // 5. Two concurrent ReadAsync calls (interleaved, zero shared state, including one failing while sibling succeeds).
    {
        var p1EnteredA = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var p1EnteredB = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirstWave = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        async Task<ImmutableArray<JsonElement>> RunConcurrentLeg(string marker, TaskCompletionSource entered)
        {
            int legInFlight = 0;
            var res = await CodexTurnPages.ReadAsync("shared-turn", async (cursor, _) =>
            {
                Check(Interlocked.Increment(ref legInFlight) == 1, "Single ReadAsync must not overlap its own fetch calls");
                try
                {
                    if (cursor is null)
                    {
                        entered.TrySetResult();
                        await releaseFirstWave.Task.ConfigureAwait(false);
                        using var doc1 = JsonDocument.Parse(BuildPageJson("shared-turn", ["u", $"mid-{marker}"], "\"shared-cursor\""));
                        return doc1.RootElement.Clone();
                    }
                    await Task.Yield();
                    using var doc2 = JsonDocument.Parse(BuildPageJson("shared-turn", ["a"], "null"));
                    return doc2.RootElement.Clone();
                }
                finally
                {
                    Interlocked.Decrement(ref legInFlight);
                }
            }, CancellationToken.None).ConfigureAwait(false);
            return res;
        }

        Task<ImmutableArray<JsonElement>> callA = RunConcurrentLeg("A", p1EnteredA);
        Task<ImmutableArray<JsonElement>> callB = RunConcurrentLeg("B", p1EnteredB);
        await Task.WhenAll(p1EnteredA.Task, p1EnteredB.Task);
        releaseFirstWave.SetResult();

        ImmutableArray<JsonElement>[] both = await Task.WhenAll(callA, callB);
        Check(both[0].Select(ItemId).SequenceEqual(["u", "mid-A", "a"]), "Concurrent leg A corrupted");
        Check(both[1].Select(ItemId).SequenceEqual(["u", "mid-B", "a"]), "Concurrent leg B corrupted");

        // Concurrent sibling failure does not affect healthy call.
        var failEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var okGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        Task failingSibling = ExpectThrowsAsync<InvalidDataException>(() => CodexTurnPages.ReadAsync("shared-turn", async (_, _) =>
        {
            failEntered.TrySetResult();
            await Task.Yield();
            using var bad = JsonDocument.Parse("{\"data\":[],\"nextCursor\":\"bad\"}");
            return bad.RootElement.Clone();
        }, CancellationToken.None), "Concurrent failing sibling");

        Task<ImmutableArray<JsonElement>> healthySibling = CodexTurnPages.ReadAsync("shared-turn", async (cursor, _) =>
        {
            if (cursor is null)
            {
                await failEntered.Task.ConfigureAwait(false);
                await failingSibling.ConfigureAwait(false);
                okGate.TrySetResult();
                using var d1 = JsonDocument.Parse(BuildPageJson("shared-turn", ["u"], "\"c1\""));
                return d1.RootElement.Clone();
            }
            await okGate.Task.ConfigureAwait(false);
            using var d2 = JsonDocument.Parse(BuildPageJson("shared-turn", ["a"], "null"));
            return d2.RootElement.Clone();
        }, CancellationToken.None);

        await Task.WhenAll(failingSibling, healthySibling);
        Check((await healthySibling).Select(ItemId).SequenceEqual(["u", "a"]), "Healthy sibling affected by failing call");

        Console.WriteLine("PASS two concurrent ReadAsync calls with shared IDs/cursors and sibling failure isolation");
    }

    // 6. Cancellation (pre-entry, mid-await, late success after cancel on intermediate & final page), fetch exception passthrough, and clean recovery.
    {
        // Pre-cancelled token never calls fetch.
        using (var preCancelled = new CancellationTokenSource())
        {
            preCancelled.Cancel();
            int calls = 0;
            await ExpectThrowsAsync<OperationCanceledException>(() => CodexTurnPages.ReadAsync("t", (_, _) =>
            {
                calls++;
                throw new InvalidOperationException("fetch must not run when pre-cancelled");
            }, preCancelled.Token), "Pre-cancelled token");
            Check(calls == 0, "Pre-cancelled ReadAsync must make 0 fetch calls");
        }

        // Exact token forwarded & fetch's own custom exception preserved unwrapped.
        using (var cts = new CancellationTokenSource())
        {
            var customFailure = new IOException("synthetic transport failure");
            IOException caught = await ExpectThrowsAsync<IOException>(() => CodexTurnPages.ReadAsync("t", (_, receivedToken) =>
            {
                Check(receivedToken == cts.Token, "ReadAsync must forward exact CancellationToken to fetch");
                throw customFailure;
            }, cts.Token), "Custom fetch exception passthrough");
            Check(ReferenceEquals(caught, customFailure), "Fetch exception instance must propagate unwrapped");
        }

        // Late success after cancellation on page 1 (with nextCursor) -> throws OperationCanceledException immediately without fetching page 2.
        using (var lateMid = new CancellationTokenSource())
        {
            int calls = 0;
            await ExpectThrowsAsync<OperationCanceledException>(() => CodexTurnPages.ReadAsync("t", (_, _) =>
            {
                calls++;
                lateMid.Cancel();
                using var doc = JsonDocument.Parse(BuildPageJson("t", ["u"], "\"c2\""));
                return Task.FromResult(doc.RootElement.Clone());
            }, lateMid.Token), "Late success on intermediate page");
            Check(calls == 1, $"Late cancel on page 1 must prevent page 2 fetch (calls={calls})");
        }

        // Late success after cancellation on final page (nextCursor: null) -> throws OperationCanceledException before returning.
        using (var lateFinal = new CancellationTokenSource())
        {
            int calls = 0;
            await ExpectThrowsAsync<OperationCanceledException>(() => CodexTurnPages.ReadAsync("t", (_, _) =>
            {
                calls++;
                if (calls == 2) lateFinal.Cancel();
                string json = calls == 1
                    ? BuildPageJson("t", ["u"], "\"c2\"")
                    : BuildPageJson("t", ["a"], "null");
                using var doc = JsonDocument.Parse(json);
                return Task.FromResult(doc.RootElement.Clone());
            }, lateFinal.Token), "Late success on final page");
            Check(calls == 2, "Late cancel on final page must reject before returning");
        }

        // Recovery: independent re-call with identical turnId, cursor, and item IDs succeeds cleanly.
        ImmutableArray<JsonElement> recovered = await CodexTurnPages.ReadAsync("t", (cursor, _) =>
        {
            string json = cursor is null
                ? BuildPageJson("t", ["u"], "\"c2\"")
                : BuildPageJson("t", ["a"], "null");
            using var doc = JsonDocument.Parse(json);
            return Task.FromResult(doc.RootElement.Clone());
        }, CancellationToken.None);
        Check(recovered.Select(ItemId).SequenceEqual(["u", "a"]), "Independent recovery re-call failed");

        Console.WriteLine("PASS cancellation checkpoints, late-success cancellation, exception passthrough, and clean recovery");
    }

    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"FAIL: {ex.Message}");
    return 1;
}
