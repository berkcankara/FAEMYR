using System.IO;
using System.Windows.Threading;

namespace Faemyr;

public partial class MainWindow
{
    readonly List<FileSystemWatcher> folderWatchers = [];
    readonly Dictionary<string, int> changedPaths = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> changedDirectories = new(StringComparer.OrdinalIgnoreCase);
    readonly DispatcherTimer importTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    readonly CancellationTokenSource importsCancelled = new(); bool importing; int watcherGeneration;
    void InitializeFolderWatching() { RegisterFolderWatchers(); libraryReconcilePending = true; importTimer.Tick += async (_, _) => await ImportChangedFiles(); importTimer.Start(); }
    async void RegisterFolderWatchers()
    {
        int generation = ++watcherGeneration;
        var roots = store.Roots();
        foreach (var w in folderWatchers)
            w.Dispose();
        folderWatchers.Clear();
        var result = await Task.Run(() =>
        {
            var watchers = new List<FileSystemWatcher>();
            var errors = new List<string>();
            foreach (string root in roots)
                try
                {
                    if (!Directory.Exists(root))
                        continue;
                    var w = new FileSystemWatcher(root) { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.DirectoryName | NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size, InternalBufferSize = 32768 };
                    try
                    {
                        w.Created += FileChanged;
                        w.Changed += FileChanged;
                        w.Deleted += FileChanged;
                        w.Renamed += FileRenamed;
                        w.Error += (_, _) => { if (!closed) Dispatcher.BeginInvoke(() => { if (!closed) { libraryReconcilePending = true; Status.Text = L.T("Klasör izleyicisi yoğunluk nedeniyle değişiklik kaçırmış olabilir; Arşivi yenile ile tamamlayabilirsin."); } }); };
                        w.EnableRaisingEvents = true;
                        watchers.Add(w);
                    }
                    catch { w.Dispose(); throw; }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { errors.Add(ex.Message); }
            return (Watchers: watchers, Errors: errors);
        });
        if (closed || generation != watcherGeneration)
        { foreach (var w in result.Watchers) w.Dispose(); return; }
        folderWatchers.AddRange(result.Watchers);
        if (result.Errors.Count > 0)
            Status.Text = L.T("Klasör izlenemedi: ") + string.Join(" · ", result.Errors);
    }
    void FileRenamed(object sender, RenamedEventArgs e)
    {
        if (closed)
            return;
        Dispatcher.BeginInvoke(() =>
        {
            if (closed)
                return;
            try
            {
                if (Directory.Exists(e.FullPath))
                    foreach (string source in library.Select(t => t.AudioPath).Distinct(StringComparer.OrdinalIgnoreCase).Where(p => p.StartsWith(e.OldFullPath + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)).ToArray())
                        RelocateLibraryFile(source, System.IO.Path.Combine(e.FullPath, System.IO.Path.GetRelativePath(e.OldFullPath, source)));
                else if (File.Exists(e.FullPath) && library.Any(t => t.AudioPath.Equals(e.OldFullPath, StringComparison.OrdinalIgnoreCase)))
                    RelocateLibraryFile(e.OldFullPath, e.FullPath);
                libraryReconcilePending = true;
                RefreshView();
                FileChanged(sender, e);
            }
            catch (Exception ex) { Status.Text = L.T("Taşınan kayıt eşleştirilemedi: ") + ex.Message; }
        });
    }
    void FileChanged(object s, FileSystemEventArgs e)
    {
        if (e.ChangeType == WatcherChangeTypes.Deleted && !closed)
            Dispatcher.BeginInvoke(() => { if (!closed) libraryReconcilePending = true; });
        string path = e.FullPath;
        if (path.StartsWith(Paths.Data + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || path.Equals(Paths.Data, StringComparison.OrdinalIgnoreCase))
            return;
        // A folder moved or renamed into place reports only the folder itself, not
        // the files inside it; queue the folder so its music is imported too.
        if (e.ChangeType is WatcherChangeTypes.Created or WatcherChangeTypes.Renamed && Directory.Exists(path))
        {
            if (!closed)
            { string folder = path; Dispatcher.BeginInvoke(() => { if (!closed) changedDirectories.Add(folder); }); }
            return;
        }
        var ext = System.IO.Path.GetExtension(path);
        if (ext.Equals(".wvc", StringComparison.OrdinalIgnoreCase))
            path = System.IO.Path.ChangeExtension(path, ".wv");
        else if (!Extensions.Contains(ext))
            return;
        if (closed)
            return;
        string pending = path;
        Dispatcher.BeginInvoke(() => { if (!closed) changedPaths[pending] = 0; });
    }
    async Task ImportChangedFiles()
    {
        if (closed || importing || reconcilingLibrary || scanCts != null || (!libraryReconcilePending && changedPaths.Count == 0 && changedDirectories.Count == 0))
            return;
        importing = true;
        try
        {
            bool imported = false;
            if (changedDirectories.Count > 0)
            {
                var folders = changedDirectories.ToArray();
                changedDirectories.Clear();
                foreach (string folder in folders)
                { try { imported |= await ImportDirectoryAsync(folder, importsCancelled.Token) > 0; } catch (OperationCanceledException) { return; } if (closed) return; }
            }
            var batch = changedPaths.Take(12).ToList();
            foreach (var item in batch)
            {
                changedPaths.Remove(item.Key);
                if (!File.Exists(item.Key))
                    continue;
                try
                { var cuePaths = library.Where(t => t.IsCue && t.AudioPath.Equals(item.Key, StringComparison.OrdinalIgnoreCase)).Select(t => t.CueSheetPath).Distinct(StringComparer.OrdinalIgnoreCase).Where(File.Exists).ToArray(); if (cuePaths.Length > 0) { foreach (var cue in cuePaths) { var tracks = await Task.Run(() => ReadLibraryFile(cue, importsCancelled.Token), importsCancelled.Token); if (closed) return; ApplyImportedTracks(cue, tracks); } } else { var tracks = await Task.Run(() => ReadLibraryFile(item.Key, importsCancelled.Token), importsCancelled.Token); if (closed) return; ApplyImportedTracks(item.Key, tracks); } }
                catch (OperationCanceledException) { return; }
                catch (Exception ex) { if (!closed) { if (item.Value < 4 && !changedPaths.ContainsKey(item.Key)) changedPaths[item.Key] = item.Value + 1; else Status.Text = L.T("Otomatik eklenemedi: ") + System.IO.Path.GetFileName(item.Key) + " · " + ex.Message; } continue; }
                imported = true;
            }
            if (!closed && libraryReconcilePending)
            { libraryReconcilePending = false; await ReconcileLibraryAsync(ct: importsCancelled.Token); }
            if (imported && !closed)
                RefreshView();
        }
        finally { importing = false; }
    }
    // Imports a folder that appeared as a whole, as a rescan of that folder
    // would: CUE sheets first, files the library already has unchanged skipped,
    // and audio files covered by a CUE sheet not added again on their own.
    async Task<int> ImportDirectoryAsync(string directory, CancellationToken ct)
    {
        if (!Directory.Exists(directory))
            return 0;
        var known = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in library)
            if (!t.IsCue)
                known[t.Path] = t.Modified;
        var cueAudio = library.Where(t => t.IsCue).Select(t => t.AudioPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var files = await Task.Run(() => Walk(directory, _ => { }).Select(path => { long modified; try { modified = File.GetLastWriteTimeUtc(path).Ticks; } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { modified = -1; } return (Path: path, Modified: modified, Cue: path.EndsWith(".cue", StringComparison.OrdinalIgnoreCase)); })
         .Where(file => file.Modified >= 0).OrderByDescending(file => file.Cue).ToArray(), ct);
        int added = 0;
        foreach (var (path, modified, cue) in files)
        {
            ct.ThrowIfCancellationRequested();
            if (closed)
                break;
            if (!cue && (cueAudio.Contains(path) || known.TryGetValue(path, out long old) && old == modified))
                continue;
            List<Track> tracks;
            try
            { tracks = await Task.Run(() => ReadLibraryFile(path, ct), ct); }
            catch (OperationCanceledException) { throw; }
            catch (Exception) { changedPaths.TryAdd(path, 1); continue; }// Still being copied, for example; retried with the file queue.
            if (closed)
                break;
            ApplyImportedTracks(path, tracks);
            foreach (var track in tracks)
                if (track.IsCue)
                    cueAudio.Add(track.AudioPath);
            added += tracks.Count;
        }
        return added;
    }
    void StopFolderWatching() { watcherGeneration++; importTimer.Stop(); importsCancelled.Cancel(); foreach (var w in folderWatchers) w.Dispose(); folderWatchers.Clear(); }
}
