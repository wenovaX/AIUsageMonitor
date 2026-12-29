#if MAC_PERSONAL
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32.SafeHandles;

namespace AIUsageMonitor.Services;

internal sealed class StorageConflictException : IOException;
internal sealed class StorageBusyException : IOException;

internal sealed record StorageState(int Version, Guid Id, StorageLocation Current, StorageLocation? Pending = null);
[JsonSerializable(typeof(StorageState))]
internal partial class StorageJson : JsonSerializerContext;

// The selector stays in Application Support. No credential, account name or
// absolute portable path is written to it. A second process cannot race startup.
internal sealed class StorageSession : IDisposable
{
    private const string Lib = "/usr/lib/libSystem.B.dylib";
    private const string Marker = ".aiusage-id";
    private const string Locator = "storage-v1.json";
    private const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private readonly string _support, _bundle, _portable;
    private readonly SafeFileHandle _instance;
    private SafeFileHandle? _lease;
    private readonly StorageState _state;
    private readonly (long Device, ulong Inode, ulong DataInode) _identity;
    private bool _retired;
    private string Selector => Path.Combine(_support, Locator);
    internal StorageMode Mode => _state.Current.Mode;
    internal string UserDataDirectory { get; }
    internal string Resolve(StorageLocation location) => location.Resolve(_support, _portable);

    [DllImport(Lib, EntryPoint = "flock")]
    private static extern int Flock(SafeFileHandle file, int operation);

    [DllImport(Lib, EntryPoint = "renamex_np")]
    private static extern int Rename([MarshalAs(UnmanagedType.LPUTF8Str)] string source,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string target, uint flags);

    private static void MoveExclusive(string from, string to)
    {
        if (Rename(from, to, 4 /* RENAME_EXCL */) != 0) throw new IOException("Storage rename failed.");
    }

    private static void Lock(SafeFileHandle file, bool exclusive)
    {
        if (Flock(file, (exclusive ? 2 : 1) | 4 /* LOCK_NB */) != 0) throw new StorageBusyException();
    }

    internal StorageSession(string support, string bundle)
    {
        _support = Path.GetFullPath(support);
        _bundle = Path.GetFullPath(bundle);
        _portable = Path.GetDirectoryName(_bundle) ?? throw new InvalidDataException();
        Directory.CreateDirectory(_support, Private);
        CheckParent(_support);
        _instance = StorageTransfer.OpenDirectory(_support);
        try
        {
            Lock(_instance, true);
            _state = Load();
            UserDataDirectory = Resolve(_state.Current);
            _lease = StorageTransfer.OpenDirectory(UserDataDirectory);
            Lock(_lease, false);
            _identity = Verify(UserDataDirectory, _state.Id);
        }
        catch { Dispose(); throw; }
    }

    private static void CheckParent(string directory)
    {
        var parent = StorageTransfer.InspectDirectory(directory);
        if ((parent.Mode & 0x12) != 0) throw new IOException("Directory is writable by others.");
    }

    private static (long, ulong, ulong) Verify(string path, Guid id)
    {
        CheckParent(Path.GetDirectoryName(path)!);
        var root = StorageTransfer.InspectDirectory(path);
        if ((root.Mode & 0x3f) != 0) throw new IOException("Private storage required.");
        // Finder opens data directly. It can be replaced independently of its parent.
        var data = StorageTransfer.InspectDirectory(Path.Combine(path, "data"));
        if (data.Device != root.Device || ReadId(path) != id) throw new InvalidDataException();
        return (root.Device, root.Inode, data.Inode);
    }

    private static Guid ReadId(string path)
    {
        var marker = new FileInfo(Path.Combine(path, Marker));
        if (!marker.Exists || marker.Length != 32 || marker.LinkTarget != null ||
            !Guid.TryParseExact(File.ReadAllText(marker.FullName), "N", out var id) || id == Guid.Empty)
            throw new InvalidDataException();
        return id;
    }

    private static void WriteNew(string path, byte[] bytes)
    {
        using var file = new FileStream(path, new FileStreamOptions
        {
            Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None,
            UnixCreateMode = UnixFileMode.UserWrite | UnixFileMode.UserRead
        });
        file.Write(bytes);
        file.Flush(flushToDisk: true);
    }

    private void Save(StorageState state)
    {
        var tmp = Selector + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            WriteNew(tmp, JsonSerializer.SerializeToUtf8Bytes(state, StorageJson.Default.StorageState));
            File.Move(tmp, Selector, overwrite: true);
        }
        finally { File.Delete(tmp); }
    }

    private StorageState Load()
    {
        var file = new FileInfo(Selector);
        if (file.LinkTarget != null || Directory.Exists(Selector)) throw new InvalidDataException();
        if (!file.Exists)
        {
            // Only a first run (or an existing pre-selector install) can create a root.
            var location = new StorageLocation(StorageMode.Default);
            var root = Resolve(location);
            if (new DirectoryInfo(root).LinkTarget != null) throw new InvalidDataException();
            if (!Directory.Exists(root)) StorageTransfer.CreateDirectoryExclusive(root);
            var info = StorageTransfer.InspectDirectory(root);
            if ((info.Mode & 0x3f) != 0) throw new IOException("Private storage required.");
            var data = Path.Combine(root, "data");
            if (new DirectoryInfo(data).LinkTarget != null) throw new InvalidDataException();
            if (!Directory.Exists(data)) StorageTransfer.CreateDirectoryExclusive(data);
            var marker = Path.Combine(root, Marker);
            if (!File.Exists(marker)) WriteNew(marker, System.Text.Encoding.ASCII.GetBytes(Guid.NewGuid().ToString("N")));
            var initial = new StorageState(1, ReadId(root), location);
            Save(initial);
            return initial;
        }

        if (file.Length > 16384) throw new InvalidDataException();
        var state = JsonSerializer.Deserialize(File.ReadAllBytes(Selector), StorageJson.Default.StorageState);
        if (state is not { Version: 1, Current: not null } || state.Id == Guid.Empty) throw new InvalidDataException();
        if (state.Pending != null)
        {
            // Only an atomic same-device rename uses a pending selector. The same
            // tree is at one end or the other, even after forced termination.
            var from = Resolve(state.Current);
            var to = Resolve(state.Pending);
            if (Directory.Exists(from) == Directory.Exists(to)) throw new InvalidDataException();
            var use = Directory.Exists(from) ? state.Current : state.Pending;
            Verify(Resolve(use), state.Id);
            Save(state = state with { Current = use, Pending = null });
        }
        return state;
    }

    internal void RequireAvailable()
    {
        if (_retired || Verify(UserDataDirectory, _state.Id) != _identity)
            throw new IOException("Active storage changed.");
    }

    private static bool Within(string path, string root) =>
        path.Equals(root, StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    internal void Preflight(StorageLocation destination)
    {
        RequireAvailable();
        var target = Resolve(destination);
        var parent = Path.GetDirectoryName(target)!;
        if (Within(target, _bundle) || Within(_bundle, target) || Within(_support, target) ||
            Within(UserDataDirectory, target) || Within(target, UserDataDirectory) ||
            parent.Split(Path.DirectorySeparatorChar).Any(p => p.EndsWith(".app", StringComparison.OrdinalIgnoreCase)))
            throw new StorageConflictException();
        CheckParent(parent);
        if (Path.Exists(target) || new DirectoryInfo(target).LinkTarget != null) throw new StorageConflictException();
        // Probe writability before shutting down any running services.
        var probe = Path.Combine(parent, ".aiusage-check-" + Guid.NewGuid().ToString("N"));
        StorageTransfer.CreateDirectoryExclusive(probe);
        Directory.Delete(probe);
    }

    // Called only after all writers and CLI children have drained. The caller
    // restarts the app afterwards; existing service objects never change roots.
    internal bool Move(StorageLocation destination)
    {
        Preflight(destination);
        try
        {
            Lock(_lease!, true);
            RequireAvailable();
            StorageTransfer.Validate(UserDataDirectory);
            StorageAccounts.Validate(UserDataDirectory);
            var target = Resolve(destination);
            var parent = Path.GetDirectoryName(target)!;
            var next = _state with { Current = destination };
            if (StorageTransfer.InspectDirectory(parent).Device != _identity.Device)
                return CopyAcrossDevices(parent, target, next);
            Save(_state with { Pending = destination });
            bool moved = false;
            try
            {
                RequireAvailable();
                MoveExclusive(UserDataDirectory, target);
                moved = true;
                if (Verify(target, _state.Id) != _identity) throw new InvalidDataException();
                Save(next);
                _retired = true;
                return true;
            }
            catch
            {
                if (moved) MoveExclusive(target, UserDataDirectory);
                Save(_state);
                throw;
            }
        }
        finally { if (!_retired) Lock(_lease!, false); }
    }

    private bool CopyAcrossDevices(string parent, string target, StorageState next)
    {
        var stage = Path.Combine(parent, ".aiusage-move-" + Guid.NewGuid().ToString("N"));
        var copy = Path.Combine(stage, "userdata");
        StorageTransfer.CreateDirectoryExclusive(stage);
        try
        {
            StorageTransfer.CopyVerified(UserDataDirectory, copy);
            var copied = Verify(copy, _state.Id);
            RequireAvailable();
            MoveExclusive(copy, target);
            try
            {
                if (Verify(target, _state.Id) != copied) throw new InvalidDataException();
                Save(next);
                _retired = true;
            }
            catch
            {
                MoveExclusive(target, copy);
                throw;
            }
        }
        finally
        {
            try { Directory.Delete(stage, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        // Source removal is deliberately after publishing the verified destination.
        // Cleanup failure leaves a complete old copy and never reverts the selection.
        try
        {
            if (Verify(UserDataDirectory, _state.Id) != _identity) return false;
            Directory.Delete(UserDataDirectory, recursive: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { return false; }
    }

    // Losing the selector makes Load() adopt a pre-existing default installation.
    // A copy interrupted after committing a different volume can leave one behind.
    // Never erase the active store or adopt that copy until the conflict is resolved.
    internal void CheckResetDestination()
    {
        var fallback = Resolve(new(StorageMode.Default));
        if (fallback != UserDataDirectory) RequireAbsent(fallback);
    }

    internal static void RequireAbsent(string path)
    {
        // Exists() also returns false on access errors. Fail closed on anything
        // except a missing entry, including files and dangling symbolic links.
        try { _ = File.GetAttributes(path); }
        catch (FileNotFoundException) { return; }
        throw new StorageConflictException();
    }

    internal void BeginReset()
    {
        RequireAvailable();
        try
        {
            Lock(_lease!, true);
            RequireAvailable();
            CheckResetDestination();
        }
        catch
        {
            Lock(_lease!, false);
            throw;
        }
    }

    internal void ForgetAfterReset()
    {
        RequireAbsent(UserDataDirectory);
        CheckResetDestination();
        _retired = true;
        File.Delete(Selector);
    }

    public void Dispose()
    {
        _retired = true;
        _lease?.Dispose();
        _instance.Dispose();
    }
}
#endif
