using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using AIUsageMonitor.PlatformAbstractions;
using Microsoft.Win32.SafeHandles;

namespace AIUsageMonitor.PlatformImplementations;

internal sealed class WindowsCliPlatform : ICliPlatform
{
    public string CodexMissingKey => "errors.codex_cli_missing";
    public bool AllowsSharedAgyLogin => true;

    public string? FindExecutable(CliTool tool) => tool switch
    {
        CliTool.Codex => FindCodex(),
        CliTool.Antigravity => FindAntigravity(),
        _ => throw new ArgumentOutOfRangeException(nameof(tool))
    };

    public void ConfigureProcess(CliTool tool, ProcessStartInfo start, string? profile)
    {
        // Leave the legacy, read-only shared agy probe alone. A linked account
        // uses its own Windows profile, including libraries that ignore HOME.
        if (profile == null) return;
        // Do not pass another provider's credentials to a CLI or its child tools.
        foreach (var key in InheritedProfiles) start.Environment.Remove(key);
        if (tool != CliTool.Antigravity) return;
        var home = Path.GetFullPath(profile);
        var drive = Path.GetPathRoot(home)!.TrimEnd(Path.DirectorySeparatorChar);
        start.Environment["USERPROFILE"] = home;
        start.Environment["HOMEDRIVE"] = drive;
        start.Environment["HOMEPATH"] = home[drive.Length..];
        var appData = Path.Combine(home, "AppData");
        start.Environment["APPDATA"] = Path.Combine(appData, "Roaming");
        start.Environment["LOCALAPPDATA"] = Path.Combine(appData, "Local");
        start.Environment["XDG_STATE_HOME"] = Path.Combine(home, ".local", "state");
    }

    private static readonly string[] InheritedProfiles =
    [
        "GEMINI_API_KEY", "GOOGLE_API_KEY", "AGY_ADC_AUTH", "GOOGLE_APPLICATION_CREDENTIALS",
        "GOOGLE_CLOUD_PROJECT", "GOOGLE_CLOUD_QUOTA_PROJECT", "CLOUDSDK_CONFIG",
        "CLOUDSDK_AUTH_ACCESS_TOKEN", "GOOGLE_OAUTH_ACCESS_TOKEN", "GEMINI_CLI_HOME",
        "AGY_HOME", "AGY_CLI_HOME", "CODEX_HOME", "CODEX_SQLITE_HOME",
        "CODEX_API_KEY", "OPENAI_API_KEY", "AIDECK_OPENAI_API_KEY", "CODEX_ACCESS_TOKEN"
    ];

    public void CreateProfileDirectory(CliTool tool, string path)
    {
        if (tool is not (CliTool.Codex or CliTool.Antigravity)) throw new ArgumentOutOfRangeException(nameof(tool));
        if (!Path.IsPathFullyQualified(path)) throw new ArgumentException("CLI profiles must be absolute.");
        if (new DirectoryInfo(path).LinkTarget != null) throw new IOException("Unexpected CLI profile link.");
        Directory.CreateDirectory(path);
    }

    // A CLI's working-directory handle may linger briefly after process exit.
    public bool IsProfileBusy(IOException error) => (error.HResult & 0xffff) is 32 or 33 or 145;

    private static string? FindCodex()
    {
        var standalone = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs", "OpenAI", "Codex", "bin", "codex.exe");
        if (File.Exists(standalone))
            return standalone;

        foreach (var entry in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            var path = entry.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(path))
                continue;
            var executable = Path.Combine(path, "codex.exe");
            if (File.Exists(executable))
                return executable;
        }

#if WINDOWS
        try
        {
            var packages = new global::Windows.Management.Deployment.PackageManager();
            foreach (var package in packages.FindPackagesForUser("", "OpenAI.Codex_2p2nqsd0c76g0"))
            {
                var executable = Path.Combine(package.InstalledLocation.Path, "app", "resources", "codex.exe");
                if (File.Exists(executable))
                    return executable;
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            // The native CLI can still be installed separately.
        }
#endif
        return null;
    }

    private static string? FindAntigravity()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string[] knownDirectories =
        [
            Path.Combine(local, "agy", "bin"),
            Path.Combine(profile, ".gemini", "bin"),
            Path.Combine(local, "Microsoft", "WinGet", "Links"),
            Path.Combine(programFiles, "Google", "antigravity-cli")
        ];
        return FindAntigravity(HostDirectory(Environment.ProcessPath, AppContext.BaseDirectory),
            knownDirectories, PathDirectories());
    }

    // WinAppSDK extracts the managed app alongside its native dependencies.
    // The portable CLI stays beside the original executable, outside that folder.
    internal static string HostDirectory(string? processPath, string baseDirectory) =>
        !string.IsNullOrEmpty(processPath) && Path.IsPathFullyQualified(processPath)
            ? Path.GetDirectoryName(processPath) ?? baseDirectory : baseDirectory;

    internal static string? FindAntigravity(string appDirectory, IEnumerable<string> knownDirectories,
        IEnumerable<string> searchPath)
    {
        // Never resolve a relative candidate against the current working directory.
        string? neighbor = Path.IsPathFullyQualified(appDirectory)
            ? Path.GetFullPath(Path.Combine(appDirectory, "agy.exe")) : null;
        foreach (string directory in knownDirectories.Append(appDirectory).Concat(searchPath))
        {
            if (!Path.IsPathFullyQualified(directory))
                continue;
            var candidate = Path.Combine(directory, "agy.exe");
            if (!File.Exists(candidate))
                continue;
            // A duplicate PATH entry must not bypass the portable copy's signature check.
            if (neighbor != null && string.Equals(Path.GetFullPath(candidate), neighbor, StringComparison.OrdinalIgnoreCase) &&
                !SignedCli.IsTrusted(neighbor, "Google LLC"))
                continue;
            return candidate;
        }
        return null;
    }

    private static IEnumerable<string> PathDirectories()
    {
        foreach (var scope in new[] { EnvironmentVariableTarget.Process, EnvironmentVariableTarget.User, EnvironmentVariableTarget.Machine })
        {
            var path = Environment.GetEnvironmentVariable("Path", scope) ?? "";
            foreach (string entry in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
                yield return Environment.ExpandEnvironmentVariables(entry.Trim().Trim('"'));
        }
    }

#if WINDOWS_PROJECTS
    // API credentials may only reach the expected publisher, including PATH installs.
    // Keep the image read-locked through CreateProcess so it cannot be replaced
    // between the signature check and the final handoff.
    internal static SafeFileHandle LockTrustedAgy(string path) => LockSignedCli(path, "agy.exe", "Google LLC");
    internal static SafeFileHandle LockTrustedCodex(string path) => LockSignedCli(path, "codex.exe", "OpenAI OpCo, LLC");

    private static SafeFileHandle LockSignedCli(string path, string fileName, string publisher)
    {
        if (!Path.IsPathFullyQualified(path) ||
            !Path.GetFileName(path).Equals(fileName, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Invalid CLI executable.");
        var image = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (!SignedCli.IsTrusted(path, publisher)) throw new InvalidDataException("Untrusted CLI executable.");
            return image;
        }
        catch
        {
            image.Dispose();
            throw;
        }
    }
#endif

    private static class SignedCli
    {
#if MACCATALYST
        // The common CLI adapter assembly is also linked into the Mac app.
        public static bool IsTrusted(string path, string publisher) => false;
#else
        private static readonly object Gate = new();
        private static readonly Dictionary<string, (FileId Id, long Changed, long Modified, long Length, long CheckedAt, bool Trusted)> Cache = new();

        public static bool IsTrusted(string path, string publisher)
        {
            if (!OperatingSystem.IsWindows()) return false;
            try
            {
                lock (Gate)
                {
                    if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return false;
                    using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                    // Checking a large CLI for every account is expensive. Key by the opened file,
                    // including NTFS change time, and never keep the executable locked across probes.
                    if (!GetFileInformationByHandleEx(file, 0, out BasicInfo info, (uint)Marshal.SizeOf<BasicInfo>()) ||
                        !GetFileInformationByHandleEx(file, 18, out FileId id, (uint)Marshal.SizeOf<FileId>()))
                        return Verify(path, file, publisher);
                    long length = RandomAccess.GetLength(file);
                    long now = Environment.TickCount64;
                    if (Cache.TryGetValue(publisher, out var last) && last.Id == id && last.Changed == info.Changed &&
                        last.Modified == info.Modified && last.Length == length && now - last.CheckedAt < 60_000)
                        return last.Trusted;

                    bool trusted = Verify(path, file, publisher);
                    Cache[publisher] = (id, info.Changed, info.Modified, length, now, trusted);
                    return trusted;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException
                or DllNotFoundException or EntryPointNotFoundException)
            {
                return false;
            }
        }

        private static bool Verify(string path, SafeFileHandle handle, string publisher)
        {
            // WINTRUST_ACTION_GENERIC_VERIFY_V2 validates the file digest and the signing chain.
            // Read the publisher from that same verified chain, never from executable metadata.
            Guid policy = new("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");
            var file = new TrustFile { Size = (uint)Marshal.SizeOf<TrustFile>(), Handle = handle.DangerousGetHandle() };
            var trust = new TrustData
            {
                Size = (uint)Marshal.SizeOf<TrustData>(), Ui = 2, Choice = 1, Action = 1,
                Flags = 0x1000 | 0x2000 // Cache-only URL retrieval, disable MD2/MD4
            };
            try
            {
                file.Path = Marshal.StringToCoTaskMemUni(path);
                trust.File = Marshal.AllocHGlobal((int)file.Size);
                Marshal.StructureToPtr(file, trust.File, false);
                if (WinVerifyTrust(-1, ref policy, ref trust) != 0 || trust.State == 0) return false;
                var provider = WTHelperProvDataFromStateData(trust.State);
                var signer = provider == 0 ? 0 : WTHelperGetProvSignerFromChain(provider, 0, 0, 0);
                var leaf = signer == 0 ? 0 : WTHelperGetProvCertFromChain(signer, 0);
                // CRYPT_PROVIDER_CERT starts with DWORD cbStruct followed by aligned PCCERT_CONTEXT.
                var context = leaf == 0 ? 0 : Marshal.ReadIntPtr(leaf, nint.Size);
                if (context == 0) return false;
                using var certificate = new X509Certificate2(context);
                var subject = certificate.SubjectName.EnumerateRelativeDistinguishedNames();
                bool Matches(string oid) => subject.Any(rdn => !rdn.HasMultipleElements &&
                    rdn.GetSingleElementType().Value == oid && rdn.GetSingleElementValue() == publisher);
                return Matches("2.5.4.3") && Matches("2.5.4.10"); // Common name and organization
            }
            finally
            {
                if (trust.State != 0)
                {
                    trust.Action = 2; // WTD_STATEACTION_CLOSE
                    WinVerifyTrust(-1, ref policy, ref trust);
                }
                Marshal.FreeHGlobal(trust.File);
                Marshal.FreeCoTaskMem(file.Path);
                GC.KeepAlive(handle);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BasicInfo { public long Creation, Access, Modified, Changed; public uint Attributes; }
        [StructLayout(LayoutKind.Sequential)]
        private readonly record struct FileId(ulong Volume, Guid Id);
        [StructLayout(LayoutKind.Sequential)]
        private struct TrustFile { public uint Size; public nint Path, Handle, Subject; }
        [StructLayout(LayoutKind.Sequential)]
        private struct TrustData
        {
            public uint Size;
            public nint Callbacks, Sip;
            public uint Ui, Revocation, Choice;
            public nint File;
            public uint Action;
            public nint State, Url;
            public uint Flags, Context;
            public nint Signature;
        }

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("kernel32.dll", ExactSpelling = true)]
        private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int kind, out BasicInfo info, uint size);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("kernel32.dll", ExactSpelling = true)]
        private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int kind, out FileId id, uint size);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("wintrust.dll", ExactSpelling = true)]
        private static extern int WinVerifyTrust(nint window, ref Guid policy, ref TrustData trust);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("wintrust.dll", ExactSpelling = true)]
        private static extern nint WTHelperProvDataFromStateData(nint state);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("wintrust.dll", ExactSpelling = true)]
        private static extern nint WTHelperGetProvSignerFromChain(nint provider, uint index, int counterSigner, uint counterIndex);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("wintrust.dll", ExactSpelling = true)]
        private static extern nint WTHelperGetProvCertFromChain(nint signer, uint index);
#endif
    }
}
