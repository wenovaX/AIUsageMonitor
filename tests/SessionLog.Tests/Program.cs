using AIUsageMonitor.Services;
using System.Diagnostics;
using System.Text.RegularExpressions;

if (args.Length == 2)
{
    SessionLog.Start(args[0]);
    SessionLog.Record(SessionEvent.NetworkOffline);
    SessionLog.Record(SessionEvent.RefreshDeferred, provider: AiProvider.Codex, elapsedMs: 125);
    SessionLog.Record(SessionEvent.NetworkRestored);
    SessionLog.RecordRefreshBatch(3, [true, false, true], busy: 0);
    SessionLog.RecordRefreshBatch(3, [true], busy: 1);
    SessionLog.RecordRefreshBatch(2, [], busy: 2);
    SessionLog.RecordRefreshBatch(2, [true, true], busy: 0);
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
    var batches = normal.Split('\n').Where(line => line.Contains("RefreshPartial") || line.Contains("RefreshFinished"))
        .Select(line => line[(line.IndexOf(' ') + 1)..].TrimEnd());
    if (!batches.SequenceEqual([
            "RefreshPartial completed=2/3 skipped=0 busy=0",
            "RefreshPartial completed=1/3 skipped=2 busy=1",
            "RefreshPartial completed=0/2 skipped=2 busy=2",
            "RefreshFinished completed=2/2 skipped=0 busy=0"
        ]))
        throw new Exception("Refresh result counts did not match the original selection.");
    Console.WriteLine("PASS failed, mixed, all-busy and fully completed refresh batches");
    Run("cap");
    var capped = File.ReadAllText(Directory.GetFiles(folder, "*.exit.log").Order().Last());
    if (capped.Length is < 262144 or > 263168 || !capped.Contains("TrayExit") || !capped.Contains("ProcessExit code=0"))
        throw new Exception("Routine timing logs bypassed the cap or suppressed shutdown events");
    Console.WriteLine("PASS bounded timings, independent Google and CLI outcomes, shutdown after log cap");
}
finally
{
    Directory.Delete(root, recursive: true);
}
