using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Threading;
using SmartNotes.Core.Models;

namespace SmartNotes.Core.Services;

/// <summary>
/// Keeps the notes the same on several PCs through a folder the user already syncs (OneDrive, Dropbox, a NAS).
/// No account and no server: the notes stay in the local data folder as before, and each PC also writes a copy of
/// them to &lt;sync folder&gt;\SmartNotes Sync\notes-&lt;pc&gt;-&lt;id&gt;.json, 3 s after its last save. It reads the other PCs'
/// files when they change (file watcher, plus a check every minute because watchers miss events on network and
/// cloud folders) and merges them with <see cref="SyncMerge"/>. Every PC only ever writes its own file.
/// Before the first sync with a folder, the notes are backed up (backups\&lt;date&gt;-before-sync).
/// Everything that touches the sync folder runs in the background: a NAS that is switched off takes many seconds to
/// answer, and on the UI thread every note would freeze that long, once a minute. The results come back to the UI thread.
/// </summary>
public sealed class SyncService : IDisposable
{
    public const string SubfolderName = "SmartNotes Sync";
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };
    private static string TombstoneFile => Path.Combine(AppPaths.DataFolder, "sync-deleted.json");

    private readonly NoteStorageService _storage;
    private readonly SettingsService _settings;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _writeTimer;
    private readonly DispatcherTimer _readTimer;
    private readonly DispatcherTimer _pollTimer;
    private readonly Dictionary<Guid, DateTime> _deleted;
    private FileSystemWatcher? _watcher;
    private string _lastWritten = "";
    private Dictionary<string, DateTime> _seenFiles = new(StringComparer.OrdinalIgnoreCase);

    // UI thread only: one read and one write at a time; what was started for a previous folder is ignored when it returns
    private int _generation;
    private bool _reading, _readAgain;
    private Task? _writing;

    /// <summary>Changes from the other PCs, to be applied to the open notes (on the UI thread).</summary>
    public event Action<SyncPlan>? PlanReady;

    /// <summary>For Settings: when this PC last read the folder and how many other PCs it saw there.</summary>
    public DateTime? LastSync { get; private set; }
    public int OtherDevices { get; private set; }
    public string? LastError { get; private set; }

    public SyncService(NoteStorageService storage, SettingsService settings, Dispatcher dispatcher)
    {
        _storage = storage;
        _settings = settings;
        _dispatcher = dispatcher;
        _deleted = LoadTombstones();
        _writeTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromSeconds(3) };
        _writeTimer.Tick += (s, e) => { _writeTimer.Stop(); WriteNow(); };
        _readTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromSeconds(1.5) };
        _readTimer.Tick += (s, e) => { _readTimer.Stop(); CheckNow(); };
        _pollTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromMinutes(1) };
        _pollTimer.Tick += (s, e) => CheckNow();

        _storage.Saved += OnLocalSaved;
        _storage.NoteDeleted += OnLocalDeleted;
        _storage.NoteRestored += OnLocalRestored;
    }

    public bool IsOn => !string.IsNullOrWhiteSpace(_settings.Settings.SyncFolder);

    public string? SyncDirectory => IsOn ? Path.Combine(_settings.Settings.SyncFolder, SubfolderName) : null;

    private string DeviceId
    {
        get
        {
            var s = _settings.Settings;
            if (string.IsNullOrWhiteSpace(s.SyncDeviceId))
            {
                s.SyncDeviceId = Guid.NewGuid().ToString("N");
                _settings.Save();
            }
            return s.SyncDeviceId;
        }
    }

    public string OwnFileName => $"notes-{Sanitize(Environment.MachineName)}-{DeviceId[..8]}.json";

    /// <summary>Starts (or restarts, after the folder changed) syncing; does nothing while sync is off.</summary>
    public void Restart()
    {
        StopWatching();
        LastError = null;
        if (!IsOn) return;
        var s = _settings.Settings;
        if (!string.Equals(s.SyncBackedUpFor, s.SyncFolder, StringComparison.OrdinalIgnoreCase))
        {
            // a new folder may bring in notes from other PCs: keep this PC's notes as they were first
            // (in the data folder, so it is done even if the sync folder can't be reached until later)
            DataBackupService.Snapshot("before-sync");
            s.SyncBackedUpFor = s.SyncFolder;
            _settings.Save();
        }
        _pollTimer.Start();
        CheckNow();
        WriteNow();
    }

    /// <summary>Makes sure the folder is there and watches it. Throws while it can't be reached (the minute check tries again).</summary>
    private FileSystemWatcher Watch(string dir)
    {
        Directory.CreateDirectory(dir);
        var watcher = new FileSystemWatcher(dir, "notes-*.json")
        {
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
            IncludeSubdirectories = false,
        };
        watcher.Changed += OnFolderChanged;
        watcher.Created += OnFolderChanged;
        watcher.Renamed += OnFolderChanged;
        // the connection to a network folder dropped: set the watcher up again with the next check
        watcher.Error += (s, e) => _dispatcher.BeginInvoke(() =>
        {
            if (_watcher != watcher) return;
            watcher.Dispose();
            _watcher = null;
        });
        try
        {
            watcher.EnableRaisingEvents = true;
        }
        catch
        {
            watcher.Dispose();
            throw;
        }
        AppLog.Write($"Sync: watching {dir}.");
        return watcher;
    }

    private void OnFolderChanged(object sender, FileSystemEventArgs e)
    {
        if (string.Equals(e.Name, OwnFileName, StringComparison.OrdinalIgnoreCase)) return;
        _dispatcher.BeginInvoke(() => { _readTimer.Stop(); _readTimer.Start(); });
    }

    private void OnLocalSaved() => _dispatcher.BeginInvoke(() =>
    {
        if (!IsOn) return;
        _writeTimer.Stop();
        _writeTimer.Start();
    });

    private void OnLocalDeleted(Guid id, DateTime at)
    {
        lock (_deleted) _deleted[id] = at;
        SaveTombstones();
    }

    private void OnLocalRestored(Guid id)
    {
        lock (_deleted) _deleted.Remove(id);
        SaveTombstones();
    }

    /// <summary>Writes this PC's file (only when something changed since the last write), in the background.</summary>
    public void WriteNow() => WriteNow(wait: false);

    private void WriteNow(bool wait)
    {
        if (!IsOn) return;
        if (_writing is { IsCompleted: false })
        {
            if (!wait)
            {
                _writeTimer.Stop();
                _writeTimer.Start(); // after the one that is running
                return;
            }
            try { _writing.Wait(TimeSpan.FromSeconds(5)); } catch { } // it logs its own errors
        }
        try
        {
            var snapshot = new SyncSnapshot
            {
                DeviceId = DeviceId,
                DeviceName = Environment.MachineName,
                WrittenAt = DateTime.Now,
                Notes = _storage.Notes.Where(n => !n.IsUntouchedSample).ToList(), // a new PC's welcome notes stay on it
                Deleted = CurrentTombstones().Select(kv => new SyncTombstone { Id = kv.Key, DeletedAt = kv.Value }).ToList(),
            };
            string body = JsonSerializer.Serialize(new { snapshot.Notes, snapshot.Deleted }, JsonOptions);
            if (body == _lastWritten) return;
            string text = JsonSerializer.Serialize(snapshot, JsonOptions); // here: the notes belong to the UI thread
            string dir = SyncDirectory!, file = Path.Combine(dir, OwnFileName);
            int generation = _generation;
            void Write()
            {
                Directory.CreateDirectory(dir);
                AtomicFile.WriteAllText(file, text);
            }
            if (wait)
            {
                Write();
                _lastWritten = body;
                return;
            }
            _writing = Task.Run(() =>
            {
                Exception? problem = null;
                try { Write(); }
                catch (Exception ex)
                {
                    problem = ex;
                    AppLog.Error("Writing to the sync folder", ex);
                }
                _dispatcher.BeginInvoke(() =>
                {
                    if (generation != _generation) return;
                    if (problem == null) _lastWritten = body;
                    else LastError = problem.Message;
                });
            });
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            AppLog.Error("Writing to the sync folder", ex);
        }
    }

    /// <summary>Looks (in the background) for changes in the other PCs' files and hands them to <see cref="PlanReady"/>.
    /// Also writes this PC's file again if the last try failed.</summary>
    public void CheckNow()
    {
        if (!IsOn) return;
        if (_reading)
        {
            _readAgain = true;
            return;
        }
        _reading = true;
        _readAgain = false;
        int generation = _generation;
        string dir = SyncDirectory!, ownFile = OwnFileName, deviceId = DeviceId;
        bool watch = _watcher == null;
        var seen = _seenFiles;
        Task.Run(() =>
        {
            FileSystemWatcher? watcher = null;
            FolderRead? read = null;
            Exception? problem = null;
            try
            {
                if (watch) watcher = Watch(dir);
                read = ReadFolder(dir, ownFile, deviceId, seen);
            }
            catch (Exception ex)
            {
                problem = ex; // e.g. the NAS is offline: the minute check keeps trying
            }
            _dispatcher.BeginInvoke(() => FolderWasRead(generation, watcher, read, problem));
        });
    }

    private void FolderWasRead(int generation, FileSystemWatcher? watcher, FolderRead? read, Exception? problem)
    {
        _reading = false;
        if (generation != _generation)
        {
            watcher?.Dispose(); // the folder was changed or sync turned off meanwhile
            if (_readAgain) CheckNow();
            return;
        }
        if (watcher != null) _watcher = watcher;
        if (problem != null || read == null)
        {
            string message = problem?.Message ?? "";
            if (message != LastError) AppLog.Write($"[Error] Reading the sync folder: {problem?.GetType().Name}: {message}"); // once, not every minute
            LastError = message;
            return;
        }

        bool wasUnreachable = LastError != null;
        LastSync = DateTime.Now;
        LastError = null;
        if (read.Snapshots != null)
        {
            _seenFiles = read.Seen;
            OtherDevices = read.Snapshots.Select(r => r.DeviceId).Distinct().Count();
            try
            {
                var plan = SyncMerge.Plan(_storage.Notes, CurrentTombstones(), read.Snapshots);
                if (!plan.IsEmpty)
                {
                    AppLog.Write($"Sync: {plan.Added.Count} new, {plan.Updated.Count} changed, {plan.Deleted.Count} deleted on another PC.");
                    PlanReady?.Invoke(plan);
                }
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                AppLog.Error("Merging the other PCs' notes", ex);
            }
        }
        if (wasUnreachable) WriteNow(); // what couldn't be written while the folder was away
        if (_readAgain) CheckNow();
    }

    /// <param name="Snapshots">Every other PC's notes, or null when no file changed since the last look.</param>
    /// <param name="Seen">The time stamps of the files that were read.</param>
    internal sealed record FolderRead(List<SyncSnapshot>? Snapshots, Dictionary<string, DateTime> Seen);

    /// <summary>
    /// The other PCs' files in <paramref name="dir"/>. Unchanged files (same time stamps as in <paramref name="seen"/>) are
    /// not opened at all; if one changed, all are read, because the merge has to see every PC's notes and deletions together.
    /// </summary>
    internal static FolderRead ReadFolder(string dir, string ownFile, string deviceId, IReadOnlyDictionary<string, DateTime> seen)
    {
        var stamps = Directory.GetFiles(dir, "notes-*.json")
            .Where(f => !string.Equals(Path.GetFileName(f), ownFile, StringComparison.OrdinalIgnoreCase))
            .ToDictionary(f => f, File.GetLastWriteTimeUtc, StringComparer.OrdinalIgnoreCase);
        var read = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        if (stamps.Count == seen.Count && stamps.All(s => seen.TryGetValue(s.Key, out var before) && before == s.Value))
        {
            return new FolderRead(null, stamps);
        }
        var snapshots = new List<SyncSnapshot>();
        foreach (var (file, stamp) in stamps)
        {
            // a file that can't be read right now is not marked as seen, so the next look tries it again
            if (ReadSnapshot(file) is not { } snapshot) continue;
            read[file] = stamp;
            if (snapshot.DeviceId != deviceId) snapshots.Add(snapshot); // else: this PC under an earlier name
        }
        return new FolderRead(snapshots, read);
    }

    /// <summary>Another PC's file, or null when it can't be read right now (half-written, locked, damaged).</summary>
    public static SyncSnapshot? ReadSnapshot(string file)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                var snapshot = JsonSerializer.Deserialize<SyncSnapshot>(File.ReadAllText(file));
                if (snapshot == null || snapshot.Format != 1) return null;
                snapshot.DeviceId ??= "";
                snapshot.Notes ??= new();
                snapshot.Notes.RemoveAll(n => n == null || n.Id == Guid.Empty);
                foreach (var note in snapshot.Notes) NoteStorageService.Repair(note); // like this PC's own notes: no null lists in a window
                snapshot.Deleted ??= new();
                return snapshot;
            }
            catch (IOException)
            {
                System.Threading.Thread.Sleep(150);
            }
            catch (Exception ex)
            {
                AppLog.Error($"Unreadable sync file {Path.GetFileName(file)}", ex);
                return null;
            }
        }
        return null;
    }

    private Dictionary<Guid, DateTime> CurrentTombstones()
    {
        var oldest = DateTime.Now - SyncMerge.TombstoneLifetime;
        lock (_deleted)
        {
            foreach (var id in _deleted.Where(kv => kv.Value < oldest).Select(kv => kv.Key).ToList()) _deleted.Remove(id);
            return new Dictionary<Guid, DateTime>(_deleted);
        }
    }

    private static Dictionary<Guid, DateTime> LoadTombstones()
    {
        try
        {
            if (File.Exists(TombstoneFile))
            {
                var list = JsonSerializer.Deserialize<List<SyncTombstone>>(File.ReadAllText(TombstoneFile));
                if (list != null) return list.Where(t => t != null).GroupBy(t => t.Id).ToDictionary(g => g.Key, g => g.Max(t => t.DeletedAt));
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Reading the list of deleted notes", ex);
        }
        return new Dictionary<Guid, DateTime>();
    }

    private void SaveTombstones()
    {
        try
        {
            var list = CurrentTombstones().Select(kv => new SyncTombstone { Id = kv.Key, DeletedAt = kv.Value }).ToList();
            AtomicFile.WriteAllText(TombstoneFile, JsonSerializer.Serialize(list, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex)
        {
            AppLog.Error("Saving the list of deleted notes", ex);
        }
    }

    private static string Sanitize(string s) => string.Concat(s.Select(c => char.IsLetterOrDigit(c) || c == '-' ? c : '-'));

    private void StopWatching()
    {
        _generation++;
        _pollTimer.Stop();
        _readTimer.Stop();
        if (_watcher != null)
        {
            _watcher.EnableRaisingEvents = false;
            _watcher.Dispose();
            _watcher = null;
        }
        _seenFiles = new(StringComparer.OrdinalIgnoreCase); // a new one: a read in the background may still use the old one
        _lastWritten = "";
    }

    public void Dispose()
    {
        if (_writeTimer.IsEnabled)
        {
            _writeTimer.Stop();
            WriteNow(wait: true); // edits from the last 3 seconds
        }
        else if (_writing is { IsCompleted: false })
        {
            try { _writing.Wait(TimeSpan.FromSeconds(5)); } catch { }
        }
        StopWatching();
        _storage.Saved -= OnLocalSaved;
        _storage.NoteDeleted -= OnLocalDeleted;
        _storage.NoteRestored -= OnLocalRestored;
    }
}
