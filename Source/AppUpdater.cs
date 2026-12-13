using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Windows;
using Microsoft.Win32;

namespace Faemyr;

public static class AppUpdater
{
    public enum Method { Setup, Portable, Page }
    public const string PreviousFolder = ".faemyr-previous";
    // 1.0.2 deletes PreviousFolder on a timer. It must never see a live 1.0.3 journal there.
    internal const string TransactionFolder = ".faemyr-transaction";
    public const string ApplyArgument = "--apply-update";
    internal const string SetupArgument = "--apply-setup-update";
    internal const string RecoverArgument = "--recover-update";
    internal const string StartupArgument = "--update-startup";
    internal const string SetupStartupArgument = "--setup-update-startup";
    const string DataVariable = "FAEMYR_DATA_DIRECTORY";
    const string LegacyHandoff = "FAEMYR_UPDATE_KEEP_DATA_VARIABLE";
    const string RelaunchDirectory = "FAEMYR_UPDATE_WORKING_DIRECTORY";
    const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{143BE633-E847-4713-BCF1-23517D58B46E}_is1";
    public static readonly string[] SetupArguments = ["/SP-", "/SILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/CLOSEAPPLICATIONS", "/RELAUNCH"];
    internal static int ExitWaitMilliseconds { get; set; } = 60000;
    internal static int StartupWaitMilliseconds { get; set; } = 180000;
    internal static Func<string, bool>? FailCopy { get; set; }
    internal static bool Expected(Exception ex) => ex is IOException or UnauthorizedAccessException or InvalidDataException or
     InvalidOperationException or TimeoutException or ArgumentException or Win32Exception or JsonException or System.Security.SecurityException;

    internal static void RestoreHelperWorkingDirectory(string[] args)
    {
        if (args.FirstOrDefault() is not (ApplyArgument or SetupArgument or RecoverArgument))
            return;
        if (Environment.GetEnvironmentVariable(RelaunchDirectory) is { } cwd && Directory.Exists(cwd))
            Environment.CurrentDirectory = cwd;
    }

    internal static Version? BinaryVersion(string path) => File.Exists(path) ? UpdateChecker.Parse(FileVersionInfo.GetVersionInfo(path).ProductVersion) : null;

    public static Method For(UpdateInfo update, string folder)
    {
        // An unsigned release is offered only as its download page.
        if (update.SumsUrl == null || update.SignatureUrl == null)
            return Method.Page;
        if (UpdateChecker.IsSetupInstall(folder))
            return update.SetupUrl != null ? Method.Setup : Method.Page;
        return update.PortableUrl != null && CanWrite(folder) ? Method.Portable : Method.Page;
    }

    static bool CanWrite(string folder)
    {
        try
        {
            UpdateFiles.CheckPath(folder);
            string probe = Path.Combine(folder, ".faemyr-write-test-" + Guid.NewGuid().ToString("N"));
            using var file = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
            return true;
        }
        catch (Exception ex) when (Expected(ex)) { return false; }
    }

    // Compatibility with the existing setup launcher and tests. The supervised
    // path builds an explicit /DIR argument and owns relaunch itself.
    public static ProcessStartInfo SetupStart(string setup) => new(setup)
    {
        UseShellExecute = true,
        WorkingDirectory = Path.GetDirectoryName(setup)!,
        Arguments = string.Join(' ', SetupArguments)
    };

    public static string Unpack(string zip, Version version, CancellationToken ct = default)
    {
        UpdateFiles.CheckPath(zip);
        string workspace = UpdateChecker.CreateWorkspace();
        string app = Path.Combine(workspace, "Faemyr");
        try
        {
            using var archive = ZipFile.OpenRead(zip);
            var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long bytes = 0;
            foreach (var entry in archive.Entries)
            {
                ct.ThrowIfCancellationRequested();
                var (relative, folder) = ArchivePath(entry);
                if ((entry.ExternalAttributes & 0x400) != 0 || ((entry.ExternalAttributes >> 16) & 0xf000) is 0xa000 or 0x6000 or 0x2000)
                    throw new InvalidDataException("The update archive contains a link or special file.");
                if (folder)
                {
                    if (files.Contains(relative))
                        throw new InvalidDataException("The update ZIP contains a conflicting directory.");
                    directories.Add(relative);
                    continue;
                }
                if (relative.Length == 0 || directories.Contains(relative) || !files.Add(relative) || files.Count > 10000 || entry.Length > UpdateFiles.MaximumPayloadBytes)
                    throw new InvalidDataException("The update ZIP contains a conflicting or invalid file.");
                for (string? parent = Path.GetDirectoryName(relative); !string.IsNullOrEmpty(parent); parent = Path.GetDirectoryName(parent))
                {
                    if (files.Contains(parent))
                        throw new InvalidDataException("The update ZIP contains a conflicting path.");
                    directories.Add(parent);
                }
                bytes = checked(bytes + entry.Length);
                if (bytes > UpdateFiles.MaximumPayloadBytes)
                    throw new InvalidDataException("The update ZIP is too large.");
            }
            UpdateFiles.RequireSpace(workspace, bytes);
            foreach (var entry in archive.Entries)
            {
                ct.ThrowIfCancellationRequested();
                var (relative, folder) = ArchivePath(entry);
                if (folder)
                    continue;
                string destination = Path.Combine(app, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                using var input = entry.Open();
                using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                byte[] buffer = new byte[65536];
                long done = 0;
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    int read = input.Read(buffer);
                    if (read == 0)
                        break;
                    done += read;
                    if (done > entry.Length)
                        throw new InvalidDataException("The ZIP entry exceeded its declared size.");
                    output.Write(buffer, 0, read);
                }
                if (done != entry.Length)
                    throw new InvalidDataException("The ZIP entry was truncated.");
                output.Flush(true);
            }
            if (!File.Exists(Path.Combine(app, AppBrand.Executable)) || BinaryVersion(Path.Combine(app, "Faemyr.dll")) != version)
                throw new InvalidDataException($"The update ZIP does not contain Faemyr {version.ToString(3)}.");
            var manifest = UpdateFileManifest.Read(app, version, require: version >= new Version(1, 0, 3), verifyFiles: true);
            if (manifest != null && !files.SetEquals(manifest.Keys))
                throw new InvalidDataException("The ZIP does not match its Faemyr file manifest.");
            return app;
        }
        catch { UpdateFiles.TryDeleteTree(workspace); throw; }
    }

    static (string Relative, bool Folder) ArchivePath(ZipArchiveEntry entry)
    {
        string full = entry.FullName.Replace('\\', '/');
        bool folder = full.EndsWith('/');
        if (full == "Faemyr/")
            return ("", true);
        if (!full.StartsWith("Faemyr/", StringComparison.Ordinal))
            throw new InvalidDataException("An update ZIP entry lies outside Faemyr.");
        return (UpdateFiles.Relative(folder ? full[7..^1] : full[7..]), folder);
    }

    public static ProcessStartInfo PortableStart(string unpacked, string target, int waitFor)
    {
        var start = Start(Path.Combine(unpacked, AppBrand.Executable), unpacked, ApplyArgument, target, waitFor.ToString());
        start.Environment[RelaunchDirectory] = Environment.CurrentDirectory;
        return start;
    }

    internal static ProcessStartInfo PrepareSetup(string setup, string target, Version version, int pid, CancellationToken ct)
    {
        CheckSetupTarget(target);
        string workspace = Path.GetDirectoryName(setup)!;
        string helper = Path.Combine(workspace, "host");
        var current = BinaryVersion(Path.Combine(target, "Faemyr.dll")) ?? throw new InvalidDataException("The installed version cannot be identified.");
        var files = UpdateFileManifest.Read(target, current, require: true)!;
        UpdateFiles.RequireSpace(workspace, files.Values.Sum(f => f.Length));
        foreach (var item in files.Values)
        {
            ct.ThrowIfCancellationRequested();
            string copy = Path.Combine(helper, item.Path);
            UpdateFiles.Copy(Path.Combine(target, item.Path), copy);
            if (!UpdateFiles.Matches(copy, item.Sha256))
                throw new IOException("The setup helper did not match the installed file manifest.");
        }
        var start = Start(Path.Combine(helper, AppBrand.Executable), helper, SetupArgument, target, pid.ToString(), setup, version.ToString(3));
        start.Environment[RelaunchDirectory] = Environment.CurrentDirectory;
        return start;
    }

    internal static IEnumerable<string> ProtectedDataDirectories(string target)
    {
        yield return Path.Combine(target, "data");
        string cwd = Environment.GetEnvironmentVariable(RelaunchDirectory) ?? target;
        foreach (string variable in new[] { DataVariable, "LYRA_DATA_DIRECTORY", "AHENK_DATA_DIRECTORY" })
            if (Environment.GetEnvironmentVariable(variable) is { Length: > 0 } value)
                yield return Path.GetFullPath(value, Path.GetFullPath(cwd));
    }

    // Retained in-process for the fixture tests. The executable entry point
    // additionally validates versions, waits for the old process and supervises startup.
    public static void Apply(string source, string target)
    {
        using var guard = PortableUpdateTransaction.Lock(target);
        var transaction = PortableUpdateTransaction.Prepare(source, target, requireManifest: false);
        try
        { transaction.Install(); }
        catch (Exception ex) when (Expected(ex))
        {
            try
            { transaction.Rollback(); }
            catch (Exception second) when (Expected(second)) { throw new IOException("The update and its rollback both failed.", new AggregateException(ex, second)); }
            throw;
        }
    }

    internal static void CopyCheckpoint(string step, string file, string target)
    {
        if (step == "copy" && FailCopy?.Invoke(Path.Combine(target, file)) == true)
            throw new IOException("Simulated copy failure.");
    }

    public static int RunApply(string target, int waitFor, bool relaunch)
    {
        PortableUpdateTransaction? transaction = null;
        bool startupAccepted = false;
        try
        {
            target = PortableUpdateTransaction.Normalize(target);
            using var guard = PortableUpdateTransaction.Lock(target);
            // Keep this inside the handler and before any read/write of the transaction.
            WaitForExit(target, waitFor);
            var pending = PortableUpdateTransaction.Open(target);
            if (pending != null)
                Resolve(pending);
            PortableUpdateTransaction.DiscardInterruptedStages(target);
            var previousVersion = BinaryVersion(Path.Combine(target, "Faemyr.dll"));
            var newVersion = BinaryVersion(Path.Combine(AppContext.BaseDirectory, "Faemyr.dll"));
            if (previousVersion == null || newVersion == null || newVersion <= previousVersion)
                throw new InvalidDataException("The portable update is not newer than the installed version.");
            try
            {
                transaction = PortableUpdateTransaction.Prepare(AppContext.BaseDirectory, target, requireManifest: true);
                transaction.Install();
                if (relaunch)
                {
                    using var started = Launch(target, StartupArgument, transaction.Id.ToString("N"));
                    WaitForStartup(started, transaction.Healthy);
                    startupAccepted = true;
                    transaction.Complete();
                }
            }
            catch (Exception ex) when (Expected(ex))
            {
                // If the new instance could not be stopped, it still owns files. Leave the
                // journal for the next startup rather than modifying a running installation.
                if (startupAccepted || ex is StartupStillRunningException)
                    throw;
                try
                { (transaction ?? PortableUpdateTransaction.Open(target))?.Rollback(); }
                catch (Exception second) when (Expected(second)) { throw new IOException("The update and its rollback both failed.", new AggregateException(ex, second)); }
                if (relaunch && previousVersion == BinaryVersion(Path.Combine(target, "Faemyr.dll")))
                {
                    guard.Dispose();
                    using (Launch(target))
                    { }
                }
                throw;
            }
            return 0;
        }
        catch (Exception ex) when (Expected(ex)) { return ReportFailure("Portable update", ex, relaunch); }
    }

    static void Resolve(PortableUpdateTransaction transaction)
    {
        if (transaction.Phase is UpdatePhase.Confirmed or UpdatePhase.RolledBack)
            transaction.Clean();
        else if (transaction.Healthy())
            transaction.Complete();
        else
            transaction.Rollback();
    }

    internal static int RunRecovery(string target, int? waitFor, bool relaunch)
    {
        try
        {
            target = PortableUpdateTransaction.Normalize(target);
            if (waitFor.HasValue)
                WaitForExit(target, waitFor.Value);
            using var guard = PortableUpdateTransaction.Lock(target);
            var transaction = PortableUpdateTransaction.Open(target);
            if (transaction != null)
                Resolve(transaction);
            PortableUpdateTransaction.DiscardInterruptedStages(target);
            if (relaunch)
            { guard.Dispose(); using (Launch(target)) { } }
            return 0;
        }
        catch (Exception ex) when (Expected(ex)) { return ReportFailure("Portable update recovery", ex, relaunch); }
    }

    // Ordinary launches recover before opening the library. If the main binary
    // cannot load, .faemyr-transaction\RECOVER.cmd runs the staged independent copy.
    internal static bool BeforeStartup(string[] args, out Action? confirm)
    {
        confirm = null;
        string target = AppContext.BaseDirectory;
        try
        {
            if (args is [StartupArgument, var token] && Guid.TryParseExact(token, "N", out Guid id))
            {
                var transaction = PortableUpdateTransaction.Open(target);
                if (transaction?.Id != id || transaction.Phase != UpdatePhase.AwaitingStartup || transaction.Version != AppBrand.Version)
                    throw new InvalidDataException("The portable startup confirmation does not match the update.");
                confirm = () => transaction.MarkStarted(AppBrand.Version);
                return true;
            }
            if (args is [SetupStartupArgument, var folder, var setupToken])
            {
                var ticket = ReadSetupTicket(folder);
                if (ticket.Id.ToString("N") != setupToken || ticket.Version != AppBrand.Version || !SameDirectory(ticket.Target, target))
                    throw new InvalidDataException("The setup startup confirmation does not match the update.");
                confirm = () => UpdateFiles.WriteJson(Path.Combine(folder, "setup-ready.json"), new UpdateReady(ticket.Id, AppBrand.Version));
                return true;
            }
            using var guard = PortableUpdateTransaction.Lock(target);
            var pending = PortableUpdateTransaction.Open(target);
            if (pending == null)
                return true;
            if (pending.Phase is UpdatePhase.Confirmed or UpdatePhase.RolledBack)
            { pending.Clean(); return true; }
            if (pending.Healthy())
            { pending.Complete(); return true; }
            string recoveryFolder = Path.GetDirectoryName(pending.RecoveryExecutable)!;
            var recoveryFiles = UpdateFileManifest.Read(recoveryFolder, UpdateChecker.Parse(pending.Version), require: true)!;
            foreach (string binary in new[] { AppBrand.Executable, "Faemyr.dll" })
                if (!UpdateFiles.Matches(Path.Combine(recoveryFolder, binary), recoveryFiles[binary].Sha256))
                    throw new InvalidDataException("The portable recovery helper is incomplete.");
            var start = Start(pending.RecoveryExecutable, recoveryFolder,
             RecoverArgument, target, Environment.ProcessId.ToString());
            start.Environment[RelaunchDirectory] = Environment.CurrentDirectory;
            using var recovery = Process.Start(start);
            if (recovery == null)
                throw new IOException("Faemyr recovery could not start.");
            return false;
        }
        catch (Exception ex) when (Expected(ex))
        {
            ErrorLog.Write("Update startup", ex);
            return false;
        }
    }

    static bool SameDirectory(string a, string b) => PortableUpdateTransaction.Normalize(a)
     .Equals(PortableUpdateTransaction.Normalize(b), StringComparison.OrdinalIgnoreCase);

    static void WaitForExit(string target, int pid)
    {
        if (pid <= 0 || pid == Environment.ProcessId)
            throw new ArgumentException("Invalid update parent process.");
        Process process;
        try
        { process = Process.GetProcessById(pid); }
        catch (ArgumentException) { return; }
        using (process)
        {
            if (process.HasExited)
                return;
            string? exe;
            try
            { exe = process.MainModule?.FileName; }
            catch (Win32Exception) when (process.HasExited) { return; }
            if (exe == null || !SameDirectory(Path.GetDirectoryName(exe)!, target) ||
               !new[] { AppBrand.Executable, "Lyra.exe" }.Contains(Path.GetFileName(exe), StringComparer.OrdinalIgnoreCase))
                throw new InvalidOperationException("The update parent does not belong to this installation.");
            if (!process.WaitForExit(ExitWaitMilliseconds))
                throw new TimeoutException("The old Faemyr process did not close.");
        }
    }

    static void WaitForStartup(Process process, Func<bool> ready)
    {
        var watch = Stopwatch.StartNew();
        Exception? confirmationError = null;
        while (watch.ElapsedMilliseconds < StartupWaitMilliseconds)
        {
            if (process.HasExited)
                throw new IOException($"The updated Faemyr exited during startup ({process.ExitCode}).");
            try
            { if (ready()) return; }
            catch (Exception ex) when (Expected(ex)) { confirmationError = ex; break; }
            Thread.Sleep(100);
        }
        try
        {
            if (!process.HasExited)
                process.Kill();
            if (!process.WaitForExit(5000))
                throw new StartupStillRunningException();
        }
        catch (Win32Exception ex) { throw new StartupStillRunningException(ex); }
        throw new TimeoutException("The updated Faemyr did not finish startup.", confirmationError);
    }

    sealed class StartupStillRunningException(Exception? inner = null) : IOException("The updated Faemyr is still running. Recovery will retry after it closes.", inner);
    sealed record SetupTicket(Guid Id, string Target, string Version);

    static SetupTicket ReadSetupTicket(string folder)
    {
        if (!UpdateChecker.IsWorkspace(folder))
            throw new InvalidDataException("Invalid setup workspace.");
        return UpdateFiles.ReadJson<SetupTicket>(Path.Combine(folder, "setup-ticket.json"));
    }

    static void CheckSetupTarget(string target)
    {
        UpdateFiles.CheckPath(target);
        if (!UpdateChecker.IsSetupInstall(target) || !File.Exists(Path.Combine(target, AppBrand.Executable)))
            throw new InvalidDataException("The selected Faemyr setup installation is incomplete.");
        var protectedDirs = ProtectedDataDirectories(target).ToArray();
        // Inno writes into the existing directory. Inspect every existing program
        // path before handing control over, without traversing library directories.
        CheckSetupEntries(target, protectedDirs);
        using var registry = Registry.CurrentUser.OpenSubKey(UninstallKey);
        string? location = registry?.GetValue("InstallLocation") as string;
#if UPDATE_INTEGRATION_TEST
  if(UpdateIntegrationHooks.IsFixture(target))return;
#endif
        if (string.IsNullOrEmpty(location) || !SameDirectory(location, target))
            throw new InvalidDataException("The registered Faemyr installation directory does not match this copy.");
    }

    static void CheckSetupEntries(string folder, string[] protectedDirs)
    {
        foreach (string entry in Directory.EnumerateFileSystemEntries(folder))
        {
            if (protectedDirs.Any(dir => UpdateFiles.Within(entry, dir)))
                continue;
            UpdateFiles.CheckPath(entry);
            if (Directory.Exists(entry))
                CheckSetupEntries(entry, protectedDirs);
        }
    }

    internal static int RunSetup(string target, int pid, string setup, Version version, bool relaunch)
    {
        try
        {
            using var guard = PortableUpdateTransaction.Lock(target);
            WaitForExit(target, pid);
            CheckSetupTarget(target);
            UpdateFiles.CheckPath(setup);
            string folder = Path.GetDirectoryName(Path.GetFullPath(setup))!;
            if (!UpdateChecker.IsWorkspace(folder) || Path.GetFileName(setup) != $"Faemyr-{version.ToString(3)}{UpdateChecker.SetupSuffix}")
                throw new InvalidDataException("The setup does not belong to this update session.");
            var old = BinaryVersion(Path.Combine(target, "Faemyr.dll"));
            if (old == null || version <= old)
                throw new InvalidDataException("The Windows setup is not newer than this Faemyr.");
            var owned = UpdateFileManifest.Read(target, old);
            long estimated = owned?.Values.Sum(f => f.Length) ?? new FileInfo(setup).Length * 3;
            UpdateFiles.RequireSpace(target, estimated);
            var start = Start(setup, folder, "/SP-", "/SILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/NOCLOSEAPPLICATIONS",
             "/RESTARTEXITCODE=9", "/FAEMYRUPDATE=1", "/DIR=" + PortableUpdateTransaction.Normalize(target), "/LOG=" + Path.Combine(folder, "setup.log"));
            int exitCode;
            using (var installer = Process.Start(start) ?? throw new IOException("The Windows setup could not start."))
            {
                if (!installer.WaitForExit(30 * 60 * 1000))
                    throw new TimeoutException("The Windows setup is still running. Faemyr was not restarted.");
                exitCode = installer.ExitCode;
            }
            Version? installed = BinaryVersion(Path.Combine(target, "Faemyr.dll"));
            Version? executable = BinaryVersion(Path.Combine(target, AppBrand.Executable));
            if (exitCode != 0)
            {
                if (relaunch && exitCode != 9 && installed == old && executable == old &&
                   (owned == null || owned.Values.All(f => UpdateFiles.Matches(Path.Combine(target, f.Path), f.Sha256))))
                {
                    guard.Dispose();
                    using (Launch(target))
                    { }
                }
                throw new IOException(exitCode == 9 ? "Windows must be restarted to finish the Faemyr setup." : $"The Windows setup was cancelled or did not complete (exit {exitCode}).");
            }
            if (installed != version || executable != version)
                throw new IOException("The Windows setup did not install the expected Faemyr in this directory.");
            var current = UpdateFileManifest.Read(target, version, require: true, verifyFiles: true)!;
            foreach (var previous in owned?.Values ?? Enumerable.Empty<ManagedUpdateFile>())
            {
                string path = Path.Combine(target, previous.Path);
                if (current.ContainsKey(previous.Path) || ProtectedDataDirectories(target).Any(dir => UpdateFiles.Within(path, dir)) ||
                   !UpdateFiles.Matches(path, previous.Sha256))
                    continue;
                try
                { File.Delete(path); }
                catch (Exception ex) when (Expected(ex)) { ErrorLog.Write("Setup obsolete file", ex); }
            }
            if (relaunch)
            {
                var ticket = new SetupTicket(Guid.NewGuid(), target, version.ToString(3));
                UpdateFiles.WriteJson(Path.Combine(folder, "setup-ticket.json"), ticket);
                using var started = Launch(target, SetupStartupArgument, folder, ticket.Id.ToString("N"));
                string marker = Path.Combine(folder, "setup-ready.json");
                WaitForStartup(started, () => File.Exists(marker) && UpdateFiles.ReadJson<UpdateReady>(marker) == new UpdateReady(ticket.Id, ticket.Version));
            }
            return 0;
        }
        catch (Exception ex) when (Expected(ex)) { return ReportFailure("Setup update", ex, relaunch); }
    }

    static ProcessStartInfo Start(string exe, string folder, params string[] args)
    {
        var start = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = folder };
        foreach (string arg in args)
            start.ArgumentList.Add(arg);
        return start;
    }

    static Process Launch(string target, params string[] args)
    {
        string cwd = Environment.GetEnvironmentVariable(RelaunchDirectory) ?? target;
        if (!Directory.Exists(cwd))
            cwd = target;
        var start = Start(Path.Combine(target, AppBrand.Executable), cwd, args);
        // 1.0.2 supplied an absolute override even for the default/legacy data path.
        // New handoffs inherit the user's variables exactly.
        if (Environment.GetEnvironmentVariable(LegacyHandoff) == "0")
        {
            string? legacy = Environment.GetEnvironmentVariable("LYRA_DATA_DIRECTORY") ?? Environment.GetEnvironmentVariable("AHENK_DATA_DIRECTORY");
            string fallback = legacy is { Length: > 0 } ? Path.GetFullPath(legacy, cwd) : Path.Combine(target, "data");
            string? effective = Environment.GetEnvironmentVariable(DataVariable);
            if (effective == null || SameDirectory(fallback, effective))
                start.Environment.Remove(DataVariable);
        }
        start.Environment.Remove(LegacyHandoff);
        start.Environment.Remove(RelaunchDirectory);
        return Process.Start(start) ?? throw new IOException("Faemyr could not restart.");
    }

    static int ReportFailure(string context, Exception error, bool show)
    {
        ErrorLog.Write(context, error);
#if UPDATE_INTEGRATION_TEST
  if(UpdateIntegrationHooks.Enabled)return 1;
#endif
        if (show)
            MessageBox.Show(L.T("Güncelleme tamamlanamadı. Ayrıntılar hata günlüğünde.") + "\n\n" + error.Message,
         "Faemyr", MessageBoxButton.OK, MessageBoxImage.Warning);
        return 1;
    }
}
