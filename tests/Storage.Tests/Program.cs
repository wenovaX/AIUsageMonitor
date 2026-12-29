using AIUsageMonitor.Services;
using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;

[assembly: SupportedOSPlatform("macos")]

CheckBoundaries();
if (!OperatingSystem.IsMacOS())
{
    Console.WriteLine("SKIP Personal storage requires the Darwin file and lock APIs.");
    return;
}

[DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "flock")]
static extern int Lock(SafeFileHandle fd, int operation);

[DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "link")]
static extern int Link(string source, string target);

static void Check(bool success, string description)
{
    if (!success) throw new Exception(description);
}

static void Reject<T>(Action action) where T : Exception
{
    try { action(); }
    catch (T) { return; }
    throw new Exception($"Expected {typeof(T).Name}.");
}

static void Run(string description, Action<Fixture> test)
{
    using var fixture = new Fixture();
    test(fixture);
    Console.WriteLine("PASS " + description);
}

static void CheckBoundaries()
{
    var parent = Path.Combine(AppContext.BaseDirectory, "Example");
    var store = Path.Combine(parent, "userdata");
    var workspaces = Path.Combine(AppContext.BaseDirectory, "Workspaces");
    var managed = Path.Combine(workspaces, "Account", "Project");
    bool Allowed(string path, bool isManaged = false) => ProjectFolderPolicy.Allows(path, isManaged, workspaces, store);
    Check(!Allowed(store) && !Allowed(parent) && !Allowed(Path.Combine(parent, "child", "..")) &&
        !Allowed(Path.Combine(store, "data")) && !Allowed(Path.GetPathRoot(parent)!), "Storage overlap");
    Check(!Allowed(parent.ToUpperInvariant() + Path.DirectorySeparatorChar) &&
        Allowed(store + "-work") && Allowed(Path.Combine(parent, "Project")), "Folder boundary");
    Check(Allowed(managed, true) && !Allowed(managed) && !Allowed(workspaces, true) &&
        !Allowed(store + "-work", true), "Managed workspace boundary");
    Check(!ProjectFolderPolicy.Allows(managed, true, workspaces, store, Path.Combine(managed, "userdata")),
        "Storage moved inside a managed project");
    StorageSession.RequireAbsent(Path.Combine(AppContext.BaseDirectory, Guid.NewGuid().ToString("N")));
    Reject<StorageConflictException>(() => StorageSession.RequireAbsent(AppContext.BaseDirectory));
    Console.WriteLine("PASS project and storage boundaries, managed folders and reset guard");
}

Run("pre-selector installation, Portable relocation and Custom round trip", f =>
{
    // Seed a real directory structure before the first storage selector exists.
    f.Seed();
    using (var s = f.Open())
    {
        Check(s.Mode == StorageMode.Default && s.UserDataDirectory == f.Default, "Default root");
        Check(s.Move(f.Portable), "Incomplete move");
        Reject<IOException>(s.RequireAvailable);
    }
    Check(!Directory.Exists(f.Default) && !File.ReadAllText(f.Selector).Contains(f.Root), "Portable selector pinned a path");
    Directory.Move(f.PortableParent, f.PortableParent + "-moved");
    f.PortableParent += "-moved";
    using (var s = f.Open())
    {
        Check(s.Mode == StorageMode.Portable && s.UserDataDirectory == f.PortableRoot, "Bundle relocation");
        f.VerifyData(s.UserDataDirectory);
        Check(s.Move(f.Custom), "Custom move");
    }
    using (var s = f.Open())
    {
        Check(s.Mode == StorageMode.Custom && s.UserDataDirectory == f.CustomRoot, "Custom parent");
        f.VerifyData(s.UserDataDirectory);
        Check(s.Move(new(StorageMode.Default)), "Default move");
    }
    using var restored = f.Open();
    Check(restored.Mode == StorageMode.Default && !Directory.Exists(f.CustomRoot), "Restored selection");
    f.VerifyData(restored.UserDataDirectory);
});

Run("disconnected custom directory never creates fallback data", f =>
{
    using (var s = f.Open()) Check(s.Move(f.Custom), "Move");
    string detached = f.CustomParent + "-detached";
    Directory.Move(f.CustomParent, detached);
    Reject<IOException>(() => f.Open().Dispose());
    Check(!Directory.Exists(f.Default) && !Directory.Exists(f.CustomParent), "Fallback created");
    Directory.Move(detached, f.CustomParent);
    using var reconnected = f.Open();
    reconnected.RequireAvailable();
});

Run("a replaced store is rejected even when its marker matches", f =>
{
    f.Seed();
    using var s = f.Open();
    string original = Path.Combine(f.Root, "detached");
    Directory.Move(f.Default, original);
    Reject<IOException>(s.RequireAvailable);
    StorageTransfer.CopyVerified(original, f.Default);
    Reject<IOException>(s.RequireAvailable);
    Reject<IOException>(() => s.Move(f.Portable));
    Check(!Directory.Exists(f.PortableRoot), "Replaced root was published");
    f.VerifyData(original);
});

Run("replacing only data blocks writes, reset and migration", f =>
{
    f.Seed();
    using var s = f.Open();
    var data = Path.Combine(f.Default, "data");
    var original = Path.Combine(f.Root, "original-data");
    Directory.Move(data, original);
    Directory.CreateDirectory(data);
    var sentinel = Path.Combine(data, "keep");
    File.WriteAllText(sentinel, "untouched");
    Reject<IOException>(s.RequireAvailable);
    Reject<IOException>(s.BeginReset);
    Reject<IOException>(() => s.Move(f.Portable));
    Check(!Directory.Exists(f.PortableRoot) && File.ReadAllText(sentinel) == "untouched", "Replaced data changed");
    Directory.Delete(data, recursive: true);
    Directory.Move(original, data);
    s.RequireAvailable();
    f.VerifyData(f.Default);
});

Run("malformed selector, unexpected mode and wrong store marker fail closed", f =>
{
    using (var s = f.Open()) Check(s.Move(f.Custom), "Move");
    var valid = f.State;
    File.WriteAllText(f.Selector, "{");
    Reject<JsonException>(() => f.Open().Dispose());
    foreach (var state in new[] {
        valid with { Version = 9 }, valid with { Id = Guid.Empty },
        valid with { Current = new((StorageMode)99) },
        valid with { Current = new(StorageMode.Custom, "relative") },
        valid with { Current = new(StorageMode.Portable, f.CustomParent) }
    })
    {
        f.State = state;
        Reject<InvalidDataException>(() => f.Open().Dispose());
    }
    f.State = valid;
    var marker = Path.Combine(f.CustomRoot, ".aiusage-id");
    File.WriteAllText(marker, Guid.NewGuid().ToString("N"));
    Reject<InvalidDataException>(() => f.Open().Dispose());
    File.Delete(marker);
    Reject<InvalidDataException>(() => f.Open().Dispose());
    Check(!Directory.Exists(f.Default) && !File.Exists(marker), "Store silently reset");
});

Run("occupied, nested, redirected and bundle destinations preserve both sides", f =>
{
    f.Seed();
    using var s = f.Open();
    Directory.CreateDirectory(f.CustomRoot);
    string sentinel = Path.Combine(f.CustomRoot, "keep");
    File.WriteAllText(sentinel, "original");
    Reject<StorageConflictException>(() => s.Move(f.Custom));
    Reject<StorageConflictException>(() => s.Preflight(new(StorageMode.Custom, f.Default)));
    Reject<StorageConflictException>(() => s.Preflight(new(StorageMode.Custom, f.Bundle)));
    Directory.CreateSymbolicLink(f.PortableRoot, f.CustomRoot);
    Reject<StorageConflictException>(() => s.Move(f.Portable));
    string alias = Path.Combine(f.Root, "alias");
    Directory.CreateSymbolicLink(alias, f.CustomParent);
    Reject<IOException>(() => s.Preflight(new(StorageMode.Custom, alias)));
    Check(File.ReadAllText(sentinel) == "original" && f.State.Pending == null, "Unexpected write");
    f.VerifyData(f.Default);
});

Run("recovery of interrupted rename before and after the filesystem change", f =>
{
    f.Seed();
    f.Open().Dispose();
    var pending = f.State with { Pending = f.Portable };
    f.State = pending;
    using (var s = f.Open())
        Check(s.Mode == StorageMode.Default && f.State.Pending == null, "Old root recovery");
    f.State = pending;
    Directory.Move(f.Default, f.PortableRoot);
    using (var s = f.Open())
    {
        Check(s.Mode == StorageMode.Portable && f.State.Pending == null, "New root recovery");
        f.VerifyData(s.UserDataDirectory);
    }
    f.State = pending;
    Directory.CreateDirectory(f.Default);
    Reject<InvalidDataException>(() => f.Open().Dispose());
    Check(f.State == pending, "Ambiguous selection rewritten");
    Directory.Delete(f.Default);
    Directory.Move(f.PortableRoot, f.CustomRoot);
    Reject<InvalidDataException>(() => f.Open().Dispose());
    Check(f.State == pending, "Missing stores reset");
});

Run("duplicate app and active Terminal session block migration and reset", f =>
{
    using var s = f.Open();
    Reject<StorageBusyException>(() => f.Open().Dispose());
    using (var terminal = StorageTransfer.OpenDirectory(f.Default))
    {
        Check(Lock(terminal, 1 | 4) == 0, "Shared Terminal lock");
        Reject<StorageBusyException>(() => s.Move(f.Custom));
        Reject<StorageBusyException>(s.BeginReset);
        Check(!Directory.Exists(f.CustomRoot) && f.State.Pending == null, "Moved a live home");
    }
    Check(s.Move(f.Custom), "Lock did not release");
});

Run("shared, missing or malformed profile references and pending cleanup block migration", f =>
{
    f.Seed();
    using var s = f.Open();
    var accounts = Path.Combine(f.Default, "data", "codex_accounts.json");
    var valid = File.ReadAllText(accounts);
    File.WriteAllText(accounts, valid.Replace(f.Second.ToString(), f.First.ToString()));
    Reject<InvalidDataException>(() => s.Move(f.Portable));
    File.WriteAllText(accounts, valid);
    string auth = f.Auth(f.Default, f.First);
    File.Delete(auth);
    Reject<InvalidDataException>(() => s.Move(f.Portable));
    File.WriteAllText(auth, "first");
    string marker = Path.Combine(f.Agy(f.Default), "current");
    File.WriteAllText(marker, Guid.NewGuid().ToString("N"));
    Reject<InvalidDataException>(() => s.Move(f.Portable));
    File.WriteAllText(marker, f.Generation.ToString("N"));
    string receipt = Path.Combine(f.Default, "data", $"cleanup-{Guid.NewGuid():N}.json");
    File.WriteAllText(receipt, "{}");
    Reject<InvalidDataException>(() => s.Move(f.Portable));
    File.Delete(receipt);
    Check(f.State.Pending == null && !Directory.Exists(f.PortableRoot), "Invalid selection published");
    f.VerifyData(f.Default);
});

Run("verified copy preserves private files, executability and permitted CLI aliases", f =>
{
    f.Seed();
    using var s = f.Open();
    string tmp = Path.Combine(Path.GetDirectoryName(f.Auth(f.Default, f.First))!, "tmp");
    Directory.CreateDirectory(tmp);
    string alias = Path.Combine(tmp, "apply_patch");
    string binary = Path.Combine(f.Root, "codex");
    File.CreateSymbolicLink(alias, binary);
    string agy = Path.Combine(f.Agy(f.Default), f.Generation.ToString("N"));
    File.CreateSymbolicLink(Path.Combine(agy, "link"), "fixture");
    string script = Path.Combine(f.Default, "script");
    File.WriteAllText(script, "test");
    File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserExecute);
    // Exercise the cross-device copy-and-verify implementation without a second disk.
    StorageTransfer.CopyVerified(f.Default, f.CustomRoot);
    f.VerifyData(f.CustomRoot);
    f.VerifyData(f.Default);
    Check(new FileInfo(alias.Replace(f.Default, f.CustomRoot)).LinkTarget == binary, "Codex link");
    Check(new FileInfo(Path.Combine(agy.Replace(f.Default, f.CustomRoot), "link")).LinkTarget == "fixture", "agy link");
    Check(File.GetUnixFileMode(f.Auth(f.CustomRoot, f.First)) == (UnixFileMode.UserRead | UnixFileMode.UserWrite), "Credential mode");
    Check((File.GetUnixFileMode(Path.Combine(f.CustomRoot, "script")) & UnixFileMode.UserExecute) != 0, "Executable mode");
    File.WriteAllText(f.Auth(f.CustomRoot, f.First), "copy-only");
    f.VerifyData(f.Default);
});

Run("cross-profile links, hard links and escaping relative links are rejected before staging", f =>
{
    f.Seed();
    using var s = f.Open();
    string auth = f.Auth(f.Default, f.First);
    string other = f.Auth(f.Default, f.Second);
    File.Delete(auth);
    File.CreateSymbolicLink(auth, other);
    Reject<IOException>(() => StorageTransfer.CopyVerified(f.Default, f.CustomRoot));
    Reject<IOException>(() => s.Move(f.Portable));
    File.Delete(auth);
    Check(Link(other, auth) == 0, "Hard link setup");
    Reject<IOException>(() => StorageTransfer.CopyVerified(f.Default, f.CustomRoot));
    File.Delete(auth);
    File.WriteAllText(auth, "first");
    string generation = Path.Combine(f.Agy(f.Default), f.Generation.ToString("N"));
    File.CreateSymbolicLink(Path.Combine(generation, "escape"), "../current");
    Reject<IOException>(() => StorageTransfer.CopyVerified(f.Default, f.CustomRoot));
    Check(!Directory.Exists(f.CustomRoot) && !Directory.Exists(f.PortableRoot), "Unsafe tree published");
});

Run("reset cannot reactivate a stale default copy from a cross-volume move", f =>
{
    f.Seed();
    using (var s = f.Open()) Check(s.Move(f.Custom), "Move");
    var selected = f.State;
    // Copy the same account profiles back to simulate failed source removal.
    StorageTransfer.CopyVerified(f.CustomRoot, f.Default);
    using (var s = f.Open())
    {
        Reject<StorageConflictException>(s.CheckResetDestination);
        Reject<StorageConflictException>(s.BeginReset);
        Check(f.State == selected, "Reset changed the active store");
        f.VerifyData(f.CustomRoot);
        f.VerifyData(f.Default);
    }
    using var reopened = f.Open();
    Check(reopened.Mode == StorageMode.Custom, "Reset selected the stale copy");
});

Run("reset rechecks the fallback before removing the selector", f =>
{
    using (var s = f.Open()) Check(s.Move(f.Portable), "Move");
    using var active = f.Open();
    active.BeginReset();
    Directory.Delete(active.UserDataDirectory, recursive: true);
    f.Seed();
    Reject<StorageConflictException>(active.ForgetAfterReset);
    Check(f.State.Current == f.Portable, "Reset exposed a new default installation");
    f.VerifyData(f.Default);
});

Run("explicit reset removes the selector only after userdata is gone", f =>
{
    using (var s = f.Open()) Check(s.Move(f.Custom), "Move");
    using (var s = f.Open())
    {
        s.BeginReset();
        Reject<IOException>(s.ForgetAfterReset);
        Check(File.Exists(f.Selector), "Forgot active location");
        Directory.Delete(s.UserDataDirectory, recursive: true);
        s.ForgetAfterReset();
    }
    Check(!File.Exists(f.Selector) && Directory.Exists(f.CustomParent), "Reset deleted unrelated parent");
    using var fresh = f.Open();
    Check(fresh.Mode == StorageMode.Default, "Reset did not restore default");
});

sealed class Fixture : IDisposable
{
    private const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    public string Root { get; }
    public string PortableParent { get; set; }
    public string Bundle => Path.Combine(PortableParent, "Fixture.app");
    public string CustomParent => Path.Combine(Root, "한글 folder");
    private string Support => Path.Combine(Root, "Support");
    public string Default => Path.Combine(Support, "userdata");
    public string PortableRoot => Path.Combine(PortableParent, "userdata");
    public string CustomRoot => Path.Combine(CustomParent, "userdata");
    public string Selector => Path.Combine(Support, "storage-v1.json");
    public StorageLocation Portable => new(StorageMode.Portable);
    public StorageLocation Custom => new(StorageMode.Custom, CustomParent);
    public StorageState State
    {
        get => JsonSerializer.Deserialize(File.ReadAllBytes(Selector), StorageJson.Default.StorageState)!;
        set => File.WriteAllBytes(Selector, JsonSerializer.SerializeToUtf8Bytes(value, StorageJson.Default.StorageState));
    }
    public Guid First { get; } = Guid.NewGuid();
    public Guid Second { get; } = Guid.NewGuid();
    private readonly Guid _account = Guid.NewGuid();
    public Guid Generation { get; } = Guid.NewGuid();
    public string Agy(string dir) => Path.Combine(dir, "data", "agy-profiles", _account.ToString("N"));
    public string Auth(string dir, Guid id) => Path.Combine(dir, "data", "codex-profiles", id.ToString("N"), "auth.json");

    public Fixture()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && dir.Name != "msbuild") dir = dir.Parent;
        if (dir?.Parent is not { Name: "temp", Parent.Name: "build" } temp)
            throw new InvalidOperationException("Use the tests build lane.");
        Root = Path.Combine(temp.FullName, "work", "storage-fixtures", Guid.NewGuid().ToString("N"));
        PortableParent = Path.Combine(Root, "Portable");
        Directory.CreateDirectory(Bundle, Private);
        Directory.CreateDirectory(CustomParent, Private);
    }

    public StorageSession Open() => new(Support, Bundle);

    public void Seed()
    {
        Directory.CreateDirectory(Default, Private);
        foreach (var id in new[] { First, Second })
        {
            string auth = Auth(Default, id);
            Directory.CreateDirectory(Path.GetDirectoryName(auth)!, Private);
            File.WriteAllText(auth, id == First ? "first" : "second");
        }
        File.WriteAllText(Path.Combine(Default, "data", "codex_accounts.json"),
            JsonSerializer.Serialize(new[] { First, Second }.Select(id => new { id = Guid.NewGuid(), CliProfileId = id })));
        File.WriteAllText(Path.Combine(Default, "data", "accounts.json"),
            JsonSerializer.Serialize(new[] { new { id = _account } }));
        string generation = Path.Combine(Agy(Default), Generation.ToString("N"));
        Directory.CreateDirectory(generation, Private);
        File.WriteAllText(Path.Combine(Agy(Default), "current"), Generation.ToString("N"));
        File.WriteAllText(Path.Combine(generation, "fixture"), "agy");
        File.WriteAllText(Path.Combine(Default, "theme.json"), "{}");
    }

    public void VerifyData(string root)
    {
        StorageAccounts.Validate(root);
        if (File.ReadAllText(Auth(root, First)) != "first" || File.ReadAllText(Auth(root, Second)) != "second" ||
            File.ReadAllText(Path.Combine(Agy(root), Generation.ToString("N"), "fixture")) != "agy" ||
            File.ReadAllText(Path.Combine(root, "theme.json")) != "{}")
            throw new Exception("Data lost or profiles mixed.");
    }

    public void Dispose() => Directory.Delete(Root, recursive: true);
}
