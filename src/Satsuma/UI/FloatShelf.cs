using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Satsuma.Core;
using Satsuma.Native;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;

namespace Satsuma.UI;

/// <summary>
/// An always-on-top shelf, organized by project. Files: park files here (drop them, use the Float action, snip the
/// screen, or save into the project's folder) and drag them out into any app. Notes and To-do keep text per project.
/// Everything is saved, so the shelf comes back as you left it.
/// </summary>
public sealed class FloatShelf : Window
{
    static FloatShelf? _instance;
    static double? _lastLeft, _lastTop;
    static int _lastTab;
    const double WindowW = 368, WindowH = 480;
    const string NewProjectTag = "\u0001new";

    public sealed class Entry
    {
        public required string Path { get; init; }
        public string Name => System.IO.Path.GetFileName(Path.TrimEnd('\\'));
        public string Detail { get; init; } = "";
        public ImageSource? Thumb { get; init; }
    }

    readonly ObservableCollection<Entry> _items = new();
    readonly Dictionary<string, Entry> _cache = new(StringComparer.OrdinalIgnoreCase);
    readonly ListBox _list;
    readonly TextBlock _filesHint, _todoCount;
    readonly ComboBox _projects;
    readonly TextBox _newProject;
    readonly Segmented _tabs;
    readonly FrameworkElement[] _pages;
    readonly TextBox _notes, _todoInput;
    readonly StackPanel _todoList;
    readonly Brush _ink, _muted, _hover;
    readonly Action _onChanged;
    Action<string>? _afterNewProject;
    bool _syncing, _draggingOut;
    string _notesProject = "";
    Point _dragStart;
    Entry? _pressed;

    // ------------------------------------------------------------------ opening

    /// <summary>The Float action: park files on the active project and show the shelf near the pointer.</summary>
    public static void Add(IReadOnlyList<string> paths, Win32.POINT anchor)
    {
        ShelfStore.Add(paths);
        var shelf = Ensure(anchor);
        shelf.SelectTab(0);
        shelf.ShowNow(activate: true);
    }

    public static void ShowEmpty()
    {
        Win32.GetCursorPos(out var pt);
        Ensure(pt).ShowNow(activate: true);
    }

    /// <summary>The shelf shortcut: open it, or close it if it's already in front.</summary>
    public static void Toggle()
    {
        if (_instance is { IsVisible: true, IsActive: true }) { _instance.Close(); return; }
        ShowEmpty();
    }

    /// <summary>Shows the shelf without taking focus (after a snip, or when another app sends a file).</summary>
    public static void ShowPassive()
    {
        var shelf = Ensure(null);
        shelf.SelectTab(0);
        shelf.ShowNow(activate: false);
    }

    static FloatShelf Ensure(Win32.POINT? anchor)
    {
        if (_instance != null) return _instance;
        var shelf = _instance = new FloatShelf();
        shelf.WindowStartupLocation = WindowStartupLocation.Manual;
        if (_lastLeft is double l && _lastTop is double t) { shelf.Left = l; shelf.Top = t; }
        else if (anchor is Win32.POINT a) Ui.PlaceNear(shelf, a, WindowW, WindowH);
        else
        {
            // Bottom-right of the screen the pointer is on, out of the way.
            Win32.GetCursorPos(out var pt);
            var work = Win32.WorkAreaAt(pt);
            float s = Win32.DpiScaleAt(pt);
            shelf.Left = work.Right / s - WindowW - 8;
            shelf.Top = work.Bottom / s - WindowH - 8;
        }
        return shelf;
    }

    void ShowNow(bool activate)
    {
        if (!IsVisible)
        {
            ShowActivated = activate;
            Show();
        }
        if (activate) Ui.ForceForeground(this);
    }

    /// <summary>Visual tests: renders each tab of the shelf (with the current saved state) to PNGs in <paramref name="dir"/>.</summary>
    public static void RenderTabs(string dir)
    {
        string[] names = { "files", "notes", "todo" };
        for (int i = 0; i < names.Length; i++)
        {
            var w = new FloatShelf();
            w.SelectTab(i);
            ShelfStore.Changed -= w._onChanged;
            ToolWindow.RenderContent(w, Path.Combine(dir, $"shelf-{names[i]}.png"), WindowW);
        }
    }

    // ------------------------------------------------------------------ building

    FloatShelf()
    {
        Title = "Satsuma Shelf";
        Width = WindowW;
        Height = WindowH;
        Topmost = true;
        ShowInTaskbar = false;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        AllowDrop = true;

        bool dark = Overlay.ThemeInfo.IsDark;
        Brush card = new SolidColorBrush(dark ? Color.FromArgb(244, 34, 33, 38) : Color.FromArgb(248, 251, 249, 246));
        _ink = new SolidColorBrush(dark ? Color.FromRgb(242, 238, 234) : Color.FromRgb(38, 32, 28));
        _muted = new SolidColorBrush(dark ? Color.FromRgb(170, 162, 155) : Color.FromRgb(125, 116, 108));
        _hover = new SolidColorBrush(dark ? Color.FromArgb(28, 255, 255, 255) : Color.FromArgb(18, 0, 0, 0));

        var root = new Border
        {
            Background = card,
            CornerRadius = new CornerRadius(14),
            BorderBrush = new SolidColorBrush(dark ? Color.FromArgb(40, 255, 255, 255) : Color.FromArgb(30, 0, 0, 0)),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(14),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 24, ShadowDepth = 4, Opacity = dark ? 0.5 : 0.18, Direction = 270 },
        };
        var stack = new DockPanel();
        root.Child = stack;

        // Header: icon, project picker, snip / more / close.
        var header = new DockPanel { Margin = new Thickness(12, 10, 8, 6), Background = Brushes.Transparent };
        header.MouseLeftButtonDown += (_, e) => { if (e.OriginalSource is DockPanel or TextBlock && e.ClickCount == 1) DragMove(); };
        var close = IconButton("", "Close shelf (Esc)");
        close.Click += (_, _) => Close();
        var more = IconButton("", "Project options");
        more.Click += (_, _) => { var m = BuildMoreMenu(); m.PlacementTarget = more; m.IsOpen = true; };
        var snip = IconButton("", $"Snip the screen to this project ({Settings.Current.SnipHotkey})");
        snip.Click += async (_, _) => await SnipFromShelfAsync();
        foreach (var b in new[] { close, more, snip }) { DockPanel.SetDock(b, Dock.Right); header.Children.Add(b); }
        var icon = new TextBlock { Text = "", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 13, Foreground = new SolidColorBrush(Color.FromRgb(255, 122, 26)), Margin = new Thickness(2, 1, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(icon, Dock.Left);
        header.Children.Add(icon);
        _projects = new ComboBox { MinWidth = 150, MaxWidth = 200, HorizontalAlignment = HorizontalAlignment.Left, FontSize = 13, ToolTip = "Project" };
        _projects.SelectionChanged += OnProjectPicked;
        _newProject = new TextBox { Visibility = Visibility.Collapsed, MinWidth = 150, MaxWidth = 200, HorizontalAlignment = HorizontalAlignment.Left, FontSize = 13, ToolTip = "Name the new project, then press Enter" };
        _newProject.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { FinishNewProject(true); e.Handled = true; }
            else if (e.Key == Key.Escape) { FinishNewProject(false); e.Handled = true; }
        };
        _newProject.LostKeyboardFocus += (_, _) => FinishNewProject(true);
        var picker = new Grid();
        picker.Children.Add(_projects);
        picker.Children.Add(_newProject);
        header.Children.Add(picker);
        DockPanel.SetDock(header, Dock.Top);
        stack.Children.Add(header);

        _tabs = new Segmented(new[] { "Files", "Notes", "To-do" }, _lastTab) { Margin = new Thickness(12, 0, 12, 8) };
        _tabs.Changed += i => SelectTab(i);
        DockPanel.SetDock(_tabs, Dock.Top);
        stack.Children.Add(_tabs);

        // Files
        var files = new DockPanel();
        var filesFoot = new DockPanel { Margin = new Thickness(14, 4, 8, 10) };
        var clear = TextButton("Clear", "Take everything off this project's list (files stay where they are)");
        clear.Click += (_, _) => ShelfStore.Clear();
        DockPanel.SetDock(clear, Dock.Right);
        filesFoot.Children.Add(clear);
        _filesHint = new TextBlock { Foreground = _muted, FontSize = 11.5, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        filesFoot.Children.Add(_filesHint);
        DockPanel.SetDock(filesFoot, Dock.Bottom);
        files.Children.Add(filesFoot);
        _list = new ListBox { ItemsSource = _items, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Margin = new Thickness(6, 0, 6, 0), SelectionMode = SelectionMode.Extended };
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        _list.ItemTemplate = BuildTemplate(_ink, _muted);
        _list.ItemContainerStyle = BuildItemStyle(_hover);
        _list.PreviewMouseLeftButtonDown += (_, e) =>
        {
            _dragStart = e.GetPosition(this);
            _pressed = EntryAt(e.OriginalSource);
            if (e.ClickCount == 2 && _pressed != null) Shell.Open(_pressed.Path);
        };
        _list.PreviewMouseMove += OnListMouseMove;
        _list.PreviewMouseRightButtonUp += OnListRightClick;
        _list.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Delete) { ShelfStore.Remove(Selected().Select(i => i.Path)); e.Handled = true; }
            else if (e.Key == Key.Enter && _list.SelectedItem is Entry en) { Shell.Open(en.Path); e.Handled = true; }
        };
        files.Children.Add(_list);

        // Notes
        _notes = new TextBox
        {
            AcceptsReturn = true, AcceptsTab = true, TextWrapping = TextWrapping.Wrap, FontSize = 13,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalContentAlignment = VerticalAlignment.Top,
        };
        _notes.TextChanged += (_, _) => { if (!_syncing) ShelfStore.SetNotes(_notes.Text); };
        var notes = WithPlaceholder(_notes, "Notes for this project: addresses, commands, links. Saved as you type.");
        notes.Margin = new Thickness(12, 0, 12, 12);

        // To-do
        var todo = new DockPanel();
        _todoInput = new TextBox { FontSize = 13 };
        _todoInput.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            ShelfStore.AddTodo(_todoInput.Text);
            _todoInput.Clear();
            e.Handled = true;
        };
        var input = WithPlaceholder(_todoInput, "Add a to-do and press Enter");
        input.Margin = new Thickness(12, 0, 12, 8);
        DockPanel.SetDock(input, Dock.Top);
        todo.Children.Add(input);
        var todoFoot = new DockPanel { Margin = new Thickness(14, 4, 8, 10) };
        var clearDone = TextButton("Clear done", "Remove finished to-dos");
        clearDone.Click += (_, _) => ShelfStore.ClearDoneTodos();
        DockPanel.SetDock(clearDone, Dock.Right);
        todoFoot.Children.Add(clearDone);
        _todoCount = new TextBlock { Foreground = _muted, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
        todoFoot.Children.Add(_todoCount);
        DockPanel.SetDock(todoFoot, Dock.Bottom);
        todo.Children.Add(todoFoot);
        _todoList = new StackPanel { Margin = new Thickness(8, 0, 8, 0) };
        todo.Children.Add(new ScrollViewer { Content = _todoList, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });

        var pages = new Grid();
        _pages = new FrameworkElement[] { files, notes, todo };
        foreach (var p in _pages) pages.Children.Add(p);
        stack.Children.Add(pages);
        Content = root;

        Drop += OnDrop;
        DragOver += (_, e) =>
        {
            e.Effects = !_draggingOut && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Link : DragDropEffects.None;
            e.Handled = true;
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            if (_newProject.IsKeyboardFocusWithin) return;
            if (Keyboard.FocusedElement is TextBox) { _list.Focus(); e.Handled = true; return; }
            Close();
        };
        LocationChanged += (_, _) => { _lastLeft = Left; _lastTop = Top; };
        Activated += (_, _) => ShelfStore.Prune();
        _onChanged = () => Refresh();
        ShelfStore.Changed += _onChanged;
        Closed += (_, _) =>
        {
            ShelfStore.Changed -= _onChanged;
            ShelfStore.SaveNow();
            _instance = null;
        };
        SelectTab(_lastTab);
        Refresh();
    }

    Button IconButton(string glyph, string tip) => new()
    {
        Content = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 12, Padding = new Thickness(8, 5, 8, 5),
        ToolTip = tip, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = _muted, VerticalAlignment = VerticalAlignment.Center,
    };

    Button TextButton(string text, string tip) => new()
    {
        Content = text, FontSize = 12, Padding = new Thickness(8, 3, 8, 3), Background = Brushes.Transparent, BorderThickness = new Thickness(0),
        Foreground = _muted, ToolTip = tip, VerticalAlignment = VerticalAlignment.Center,
    };

    Grid WithPlaceholder(TextBox box, string text)
    {
        var hint = new TextBlock { Text = text, Foreground = _muted, FontSize = 12.5, Margin = new Thickness(12, 7, 12, 0), IsHitTestVisible = false, TextWrapping = TextWrapping.Wrap };
        box.TextChanged += (_, _) => hint.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var g = new Grid();
        g.Children.Add(box);
        g.Children.Add(hint);
        return g;
    }

    void SelectTab(int i)
    {
        _lastTab = i;
        if (_tabs.SelectedIndex != i) _tabs.Select(i, false);
        for (int p = 0; p < _pages.Length; p++) _pages[p].Visibility = p == i ? Visibility.Visible : Visibility.Collapsed;
    }

    // ------------------------------------------------------------------ state → UI

    void Refresh()
    {
        _syncing = true;
        try
        {
            var active = ShelfStore.Active;

            var names = ShelfStore.Projects.Select(p => p.Name).ToList();
            var shown = _projects.Items.OfType<ComboBoxItem>().Select(i => i.Tag as string).Where(t => t != NewProjectTag).ToList();
            if (!names.SequenceEqual(shown))
            {
                _projects.Items.Clear();
                foreach (var n in names) _projects.Items.Add(new ComboBoxItem { Content = n, Tag = n });
                _projects.Items.Add(new ComboBoxItem { Content = "New project…", Tag = NewProjectTag, FontStyle = FontStyles.Italic });
            }
            _projects.SelectedItem = _projects.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == active.Name);

            string folder = ShelfStore.FolderFor(active.Name);
            var paths = active.Items.Where(p => File.Exists(p) || Directory.Exists(p)).ToList();
            if (!paths.SequenceEqual(_items.Select(i => i.Path), StringComparer.OrdinalIgnoreCase))
            {
                var selected = new HashSet<string>(Selected().Select(i => i.Path), StringComparer.OrdinalIgnoreCase);
                _items.Clear();
                foreach (var p in paths)
                {
                    if (!_cache.TryGetValue(p, out var e)) _cache[p] = e = MakeEntry(p, folder);
                    _items.Add(e);
                    if (selected.Contains(p)) _list.SelectedItems.Add(e);
                }
                if (_items.Count > 0 && paths.Count > 0 && !selected.Overlaps(paths)) _list.ScrollIntoView(_items[^1]);
            }
            _filesHint.Text = _items.Count == 0
                ? $"Drop files here, then drag them out anywhere. Snips ({Settings.Current.SnipHotkey}) and files saved in this project's folder show up here too."
                : $"{(_items.Count == 1 ? "1 item" : $"{_items.Count} items")} · drag out to use · right-click for more";

            if (_notesProject != active.Name || !_notes.IsKeyboardFocusWithin)
            {
                if (_notes.Text != active.Notes) _notes.Text = active.Notes;
                _notesProject = active.Name;
            }

            RebuildTodos(active);
        }
        finally { _syncing = false; }
    }

    static Entry MakeEntry(string path, string projectFolder)
    {
        string detail = Directory.Exists(path) ? "Folder" : File.Exists(path) ? FileKinds.HumanSize(new FileInfo(path).Length) : "";
        string? parent = Path.GetDirectoryName(path.TrimEnd('\\'));
        if (parent != null && !string.Equals(parent, projectFolder, StringComparison.OrdinalIgnoreCase))
            detail += " · " + (Path.GetFileName(parent) is { Length: > 0 } p ? p : parent);
        return new Entry { Path = path, Detail = detail, Thumb = ShellThumbnail.Get(path, 64) };
    }

    void RebuildTodos(ShelfProject project)
    {
        _todoList.Children.Clear();
        foreach (var item in project.Todos.Where(t => !t.Done).Concat(project.Todos.Where(t => t.Done)))
        {
            var row = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(6, 3, 2, 3), Background = Brushes.Transparent };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var label = new TextBlock { Text = item.Text, TextWrapping = TextWrapping.Wrap, Foreground = item.Done ? _muted : _ink, FontSize = 13 };
            if (item.Done) label.TextDecorations = TextDecorations.Strikethrough;
            var check = new CheckBox { Content = label, IsChecked = item.Done, VerticalContentAlignment = VerticalAlignment.Center, MinWidth = 0 };
            check.Click += (_, _) => ShelfStore.SetTodoDone(item, check.IsChecked == true);
            grid.Children.Add(check);
            var del = IconButton("", "Delete");
            del.FontSize = 10;
            del.Visibility = Visibility.Hidden;
            del.Click += (_, _) => ShelfStore.RemoveTodo(item);
            Grid.SetColumn(del, 1);
            grid.Children.Add(del);
            row.Child = grid;
            row.MouseEnter += (_, _) => { row.Background = _hover; del.Visibility = Visibility.Visible; };
            row.MouseLeave += (_, _) => { row.Background = Brushes.Transparent; del.Visibility = Visibility.Hidden; };
            row.ContextMenu = new ContextMenu();
            var copy = new MenuItem { Header = "Copy text" };
            copy.Click += async (_, _) => await FileActions.SetClipboardTextAsync(item.Text);
            row.ContextMenu.Items.Add(copy);
            _todoList.Children.Add(row);
        }
        int open = project.Todos.Count(t => !t.Done), done = project.Todos.Count - open;
        _todoCount.Text = project.Todos.Count == 0 ? "Nothing to do yet." : done == 0 ? $"{open} to do" : $"{open} to do · {done} done";
    }

    // ------------------------------------------------------------------ projects

    void OnProjectPicked(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || _projects.SelectedItem is not ComboBoxItem item) return;
        if ((string)item.Tag == NewProjectTag) { BeginNewProject(null); return; }
        ShelfStore.SetActive((string)item.Tag);
    }

    void BeginNewProject(Action<string>? then)
    {
        _afterNewProject = then;
        _syncing = true;
        _projects.SelectedItem = _projects.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == ShelfStore.Active.Name);
        _syncing = false;
        _projects.Visibility = Visibility.Collapsed;
        _newProject.Visibility = Visibility.Visible;
        _newProject.Text = "";
        Ui.ForceForeground(this);
        _newProject.Focus();
    }

    void FinishNewProject(bool create)
    {
        if (_newProject.Visibility != Visibility.Visible) return;
        _newProject.Visibility = Visibility.Collapsed;
        _projects.Visibility = Visibility.Visible;
        var then = _afterNewProject;
        _afterNewProject = null;
        string name = ShelfStore.CleanName(_newProject.Text);
        if (!create || name.Length == 0) return;
        var project = ShelfStore.GetOrCreate(name);
        if (then != null) then(project.Name);
        else ShelfStore.SetActive(project.Name);
    }

    ContextMenu BuildMoreMenu()
    {
        var active = ShelfStore.Active;
        var menu = new ContextMenu();
        Item(menu, "Open project folder", () =>
        {
            Directory.CreateDirectory(ShelfStore.FolderFor(active.Name));
            Shell.Open(ShelfStore.FolderFor(active.Name));
        });
        Item(menu, "Copy folder path", () => _ = FileActions.SetClipboardTextAsync(ShelfStore.FolderFor(active.Name)));
        Item(menu, "New project…", () => BeginNewProject(null));
        if (active.Name != ShelfStore.DefaultProject)
            Item(menu, $"Remove “{active.Name}” from the shelf", () => ShelfStore.RemoveProject(active.Name),
                "Its folder and files stay in Documents\\Satsuma Shelf");
        menu.Items.Add(new Separator());
        Item(menu, "Snip to shelf", () => _ = SnipFromShelfAsync(), gesture: Settings.Current.SnipHotkey);
        Item(menu, "Copy text from the screen", () => _ = SnipFromShelfAsync(text: true), gesture: Settings.Current.TextSnipHotkey);
        return menu;
    }

    static MenuItem Item(ItemsControl parent, string header, Action click, string? tip = null, string? gesture = null)
    {
        var mi = new MenuItem { Header = header, ToolTip = tip, InputGestureText = gesture ?? "" };
        mi.Click += (_, _) => click();
        parent.Items.Add(mi);
        return mi;
    }

    /// <summary>Snips with the shelf out of the way, so it isn't in the picture.</summary>
    async Task SnipFromShelfAsync(bool text = false)
    {
        Hide();
        await Task.Delay(200); // let the compositor drop the shelf from the screen before it's captured
        try { await (text ? Snipper.SnipTextAsync() : Snipper.SnipToShelfAsync()); }
        finally { if (_instance == this) ShowNow(activate: false); }
    }

    // ------------------------------------------------------------------ files

    static Entry? EntryAt(object source) => (source as FrameworkElement)?.DataContext as Entry;

    List<Entry> Selected() => _list.SelectedItems.Cast<Entry>().ToList();

    void OnDrop(object sender, DragEventArgs e)
    {
        if (_draggingOut || e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
        ShelfStore.Add(files);
        SelectTab(0);
    }

    void OnListMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _pressed == null) return;
        var pos = e.GetPosition(this);
        if (Math.Abs(pos.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(pos.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        var selected = Selected();
        var paths = (selected.Contains(_pressed) && selected.Count > 1 ? selected : new List<Entry> { _pressed }).Select(i => i.Path).ToList();
        _pressed = null;
        var hwnd = new WindowInteropHelper(this).Handle;
        _draggingOut = true;
        try { ShellDrag.DoDragDrop(hwnd, paths); }
        finally { _draggingOut = false; }
        ShelfStore.Prune(); // items moved away no longer exist
    }

    void OnListRightClick(object sender, MouseButtonEventArgs e)
    {
        var hit = EntryAt(e.OriginalSource);
        if (hit == null) return;
        if (!_list.SelectedItems.Contains(hit)) { _list.SelectedItems.Clear(); _list.SelectedItems.Add(hit); }
        var targets = Selected();
        var menu = BuildItemMenu(targets);
        menu.PlacementTarget = _list;
        menu.IsOpen = true;
        e.Handled = true;
    }

    ContextMenu BuildItemMenu(List<Entry> targets)
    {
        var paths = targets.Select(t => t.Path).ToList();
        var active = ShelfStore.Active;
        string folder = ShelfStore.FolderFor(active.Name);
        bool one = paths.Count == 1;
        var menu = new ContextMenu();
        Item(menu, one ? "Open" : $"Open {paths.Count} items", () => { foreach (var p in paths) Shell.Open(p); });
        Item(menu, "Show in folder", () => Shell.RevealInExplorer(paths));
        menu.Items.Add(new Separator());
        Item(menu, one ? "Copy" : $"Copy {paths.Count} items", () => _ = FileActions.CopyFilesAsync(paths), "Paste into Explorer, mail or chat");
        if (one && File.Exists(paths[0]) && FileKinds.IsImageLike(FileKinds.KindOf(paths[0])))
            Item(menu, "Copy as picture", () => _ = CopyPictureAsync(paths[0]), "Paste straight into a chat or document");
        Item(menu, one ? "Copy path" : "Copy paths", () => _ = FileActions.SetClipboardTextAsync(string.Join(Environment.NewLine, paths)));
        menu.Items.Add(new Separator());
        var outside = paths.Where(p => !string.Equals(Path.GetDirectoryName(p.TrimEnd('\\')), folder, StringComparison.OrdinalIgnoreCase)).ToList();
        if (outside.Count > 0)
            Item(menu, $"Keep a copy in “{active.Name}”", () =>
            {
                foreach (var p in outside)
                {
                    try { ShelfStore.CopyIntoProject(p); }
                    catch (Exception ex) { Log.Warn($"Copy into project failed for {p}: {ex.Message}"); }
                }
            }, $"Copies into {folder}, so it stays even if the original moves");
        var move = new MenuItem { Header = "Move to project" };
        foreach (var p in ShelfStore.Projects.Where(p => p != active))
        {
            string name = p.Name;
            Item(move, name, () => ShelfStore.MoveTo(paths, name));
        }
        if (move.Items.Count > 0) move.Items.Add(new Separator());
        Item(move, "New project…", () => BeginNewProject(name => ShelfStore.MoveTo(paths, name)));
        menu.Items.Add(move);
        menu.Items.Add(new Separator());
        Item(menu, "Remove from shelf", () => ShelfStore.Remove(paths), "The file itself stays where it is");
        return menu;
    }

    static async Task CopyPictureAsync(string file)
    {
        try
        {
            using var img = await Ops.Convert.ImageConverter.DecodeAsync(file);
            using var sk = SkiaSharp.SKImage.FromBitmap(img.Bitmap);
            using var data = sk.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            var png = data.ToArray();
            await Ui.Run(() => Snipper.TryCopyImage(png, file));
        }
        catch (Exception ex) { Notify.Fail("Couldn't copy the picture", ex.Message); }
    }

    // ------------------------------------------------------------------ templates

    static DataTemplate BuildTemplate(Brush ink, Brush muted)
    {
        var grid = new FrameworkElementFactory(typeof(DockPanel));
        grid.SetValue(MarginProperty, new Thickness(4, 3, 4, 3));
        var img = new FrameworkElementFactory(typeof(Image));
        img.SetBinding(Image.SourceProperty, new System.Windows.Data.Binding(nameof(Entry.Thumb)));
        img.SetValue(WidthProperty, 32.0);
        img.SetValue(HeightProperty, 32.0);
        img.SetValue(MarginProperty, new Thickness(0, 0, 10, 0));
        img.SetValue(DockPanel.DockProperty, Dock.Left);
        grid.AppendChild(img);
        var texts = new FrameworkElementFactory(typeof(StackPanel));
        texts.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        var name = new FrameworkElementFactory(typeof(TextBlock));
        name.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(Entry.Name)));
        name.SetValue(TextBlock.ForegroundProperty, ink);
        name.SetValue(TextBlock.FontSizeProperty, 12.5);
        name.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        texts.AppendChild(name);
        var detail = new FrameworkElementFactory(typeof(TextBlock));
        detail.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(Entry.Detail)));
        detail.SetValue(TextBlock.ForegroundProperty, muted);
        detail.SetValue(TextBlock.FontSizeProperty, 11.0);
        detail.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        texts.AppendChild(detail);
        grid.AppendChild(texts);
        return new DataTemplate { VisualTree = grid };
    }

    static Style BuildItemStyle(Brush hover)
    {
        var style = new Style(typeof(ListBoxItem));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(4)));
        style.Setters.Add(new Setter(Control.CursorProperty, Cursors.Hand));
        style.Setters.Add(new Setter(ToolTipProperty, new System.Windows.Data.Binding(nameof(Entry.Path))));
        var template = new ControlTemplate(typeof(ListBoxItem));
        var border = new FrameworkElementFactory(typeof(Border), "Bd");
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        border.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        border.SetValue(Border.PaddingProperty, new Thickness(4));
        border.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
        template.VisualTree = border;
        var trigger = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        trigger.Setters.Add(new Setter(Border.BackgroundProperty, hover, "Bd"));
        template.Triggers.Add(trigger);
        var sel = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
        sel.Setters.Add(new Setter(Border.BackgroundProperty, new SolidColorBrush(Color.FromArgb(46, 255, 122, 26)), "Bd"));
        template.Triggers.Add(sel);
        style.Setters.Add(new Setter(Control.TemplateProperty, template));
        return style;
    }
}
