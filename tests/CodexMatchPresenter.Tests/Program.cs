using AIUsageMonitor.Views;

static void Check(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException(message);
}

var ko = new Dictionary<string, string>(StringComparer.Ordinal)
{
    ["external_chats.registered"] = "등록 계정",
    ["external_chats.link_required"] = "계정 연결 필요",
    ["external_chats.unverified"] = "확인 불가",
    ["external_chats.busy"] = "사용 중",
    ["external_chats.locked"] = "잠김",
    ["external_chats.selected"] = "선택됨",
    ["discovery.select"] = "선택",
};

var en = new Dictionary<string, string>(StringComparer.Ordinal)
{
    ["external_chats.registered"] = "Registered account",
    ["external_chats.link_required"] = "Account connection required",
    ["external_chats.unverified"] = "Unverified",
    ["external_chats.busy"] = "In use",
    ["external_chats.locked"] = "Locked",
    ["external_chats.selected"] = "Selected",
    ["discovery.select"] = "Select",
};

static Func<string, string> Lookup(IReadOnlyDictionary<string, string> table) =>
    key => table.TryGetValue(key, out var value)
        ? value
        : throw new KeyNotFoundException($"Unexpected resource key: {key}");

static string? SyntheticSafeName(string? raw)
{
    if (string.IsNullOrWhiteSpace(raw))
        return null;
    string trimmed = raw.Trim();
    if (trimmed.Length > 240 ||
        trimmed.Contains('@', StringComparison.Ordinal) ||
        trimmed.Contains('\\', StringComparison.Ordinal) ||
        trimmed.Contains('/', StringComparison.Ordinal) ||
        trimmed.StartsWith("sk-", StringComparison.OrdinalIgnoreCase))
    {
        return null;
    }
    return trimmed;
}

try
{
    // 1. Anonymous mode short-circuits immediately without invoking either callback.
    {
        var candidates = new[]
        {
            new CodexMatchRow(CodexMatchState.Matched, "Desk Alpha", IsBusy: false, CanResume: true, IsSelected: true),
            new CodexMatchRow(CodexMatchState.Matched, "Desk Alpha", IsBusy: true, CanResume: true, IsSelected: true),
            new CodexMatchRow(CodexMatchState.NeedsConnection, "LeakedName", IsBusy: false, CanResume: true, IsSelected: true),
            new CodexMatchRow(CodexMatchState.Unknown, "LeakedName", IsBusy: false, CanResume: false, IsSelected: false),
            new CodexMatchRow((CodexMatchState)99, "LeakedName", IsBusy: true, CanResume: true, IsSelected: true),
        };

        foreach (var row in candidates)
        {
            var result = CodexMatchPresenter.Describe(
                row,
                anonymous: true,
                safeName: _ => throw new InvalidOperationException("safeName must not be called in anonymous mode"),
                text: _ => throw new InvalidOperationException("text must not be called in anonymous mode"));
            Check(result is null, $"Anonymous mode must return null for {row.State}");
        }

        Console.WriteLine("PASS anonymous mode returns null without invoking callbacks");
    }

    // 2. Same alias lifecycle: selectable -> selected -> busy -> locked -> reselected (both fields checked together).
    {
        const string alias = "Studio North";
        int safeCalls = 0;
        string? TrackSafe(string? value)
        {
            safeCalls++;
            return SyntheticSafeName(value);
        }

        var available = new CodexMatchRow(CodexMatchState.Matched, alias, IsBusy: false, CanResume: true, IsSelected: false);
        var step0 = CodexMatchPresenter.Describe(available, anonymous: false, TrackSafe, Lookup(ko));
        Check(step0 == new CodexMatchCaption("Studio North", "선택"), $"Unexpected initial selectable caption: {step0}");

        var selected = available with { IsSelected = true };
        var step1 = CodexMatchPresenter.Describe(selected, anonymous: false, TrackSafe, Lookup(ko));
        Check(step1 == new CodexMatchCaption("Studio North", "선택됨"), $"Unexpected selected caption: {step1}");

        var busyWhileSelected = selected with { IsBusy = true };
        var step2 = CodexMatchPresenter.Describe(busyWhileSelected, anonymous: false, TrackSafe, Lookup(ko));
        Check(step2 == new CodexMatchCaption("Studio North", "사용 중"), $"Busy must override selected: {step2}");

        var lockedAfterBusy = selected with { IsBusy = false, CanResume = false };
        var step3 = CodexMatchPresenter.Describe(lockedAfterBusy, anonymous: false, TrackSafe, Lookup(ko));
        Check(step3 == new CodexMatchCaption("Studio North", "잠김"), $"Unresumable matched row must stay locked: {step3}");

        var unlockedUnselected = lockedAfterBusy with { CanResume = true, IsSelected = false };
        var step4 = CodexMatchPresenter.Describe(unlockedUnselected, anonymous: false, TrackSafe, Lookup(ko));
        Check(step4 == new CodexMatchCaption("Studio North", "선택"), $"Recovered unselected row must show select: {step4}");

        var reselected = unlockedUnselected with { IsSelected = true };
        var step5 = CodexMatchPresenter.Describe(reselected, anonymous: false, TrackSafe, Lookup(ko));
        Check(step5 == new CodexMatchCaption("Studio North", "선택됨"), $"Reselected row must show selected: {step5}");
        Check(safeCalls == 6, $"Expected safeName once per Matched call (6), got {safeCalls}");

        Console.WriteLine("PASS same-alias lifecycle (select -> selected -> busy -> locked -> reselected)");
    }

    // 3. NeedsConnection, Unknown, and undefined enum values with residual nickname and selection never leak or call safeName.
    {
        const string secretNickname = "ResidualPrivateNickname";
        var nonMatchedStates = new[]
        {
            (State: CodexMatchState.NeedsConnection, ExpectedKo: "계정 연결 필요", ExpectedEn: "Account connection required"),
            (State: CodexMatchState.Unknown, ExpectedKo: "확인 불가", ExpectedEn: "Unverified"),
            (State: (CodexMatchState)(-1), ExpectedKo: "확인 불가", ExpectedEn: "Unverified"),
            (State: (CodexMatchState)3, ExpectedKo: "확인 불가", ExpectedEn: "Unverified"),
            (State: (CodexMatchState)999, ExpectedKo: "확인 불가", ExpectedEn: "Unverified"),
        };

        foreach (var item in nonMatchedStates)
        {
            // Residual IsSelected=true and CanResume=true must still resolve to locked (or busy if IsBusy=true), never selected.
            var staleSelected = new CodexMatchRow(item.State, secretNickname, IsBusy: false, CanResume: true, IsSelected: true);
            var koCaption = CodexMatchPresenter.Describe(
                staleSelected,
                anonymous: false,
                safeName: _ => throw new InvalidOperationException($"safeName must not run for {item.State}"),
                text: Lookup(ko));
            Check(koCaption is { } koValue && koValue == new CodexMatchCaption(item.ExpectedKo, "잠김"),
                $"Non-matched state {item.State} must lock and hide residual alias/selection");
            var verifiedKo = koCaption!.Value;
            Check(!verifiedKo.AccountLabel.Contains(secretNickname, StringComparison.Ordinal) &&
                  !verifiedKo.ButtonLabel.Contains(secretNickname, StringComparison.Ordinal),
                "Residual nickname leaked into non-matched caption");

            var staleBusy = staleSelected with { IsBusy = true };
            var enCaption = CodexMatchPresenter.Describe(
                staleBusy,
                anonymous: false,
                safeName: _ => throw new InvalidOperationException($"safeName must not run for busy {item.State}"),
                text: Lookup(en));
            Check(enCaption == new CodexMatchCaption(item.ExpectedEn, "In use"),
                $"Busy non-matched state {item.State} must report busy with safe status label");
        }

        Console.WriteLine("PASS non-matched and undefined enum states block alias leak, safeName call, and stale selection");
    }

    // 4. Safe vs rejected nicknames in Matched state, without raw fallback or custom masking.
    {
        var rejectedInputs = new (string? Raw, string? CallbackReturn)[]
        {
            (null, null),
            ("", null),
            ("   ", null),
            ("synthetic@example.invalid", null),
            (@"C:\Synthetic\Profile\User", null),
            ("sk-synthetic-secret-value", null),
            ("ValidInputRejectedToEmpty", ""),
            ("ValidInputRejectedToSpaces", "   \t  "),
        };

        foreach (var (raw, returned) in rejectedInputs)
        {
            string? observedInput = "uncalled";
            var row = new CodexMatchRow(CodexMatchState.Matched, raw, IsBusy: false, CanResume: true, IsSelected: false);
            var caption = CodexMatchPresenter.Describe(
                row,
                anonymous: false,
                safeName: input => { observedInput = input; return returned; },
                text: Lookup(ko));

            Check(observedInput == raw, "safeName must receive exact Nickname value");
            Check(caption == new CodexMatchCaption("등록 계정", "선택"),
                $"Rejected nickname '{raw}' must fall back to registered account label");
        }

        var acceptedRow = new CodexMatchRow(CodexMatchState.Matched, "  Harbor Team  ", IsBusy: false, CanResume: true, IsSelected: true);
        var accepted = CodexMatchPresenter.Describe(acceptedRow, anonymous: false, SyntheticSafeName, Lookup(en));
        Check(accepted == new CodexMatchCaption("Harbor Team", "Selected"), "Accepted safe alias must be used verbatim");

        Console.WriteLine("PASS safe vs rejected nicknames and registered-account fallback");
    }

    // 5. Dynamic language switching (ko -> en -> ko) without static caching, plus exhaustive 48-state matrix.
    {
        var active = ko;
        string DynamicText(string key) => Lookup(active)(key);

        var row = new CodexMatchRow(CodexMatchState.Matched, null, IsBusy: false, CanResume: true, IsSelected: true);
        Check(CodexMatchPresenter.Describe(row, false, SyntheticSafeName, DynamicText) ==
              new CodexMatchCaption("등록 계정", "선택됨"), "Korean lookup failed");

        active = en;
        Check(CodexMatchPresenter.Describe(row, false, SyntheticSafeName, DynamicText) ==
              new CodexMatchCaption("Registered account", "Selected"), "English switch failed");

        active = ko;
        Check(CodexMatchPresenter.Describe(row, false, SyntheticSafeName, DynamicText) ==
              new CodexMatchCaption("등록 계정", "선택됨"), "Return to Korean failed");

        var states = new[]
        {
            CodexMatchState.Unknown,
            CodexMatchState.Matched,
            CodexMatchState.NeedsConnection,
            (CodexMatchState)(-7),
            (CodexMatchState)4,
            (CodexMatchState)int.MaxValue,
        };

        int combinations = 0;
        foreach (var state in states)
        foreach (bool busy in new[] { false, true })
        foreach (bool canResume in new[] { false, true })
        foreach (bool isSelected in new[] { false, true })
        {
            combinations++;
            var candidate = new CodexMatchRow(state, "SyntheticUser", busy, canResume, isSelected);
            if (CodexMatchPresenter.Describe(candidate, anonymous: false, SyntheticSafeName, Lookup(en)) is not { } actualValue)
                throw new InvalidOperationException("Non-anonymous Describe must not return null");

            string expectedAccount = state switch
            {
                CodexMatchState.Matched => "SyntheticUser",
                CodexMatchState.NeedsConnection => "Account connection required",
                _ => "Unverified",
            };
            string expectedButton = busy
                ? "In use"
                : state != CodexMatchState.Matched || !canResume
                    ? "Locked"
                    : isSelected
                        ? "Selected"
                        : "Select";

            Check(actualValue == new CodexMatchCaption(expectedAccount, expectedButton),
                $"Matrix mismatch for ({state}, busy={busy}, resume={canResume}, selected={isSelected}): got ({actualValue.AccountLabel}, {actualValue.ButtonLabel})");
        }
        Check(combinations == 48, $"Expected 48 combinations, tested {combinations}");

        Console.WriteLine("PASS live language switching and 48-combination priority/contradiction matrix");
    }

    // 6. Record ToString() returns type name only and null callback guards work when non-anonymous.
    {
        var row = new CodexMatchRow(CodexMatchState.Matched, "PrivateSyntheticHandle", IsBusy: true, CanResume: true, IsSelected: true);
        var caption = new CodexMatchCaption("PrivateSyntheticHandle", "Selected");
        Check(row.ToString() == nameof(CodexMatchRow), $"CodexMatchRow.ToString() leaked fields: {row}");
        Check(caption.ToString() == nameof(CodexMatchCaption), $"CodexMatchCaption.ToString() leaked fields: {caption}");

        var probe = new CodexMatchRow(CodexMatchState.Unknown, null, false, false, false);
        bool nullSafeCaught = false;
        try { _ = CodexMatchPresenter.Describe(probe, anonymous: false, null!, Lookup(ko)); }
        catch (ArgumentNullException) { nullSafeCaught = true; }

        bool nullTextCaught = false;
        try { _ = CodexMatchPresenter.Describe(probe, anonymous: false, SyntheticSafeName, null!); }
        catch (ArgumentNullException) { nullTextCaught = true; }

        Check(nullSafeCaught && nullTextCaught, "Non-anonymous null callbacks must throw ArgumentNullException");
        Console.WriteLine("PASS record ToString() type-name-only contract and callback guards");
    }

    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"FAIL: {ex.Message}");
    return 1;
}
