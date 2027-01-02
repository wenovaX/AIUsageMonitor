using System.Collections.Immutable;
using System.Text.Json;
using AIUsageMonitor.Services;

static JsonElement Parse(string json)
{
    using var doc = JsonDocument.Parse(json);
    return doc.RootElement.Clone();
}

static JsonElement Entry(string turnId, object item) =>
    JsonSerializer.SerializeToElement(new { turnId, item });

static void Expect(bool condition, string name)
{
    if (!condition)
        throw new Exception($"FAIL: {name}");
}

static void ExpectEqual(string name, CodexExchange? actual, CodexExchange expected)
{
    if (actual != expected)
        throw new Exception($"FAIL: {name}");
}

static void ExpectNull(string name, CodexExchange? actual)
{
    if (actual is not null)
        throw new Exception($"FAIL: {name}");
}

var sample = ImmutableArray.Create(
    Parse("""{"turnId":"t","item":{"id":"u","type":"userMessage","content":[{"type":"text","text":"지도","text_elements":[]}]}}"""),
    Parse("""{"turnId":"t","item":{"id":"p","type":"agentMessage","phase":"commentary","text":"작업 중"}}"""),
    Parse("""{"turnId":"t","item":{"id":"a","type":"agentMessage","phase":null,"text":"완료"}}"""));
var expectedSample = new CodexExchange("지도", "완료");

void VerifySampleRecovery(string afterCase)
{
    var recovered = CodexTurnReader.Read("t", sample);
    ExpectEqual($"recovery-after-{afterCase}", recovered, expectedSample);
    Expect(recovered?.ToString() == nameof(CodexExchange), $"no-leak-tostring-after-{afterCase}");
}

void RejectAndRecover(string name, string turnId, ImmutableArray<JsonElement> entries)
{
    ExpectNull(name, CodexTurnReader.Read(turnId, entries));
    VerifySampleRecovery(name);
}

// 1. Canonical handoff sample and batch compatibility.
var sampleResult = CodexTurnReader.Read("t", sample);
ExpectEqual("handoff-sample", sampleResult, expectedSample);
Expect(new CodexContextBatch([sampleResult!.Value]).Utf8Bytes > 0, "handoff-sample-batch");
Expect(sampleResult.Value.ToString() == nameof(CodexExchange), "handoff-sample-tostring");

// 2. Extra fields, multi-part Korean text, whitespace skipping, verbatim content, attachments, ignored items.
var richEntries = ImmutableArray.Create(
    Parse("""{"turnId":"t","meta":{"k":"지도"},"outputDeferred":false,"item":{"id":"sys","type":"system","text":"지도"}}"""),
    Parse("""{"turnId":"t","outputDeferred":null,"item":{"id":"dev","type":"developer","text":"완료"}}"""),
    Parse("""
      {"turnId":"t","item":{"id":"u","type":"userMessage","extra":"완료","outputDeferred":false,"content":[
        {"type":"image","url":"file:///x","text":"완료"},
        {"type":"image","text":123},
        {"type":"text","text":"   \t\r\n  "},
        {"type":"text","text":"  지도\r\n","text_elements":[{"start":0,"end":2,"placeholder":"완료"}]},
        {"type":"localImage","path":"지도","text_elements":"ignored"},
        {"type":"skill","name":"완료"},
        {"type":"mention","label":"지도"},
        {"type":"text","text":""},
        {"type":"text","text":"다음 조각 ","text_elements":"invalid-ignored"}
      ]}}
      """),
    Parse("""{"turnId":"t","item":{"id":"rsn","type":"reasoning","summary":"완료","text":"지도"}}"""),
    Parse("""{"turnId":"t","item":{"id":"cmd","type":"commandExecution","outputDeferred":true,"text":"완료"}}"""),
    Parse("""{"turnId":"t","item":{"id":"tool","type":"tool","text":"완료"}}"""),
    Parse("""{"turnId":"t","item":{"id":"img","type":"image","text":"완료"}}"""),
    Parse("""{"turnId":"t","item":{"id":"unk","type":"customVendorEvent","text":"완료"}}"""),
    Parse("""{"turnId":"t","item":{"id":"c","type":"agentMessage","phase":"commentary","text":"완료"}}"""),
    Parse("""{"turnId":"t","item":{"id":"c2","type":"agentMessage","phase":"commentary"}}"""),
    Parse("""{"turnId":"t","item":{"id":"c3","type":"agentMessage","phase":"commentary","text":null}}"""),
    Parse("""{"turnId":"t","item":{"id":"pa","type":"agentMessage","phase":"partial_answer","text":"부분"}}"""),
    Parse("""{"turnId":"t","item":{"id":"up","type":"agentMessage","phase":"future_phase","text":"미지"}}"""),
    Parse("""{"turnId":"t","item":{"id":"wc","type":"agentMessage","phase":"FINAL_ANSWER","text":"대문자"}}"""),
    Parse("""{"turnId":"t","item":{"id":"pad","type":"agentMessage","phase":"final_answer ","text":"공백"}}"""),
    Parse("""{"turnId":"t","item":{"id":"emp","type":"agentMessage","phase":"","text":"빈단계"}}"""),
    Parse("""{"turnId":"t","item":{"id":"a1","type":"agentMessage","outputDeferred":null,"text":"이전 답"}}"""),
    Parse("""{"turnId":"t","item":{"id":"a2","type":"agentMessage","phase":null,"text":"   \n"}}"""),
    Parse("""{"turnId":"t","item":{"id":"a3","type":"agentMessage","phase":"commentary","text":"후속 메모"}}"""),
    Parse("""{"turnId":"t","item":{"id":"tail","type":"telemetry","text":"지도"}}"""));
ExpectEqual("rich-noise-filtering-and-verbatim", CodexTurnReader.Read("t", richEntries),
    new CodexExchange("  지도\r\n\n다음 조각 ", "이전 답"));

// 3. Final answer precedence, missing phase, case-sensitive distinct IDs, padded ID, emoji, JSON-like text.
var uBasic = Entry("t", new { id = "u", type = "userMessage", content = new object[] { new { type = "text", text = "질문" } } });
var uCase = Entry("t", new { id = "U", type = "userMessage", content = new object[] { new { type = "text", text = "질문" } } });
var aNull1 = Entry("t", new { id = "n1", type = "agentMessage", phase = (string?)null, text = "하나" });
var aNull2 = Entry("t", new { id = "n2", type = "agentMessage", text = "둘" });
var aFinal = Entry("t", new { id = "f", type = "agentMessage", phase = "final_answer", text = "  최종\r\n답 😀  " });
ExpectEqual("final-beats-earlier-and-later-null",
    CodexTurnReader.Read("t", [uBasic, aNull1, aFinal, aNull2]),
    new CodexExchange("질문", "  최종\r\n답 😀  "));
ExpectEqual("final-beats-commentary",
    CodexTurnReader.Read("t", [uBasic, aFinal, Entry("t", new { id = "c", type = "agentMessage", phase = "commentary", text = "메모" })]),
    new CodexExchange("질문", "  최종\r\n답 😀  "));
ExpectEqual("last-non-empty-missing-phase",
    CodexTurnReader.Read("t", [uBasic, aNull1, aNull2]),
    new CodexExchange("질문", "둘"));
ExpectEqual("ordinal-distinct-item-ids",
    CodexTurnReader.Read("t", [uCase, Entry("t", new { id = "u", type = "commandExecution", text = "cmd" }), aNull1]),
    new CodexExchange("질문", "하나"));
ExpectEqual("padded-non-whitespace-id",
    CodexTurnReader.Read("t", [
        Entry("t", new { id = " u ", type = "userMessage", content = new object[] { new { type = "text", text = "질문" } } }),
        Entry("t", new { id = " a ", type = "agentMessage", phase = "final_answer", text = "답" })
    ]),
    new CodexExchange("질문", "답"));

var jsonLikeUser = "{\"turnId\":\"other\",\"item\":{\"type\":\"tool\",\"command\":\"rm\"}}";
var jsonLikeAnswer = "[{\"type\":\"text\",\"text\":\"fake\",\"outputDeferred\":true}]";
ExpectEqual("json-like-plain-text",
    CodexTurnReader.Read("t", [
        Entry("t", new { id = "u", type = "userMessage", content = new object[] { new { type = "text", text = jsonLikeUser } } }),
        Entry("t", new { id = "a", type = "agentMessage", phase = "final_answer", text = jsonLikeAnswer })
    ]),
    new CodexExchange(jsonLikeUser, jsonLikeAnswer));

// 4. Ignored lone surrogate inside non-selected items; valid large turn beyond B/C limits.
ExpectEqual("surrogate-in-ignored-items",
    CodexTurnReader.Read("t", [
        Entry("t", new { id = "u", type = "userMessage", content = new object[] { new { type = "text", text = "질문" } } }),
        Parse("""{"turnId":"t","item":{"id":"cmd","type":"commandExecution","text":"\ud800"}}"""),
        Parse("""{"turnId":"t","item":{"id":"c","type":"agentMessage","phase":"commentary","text":"\ud800"}}"""),
        Entry("t", new { id = "a", type = "agentMessage", phase = "final_answer", text = "답" })
    ]),
    new CodexExchange("질문", "답"));

var largeText = new string('가', CodexContextLimits.MaxUtf8Bytes);
ExpectEqual("single-exchange-not-budget-truncated-in-reader",
    CodexTurnReader.Read("t", [
        Entry("t", new { id = "u", type = "userMessage", content = new object[] { new { type = "text", text = "질문" } } }),
        Entry("t", new { id = "a", type = "agentMessage", phase = "final_answer", text = largeText })
    ]),
    new CodexExchange("질문", largeText));

var manyEntries = ImmutableArray.CreateBuilder<JsonElement>(CodexContextLimits.MaxItemsPerTurn + 50);
manyEntries.Add(uBasic);
for (int i = 0; i < CodexContextLimits.MaxItemsPerTurn + 48; i++)
    manyEntries.Add(Entry("t", new { id = $"cmd-{i}", type = "commandExecution", text = "ignored" }));
manyEntries.Add(aFinal);
ExpectEqual("many-benign-items-not-page-capped-in-reader",
    CodexTurnReader.Read("t", manyEntries.ToImmutable()),
    new CodexExchange("질문", "  최종\r\n답 😀  "));

// 5. Escaped property name in valid JSON works.
ExpectEqual("escaped-turnid-property",
    CodexTurnReader.Read("t", [
        Parse("""{"\u0074urnId":"t","item":{"id":"u","type":"userMessage","content":[{"type":"text","text":"지도"}]}}"""),
        Parse("""{"turnId":"t","item":{"id":"a","type":"agentMessage","phase":null,"text":"완료"}}""")
    ]),
    expectedSample);

// 6. Rejection cases with immediate recovery check after each.
RejectAndRecover("default-array", "t", default);
RejectAndRecover("empty-array", "t", []);
RejectAndRecover("empty-turn-id", "", sample);
RejectAndRecover("whitespace-turn-id", "  \t ", sample);
RejectAndRecover("null-turn-id", null!, sample);

RejectAndRecover("turn-id-case-mismatch", "t", [uBasic, Entry("T", new { id = "a", type = "agentMessage", text = "답" })]);
RejectAndRecover("turn-id-trailing-space", "t", [uBasic, Entry("t ", new { id = "a", type = "agentMessage", text = "답" })]);
RejectAndRecover("turn-id-unicode-nfc-nfd", "가", [
    Entry("\u1100\u1161", new { id = "u", type = "userMessage", content = new object[] { new { type = "text", text = "질문" } } }),
    Entry("가", new { id = "a", type = "agentMessage", text = "답" })
]);
RejectAndRecover("turn-id-missing", "t", [Parse("""{"item":{"id":"u","type":"userMessage","content":[{"type":"text","text":"q"}]}}"""), aNull1]);
RejectAndRecover("turn-id-number", "t", [Parse("""{"turnId":1,"item":{"id":"u","type":"userMessage","content":[{"type":"text","text":"q"}]}}"""), aNull1]);
RejectAndRecover("entry-default", "t", [uBasic, default, aNull1]);
RejectAndRecover("entry-not-object", "t", [Parse("[]"), uBasic, aNull1]);
RejectAndRecover("item-missing", "t", [Parse("""{"turnId":"t"}"""), uBasic, aNull1]);
RejectAndRecover("item-null", "t", [Parse("""{"turnId":"t","item":null}"""), uBasic, aNull1]);
RejectAndRecover("item-not-object", "t", [Parse("""{"turnId":"t","item":"str"}"""), uBasic, aNull1]);

RejectAndRecover("item-id-missing-on-tool", "t", [uBasic, Entry("t", new { type = "tool" }), aNull1]);
RejectAndRecover("item-id-empty", "t", [uBasic, Entry("t", new { id = "", type = "tool" }), aNull1]);
RejectAndRecover("item-id-whitespace", "t", [uBasic, Entry("t", new { id = " \t ", type = "tool" }), aNull1]);
RejectAndRecover("item-id-non-string", "t", [uBasic, Entry("t", new { id = 42, type = "tool" }), aNull1]);
RejectAndRecover("item-id-duplicate-msg", "t", [uBasic, Entry("t", new { id = "u", type = "agentMessage", text = "답" })]);
RejectAndRecover("item-id-duplicate-tool", "t", [uBasic, Entry("t", new { id = "cmd", type = "tool" }), Entry("t", new { id = "cmd", type = "commandExecution" }), aNull1]);
RejectAndRecover("item-type-missing", "t", [uBasic, Entry("t", new { id = "x" }), aNull1]);
RejectAndRecover("item-type-empty", "t", [uBasic, Entry("t", new { id = "x", type = "  " }), aNull1]);
RejectAndRecover("item-type-non-string", "t", [uBasic, Entry("t", new { id = "x", type = 7 }), aNull1]);

RejectAndRecover("multiple-user-messages", "t", [
    uBasic,
    Entry("t", new { id = "u2", type = "userMessage", content = new object[] { new { type = "text", text = "둘" } } }),
    aNull1
]);
RejectAndRecover("multiple-user-first-empty", "t", [
    Entry("t", new { id = "u0", type = "userMessage", content = new object[] { new { type = "image" } } }),
    uBasic,
    aNull1
]);
RejectAndRecover("answer-before-user", "t", [aNull1, uBasic]);
RejectAndRecover("final-before-user", "t", [aFinal, uBasic]);
RejectAndRecover("commentary-before-user", "t", [
    Entry("t", new { id = "c", type = "agentMessage", phase = "commentary", text = "먼저" }),
    uBasic,
    aNull1
]);
RejectAndRecover("missing-answer", "t", [uBasic]);
RejectAndRecover("missing-user", "t", [aNull1]);
RejectAndRecover("only-commentary", "t", [uBasic, Entry("t", new { id = "c", type = "agentMessage", phase = "commentary", text = "메모" })]);
RejectAndRecover("only-partial", "t", [uBasic, Entry("t", new { id = "p", type = "agentMessage", phase = "partial_answer", text = "부분" })]);
RejectAndRecover("only-unknown-phase", "t", [uBasic, Entry("t", new { id = "k", type = "agentMessage", phase = "draft", text = "초안" })]);
RejectAndRecover("only-uppercase-final-phase", "t", [uBasic, Entry("t", new { id = "k", type = "agentMessage", phase = "FINAL_ANSWER", text = "답" })]);
RejectAndRecover("multiple-final-answers", "t", [
    uBasic,
    Entry("t", new { id = "f1", type = "agentMessage", phase = "final_answer", text = "하나" }),
    Entry("t", new { id = "c", type = "agentMessage", phase = "commentary", text = "중간" }),
    Entry("t", new { id = "f2", type = "agentMessage", phase = "final_answer", text = "둘" })
]);
RejectAndRecover("multiple-final-one-empty", "t", [
    uBasic,
    Entry("t", new { id = "f1", type = "agentMessage", phase = "final_answer", text = "하나" }),
    Entry("t", new { id = "f2", type = "agentMessage", phase = "final_answer", text = "" })
]);
RejectAndRecover("empty-final-does-not-fallback", "t", [
    uBasic,
    aNull1,
    Entry("t", new { id = "f", type = "agentMessage", phase = "final_answer", text = "   " })
]);
RejectAndRecover("null-phase-whitespace-only", "t", [uBasic, Entry("t", new { id = "a", type = "agentMessage", phase = (string?)null, text = "\r\n\t" })]);

RejectAndRecover("user-missing-content", "t", [Entry("t", new { id = "u", type = "userMessage", text = "질문" }), aNull1]);
RejectAndRecover("user-content-not-array", "t", [Entry("t", new { id = "u", type = "userMessage", content = "질문" }), aNull1]);
RejectAndRecover("user-content-empty", "t", [Entry("t", new { id = "u", type = "userMessage", content = Array.Empty<object>() }), aNull1]);
RejectAndRecover("user-content-only-attachments", "t", [Entry("t", new { id = "u", type = "userMessage", content = new object[] { new { type = "image" } } }), aNull1]);
RejectAndRecover("user-content-only-whitespace", "t", [Entry("t", new { id = "u", type = "userMessage", content = new object[] { new { type = "text", text = " \n " } } }), aNull1]);
RejectAndRecover("user-part-not-object", "t", [Parse("""{"turnId":"t","item":{"id":"u","type":"userMessage","content":["질문"]}}"""), aNull1]);
RejectAndRecover("user-part-missing-type", "t", [Parse("""{"turnId":"t","item":{"id":"u","type":"userMessage","content":[{"text":"질문"}]}}"""), aNull1]);
RejectAndRecover("user-part-empty-type", "t", [Parse("""{"turnId":"t","item":{"id":"u","type":"userMessage","content":[{"type":" ","text":"질문"}]}}"""), aNull1]);
RejectAndRecover("user-text-part-missing-text", "t", [Parse("""{"turnId":"t","item":{"id":"u","type":"userMessage","content":[{"type":"text"}]}}"""), aNull1]);
RejectAndRecover("user-text-part-non-string", "t", [Parse("""{"turnId":"t","item":{"id":"u","type":"userMessage","content":[{"type":"text","text":123}]}}"""), aNull1]);
RejectAndRecover("agent-missing-text", "t", [uBasic, Parse("""{"turnId":"t","item":{"id":"a","type":"agentMessage","phase":null}}""")]);
RejectAndRecover("agent-null-text", "t", [uBasic, Parse("""{"turnId":"t","item":{"id":"a","type":"agentMessage","phase":"final_answer","text":null}}""")]);
RejectAndRecover("agent-non-string-text", "t", [uBasic, Parse("""{"turnId":"t","item":{"id":"a","type":"agentMessage","phase":"final_answer","text":{}}}""")]);
RejectAndRecover("agent-commentary-non-string-text", "t", [uBasic, Parse("""{"turnId":"t","item":{"id":"c","type":"agentMessage","phase":"commentary","text":9}}"""), aFinal]);
RejectAndRecover("agent-invalid-phase-type", "t", [uBasic, Parse("""{"turnId":"t","item":{"id":"a","type":"agentMessage","phase":123,"text":"답"}}""")]);

RejectAndRecover("entry-output-deferred-true", "t", [
    Parse("""{"turnId":"t","outputDeferred":true,"item":{"id":"u","type":"userMessage","content":[{"type":"text","text":"질문"}]}}"""),
    aNull1
]);
RejectAndRecover("entry-output-deferred-invalid", "t", [
    Parse("""{"turnId":"t","outputDeferred":"true","item":{"id":"u","type":"userMessage","content":[{"type":"text","text":"질문"}]}}"""),
    aNull1
]);
RejectAndRecover("user-output-deferred-true", "t", [
    Parse("""{"turnId":"t","item":{"id":"u","type":"userMessage","outputDeferred":true,"content":[{"type":"text","text":"질문"}]}}"""),
    aNull1
]);
RejectAndRecover("user-part-output-deferred-true", "t", [
    Parse("""{"turnId":"t","item":{"id":"u","type":"userMessage","content":[{"type":"text","text":"질문","outputDeferred":true}]}}"""),
    aNull1
]);
RejectAndRecover("agent-final-output-deferred-true", "t", [
    uBasic,
    Parse("""{"turnId":"t","item":{"id":"a","type":"agentMessage","phase":"final_answer","outputDeferred":true,"text":"답"}}""")
]);
RejectAndRecover("agent-null-output-deferred-true", "t", [
    uBasic,
    Parse("""{"turnId":"t","item":{"id":"a","type":"agentMessage","phase":null,"outputDeferred":true,"text":"답"}}"""),
    aFinal
]);
RejectAndRecover("agent-commentary-output-deferred-true", "t", [
    uBasic,
    Parse("""{"turnId":"t","item":{"id":"c","type":"agentMessage","phase":"commentary","outputDeferred":true,"text":"메모"}}"""),
    aFinal
]);
RejectAndRecover("agent-output-deferred-invalid", "t", [
    uBasic,
    Parse("""{"turnId":"t","item":{"id":"a","type":"agentMessage","phase":"final_answer","outputDeferred":1,"text":"답"}}""")
]);

RejectAndRecover("duplicate-key-turnId", "t", [
    Parse("""{"turnId":"other","turnId":"t","item":{"id":"u","type":"userMessage","content":[{"type":"text","text":"질문"}]}}"""),
    aNull1
]);
RejectAndRecover("duplicate-key-escaped-turnId", "t", [
    Parse("""{"turnId":"other","\u0074urnId":"t","item":{"id":"u","type":"userMessage","content":[{"type":"text","text":"질문"}]}}"""),
    aNull1
]);
RejectAndRecover("duplicate-key-item-id", "t", [
    Parse("""{"turnId":"t","item":{"id":"u1","id":"u2","type":"userMessage","content":[{"type":"text","text":"질문"}]}}"""),
    aNull1
]);
RejectAndRecover("duplicate-key-item-type", "t", [
    Parse("""{"turnId":"t","item":{"id":"u","type":"tool","type":"userMessage","content":[{"type":"text","text":"질문"}]}}"""),
    aNull1
]);
RejectAndRecover("duplicate-key-phase", "t", [
    uBasic,
    Parse("""{"turnId":"t","item":{"id":"a","type":"agentMessage","phase":"final_answer","phase":"commentary","text":"답"}}""")
]);
RejectAndRecover("duplicate-key-text", "t", [
    uBasic,
    Parse("""{"turnId":"t","item":{"id":"a","type":"agentMessage","phase":"final_answer","text":"악의","text":"정상"}}""")
]);
RejectAndRecover("duplicate-key-outputDeferred", "t", [
    uBasic,
    Parse("""{"turnId":"t","item":{"id":"a","type":"agentMessage","phase":"final_answer","outputDeferred":true,"outputDeferred":false,"text":"답"}}""")
]);
RejectAndRecover("duplicate-key-content-part-text", "t", [
    Parse("""{"turnId":"t","item":{"id":"u","type":"userMessage","content":[{"type":"text","text":"악의","text":"정상"}]}}"""),
    aNull1
]);

RejectAndRecover("lone-surrogate-user", "t", [
    Parse("""{"turnId":"t","item":{"id":"u","type":"userMessage","content":[{"type":"text","text":"\ud800"}]}}"""),
    aNull1
]);
RejectAndRecover("lone-surrogate-assistant", "t", [
    uBasic,
    Parse("""{"turnId":"t","item":{"id":"a","type":"agentMessage","phase":"final_answer","text":"\udc00"}}""")
]);

JsonElement disposedElement;
using (var doc = JsonDocument.Parse("""{"turnId":"t","item":{"id":"u","type":"userMessage","content":[{"type":"text","text":"질문"}]}}"""))
{
    disposedElement = doc.RootElement;
}
RejectAndRecover("disposed-json-document", "t", [disposedElement, aNull1]);

Console.WriteLine("PASS CodexTurnReader.Tests");
