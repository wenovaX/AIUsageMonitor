using System.Diagnostics;

namespace AIUsageMonitor.PlatformAbstractions;

internal enum CliTool { Codex, Antigravity }

// OS policy for background tools. Neither account identity nor command arguments
// belong to the OS, and a new process always gets its own environment.
internal interface ICliPlatform
{
    string? FindExecutable(CliTool tool);
    string CodexMissingKey { get; }
    bool AllowsSharedAgyLogin { get; }
    void ConfigureProcess(CliTool tool, ProcessStartInfo start, string? profile);
    void CreateProfileDirectory(CliTool tool, string path);
    bool IsProfileBusy(IOException error);
}
