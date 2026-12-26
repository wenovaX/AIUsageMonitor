using AIUsageMonitor.Services;
using System.Diagnostics;
using System.Text.RegularExpressions;

if (args.Length == 2)
{
    SessionLog.Start(args[0]);
    SessionLog.Record(SessionEvent.NetworkOffline);
    SessionLog.Record(SessionEvent.RefreshDeferred, provider: AiProvider.Codex, elapsedMs: 125);
    SessionLog.Record(SessionEvent.NetworkRestored);
    SessionLog.Record(SessionEvent.RefreshPartial, total: 3, completed: 2);
    if (args[1] == "fault")
    {
        try { throw new InvalidOperationException(@"private@example.invalid C:\Users\private token=fake"); }
        catch (Exception e) { SessionLog.Record(SessionEvent.WinUiUnhandled, e); }
    }
    else SessionLog.Record(SessionEvent.TrayExit);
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
        Regex.IsMatch(fault, @"private|example|Users|token|fake|\.cs|Exception|@" ) ||
        !normal.Contains("RefreshDeferred provider=Codex ms=125") ||
        !normal.Contains("RefreshPartial completed=2/3") ||
        !normal.Contains("TrayExit") || !normal.Contains("ProcessExit code=0") ||
        Directory.GetFiles(folder, "*.unknown.log").Length != 1 ||
        !File.Exists(Path.Combine(folder, "run-unrelated.active.log")) ||
        Directory.GetFiles(folder).Length != 11)
        throw new Exception("Session privacy, exit status or retention failed");
    Console.WriteLine("PASS privacy, managed fault, exit, interrupted run, rotation");
}
finally
{
    Directory.Delete(root, recursive: true);
}
