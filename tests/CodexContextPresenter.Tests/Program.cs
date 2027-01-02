using System.Text.Json;
using AIUsageMonitor.Views;

static void Check(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException(message);
}

static void CheckNoLeak(CodexContextPrompt prompt, string forbidden, string label)
{
    Check(!prompt.Action.Contains(forbidden, StringComparison.Ordinal), $"{label}: leaked into Action");
    Check(!prompt.Title.Contains(forbidden, StringComparison.Ordinal), $"{label}: leaked into Title");
    Check(!prompt.Body.Contains(forbidden, StringComparison.Ordinal), $"{label}: leaked into Body");
    Check(!prompt.Accept.Contains(forbidden, StringComparison.Ordinal), $"{label}: leaked into Accept");
    Check(!prompt.Cancel.Contains(forbidden, StringComparison.Ordinal), $"{label}: leaked into Cancel");
}

static string ActiveSymbol()
{
#if WINDOWS_PROJECTS && MAC_PERSONAL
    return "WINDOWS_PROJECTS+MAC_PERSONAL";
#elif WINDOWS_PROJECTS
    return "WINDOWS_PROJECTS";
#elif MAC_PERSONAL
    return "MAC_PERSONAL";
#else
    throw new InvalidOperationException("Neither WINDOWS_PROJECTS nor MAC_PERSONAL is defined");
#endif
}

static Dictionary<string, string> LoadStrictJson(string path)
{
    using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
    Check(doc.RootElement.ValueKind == JsonValueKind.Object, $"{path}: root must be an object");
    var map = new Dictionary<string, string>(StringComparer.Ordinal);
    foreach (var prop in doc.RootElement.EnumerateObject())
    {
        Check(prop.Value.ValueKind == JsonValueKind.String, $"{path}: value for {prop.Name} must be string");
        Check(map.TryAdd(prop.Name, prop.Value.GetString()!), $"{path}: duplicate key {prop.Name}");
    }
    return map;
}

static string FindRepoRoot()
{
    foreach (var start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
    {
        var dir = new DirectoryInfo(start);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "AiDeck.csproj")))
                return dir.FullName;
            dir = dir.Parent;
        }
    }
    throw new DirectoryNotFoundException("Could not locate AiDeck.csproj");
}

static Func<string, string> Lookup(IReadOnlyDictionary<string, string> table) =>
    key => table.TryGetValue(key, out var value)
        ? value
        : throw new KeyNotFoundException($"Unexpected resource key: {key}");

static string? SyntheticSafeName(string? raw)
{
    if (string.IsNullOrWhiteSpace(raw))
        return null;
    string trimmed = raw.Trim();
    if (trimmed.Contains('@', StringComparison.Ordinal) ||
        trimmed.Contains('/', StringComparison.Ordinal) ||
        trimmed.Contains('\\', StringComparison.Ordinal) ||
        trimmed.StartsWith("sk-", StringComparison.OrdinalIgnoreCase))
    {
        return null;
    }
    return trimmed;
}

const string ExpectedKoAction = "맥락 이어가기";
const string ExpectedKoTitle = "새 대화로 이어갈까요?";
const string ExpectedKoBodyTemplate = "{0} 계정의 새 대화에 최근 질문과 답변을 저장해요.\n원본은 그대로 두고, 새 대화에는 이전 말풍선이 보이지 않아요.";
const string ExpectedKoAccept = "이어가기";

const string ExpectedEnAction = "Continue with context";
const string ExpectedEnTitle = "Continue in a new chat?";
const string ExpectedEnBodyTemplate = "Recent questions and answers will be saved in a new chat for {0}.\nThe original stays unchanged. Earlier messages won\u2019t appear in the new chat.";
const string ExpectedEnAccept = "Continue";

try
{
    string repoRoot = FindRepoRoot();
    var koFile = LoadStrictJson(Path.Combine(repoRoot, "Resources", "Strings", "ko.json"));
    var enFile = LoadStrictJson(Path.Combine(repoRoot, "Resources", "Strings", "en.json"));

    // 1. Validate actual ko.json / en.json entries match specification and have parity.
    {
        Check(koFile.Count == enFile.Count, $"Resource key count mismatch: ko={koFile.Count}, en={enFile.Count}");
        Check(koFile["external_chats.context_action"] == ExpectedKoAction, "ko context_action mismatch");
        Check(koFile["external_chats.context_title"] == ExpectedKoTitle, "ko context_title mismatch");
        Check(koFile["external_chats.context_body"] == ExpectedKoBodyTemplate, "ko context_body mismatch");
        Check(koFile["external_chats.context_accept"] == ExpectedKoAccept, "ko context_accept mismatch");
        Check(enFile["external_chats.context_action"] == ExpectedEnAction, "en context_action mismatch");
        Check(enFile["external_chats.context_title"] == ExpectedEnTitle, "en context_title mismatch");
        Check(enFile["external_chats.context_body"] == ExpectedEnBodyTemplate, "en context_body mismatch");
        Check(enFile["external_chats.context_accept"] == ExpectedEnAccept, "en context_accept mismatch");
        Check(koFile.ContainsKey("external_chats.registered") && enFile.ContainsKey("external_chats.registered"),
            "external_chats.registered must exist in both resources");
        Check(koFile.ContainsKey("common.cancel") && enFile.ContainsKey("common.cancel"),
            "common.cancel must exist in both resources");

        foreach (var (lang, body) in new[] { ("ko", koFile["external_chats.context_body"]), ("en", enFile["external_chats.context_body"]) })
        {
            Check(body.Split('\n').Length == 2, $"{lang} context_body must contain exactly one LF newline");
            Check(!body.Contains('\r', StringComparison.Ordinal), $"{lang} context_body must not contain CR");
            Check(!body.Contains("\\n", StringComparison.Ordinal), $"{lang} context_body must decode \\n to LF");
        }

        Console.WriteLine($"PASS [{ActiveSymbol()}] resource keys verified against ko.json and en.json");
    }

    // 2. Anonymous mode returns null immediately with zero callback invocations, even with null callbacks.
    {
        int safeCalls = 0;
        int textCalls = 0;
        var inputs = new[] { null, "", "   ", "Desk Alpha", "synthetic@example.invalid", "{0}", @"C:\Synthetic\Path" };

        foreach (var raw in inputs)
        {
            var result = CodexContextPresenter.Describe(
                raw,
                anonymous: true,
                safeName: _ => { safeCalls++; throw new InvalidOperationException("safeName must not run in anonymous mode"); },
                text: _ => { textCalls++; throw new InvalidOperationException("text must not run in anonymous mode"); });
            Check(result is null, "Anonymous mode must return null");

            var withNullCallbacks = CodexContextPresenter.Describe(raw, anonymous: true, null!, null!);
            Check(withNullCallbacks is null, "Anonymous mode must return null even if callbacks are null");
        }

        Check(safeCalls == 0 && textCalls == 0, $"Anonymous callback counts must be 0, got safe={safeCalls}, text={textCalls}");
        Console.WriteLine($"PASS [{ActiveSymbol()}] anonymous mode yields null with 0 callback invocations");
    }

    // 3. Safe name substitution vs fallback to external_chats.registered, without leaking raw nickname.
    {
        var fallbackCases = new (string? Raw, string? SafeResult, string Label)[]
        {
            (null, null, "null"),
            ("", null, "empty"),
            ("   ", null, "spaces"),
            ("synthetic@example.invalid", null, "email"),
            (@"C:\Synthetic\User\Home", null, "windows-path"),
            ("/synthetic/user/home", null, "posix-path"),
            ("sk-synthetic-token", null, "token"),
            ("RawSecretAlpha", "", "empty-safe-return"),
            ("RawSecretBeta", "   \t\r\n  ", "whitespace-safe-return"),
            ("RawSecretGamma", "\u00A0\u2003", "unicode-whitespace-safe-return"),
        };

        foreach (var (raw, safeResult, label) in fallbackCases)
        {
            string? seenRaw = "uncalled";
            int safeCalls = 0;
            var requestedKeys = new List<string>();
            string TrackText(string key)
            {
                requestedKeys.Add(key);
                return Lookup(koFile)(key);
            }

            var prompt = CodexContextPresenter.Describe(
                raw,
                anonymous: false,
                safeName: value => { safeCalls++; seenRaw = value; return safeResult; },
                text: TrackText);

            Check(prompt is { } p, $"{label}: expected non-null prompt");
            var actual = prompt!.Value;
            Check(safeCalls == 1 && seenRaw == raw, $"{label}: safeName must be called once with raw input");
            Check(requestedKeys.Contains("external_chats.registered", StringComparer.Ordinal),
                $"{label}: fallback must look up external_chats.registered");
            Check(actual == new CodexContextPrompt(
                    ExpectedKoAction,
                    ExpectedKoTitle,
                    string.Format(ExpectedKoBodyTemplate, koFile["external_chats.registered"]),
                    ExpectedKoAccept,
                    koFile["common.cancel"]),
                $"{label}: unexpected fallback prompt");
            if (!string.IsNullOrWhiteSpace(raw))
                CheckNoLeak(actual, raw, label);
        }

        // When safeName transforms raw nickname to a different safe label, only safeName's return value appears.
        {
            const string raw = "RawSyntheticHandle";
            const string returned = "  Harbor Desk  ";
            var requestedKeys = new List<string>();
            var prompt = CodexContextPresenter.Describe(
                raw,
                anonymous: false,
                safeName: value => { Check(value == raw, "safeName received wrong raw value"); return returned; },
                text: key => { requestedKeys.Add(key); return Lookup(enFile)(key); });

            Check(prompt is { }, "Transformed safe name must return prompt");
            var actual = prompt!.Value;
            Check(!requestedKeys.Contains("external_chats.registered", StringComparer.Ordinal),
                "Valid safe name must not request external_chats.registered");
            Check(requestedKeys.Count == 5, $"Expected 5 text lookups for valid safe name, got {requestedKeys.Count}");
            Check(actual == new CodexContextPrompt(
                    ExpectedEnAction,
                    ExpectedEnTitle,
                    string.Format(ExpectedEnBodyTemplate, returned),
                    ExpectedEnAccept,
                    enFile["common.cancel"]),
                "Accepted safe name must be used verbatim without trimming");
            CheckNoLeak(actual, raw, "transformed");
        }

        Console.WriteLine($"PASS [{ActiveSymbol()}] fallback replacement, verbatim safe name, and no raw leak");
    }

    // 4. Braces inside safe name or fallback label must never be re-interpreted; non-Body fields are not formatted.
    {
        var bracedNames = new[]
        {
            "{0}",
            "{1}",
            "{0:D}",
            "{{0}}",
            "{unclosed",
            "unopened}",
            "{0} {1} {bad}",
            "Desk {0} / {{name}} }",
        };

        foreach (var braced in bracedNames)
        {
            var koPrompt = CodexContextPresenter.Describe("IgnoredRaw", false, _ => braced, Lookup(koFile))!.Value;
            Check(koPrompt.Body == ExpectedKoBodyTemplate.Replace("{0}", braced, StringComparison.Ordinal),
                $"ko Body re-interpreted braces for {braced}");
            CheckNoLeak(koPrompt, "IgnoredRaw", $"braced-ko-{braced}");

            // Fallback label containing braces also must not be re-interpreted.
            var customFallback = new Dictionary<string, string>(enFile, StringComparer.Ordinal)
            {
                ["external_chats.registered"] = braced,
                ["external_chats.context_action"] = "Action {0} {bad}",
                ["external_chats.context_title"] = "Title {0}",
                ["external_chats.context_accept"] = "Accept {0}",
                ["common.cancel"] = "Cancel {0}",
            };
            var enPrompt = CodexContextPresenter.Describe("IgnoredRaw", false, _ => null, Lookup(customFallback))!.Value;
            Check(enPrompt.Action == "Action {0} {bad}", "Action must not pass through string.Format");
            Check(enPrompt.Title == "Title {0}", "Title must not pass through string.Format");
            Check(enPrompt.Accept == "Accept {0}", "Accept must not pass through string.Format");
            Check(enPrompt.Cancel == "Cancel {0}", "Cancel must not pass through string.Format");
            Check(enPrompt.Body == ExpectedEnBodyTemplate.Replace("{0}", braced, StringComparison.Ordinal),
                $"en Body re-interpreted fallback braces for {braced}");
        }

        Console.WriteLine($"PASS [{ActiveSymbol()}] brace-safe Body formatting and unformatted non-Body fields");
    }

    // 5. Dynamic language switching (ko -> en -> ko) and toggling anonymous on/off repeatedly without stale state.
    {
        var active = koFile;
        int safeCalls = 0;
        int textCalls = 0;

        string? TrackSafe(string? raw)
        {
            safeCalls++;
            return SyntheticSafeName(raw);
        }

        string DynamicText(string key)
        {
            textCalls++;
            return Lookup(active)(key);
        }

        var koStep = CodexContextPresenter.Describe("Studio North", false, TrackSafe, DynamicText)!.Value;
        Check(koStep.Action == ExpectedKoAction && koStep.Title == ExpectedKoTitle &&
              koStep.Body == ExpectedKoBodyTemplate.Replace("{0}", "Studio North", StringComparison.Ordinal) &&
              koStep.Accept == ExpectedKoAccept && koStep.Cancel == koFile["common.cancel"],
            "Initial ko prompt mismatch");
        Check(safeCalls == 1 && textCalls == 5, $"Unexpected counts after ko step: safe={safeCalls}, text={textCalls}");

        // Switch back to anonymous: zero additional callbacks.
        Check(CodexContextPresenter.Describe("Studio North", true, TrackSafe, DynamicText) is null,
            "Re-entering anonymous mode must return null");
        Check(safeCalls == 1 && textCalls == 5, "Re-entering anonymous mode must not call callbacks");

        // Switch language to en while returning from anonymous.
        active = enFile;
        var enStep = CodexContextPresenter.Describe("Studio North", false, TrackSafe, DynamicText)!.Value;
        Check(enStep.Action == ExpectedEnAction && enStep.Title == ExpectedEnTitle &&
              enStep.Body == ExpectedEnBodyTemplate.Replace("{0}", "Studio North", StringComparison.Ordinal) &&
              enStep.Accept == ExpectedEnAccept && enStep.Cancel == enFile["common.cancel"],
            "Switched en prompt mismatch");
        Check(safeCalls == 2 && textCalls == 10, $"Unexpected counts after en step: safe={safeCalls}, text={textCalls}");

        // Toggle anonymous again with an unsafe email candidate.
        Check(CodexContextPresenter.Describe("synthetic@example.invalid", true, TrackSafe, DynamicText) is null,
            "Second anonymous toggle must return null");
        Check(safeCalls == 2 && textCalls == 10, "Second anonymous toggle must not call callbacks");

        // Return to ko with fallback account label.
        active = koFile;
        var koFallback = CodexContextPresenter.Describe("synthetic@example.invalid", false, TrackSafe, DynamicText)!.Value;
        Check(koFallback.Body == ExpectedKoBodyTemplate.Replace("{0}", koFile["external_chats.registered"], StringComparison.Ordinal),
            "Return to ko fallback mismatch");
        CheckNoLeak(koFallback, "synthetic@example.invalid", "toggle-fallback");
        Check(safeCalls == 3 && textCalls == 16, $"Unexpected counts after ko fallback step: safe={safeCalls}, text={textCalls}");

        // Final anonymous toggle.
        Check(CodexContextPresenter.Describe(null, true, TrackSafe, DynamicText) is null,
            "Final anonymous toggle must return null");
        Check(safeCalls == 3 && textCalls == 16, "Final anonymous toggle must not call callbacks");

        Console.WriteLine($"PASS [{ActiveSymbol()}] live language switching and anonymous re-toggling");
    }

    // 6. ToString() returns type name only and non-anonymous null callbacks throw ArgumentNullException.
    {
        var prompt = new CodexContextPrompt(
            "PrivateAction", "PrivateTitle", "PrivateBodyHandle", "PrivateAccept", "PrivateCancel");
        Check(prompt.ToString() == nameof(CodexContextPrompt), $"ToString() leaked fields: {prompt}");
        Check(default(CodexContextPrompt).ToString() == nameof(CodexContextPrompt),
            "default(CodexContextPrompt).ToString() must return type name");

        bool nullSafeCaught = false;
        try { _ = CodexContextPresenter.Describe("Desk", false, null!, Lookup(koFile)); }
        catch (ArgumentNullException) { nullSafeCaught = true; }

        bool nullTextCaught = false;
        try { _ = CodexContextPresenter.Describe("Desk", false, SyntheticSafeName, null!); }
        catch (ArgumentNullException) { nullTextCaught = true; }

        Check(nullSafeCaught && nullTextCaught, "Non-anonymous null callbacks must throw ArgumentNullException");
        Console.WriteLine($"PASS [{ActiveSymbol()}] ToString() non-exposure and null callback guards");
    }

    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"FAIL: {ex.Message}");
    return 1;
}
