using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Threading;

namespace Satsuma.Core;

public sealed class TodoItem
{
    public string Text { get; set; } = "";
    public bool Done { get; set; }
}

public sealed class ShelfNote
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    public DateTime Updated { get; set; } = DateTime.Now;

    /// <summary>The links in the body, in order.</summary>
    [JsonIgnore] public List<string> Links => Satsuma.Core.Links.Find(Body);

    /// <summary>The title if it has one, else what the link is ("Google Sheet"), else the first line.</summary>
    [JsonIgnore]
    public string DisplayTitle
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(Title)) return Title.Trim();
            var first = FirstLine(Body);
            if (first.Length == 0) return "Untitled note";
            var links = Satsuma.Core.Links.Find(first);
            return links.Count == 1 && first == links[0] ? Satsuma.Core.Links.Label(links[0]) : first;
        }
    }

    static string FirstLine(string s) => s.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "";
}

public sealed class ShelfProject
{
    public string Name { get; set; } = "";
    /// <summary>Files and folders parked on the shelf. They can live anywhere; the project folder is just the default home.</summary>
    public List<string> Items { get; set; } = new();
    /// <summary>Separate titled notes, newest first.</summary>
    [JsonPropertyName("NoteList")] public List<ShelfNote> Notes { get; set; } = new();
    /// <summary>The single notes box from early 1.2.0 builds. Moved into <see cref="Notes"/> on load, then dropped.</summary>
    [JsonPropertyName("Notes"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? LegacyNotes { get; set; }
    public List<TodoItem> Todos { get; set; } = new();
}

public enum ShelfTab { Files, Notes, Todo }

public sealed class ShelfData
{
    public string Active { get; set; } = ShelfStore.DefaultProject;
    public List<ShelfProject> Projects { get; set; } = new();
}

/// <summary>
/// The shelf's saved state: projects, each with its parked files, notes and to-dos. Every project also has a real
/// folder under Documents\Satsuma Shelf. Snips are saved there, and any file that appears in it (from Explorer,
/// a script or Claude Code) shows up on the shelf. Other apps can also send files with <c>Satsuma.exe --shelf</c>.
/// All members are used on the UI thread.
/// </summary>
public static class ShelfStore
{
    public const string DefaultProject = "General";
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.Never };
    static string DataFile => Path.Combine(AppPaths.DataDir, "shelf.json");
    public static string InboxDir => Path.Combine(AppPaths.DataDir, "inbox");
    public static string Root { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Satsuma Shelf");

    static ShelfData _data = new();
    static bool _loaded;
    static FileSystemWatcher? _rootWatcher, _inboxWatcher;
    static DispatcherTimer? _saveTimer;
    static Dispatcher? _ui;

    /// <summary>Raised after anything changes (items, projects, notes, active project).</summary>
    public static event Action? Changed;
    /// <summary>Raised when files arrive from outside (the watched folder or the inbox), so the shelf can show itself.</summary>
    public static event Action<string, ShelfTab>? Arrived;

    public static IReadOnlyList<ShelfProject> Projects { get { EnsureLoaded(); return _data.Projects; } }

    public static ShelfProject Active
    {
        get
        {
            EnsureLoaded();
            return Find(_data.Active) ?? _data.Projects[0];
        }
    }

    public static string FolderFor(string project) => Path.Combine(Root, project);

    // ------------------------------------------------------------------ lifecycle

    /// <summary>Loads saved state and starts watching the project folders and the inbox. Call once on the UI thread.</summary>
    public static void Start(Dispatcher ui)
    {
        _ui = ui;
        EnsureLoaded();
        try
        {
            Directory.CreateDirectory(Root);
            _rootWatcher = new FileSystemWatcher(Root) { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName };
            _rootWatcher.Created += (_, e) => OnFolderEvent(e.FullPath);
            _rootWatcher.Renamed += (_, e) => OnFolderEvent(e.FullPath);
            _rootWatcher.EnableRaisingEvents = true;
        }
        catch (Exception ex) { Log.Warn("Shelf folder watch failed: " + ex.Message); }
        try
        {
            Directory.CreateDirectory(InboxDir);
            _inboxWatcher = new FileSystemWatcher(InboxDir, "*.json") { NotifyFilter = NotifyFilters.FileName };
            _inboxWatcher.Created += (_, _) => Post(DrainInbox);
            _inboxWatcher.Renamed += (_, _) => Post(DrainInbox);
            _inboxWatcher.EnableRaisingEvents = true;
        }
        catch (Exception ex) { Log.Warn("Shelf inbox watch failed: " + ex.Message); }
        DrainInbox();
    }

    static void Post(Action a) => _ui?.BeginInvoke(a);

    static void EnsureLoaded()
    {
        if (_loaded) return;
        _loaded = true;
        try
        {
            if (File.Exists(DataFile)) _data = JsonSerializer.Deserialize<ShelfData>(File.ReadAllText(DataFile), Json) ?? new ShelfData();
        }
        catch (Exception ex)
        {
            // Keep the unreadable file; the next save would otherwise replace it with an empty shelf.
            Log.Warn("Shelf load failed, starting empty: " + ex.Message);
            try { File.Copy(DataFile, DataFile + $".unreadable-{DateTime.Now:yyyyMMdd-HHmmss}", true); } catch { }
            _data = new ShelfData();
        }
        _data.Projects.RemoveAll(p => string.IsNullOrWhiteSpace(p.Name));
        bool migrated = false;
        foreach (var p in _data.Projects)
        {
            p.Notes ??= new();
            p.Notes.RemoveAll(n => n == null);
            if (p.LegacyNotes != null)
            {
                if (p.LegacyNotes.Trim().Length > 0) p.Notes.Insert(0, new ShelfNote { Body = p.LegacyNotes.Trim() });
                p.LegacyNotes = null;
                migrated = true;
            }
        }
        // Folders made in Explorer become projects too.
        try
        {
            if (Directory.Exists(Root))
                foreach (var dir in Directory.EnumerateDirectories(Root))
                {
                    var name = Path.GetFileName(dir);
                    if (!name.StartsWith('.') && Find(name) == null) _data.Projects.Add(new ShelfProject { Name = name });
                }
        }
        catch { }
        if (Find(DefaultProject) == null) _data.Projects.Insert(0, new ShelfProject { Name = DefaultProject });
        foreach (var p in _data.Projects) p.Items.RemoveAll(i => !File.Exists(i) && !Directory.Exists(i));
        if (Find(_data.Active) == null) _data.Active = DefaultProject;
        if (migrated)
        {
            try { if (!File.Exists(DataFile + ".before-notes")) File.Copy(DataFile, DataFile + ".before-notes"); } catch { }
            SaveNow();
        }
    }

    static ShelfProject? Find(string name) => _data.Projects.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Saves soon (coalesces bursts of edits such as typing notes).</summary>
    public static void SaveSoon()
    {
        if (_ui == null) { SaveNow(); return; }
        _saveTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(600), DispatcherPriority.Background, (_, _) => { _saveTimer!.Stop(); SaveNow(); }, _ui);
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    public static void SaveNow()
    {
        if (!_loaded) return; // never overwrite the saved shelf with an empty one
        _saveTimer?.Stop();
        try
        {
            Directory.CreateDirectory(AppPaths.DataDir);
            string tmp = DataFile + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_data, Json));
            File.Move(tmp, DataFile, true);
        }
        catch (Exception ex) { Log.Warn("Shelf save failed: " + ex.Message); }
    }

    static void Touch()
    {
        SaveSoon();
        Changed?.Invoke();
    }

    // ------------------------------------------------------------------ projects

    public static void SetActive(string name)
    {
        var p = Find(name) ?? throw new ArgumentException("No such project: " + name);
        if (p.Name == _data.Active) return;
        _data.Active = p.Name;
        Touch();
    }

    /// <summary>Returns a usable folder name: invalid characters removed, trimmed, not empty.</summary>
    public static string CleanName(string name)
    {
        var bad = Path.GetInvalidFileNameChars();
        var clean = new string(name.Where(c => !bad.Contains(c)).ToArray()).Trim().TrimEnd('.');
        return clean.Length == 0 ? "" : clean.Length > 60 ? clean[..60].Trim() : clean;
    }

    /// <summary>Creates the project (and its folder) if needed and returns it.</summary>
    public static ShelfProject GetOrCreate(string name)
    {
        EnsureLoaded();
        name = CleanName(name);
        if (name.Length == 0) name = DefaultProject;
        var p = Find(name);
        if (p == null)
        {
            p = new ShelfProject { Name = name };
            _data.Projects.Add(p);
            Touch();
        }
        try { Directory.CreateDirectory(FolderFor(p.Name)); } catch (Exception ex) { Log.Warn("Couldn't create project folder: " + ex.Message); }
        return p;
    }

    /// <summary>Removes a project from the shelf. Its folder and files stay on disk.</summary>
    public static void RemoveProject(string name)
    {
        var p = Find(name);
        if (p == null || p.Name == DefaultProject) return;
        _data.Projects.Remove(p);
        if (string.Equals(_data.Active, name, StringComparison.OrdinalIgnoreCase)) _data.Active = DefaultProject;
        Touch();
    }

    // ------------------------------------------------------------------ items

    public static bool Add(IEnumerable<string> paths, ShelfProject? project = null)
    {
        project ??= Active;
        bool any = false;
        foreach (var raw in paths)
        {
            string path;
            try { path = Path.GetFullPath(raw.Trim().Trim('"')); } catch { continue; }
            if (!File.Exists(path) && !Directory.Exists(path)) continue;
            if (project.Items.Any(i => string.Equals(i, path, StringComparison.OrdinalIgnoreCase))) continue;
            project.Items.Add(path);
            any = true;
        }
        if (any) Touch();
        return any;
    }

    public static void Remove(IEnumerable<string> paths, ShelfProject? project = null)
    {
        project ??= Active;
        var set = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
        if (project.Items.RemoveAll(set.Contains) > 0) Touch();
    }

    public static void Clear(ShelfProject? project = null)
    {
        project ??= Active;
        if (project.Items.Count == 0) return;
        project.Items.Clear();
        Touch();
    }

    /// <summary>Drops entries whose files were moved or deleted. Returns true if any were removed.</summary>
    public static bool Prune(ShelfProject? project = null)
    {
        project ??= Active;
        if (project.Items.RemoveAll(i => !File.Exists(i) && !Directory.Exists(i)) == 0) return false;
        Touch();
        return true;
    }

    /// <summary>
    /// Moves items to another project. Files that live in the source project's folder are moved on disk to the
    /// target's folder; files that live elsewhere just change which list they're on.
    /// </summary>
    public static void MoveTo(IEnumerable<string> paths, string targetName)
    {
        var source = Active;
        var target = GetOrCreate(targetName);
        if (ReferenceEquals(source, target)) return;
        string srcFolder = FolderFor(source.Name), dstFolder = FolderFor(target.Name);
        foreach (var path in paths.ToList())
        {
            string final = path;
            try
            {
                if (string.Equals(Path.GetDirectoryName(path.TrimEnd('\\')), srcFolder, StringComparison.OrdinalIgnoreCase))
                {
                    string dest = Path.Combine(dstFolder, Path.GetFileName(path.TrimEnd('\\')));
                    if (File.Exists(dest) || Directory.Exists(dest))
                        dest = Ops.OutputPaths.Unique(dstFolder, Path.GetFileNameWithoutExtension(path), Directory.Exists(path) ? "" : Path.GetExtension(path).TrimStart('.'));
                    // Ignore the watcher event for the moved file; we add it to the target ourselves.
                    if (Directory.Exists(path)) Directory.Move(path, dest); else File.Move(path, dest);
                    final = dest;
                }
            }
            catch (Exception ex) { Log.Warn($"Couldn't move {path}: {ex.Message}"); }
            source.Items.RemoveAll(i => string.Equals(i, path, StringComparison.OrdinalIgnoreCase));
            if (!target.Items.Any(i => string.Equals(i, final, StringComparison.OrdinalIgnoreCase))) target.Items.Add(final);
        }
        Touch();
    }

    /// <summary>Copies a file into the active project's folder and swaps the shelf entry for the copy.</summary>
    public static string CopyIntoProject(string path)
    {
        var project = Active;
        string folder = FolderFor(project.Name);
        Directory.CreateDirectory(folder);
        string name = Path.GetFileName(path.TrimEnd('\\'));
        string dest = Path.Combine(folder, name);
        if (string.Equals(Path.GetFullPath(path), dest, StringComparison.OrdinalIgnoreCase)) return path;
        if (File.Exists(dest) || Directory.Exists(dest))
            dest = Ops.OutputPaths.Unique(folder, Path.GetFileNameWithoutExtension(name), Directory.Exists(path) ? "" : Path.GetExtension(name).TrimStart('.'));
        if (Directory.Exists(path)) Microsoft.VisualBasic.FileIO.FileSystem.CopyDirectory(path, dest, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs);
        else File.Copy(path, dest);
        int index = project.Items.FindIndex(i => string.Equals(i, path, StringComparison.OrdinalIgnoreCase));
        project.Items.RemoveAll(i => string.Equals(i, dest, StringComparison.OrdinalIgnoreCase));
        if (index >= 0) project.Items[index] = dest; else project.Items.Add(dest);
        Touch();
        return dest;
    }

    // ------------------------------------------------------------------ notes and to-dos

    /// <summary>Adds a note at the top of the project's list.</summary>
    public static ShelfNote AddNote(string title, string body, ShelfProject? project = null)
    {
        var note = new ShelfNote { Title = title.Trim(), Body = body.Trim() };
        (project ?? Active).Notes.Insert(0, note);
        Touch();
        return note;
    }

    /// <summary>Saves an edit. Doesn't raise <see cref="Changed"/>: while you type, the editor is the only view of the note.</summary>
    public static void UpdateNote(ShelfNote note, string title, string body)
    {
        if (note.Title == title && note.Body == body) return;
        note.Title = title;
        note.Body = body;
        note.Updated = DateTime.Now;
        SaveSoon();
    }

    public static ShelfProject? ProjectOf(ShelfNote note) => Projects.FirstOrDefault(p => p.Notes.Contains(note));

    /// <summary>Deletes a note. Returns where it was, so it can be put back.</summary>
    public static (ShelfProject project, int index)? RemoveNote(ShelfNote note)
    {
        var p = ProjectOf(note);
        if (p == null) return null;
        int index = p.Notes.IndexOf(note);
        p.Notes.RemoveAt(index);
        Touch();
        return (p, index);
    }

    public static void RestoreNote(ShelfNote note, ShelfProject project, int index)
    {
        if (!_data.Projects.Contains(project) || project.Notes.Contains(note)) return;
        project.Notes.Insert(Math.Clamp(index, 0, project.Notes.Count), note);
        Touch();
    }

    public static void MoveNote(ShelfNote note, string targetName)
    {
        var source = ProjectOf(note);
        var target = GetOrCreate(targetName);
        if (source == null || ReferenceEquals(source, target)) return;
        source.Notes.Remove(note);
        target.Notes.Insert(0, note);
        Touch();
    }

    public static void AddTodo(string text, ShelfProject? project = null)
    {
        text = text.Trim();
        if (text.Length == 0) return;
        (project ?? Active).Todos.Add(new TodoItem { Text = text });
        Touch();
    }

    public static void SetTodoDone(TodoItem item, bool done)
    {
        if (item.Done == done) return;
        item.Done = done;
        Touch();
    }

    public static void RemoveTodo(TodoItem item)
    {
        if (Active.Todos.Remove(item)) Touch();
    }

    public static void ClearDoneTodos()
    {
        if (Active.Todos.RemoveAll(t => t.Done) > 0) Touch();
    }

    // ------------------------------------------------------------------ outside sources

    static readonly string[] TempPatterns = { ".tmp", ".crdownload", ".part", ".partial", ".download", "~" };

    static void OnFolderEvent(string fullPath)
    {
        // Called on a thread-pool thread. Only direct children of a project folder count.
        var rel = Path.GetRelativePath(Root, fullPath);
        if (rel.StartsWith("..") || Path.IsPathRooted(rel)) return;
        var parts = rel.Split(Path.DirectorySeparatorChar);
        string name = Path.GetFileName(fullPath);
        if (name.StartsWith('.') || name.StartsWith("~$") || TempPatterns.Any(t => name.EndsWith(t, StringComparison.OrdinalIgnoreCase))) return;
        if (parts.Length == 1)
        {
            if (Directory.Exists(fullPath)) Post(() => { if (Find(name) == null) { _data.Projects.Add(new ShelfProject { Name = name }); Touch(); } });
            return;
        }
        if (parts.Length != 2) return;
        string projectName = parts[0];
        Post(() =>
        {
            var p = Find(projectName) ?? GetOrCreate(projectName);
            if (Add(new[] { fullPath }, p)) Arrived?.Invoke(p.Name, ShelfTab.Files);
        });
    }

    sealed class InboxRequest
    {
        public List<string> Files { get; set; } = new();
        public string? Project { get; set; }
        public string? Note { get; set; }
        public string? Title { get; set; }
        public string? Todo { get; set; }
        public bool Copy { get; set; }
    }

    /// <summary>
    /// Command-line entry (<c>--shelf</c>, <c>--note</c>, <c>--todo</c>): writes a request for the running instance to pick up.
    /// Works whether or not Satsuma is already running; a fresh instance reads the inbox when it starts.
    /// </summary>
    public static void WriteInboxRequest(string[] args)
    {
        var req = new InboxRequest();
        for (int i = 1; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--project" when i + 1 < args.Length: req.Project = args[++i]; break;
                case "--title" when i + 1 < args.Length: req.Title = args[++i]; break;
                case "--copy": req.Copy = true; break;
                default:
                    if (args[0] == "--shelf") { try { req.Files.Add(Path.GetFullPath(args[i])); } catch { } }
                    else if (args[0] == "--note") req.Note = req.Note == null ? args[i] : req.Note + " " + args[i];
                    else if (args[0] == "--todo") req.Todo = req.Todo == null ? args[i] : req.Todo + " " + args[i];
                    break;
            }
        }
        Directory.CreateDirectory(InboxDir);
        string name = $"{DateTime.UtcNow:yyyyMMddHHmmssfff}-{Environment.ProcessId}-{Guid.NewGuid():N}";
        string tmp = Path.Combine(InboxDir, name + ".tmp");
        File.WriteAllText(tmp, JsonSerializer.Serialize(req, Json));
        File.Move(tmp, Path.Combine(InboxDir, name + ".json")); // rename so the watcher never sees a half-written file
    }

    static void DrainInbox()
    {
        string[] files;
        try { files = Directory.Exists(InboxDir) ? Directory.GetFiles(InboxDir, "*.json").OrderBy(f => f).ToArray() : Array.Empty<string>(); }
        catch { return; }
        foreach (var f in files)
        {
            InboxRequest? req = null;
            try { req = JsonSerializer.Deserialize<InboxRequest>(File.ReadAllText(f), Json); }
            catch (IOException) { continue; } // still being written; the rename event will bring us back
            catch (Exception ex) { Log.Warn("Bad shelf inbox file: " + ex.Message); }
            try { File.Delete(f); } catch { }
            if (req == null) continue;
            try { Apply(req); } catch (Exception ex) { Log.Warn("Shelf inbox request failed: " + ex.Message); }
        }
    }

    static void Apply(InboxRequest req)
    {
        var project = string.IsNullOrWhiteSpace(req.Project) ? Active : GetOrCreate(req.Project);
        bool changed = false;
        if (req.Files.Count > 0)
        {
            var paths = req.Files;
            if (req.Copy)
            {
                string folder = FolderFor(project.Name);
                Directory.CreateDirectory(folder);
                paths = paths.Where(File.Exists).Select(src =>
                {
                    string dest = Path.Combine(folder, Path.GetFileName(src));
                    if (string.Equals(src, dest, StringComparison.OrdinalIgnoreCase)) return src;
                    if (File.Exists(dest)) dest = Ops.OutputPaths.Unique(folder, Path.GetFileNameWithoutExtension(src), Path.GetExtension(src).TrimStart('.'));
                    File.Copy(src, dest);
                    return dest;
                }).ToList();
            }
            changed |= Add(paths, project);
        }
        ShelfTab tab = ShelfTab.Files;
        if (!string.IsNullOrWhiteSpace(req.Note) || !string.IsNullOrWhiteSpace(req.Title))
        {
            AddNote(req.Title ?? "", req.Note ?? "", project);
            if (!changed) tab = ShelfTab.Notes;
            changed = true;
        }
        if (!string.IsNullOrWhiteSpace(req.Todo))
        {
            AddTodo(req.Todo, project);
            if (!changed) tab = ShelfTab.Todo;
            changed = true;
        }
        if (changed) Arrived?.Invoke(project.Name, tab);
    }
}
