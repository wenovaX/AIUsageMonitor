#if MAC_PERSONAL
using AIUsageMonitor.Models;
using System.Runtime.InteropServices;

namespace AIUsageMonitor.Services;

internal static class TerminalProtectionTests
{
    [DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "flock")]
    private static extern int Lock(int fd, int operation);

    private static async Task RequireBlocked(Func<Task> action)
    {
        try { await action(); }
        catch (TerminalBusyException) { return; }
        throw new Exception("Active terminal allowed a destructive write");
    }

    private static async Task CheckProjectsAsync(string home)
    {
        var owner = new ProjectOwner(AiProvider.Antigravity, Guid.NewGuid());
        var recent = new TerminalProjects(owner);
        var other = new TerminalProjects(new(AiProvider.Codex, owner.AccountId));
        string root = Path.Combine(home, "한글 ' $project");
        string extra = Path.Combine(home, "extra");
        var work = Path.Combine(home, "spaces");
        var id = Guid.NewGuid();
        var persistent = AgentWorkspace.Prepare(work, owner, id);
        if (persistent != AgentWorkspace.Prepare(work, owner, id) ||
            persistent == AgentWorkspace.Prepare(work, owner with { Provider = AiProvider.Codex }, id) ||
            persistent == AgentWorkspace.Prepare(work, owner with { AccountId = Guid.NewGuid() }, id))
            throw new Exception("Shared agent workspace");
        var quick = AgentWorkspace.Prepare(work, owner, null);
        var next = AgentWorkspace.Prepare(work, owner, null);
        if (quick == next) throw new Exception("Reused one-off directory");
        File.WriteAllText(Path.Combine(quick, "keep"), "x");
        AgentWorkspace.DropEmptyQuickFolder(quick);
        AgentWorkspace.DropEmptyQuickFolder(next);
        if (!File.Exists(Path.Combine(quick, "keep")) || Directory.Exists(next)) throw new Exception("Quick cleanup");
        Directory.CreateSymbolicLink(next, quick);
        try { AgentWorkspace.Prepare(next, owner, null); throw new Exception("Accepted symlink"); }
        catch (IOException) { }
        Directory.Delete(next);
        await recent.RememberAsync(ProjectLaunch.Quick);
        if (((await recent.ChoicesAsync()).Rows).Length != 0) throw new Exception("Quick history");
        var store = new ProjectStore();
        await store.UpdateAsync(c =>
        {
            for (int i = 0; i <= ProjectCatalog.MaxRecent; i++)
                c.RecordLaunch(c.Add("test", root + i, [], ProjectOrigin.Imported).Id, owner, []);
            id = c.Add("test", root, [], ProjectOrigin.Imported).Id;
            var blank = c.Add("blank", null, [], ProjectOrigin.Imported);
            c.RecordLaunch(blank.Id, owner, null);
        });
        if (((await recent.ChoicesAsync()).Rows)[0].Length != 2) throw new Exception("Folderless selection");
        await recent.RememberAsync(new(id, [root, extra]));
        await recent.RememberAsync(new(id, [root, extra, root + " two"]));
        var reopened = (await new TerminalProjects(owner).ChoicesAsync()).Rows;
        if (reopened.Length != ProjectCatalog.MaxRecent || reopened[0].Length != 5 ||
            reopened.Count(p => p.ElementAtOrDefault(2) == root) != 1 || ((await other.ChoicesAsync()).Rows).Length != 0)
            throw new Exception("Agent project ordering or isolation");
        foreach (string[] invalid in new string[][] { [], ["relative"], [root, root], [root + "\0"],
                     Enumerable.Range(0, TerminalProjects.MaxFolders + 1).Select(i => root + i).ToArray() })
        {
            try { await recent.RememberAsync(new(id, invalid)); throw new Exception("Invalid folder list"); }
            catch (InvalidDataException) { }
        }
        try { TerminalProjects.Resolve([root, extra], path => path == extra ? root : path); throw new Exception("Changed extra folder"); }
        catch (InvalidDataException) { }
        await recent.ForgetAsync([id]);
        if (((await recent.ChoicesAsync()).Rows).Any(row => row[0] == id.ToString("N"))) throw new Exception("Forgotten project restored");
        await store.UpdateIfAsync(catalog => catalog.ForgetAccount(owner));
        await store.UpdateAsync(c => id = c.Add("unlaunched", null, []).Id);
        var saved = await other.ChoicesAsync();
        if (saved.RecentCount != 0 || saved.Rows.Single()[0] != id.ToString("N"))
            throw new Exception("Unlaunched profile missing");
        await recent.RememberAsync(new(id, []));
        if ((await recent.ChoicesAsync()) is not { Rows.Length: 1, RecentCount: 1 })
            throw new Exception("Duplicated saved and recent rows");
        await store.UpdateAsync(c => c.Remove(id));
        Console.WriteLine("PASS agent projects, separate owners, replacement, invalid paths and deletion");
    }

    private static async Task CheckAntigravityAsync()
    {
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException();
        var row = new CloudAccount { id = Guid.NewGuid().ToString(), email = "agent@example.invalid" };
        var root = Path.Combine(AppDataPaths.DataDirectory, "agy-profiles", Guid.Parse(row.id).ToString("N"));
        var key = Guid.NewGuid().ToString("N");
        var home = Path.Combine(root, key);
        Directory.CreateDirectory(Path.Combine(home, ".gemini", "antigravity-cli"));
        File.WriteAllText(Path.Combine(root, "current"), key);
        var login = AntigravityProfiles.TerminalLogin(home).FullName;
        File.WriteAllText(login, "fake");
        await CheckProjectsAsync(home);
        var fake = Path.Combine(root, "fake-agy");
        File.WriteAllText(fake, "#!/bin/sh\necho 'Signed in as agent@example.invalid (Google OAuth).'\n");
        File.SetUnixFileMode(fake, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var profiles = new AntigravityProfiles(AppDataPaths.DataDirectory, fake);
        await profiles.VerifyTerminalAsync(row.id, home, row.email, default);
        try
        {
            await profiles.VerifyTerminalAsync(row.id, home, "other@example.invalid", default);
            throw new Exception("Accepted another agy identity");
        }
        catch (InvalidDataException) { }
        using (var reservation = File.Open(Path.Combine(home, ".aiusage-terminal"), FileMode.CreateNew,
            FileAccess.ReadWrite, FileShare.ReadWrite))
        {
            if (Lock(reservation.SafeFileHandle.DangerousGetHandle().ToInt32(), 2 | 4) != 0 ||
                !TerminalProtection.Profile.Capture(row).IsBusy() || !TerminalSessions.AnyBusy ||
                profiles.IsBusy(Guid.NewGuid().ToString())) throw new Exception("Missing agy lock isolation");
            await RequireBlocked(() => profiles.VerifyTerminalAsync(row.id, home, row.email, default));
            await RequireBlocked(() => profiles.ConnectAsync(row.id, row.email, default));
            await RequireBlocked(() => profiles.ReadAsync(row.id, row.email, default));
            await RequireBlocked(() => Task.Run(() => profiles.Remove(row.id)));
            await RequireBlocked(() => Task.Run(LocalAppData.Reset));
            // Never assume an invalid marker means the original terminal has exited.
            File.WriteAllText(Path.Combine(root, "current"), "");
            if (profiles.IsLinked(row.id) || profiles.CurrentHome(row.id) != null ||
                !profiles.IsBusy(row.id) || !TerminalSessions.AnyBusy)
                throw new Exception("Broken marker bypassed the active generation lock");
            await RequireBlocked(() => profiles.ConnectAsync(row.id, row.email, default));
            await RequireBlocked(() => Task.Run(() => profiles.Remove(row.id)));
            await RequireBlocked(() => Task.Run(LocalAppData.Reset));
        }
        var profile = TerminalProtection.Profile.Capture(row);
        if (profile.IsBusy() || TerminalSessions.AnyBusy || !profile.HasHistory() || !File.Exists(login))
            throw new Exception("Broken marker permanently locked the application or hid history");
        File.WriteAllText(Path.Combine(root, "current"), key);
        // Relink a previously used home. The staging login must not replace the history.
        var history = Path.Combine(home, "history");
        File.WriteAllText(history, "keep");
        File.WriteAllText(fake, "#!/bin/sh\n" + """
            set -eu
            file="$HOME/.gemini/antigravity-cli/antigravity-oauth-token-unified"
            if [ "$#" = 1 ]; then
                mkdir -p "$HOME/.gemini/antigravity-cli"
                echo renewed > "$file"
            fi
            test -s "$file" || exit 1
            echo 'Signed in as agent@example.invalid (Google OAuth).'
            """);
        await profiles.ConnectAsync(row.id, row.email, default);
        if (profiles.CurrentHome(row.id) != home || File.ReadAllText(history) != "keep" ||
            File.ReadAllText(login).Trim() != "renewed" || Directory.GetDirectories(root).Length != 1)
            throw new Exception("agy relink lost history or left credentials behind");
        File.WriteAllText(Path.Combine(root, "current"), new string('x', 32));
        await profiles.ConnectAsync(row.id, row.email, default);
        if (profiles.CurrentHome(row.id) is not { } repaired || repaired == home ||
            !profiles.IsLinked(row.id) || File.ReadAllText(history) != "keep" ||
            File.ReadAllText(login).Trim() != "renewed")
            throw new Exception("agy marker repair guessed ownership or destroyed the old generation");
        profiles.Remove(row.id);
    }

    private static async Task CheckPendingRefreshAsync()
    {
        var row = new CodexAccount { CliProfileId = Guid.NewGuid(), email = "one@example.invalid" };
        var rows = new[] { row };
        var providers = new AccountActionTests.TestProviders();
        var session = new RefreshSession(new([], rows), new(), providers, 1);
        await session.StartAsync(() => Task.CompletedTask, providers);
        var provider = AiProvider.Codex;
        Task<bool> Probe(Func<Task> between, RefreshPriority priority = RefreshPriority.Manual) =>
            session.RefreshAsync(provider, row, priority, feedback: async check =>
            {
                await check;
                await between();
            });

        // Simulate a dispatcher handoff after the worker finishes but before enqueue.
        await Probe(() => { row.CliProfileId = Guid.NewGuid(); return Task.CompletedTask; });
        await Probe(() => { row.email = "two@example.invalid"; return Task.CompletedTask; });
        await Probe(() =>
        {
            rows[0] = new CodexAccount { id = row.id, CliProfileId = row.CliProfileId, email = row.email };
            return Task.CompletedTask;
        });
        rows[0] = row;
        await Probe(() => session.RunExclusiveAsync(new(provider, row.id), () => Task.CompletedTask));
        await Probe(() => session.RunExclusiveAsync(new(provider, null), () => Task.CompletedTask));
        await Probe(() => { session.Configure(false, 1); return Task.CompletedTask; }, RefreshPriority.Background);
        if (providers.Requests != 0) throw new Exception("Enqueued a superseded or cancelled profile check");

        await Probe(() => session.RunExclusiveAsync(new(provider, "different"), () => Task.CompletedTask));
        if (providers.Requests != 1) throw new Exception("Unrelated login cancelled the neighbor");
        await Probe(() => session.StopAsync(() => Task.CompletedTask, () => Task.CompletedTask));
        if (providers.Requests != 1) throw new Exception("A late check escaped shutdown");
        Console.WriteLine("PASS pending refresh guards: changed owner, identity, exclusive, neighbors, disable and stop");
    }

    internal static async Task RunAsync(AccountActions actions, RefreshSession session,
        CodexAccountManagerService codex, CodexAccount account,
        AccountActionTests.TestProviders providers, string file)
    {
        await CheckPendingRefreshAsync();
        await CheckAntigravityAsync();
        var profile = account.CliProfileId!.Value;
        string home = LocalAppData.ProfileDirectory(profile);
        string auth = Path.Combine(home, "auth.json");
        string history = Path.Combine(home, "history.jsonl");
        string marker = Path.Combine(home, ".aiusage-terminal");
        File.WriteAllText(history, "private-work");
        var previous = AccountActionTests.Login(account.email, plan: "free");
        File.WriteAllText(auth, previous);
        byte[] original = File.ReadAllBytes(file);
        var ops = session.Operations;
        const string busy = TerminalBusyException.MessageKey;
        // Use the supervisor's real Darwin file-lock protocol without any live credentials.
        using (var reservation = File.Open(marker, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.ReadWrite))
        {
            const int exclusiveNonBlocking = 2 | 4;
            if (Lock(reservation.SafeFileHandle.DangerousGetHandle().ToInt32(), exclusiveNonBlocking) != 0 ||
                !TerminalSessions.IsBusy(profile) || !TerminalSessions.AnyBusy ||
                !TerminalSessions.HasHistory(profile))
                throw new Exception("Terminal lock was not detected");
            var relink = await actions.ConnectCodexAsync(ops.TryBegin()!, account, false);
            var duplicate = await actions.ConnectCodexAsync(ops.TryBegin()!, null, false);
            var delete = await actions.RemoveAsync(ops.TryBegin()!, AiProvider.Codex, account, (_, _) =>
                throw new Exception("Busy account's alias was removed"));
            if (relink?.ErrorKey != busy || duplicate?.ErrorKey != busy || delete?.ErrorKey != busy)
                throw new Exception("Missing active terminal guard");
            await RequireBlocked(() => codex.SaveCliLoginAsync(account, Guid.NewGuid(), "plus"));
            await RequireBlocked(() => codex.RemoveAccountEntryAsync(account.id));
            await RequireBlocked(() => Task.Run(() => LocalAppData.DeleteProfile(profile)));
            await RequireBlocked(() => Task.Run(LocalAppData.Reset));
            if (!original.SequenceEqual(File.ReadAllBytes(file)) ||
                Directory.EnumerateFiles(AppDataPaths.DataDirectory, "cleanup-*.json").Any())
                throw new Exception("Busy guard changed the account store");

            bool warned = false;
            await session.RefreshAsync(AiProvider.Codex, account, RefreshPriority.Manual,
                showBusy: () => { warned = true; return Task.CompletedTask; });
            if (!warned) throw new Exception("Manual refresh did not explain the lock");
            await session.RefreshAllAsync(RefreshPriority.Manual);
            if (await session.RefreshAsync(AiProvider.Codex, account, RefreshPriority.Background) ||
                providers.Requests != 0 || account.HasError || account.IsRefreshing || account.IsRefreshQueued)
                throw new Exception("Reserved account entered the refresh queue");
            var other = new CodexAccount { CliProfileId = Guid.NewGuid() };
            codex.Accounts.Add(other);
            await session.RefreshAllAsync(RefreshPriority.Manual);
            codex.Accounts.Remove(other);
            if (providers.Requests != 1) throw new Exception("Busy profile blocked a neighbor");

            // Simulate a restart with a deletion receipt that was already committed.
            var receipt = AppDataPaths.GetDataFilePath($"cleanup-{Guid.NewGuid():N}.json");
            JsonFileUtility.Write(receipt, new AccountCleanup.Target(AiProvider.Codex, Guid.NewGuid().ToString(), profile));
            bool touched = false;
            await actions.RetryCleanupAsync((_, _) => { touched = true; return Task.CompletedTask; });
            if (touched || !File.Exists(receipt)) throw new Exception("Cleanup receipt was consumed");
            File.Delete(receipt);
        }
        if (TerminalSessions.IsBusy(profile) || TerminalSessions.AnyBusy ||
            !TerminalSessions.HasHistory(profile))
            throw new Exception("Closed terminal did not release the profile");

        File.Delete(file);
        Directory.CreateDirectory(file);
        var failed = await actions.ConnectCodexAsync(ops.TryBegin()!, account, false);
        if (failed?.ErrorKey == null || account.CliProfileId != profile || File.ReadAllText(auth) != previous)
            throw new Exception("Failed reauthentication lost the previous login");
        Directory.Delete(file);
        File.WriteAllBytes(file, original);
        var result = await actions.ConnectCodexAsync(ops.TryBegin()!, account, false);
        if (result?.Account != account || account.CliProfileId != profile ||
            JsonFileUtility.Read<List<CodexAccount>>(file)!.Single().CliProfileId != profile ||
            File.ReadAllText(auth) != AccountActionTests.Login(account.email) || File.ReadAllText(history) != "private-work" ||
            Directory.GetDirectories(Path.GetDirectoryName(home)!).Length != 1)
            throw new Exception("Login did not preserve the original history and discard the staged home");
        var redirectedId = Guid.NewGuid();
        var redirected = LocalAppData.ProfileDirectory(redirectedId);
        Directory.CreateSymbolicLink(redirected, home);
        try
        {
            if (!TerminalSessions.IsBusy(redirectedId) || !TerminalSessions.AnyBusy)
                throw new Exception("Terminal guard followed a redirected profile");
        }
        finally { Directory.Delete(redirected); }
        Console.WriteLine("PASS terminal guards, deferred cleanup, independent refresh, login swap and rollback");
    }
}
#endif
