using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Faemyr;

internal enum UpdatePhase { Prepared, Applying, AwaitingStartup, RollingBack, RolledBack, Confirmed }
internal sealed record UpdateChange(string Path, string? Before, string? After);
internal sealed record UpdateJournal(int Schema, Guid Id, string Target, string Version, UpdatePhase Phase, UpdateChange[] Changes, string[] NewDirectories);
internal sealed record UpdateReady(Guid Id, string Version);
internal sealed record UpdateStage(Guid Id, string Target);

// The journal and all backups reach the target volume before a live file changes.
// Replaying rollback compares the expected digests, so it works repeatedly,
// including after a crash between replacing a file and changing the journal.
internal sealed class PortableUpdateTransaction
{
    readonly string target;
    UpdateJournal journal;
    string Root => Path.Combine(target, AppUpdater.TransactionFolder);
    string Plan => Path.Combine(Root, "journal.json");
    string Incoming => Path.Combine(Root, "payload");
    string Ready => Path.Combine(Root, "ready.json");
    string Partial => Path.Combine(Root, "working.part");
    internal string RecoveryExecutable => Path.Combine(Incoming, AppBrand.Executable);
    internal Guid Id => journal.Id;
    internal UpdatePhase Phase => journal.Phase;
    internal string Version => journal.Version;
    internal static Action<string, string>? Checkpoint { get; set; }

    PortableUpdateTransaction(string target, UpdateJournal journal) { this.target = target; this.journal = journal; }

    internal static string Normalize(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    internal static IDisposable Lock(string target)
    {
        UpdateFiles.CheckPath(target);
        string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Normalize(target).ToUpperInvariant())));
        var mutex = new Mutex(false, @"Global\Faemyr.Update." + key);
        try
        {
            bool taken;
            try
            { taken = mutex.WaitOne(0); }
            catch (AbandonedMutexException) { taken = true; }
            if (!taken)
                throw new IOException("An update is already in progress for this installation.");
            return new HeldMutex(mutex);
        }
        catch { mutex.Dispose(); throw; }
    }

    sealed class HeldMutex(Mutex mutex) : IDisposable
    {
        bool disposed;
        public void Dispose() { if (disposed) return; disposed = true; mutex.ReleaseMutex(); mutex.Dispose(); }
    }

    internal static PortableUpdateTransaction? Open(string target)
    {
        target = Normalize(target);
        string root = Path.Combine(target, AppUpdater.TransactionFolder);
        string path = Path.Combine(root, "journal.json");
        UpdateFiles.CheckPath(path);
        if (!Directory.Exists(root))
            return null;
        if (!Directory.EnumerateFileSystemEntries(root).Any())
        { Directory.Delete(root); return null; }
        if (!File.Exists(path))
            throw new InvalidDataException("An earlier Faemyr backup has no journal. Its files were retained.");
        var plan = UpdateFiles.ReadJson<UpdateJournal>(path);
        if (plan.Schema != 1 || plan.Id == Guid.Empty || !string.Equals(plan.Target, target, StringComparison.OrdinalIgnoreCase) ||
           !Enum.IsDefined(plan.Phase) || plan.Changes == null || plan.Changes.Length > 10000 || plan.NewDirectories == null)
            throw new InvalidDataException("The portable update journal is invalid.");
        var changes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var protectedDirs = AppUpdater.ProtectedDataDirectories(target).ToArray();
        foreach (var item in plan.Changes)
        {
            if (item == null || item.Path == null || UpdateFiles.Relative(item.Path) != item.Path || !changes.Add(item.Path) ||
               protectedDirs.Any(dir => UpdateFiles.Within(Path.Combine(target, item.Path), dir) || UpdateFiles.Within(dir, Path.Combine(target, item.Path))) ||
               item.Before == null && item.After == null || item.Before != null && !UpdateFiles.ValidHash(item.Before) ||
               item.After != null && !UpdateFiles.ValidHash(item.After))
                throw new InvalidDataException("The portable update journal contains an invalid file.");
        }
        foreach (string dir in plan.NewDirectories)
            if (UpdateFiles.Relative(dir) != dir || !changes.Any(f => f.StartsWith(dir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("The portable update journal contains an invalid directory.");
        return new(target, plan);
    }

    internal static void DiscardInterruptedStages(string target)
    {
        const string prefix = ".faemyr-stage-";
        foreach (string folder in Directory.EnumerateDirectories(target, prefix + "*"))
        {
            string name = Path.GetFileName(folder);
            if (!name.StartsWith(prefix, StringComparison.Ordinal) || !Guid.TryParseExact(name[prefix.Length..], "N", out Guid id))
                continue;
            try
            {
                string ownerPath = Path.Combine(folder, "owner.json");
                UpdateFiles.CheckPath(ownerPath);
                if (!File.Exists(ownerPath))
                    continue;
                var owner = UpdateFiles.ReadJson<UpdateStage>(ownerPath);
                if (owner.Id == id && string.Equals(owner.Target, target, StringComparison.OrdinalIgnoreCase))
                    UpdateFiles.TryDeleteTree(folder);
            }
            catch (Exception ex) when (AppUpdater.Expected(ex)) { ErrorLog.Write("Update staging cleanup", ex); }
        }
    }

    internal static PortableUpdateTransaction Prepare(string source, string target, bool requireManifest)
    {
        source = Normalize(source);
        target = Normalize(target);
        UpdateFiles.CheckPath(source);
        UpdateFiles.CheckPath(target);
        if (UpdateFiles.Within(source, target) || UpdateFiles.Within(target, source))
            throw new InvalidOperationException("The new version cannot replace itself.");
        if (!File.Exists(Path.Combine(target, AppBrand.Executable)))
            throw new InvalidDataException("The folder to update is not a Faemyr folder.");
        string library = Path.Combine(source, "Faemyr.dll");
        if (!File.Exists(Path.Combine(source, AppBrand.Executable)) || !File.Exists(library))
            throw new InvalidDataException("The new version is incomplete.");
        if (Directory.Exists(Path.Combine(target, AppUpdater.TransactionFolder)) || Directory.Exists(Path.Combine(target, AppUpdater.PreviousFolder)))
            throw new IOException("A previous Faemyr update still needs recovery.");
        string version = AppUpdater.BinaryVersion(library)?.ToString(3) ?? "0.0.0";
        var incoming = UpdateFileManifest.Read(source, UpdateChecker.Parse(version), requireManifest, verifyFiles: true)
         ?? UpdateFiles.EnumerateFiles(source).ToDictionary(path => UpdateFiles.Relative(Path.GetRelativePath(source, path)),
            path => new ManagedUpdateFile(Path.GetRelativePath(source, path), new FileInfo(path).Length, UpdateFiles.Hash(path)), StringComparer.OrdinalIgnoreCase);
        var managed = UpdateFileManifest.Read(target, AppUpdater.BinaryVersion(Path.Combine(target, "Faemyr.dll")));
        var protectedDirs = AppUpdater.ProtectedDataDirectories(target).ToArray();
        var changes = new List<UpdateChange>();
        var directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long backupBytes = 0;
        foreach (string relative in incoming.Keys.Concat(managed?.Keys ?? Enumerable.Empty<string>()).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string live = Path.Combine(target, relative);
            if (protectedDirs.Any(dir => UpdateFiles.Within(live, dir) || UpdateFiles.Within(dir, live)))
                throw new InvalidDataException("A packaged file overlaps Faemyr's data directory.");
            UpdateFiles.CheckPath(live);
            incoming.TryGetValue(relative, out var next);
            var attributes = UpdateFiles.Attributes(live);
            if (attributes is { } value && (value & FileAttributes.Directory) != 0)
                throw new IOException("A local folder conflicts with an update file.");
            string? before = attributes == null ? null : UpdateFiles.Hash(live);
            if (next == null)
            {
                // Only retire files positively identified as unmodified, previously shipped files.
                if (before == null || managed == null || !before.Equals(managed[relative].Sha256, StringComparison.OrdinalIgnoreCase))
                    continue;
            }
            if (before != null && next != null && before.Equals(next.Sha256, StringComparison.OrdinalIgnoreCase))
                continue;
            if (before != null && managed != null && relative != UpdateFiles.ManifestName &&
               (!managed.TryGetValue(relative, out var prior) || !before.Equals(prior.Sha256, StringComparison.OrdinalIgnoreCase)))
                throw new IOException("A local file conflicts with a managed update file.");
            if (before != null)
            {
                using var probe = new FileStream(live, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                backupBytes = checked(backupBytes + probe.Length);
            }
            for (string? parent = Path.GetDirectoryName(relative); !string.IsNullOrEmpty(parent); parent = Path.GetDirectoryName(parent))
            {
                var parentAttributes = UpdateFiles.Attributes(Path.Combine(target, parent));
                if (parentAttributes == null)
                    directories.Add(parent);
                else if ((parentAttributes.Value & FileAttributes.Directory) == 0)
                    throw new IOException("A local file conflicts with an update folder.");
            }
            changes.Add(new(relative, before, next?.Sha256));
        }
        UpdateFiles.RequireSpace(target, checked(backupBytes + incoming.Values.Sum(f => f.Length) + incoming.Values.Max(f => f.Length)));
        var plan = new UpdateJournal(1, Guid.NewGuid(), target, version, UpdatePhase.Prepared, changes.ToArray(), directories.ToArray());
        var transaction = new PortableUpdateTransaction(target, plan);
        string stage = Path.Combine(target, ".faemyr-stage-" + plan.Id.ToString("N"));
        try
        {
            Directory.CreateDirectory(stage);
            UpdateFiles.WriteJson(Path.Combine(stage, "owner.json"), new UpdateStage(plan.Id, target));
            foreach (var item in incoming.Values)
            {
                string copy = Path.Combine(stage, "payload", item.Path);
                var checkpoint = Checkpoint;
                UpdateFiles.Copy(Path.Combine(source, item.Path), copy, checkpoint == null ? null : () => checkpoint("stage-copy", item.Path));
                if (!UpdateFiles.Matches(copy, item.Sha256))
                    throw new IOException("An update file changed while it was staged.");
            }
            foreach (var change in plan.Changes.Where(c => c.Before != null))
            {
                string backup = Path.Combine(stage, "backup", change.Path);
                UpdateFiles.Copy(Path.Combine(target, change.Path), backup);
                if (!UpdateFiles.Matches(backup, change.Before))
                    throw new IOException("A program file changed while it was backed up.");
            }
            using (var recovery = new FileStream(Path.Combine(stage, "RECOVER.cmd"), FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                recovery.Write(Encoding.ASCII.GetBytes("@echo off\r\n\"%~dp0payload\\Faemyr.exe\" --recover-update \"%~dp0..\"\r\n"));
                recovery.Flush(true);
            }
            UpdateFiles.WriteJson(Path.Combine(stage, "journal.json"), plan);
            UpdateFiles.Move(stage, transaction.Root);
            Checkpoint?.Invoke("prepared", "");
            return transaction;
        }
        catch { UpdateFiles.TryDeleteTree(stage); throw; }
    }

    internal void Install()
    {
        SetPhase(UpdatePhase.Applying);
        foreach (var change in journal.Changes)
        {
            RequireUnchanged(change.Path, change.Before);
            if (change.After == null)
                MoveAside(change.Path);
            else
                Replace(change.Path, Path.Combine(Incoming, change.Path), change.After, "copy");
            Checkpoint?.Invoke("moved", change.Path);
        }
        SetPhase(UpdatePhase.AwaitingStartup);
    }

    internal bool Healthy()
    {
        if (Phase != UpdatePhase.AwaitingStartup || !File.Exists(Ready))
            return false;
        var ready = UpdateFiles.ReadJson<UpdateReady>(Ready);
        return ready.Id == Id && ready.Version == Version;
    }

    internal void MarkStarted(string version)
    {
        if (Phase != UpdatePhase.AwaitingStartup || version != Version)
            throw new InvalidDataException("The started Faemyr does not match the pending update.");
        UpdateFiles.WriteJson(Ready, new UpdateReady(Id, Version));
    }

    internal void Complete()
    {
        if (!Healthy())
            throw new IOException("The new Faemyr has not verified its startup.");
        foreach (var change in journal.Changes)
            RequireUnchanged(change.Path, change.After);
        SetPhase(UpdatePhase.Confirmed);
        Clean();
    }

    internal void Rollback()
    {
        if (Phase is UpdatePhase.Confirmed or UpdatePhase.RolledBack)
        { Clean(); return; }
        SetPhase(UpdatePhase.RollingBack);
        var failures = new List<Exception>();
        foreach (var change in journal.Changes.Reverse())
        {
            try
            {
                string live = Path.Combine(target, change.Path);
                UpdateFiles.CheckPath(live);
                if (change.Before == null ? UpdateFiles.Attributes(live) == null : UpdateFiles.Matches(live, change.Before))
                    continue;
                if (UpdateFiles.Attributes(live) != null)
                    RequireUnchanged(change.Path, change.After);
                Checkpoint?.Invoke("rollback", change.Path);
                if (change.Before == null)
                    MoveAside(change.Path);
                else
                    Replace(change.Path, Path.Combine(Root, "backup", change.Path), change.Before, "rollback-copy");
            }
            catch (Exception ex) when (AppUpdater.Expected(ex)) { failures.Add(ex); }
        }
        if (failures.Count != 0)
            throw new IOException("Rollback is incomplete. The journal and backup were retained.", new AggregateException(failures));
        foreach (string relative in journal.NewDirectories.OrderByDescending(p => p.Length))
        {
            string path = Path.Combine(target, relative);
            UpdateFiles.CheckPath(path);
            if (Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any())
                Directory.Delete(path);
        }
        SetPhase(UpdatePhase.RolledBack);
        Clean();
    }

    void RequireUnchanged(string relative, string? hash)
    {
        string live = Path.Combine(target, relative);
        UpdateFiles.CheckPath(live);
        if (hash == null ? UpdateFiles.Attributes(live) != null : !UpdateFiles.Matches(live, hash))
            throw new IOException("A program file changed unexpectedly. Faemyr retained the update backup.");
    }

    void Replace(string relative, string source, string hash, string phase)
    {
        string live = Path.Combine(target, relative);
        UpdateFiles.CheckPath(live);
        UpdateFiles.CheckPath(Partial);
        File.Delete(Partial);
        var checkpoint = Checkpoint;
        Action? onWrite = checkpoint == null && AppUpdater.FailCopy == null ? null : () =>
         { AppUpdater.CopyCheckpoint(phase, relative, target); checkpoint?.Invoke(phase, relative); };
        UpdateFiles.Copy(source, Partial, onWrite);
        if (!UpdateFiles.Matches(Partial, hash))
            throw new IOException("A copied file did not match the update journal.");
        Directory.CreateDirectory(Path.GetDirectoryName(live)!);
        UpdateFiles.Move(Partial, live, true);
    }

    void MoveAside(string relative)
    {
        string live = Path.Combine(target, relative);
        UpdateFiles.CheckPath(Partial);
        UpdateFiles.Move(live, Partial, true);
    }

    void SetPhase(UpdatePhase phase)
    {
        var next = journal with { Phase = phase };
        UpdateFiles.WriteJson(Plan, next);
        journal = next;
    }

    internal void Clean()
    {
        if (Phase is not (UpdatePhase.Confirmed or UpdatePhase.RolledBack))
            return;
        // The staged helper needs its runtime files through process shutdown.
        // A later, independent invocation can clean the terminal transaction.
        if (UpdateFiles.Within(AppContext.BaseDirectory, Incoming))
            return;
        // Keep the terminal journal until every other file is gone, so interrupted
        // cleanup can also be retried after a file is unlocked.
        try
        {
            _ = UpdateFiles.EnumerateFiles(Root).ToArray();
            foreach (string entry in Directory.EnumerateFileSystemEntries(Root).Where(p => !p.Equals(Plan, StringComparison.OrdinalIgnoreCase)))
            {
                if (Directory.Exists(entry))
                    UpdateFiles.TryDeleteTree(entry);
                else
                    File.Delete(entry);
            }
            if (Directory.EnumerateFileSystemEntries(Root).Any(p => !p.Equals(Plan, StringComparison.OrdinalIgnoreCase)))
                return;
            File.Delete(Plan);
            Directory.Delete(Root);
        }
        catch (Exception ex) when (AppUpdater.Expected(ex)) { ErrorLog.Write("Update cleanup", ex); }
    }
}
