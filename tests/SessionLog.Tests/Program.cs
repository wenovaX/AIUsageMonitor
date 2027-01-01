using AIUsageMonitor.Services;
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

RefreshSource[] fullCases = [RefreshSource.F5, RefreshSource.CtrlR, RefreshSource.Toolbar];
(RefreshSource Source, RefreshOutcome Result)[] singleCases =
{
    (RefreshSource.Detail, RefreshOutcome.Success),
    (RefreshSource.CardMenu, RefreshOutcome.Failed),
    (RefreshSource.TripleClick, RefreshOutcome.Canceled),
    (RefreshSource.ResetDue, RefreshOutcome.Busy),
    (RefreshSource.Detail, RefreshOutcome.Skipped)
};

if (args.Length == 2)
{
    // Force a comma decimal separator even on machines without language packs.
    var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
    culture.NumberFormat.NumberDecimalSeparator = ",";
    CultureInfo.CurrentCulture = culture;
    SessionLog.Start(args[0]);
    SessionLog.Record(SessionEvent.NetworkOffline);
    SessionLog.Record(SessionEvent.RefreshDeferred, provider: AiProvider.Codex, elapsedMs: 125);
    SessionLog.Record(SessionEvent.NetworkRestored);
    foreach (var source in fullCases)
    {
        var full = RefreshTrace.Start(source);
        SessionLog.Record(SessionEvent.RefreshFrame, trace: full);
        SessionLog.RecordRefreshBatch(1, [RefreshOutcome.Success], busy: 0, trace: full);
    }
    foreach (var (source, result) in singleCases)
    {
        var trace = RefreshTrace.Start(source);
        SessionLog.Record(result == RefreshOutcome.Skipped ? SessionEvent.RefreshFrameFallback : SessionEvent.RefreshFrame,
            provider: AiProvider.Codex, trace: trace);
        SessionLog.Record(SessionEvent.RefreshSingle, provider: AiProvider.Codex, trace: trace, outcome: result);
    }
    SessionLog.RecordRefreshBatch(3, [RefreshOutcome.Success, RefreshOutcome.Failed, RefreshOutcome.Success], busy: 0);
    SessionLog.RecordRefreshBatch(3, [RefreshOutcome.Success], busy: 1);
    SessionLog.RecordRefreshBatch(3, [RefreshOutcome.Success, RefreshOutcome.Busy], busy: 1);
    SessionLog.RecordRefreshBatch(2, [], busy: 2);
    SessionLog.RecordRefreshBatch(2, [RefreshOutcome.Success, RefreshOutcome.Success], busy: 0);
    SessionLog.Record(SessionEvent.AgyQuotaCached);
    var timing = new AntigravityTiming(2)
    {
        Completed = true, Models = AgyOutcome.Ok, Cli = AgyOutcome.Invalid,
        Credits = AgyOutcome.Missing
    };
    using (timing.Measure(AgyStage.Models)) { }
    timing.Finish(false);
    SessionLog.Record(SessionEvent.AgyTiming, timing: timing);
    if (args[1] == "cap")
    {
        for (int i = 0; i < 2500; i++) SessionLog.Record(SessionEvent.AgyTiming, timing: timing);
        SessionLog.Record(SessionEvent.RefreshSingle, provider: AiProvider.Codex,
            trace: RefreshTrace.Start(RefreshSource.Initial), outcome: RefreshOutcome.Success);
        SessionLog.Record(SessionEvent.TrayExit);
        return;
    }
    if (args[1] == "fault")
    {
        try { throw new InvalidOperationException(@"private@example.invalid C:\Users\private token=fake"); }
        catch (Exception e) { SessionLog.Record(SessionEvent.WinUiUnhandled, e); }
    }
    else
    {
        UiCallback.Run(UiOperation.Viewport, () =>
            throw new NullReferenceException(@"private@example.invalid C:\Users\private token=fake"));
        SessionLog.Record(SessionEvent.TrayExit);
    }
    return;
}

string root = Path.Combine(AppContext.BaseDirectory, Guid.NewGuid().ToString("N"));
string folder = Directory.CreateDirectory(Path.Combine(root, "diagnostics")).FullName;
try
{
    void Run(string mode)
    {
        var info = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
        info.ArgumentList.Add(root);
        info.ArgumentList.Add(mode);
        using var child = Process.Start(info)!;
        if (!child.WaitForExit(10000) || child.ExitCode != 0) throw new Exception("Child failed");
    }

    for (int i = 1; i <= 12; i++)
        File.WriteAllText(Path.Combine(folder, $"run-200001{i:D2}-000000-0000000.exit.log"), "");
    File.WriteAllText(Path.Combine(folder, "run-20200101-000000-0000000.active.log"), "");
    File.WriteAllText(Path.Combine(folder, "run-unrelated.active.log"), "");
    Run("fault");
    Run("normal");
    string fault = File.ReadAllText(Directory.GetFiles(folder, "*.fault.log").Single());
    string normal = File.ReadAllText(Directory.GetFiles(folder, "*.exit.log").Order().Last());
    if (!Regex.IsMatch(fault, @"WinUiUnhandled hr=[0-9A-F]{8} [0-9A-F]{8}\+[0-9A-F]+") ||
        !Regex.IsMatch(normal, @"UiCallbackFailed operation=Viewport hr=80004003 [0-9A-F]{8}\+[0-9A-F]+") ||
        Regex.IsMatch(fault + normal, @"private|example|Users|token|fake|\.cs|Exception|@" ) ||
        !normal.Contains("RefreshDeferred provider=Codex ms=125") ||
        !normal.Contains("AgyQuotaCached") ||
        !Regex.IsMatch(normal, @" AgyTiming attempt=2 ok=1 totalMs=\d+ authMs=-1 contextMs=-1 creditsMs=-1 modelsMs=\d+ profileMs=-1 cliMs=-1 usageMs=-1 applyMs=-1 auth=NotRun context=NotRun models=Ok credits=Missing cli=Invalid\r?\n") ||
        !normal.Contains("TrayExit") || !normal.Contains("ProcessExit code=0") ||
        Directory.GetFiles(folder, "*.unknown.log").Length != 1 ||
        !File.Exists(Path.Combine(folder, "run-unrelated.active.log")) ||
        Directory.GetFiles(folder).Length != 11)
        throw new Exception("Session privacy, exit status or retention failed");
    Console.WriteLine("PASS privacy, recovered viewport failure, managed fault, exit, interrupted run, rotation");
    var entries = normal.Split('\n', StringSplitOptions.RemoveEmptyEntries)
        .Select(line => line[(line.IndexOf(' ') + 1)..].TrimEnd()).ToArray();
    var traces = entries.Where(line => line.Contains(" request=")).ToArray();
    if (traces.Length != 2 * (fullCases.Length + singleCases.Length))
        throw new Exception("Expected one frame and one completion per accepted input.");
    var ids = new HashSet<string>();
    void CheckPair(int index, RefreshSource source, string frame, string completion, string suffix)
    {
        string fields = $@" ms=(\d+\.\d{{3}}) source={source} request=([1-9]\d*)";
        var start = Regex.Match(traces[index], $"^{frame}{fields}$");
        var end = Regex.Match(traces[index + 1], $"^{completion}{fields}{suffix}$");
        if (!start.Success || !end.Success || !ids.Add(start.Groups[2].Value) ||
            end.Groups[2].Value != start.Groups[2].Value ||
            double.Parse(end.Groups[1].Value, CultureInfo.InvariantCulture) <
            double.Parse(start.Groups[1].Value, CultureInfo.InvariantCulture))
            throw new Exception("Incorrect refresh source, request correlation, outcome or elapsed time.");
    }
    for (int i = 0; i < fullCases.Length; i++)
        CheckPair(i * 2, fullCases[i], "RefreshFrame", "RefreshFinished", " completed=1/1 skipped=0 busy=0");
    for (int i = 0; i < singleCases.Length; i++)
    {
        var (source, result) = singleCases[i];
        string frame = result == RefreshOutcome.Skipped ? "RefreshFrameFallback" : "RefreshFrame";
        CheckPair((fullCases.Length + i) * 2, source, frame + " provider=Codex", "RefreshSingle provider=Codex", $" result={result}");
    }
    Console.WriteLine("PASS invariant timings, distinct requests, frame pairing and single refresh outcomes");
    var batches = entries.Where(line => !line.Contains(" request=") &&
        (line.StartsWith("RefreshPartial ") || line.StartsWith("RefreshFinished ")));
    if (!batches.SequenceEqual([
            "RefreshPartial completed=2/3 skipped=0 busy=0",
            "RefreshPartial completed=1/3 skipped=2 busy=1",
            "RefreshPartial completed=1/3 skipped=2 busy=2",
            "RefreshPartial completed=0/2 skipped=2 busy=2",
            "RefreshFinished completed=2/2 skipped=0 busy=0"
        ]))
        throw new Exception("Refresh result counts did not match the original selection.");
    Console.WriteLine("PASS failed, mixed, all-busy and fully completed refresh batches");
    Run("cap");
    var capped = File.ReadAllText(Directory.GetFiles(folder, "*.exit.log").Order().Last());
    if (capped.Length is < 262144 or > 263168 || capped.Contains("source=Initial") ||
        !capped.Contains("TrayExit") || !capped.Contains("ProcessExit code=0"))
        throw new Exception("Routine timing logs bypassed the cap or suppressed shutdown events");
    Console.WriteLine("PASS bounded timings, independent Google and CLI outcomes, shutdown after log cap");
}
finally
{
    Directory.Delete(root, recursive: true);
}
