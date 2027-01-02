#if MAC_PERSONAL
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace AIUsageMonitor.Services;

// The caller holds the userdata lock throughout and publishes the private staging
// directory only after verification. No account contents or paths are logged here.
internal static class StorageTransfer
{
    private const string Lib = "/usr/lib/libSystem.B.dylib";
    private const int DirectoryType = 0x4000, Regular = 0x8000, Link = 0xa000;
    private const ushort PrivateDirectory = 0x1c0; // 0700
    private const ushort PrivateFile = 0x180; // 0600
    private const int ReadFlags = 0x21000004; // O_NOFOLLOW_ANY | O_CLOEXEC | O_NONBLOCK
    private const int DirectoryFlag = 0x00100000;

    // Darwin struct stat with 64-bit inodes on both supported Mac architectures.
    [StructLayout(LayoutKind.Explicit, Size = 144)]
    private struct Stat
    {
        [FieldOffset(0)] public int Device;
        [FieldOffset(4)] public ushort Mode;
        [FieldOffset(6)] public ushort Links;
        [FieldOffset(8)] public ulong Inode;
        [FieldOffset(16)] public uint Owner;
        [FieldOffset(48)] public long Modified;
        [FieldOffset(56)] public long Nanoseconds;
        [FieldOffset(64)] public long Changed;
        [FieldOffset(72)] public long ChangedNanoseconds;
        [FieldOffset(96)] public long Size;
        public readonly int Type => Mode & 0xf000;
    }

    [DllImport(Lib, EntryPoint = "open")]
    private static extern SafeFileHandle Open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);
    [DllImport(Lib, EntryPoint = "getuid")]
    private static extern uint UserId();
    [DllImport(Lib, EntryPoint = "mkdirat")]
    private static extern int MakeDirectory(SafeFileHandle parent, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, ushort mode);
    [DllImport(Lib, EntryPoint = "unlinkat")]
    private static extern int Unlink(SafeFileHandle parent, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int flags);
    [DllImport(Lib, EntryPoint = "acl_get_fd_np", SetLastError = true)]
    private static extern IntPtr GetAcl(SafeFileHandle file, int type);
    [DllImport(Lib, EntryPoint = "acl_free")]
    private static extern int FreeAcl(IntPtr acl);
    [DllImport(Lib, EntryPoint = "fstat")]
    private static extern int FStat(SafeFileHandle file, out Stat info);
    [DllImport(Lib, EntryPoint = "fstat$INODE64")]
    private static extern int FStatIntel(SafeFileHandle file, out Stat info);
    [DllImport(Lib, EntryPoint = "lstat")]
    private static extern int LStat([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out Stat info);
    [DllImport(Lib, EntryPoint = "lstat$INODE64")]
    private static extern int LStatIntel([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out Stat info);

    private static bool Intel => RuntimeInformation.ProcessArchitecture == Architecture.X64;
    private static IOException Invalid() => new("Storage tree is unavailable, unsafe or changed during transfer.");

    private static Stat Inspect(SafeFileHandle file)
    {
        if (file.IsInvalid || (Intel ? FStatIntel(file, out var info) : FStat(file, out info)) != 0 ||
            info.Owner != UserId()) throw Invalid();
        return info;
    }

    // A stale terminal reservation is reusable only as an empty, private
    // regular file. Never adopt a link to someone else's data.
    internal static (int Device, ulong Inode) InspectPrivateMarker(SafeFileHandle file)
    {
        var info = Inspect(file);
        if (info.Type != Regular || info.Links != 1 || info.Size != 0 ||
            (info.Mode & 0xfff) != PrivateFile) throw Invalid();
        return (info.Device, info.Inode);
    }

    internal static SafeFileHandle OpenDirectory(string path)
    {
        if (path.Contains('\0')) throw Invalid();
        var file = Open(path, ReadFlags | DirectoryFlag);
        if (!file.IsInvalid) return file;
        file.Dispose();
        throw Invalid();
    }

    internal static (uint Owner, uint Mode, long Device, ulong Inode) InspectDirectory(string directory)
    {
        using var file = OpenDirectory(directory);
        var info = Inspect(file);
        return (info.Owner, info.Mode, info.Device, info.Inode);
    }

    internal static void CreateDirectoryExclusive(string path)
    {
        // Pin the destination parent before creating anything, even for the empty stage.
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        using var parent = OpenDirectory(Path.GetDirectoryName(path) ?? throw Invalid());
        var name = Path.GetFileName(path);
        if (MakeDirectory(parent, name, PrivateDirectory) != 0) throw Invalid();
        try
        {
            using var file = OpenDirectory(path);
            if ((Inspect(file).Mode & 0xfff) != PrivateDirectory) throw Invalid();
            // On macOS an inherited ACL can grant access even when the mode is 0700.
            var acl = GetAcl(file, 0x100 /* ACL_TYPE_EXTENDED */);
            if (acl != IntPtr.Zero)
            {
                FreeAcl(acl);
                throw Invalid();
            }
            if (Marshal.GetLastPInvokeError() != 2 /* ENOENT: no extended ACL */) throw Invalid();
        }
        catch
        {
            Unlink(parent, name, 0x80 /* AT_REMOVEDIR: empty only */);
            throw;
        }
    }

    private readonly record struct Entry(Stat Info, string? Target)
    {
        public int PrivateMode => Info.Type switch
        {
            DirectoryType => PrivateDirectory,
            Regular => PrivateFile | (Info.Mode & (int)UnixFileMode.UserExecute),
            _ => 0
        };
    }

    internal static void Validate(string sourceUserData) => Scan(sourceUserData);

    private static OrderedDictionary<string, Entry> Scan(string root, bool requirePrivate = false)
    {
        // Parent directories must be created before their children.
        var tree = new OrderedDictionary<string, Entry>(StringComparer.Ordinal);
        var device = InspectDirectory(root).Device;

        void Visit(string path, string relative)
        {
            if ((Intel ? LStatIntel(path, out var info) : LStat(path, out info)) != 0 ||
                info.Device != device || info.Owner != UserId() ||
                info.Type is not (DirectoryType or Regular or Link) ||
                (info.Type != DirectoryType && info.Links != 1)) throw Invalid();
            var entry = new Entry(info, info.Type == Link ? CheckedLink(path, relative) : null);
            if (requirePrivate && info.Type != Link && (info.Mode & 0xfff) != entry.PrivateMode)
                throw Invalid();
            tree.Add(relative, entry);
            if (info.Type != DirectoryType) return;
            if (InspectDirectory(path).Inode != info.Inode) throw Invalid();
            foreach (var item in Directory.EnumerateFileSystemEntries(path))
                Visit(item, Path.Combine(relative, Path.GetFileName(item)));
        }

        Visit(root, "");
        if (!tree.TryGetValue("data", out var data) || data.Info.Type != DirectoryType) throw Invalid();
        return tree;
    }

    // Preserve only CLI-generated link forms. Inspect link text, never the target.
    private static string CheckedLink(string path, string relative)
    {
        var target = new FileInfo(path).LinkTarget ?? throw Invalid();
        var parts = relative.Split('/');
        if (parts is ["data", "codex-profiles", var id, "tmp", .., "apply_patch" or "applypatch"] &&
            Guid.TryParseExact(id, "N", out _) && Path.IsPathFullyQualified(target) &&
            Path.GetFileName(target) == "codex") return target;
        if (parts is ["data", "agy-profiles", var account, var generation, .., _] &&
            Guid.TryParseExact(account, "N", out _) && Guid.TryParseExact(generation, "N", out _) &&
            !Path.IsPathRooted(target))
        {
            // Only leading '..' can be resolved without traversing another symlink.
            int depth = parts.Length - 5;
            var suffix = target;
            while (suffix.StartsWith("../", StringComparison.Ordinal) && depth-- > 0) suffix = suffix[3..];
            if (!suffix.Split('/').Contains("..")) return target;
        }
        throw Invalid();
    }

    private static FileStream Reader(string path, Entry entry)
    {
        var file = Open(path, ReadFlags);
        try
        {
            if (!Inspect(file).Equals(entry.Info)) throw Invalid();
            return new FileStream(file, FileAccess.Read);
        }
        catch { file.Dispose(); throw; }
    }

    internal static void CopyVerified(string sourceUserData, string stagingUserData)
    {
        if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(sourceUserData));
        var stage = Path.GetFullPath(stagingUserData);
        if (stage.StartsWith(source + "/", StringComparison.OrdinalIgnoreCase)) throw Invalid();
        var original = Scan(source);
        foreach (var (relative, entry) in original)
        {
            var path = Path.Combine(stage, relative);
            if (entry.Info.Type == DirectoryType)
                CreateDirectoryExclusive(path);
            else if (entry.Target != null)
                File.CreateSymbolicLink(path, entry.Target);
            else
            {
                using var input = Reader(Path.Combine(source, relative), entry);
                using var output = new FileStream(path, new FileStreamOptions
                {
                    Mode = FileMode.CreateNew, Access = FileAccess.Write,
                    UnixCreateMode = (UnixFileMode)entry.PrivateMode
                });
                input.CopyTo(output);
                output.Flush(flushToDisk: true);
            }
        }

        var copied = Scan(stage, requirePrivate: true);
        if (copied.Count != original.Count) throw Invalid();
        foreach (var (relative, entry) in original)
        {
            if (!copied.TryGetValue(relative, out var other) || entry.Info.Type != other.Info.Type ||
                entry.PrivateMode != other.PrivateMode || entry.Target != other.Target) throw Invalid();
            if (entry.Info.Type != Regular) continue;
            using var input = Reader(Path.Combine(source, relative), entry);
            using var output = Reader(Path.Combine(stage, relative), other);
            if (input.Length != output.Length || !SHA256.HashData(input).AsSpan().SequenceEqual(SHA256.HashData(output)))
                throw Invalid();
        }
        var current = Scan(source);
        if (current.Count != original.Count || original.Any(e => !current.TryGetValue(e.Key, out var now) || now != e.Value))
            throw Invalid();
    }
}
#endif
