using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Satsuma.Core;
using Brush = System.Windows.Media.Brush;
using Point = System.Windows.Point;

namespace Satsuma.UI;

/// <summary>Small controls the shelf's tabs share.</summary>
static class ShelfParts
{
    public static readonly FontFamily Icons = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    public static Button IconButton(string glyph, string tip, Brush fg) => new()
    {
        Content = glyph, FontFamily = Icons, FontSize = 12, Padding = new Thickness(8, 5, 8, 5),
        ToolTip = tip, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = fg, VerticalAlignment = VerticalAlignment.Center,
    };

    public static Button TextButton(string text, string tip, Brush fg) => new()
    {
        Content = text, FontSize = 12, Padding = new Thickness(8, 3, 8, 3), Background = Brushes.Transparent, BorderThickness = new Thickness(0),
        Foreground = fg, ToolTip = tip, VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>Wraps a text box with grey hint text that shows while it's empty.</summary>
    public static Grid WithPlaceholder(TextBox box, string text, Brush fg, out TextBlock hint)
    {
        var h = hint = new TextBlock { Text = text, Foreground = fg, FontSize = 12.5, Margin = new Thickness(12, 7, 12, 0), IsHitTestVisible = false, TextWrapping = TextWrapping.Wrap };
        box.TextChanged += (_, _) => h.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var g = new Grid();
        g.Children.Add(box);
        g.Children.Add(h);
        return g;
    }

    public static MenuItem Item(ItemsControl parent, string header, Action click, string? tip = null, string? gesture = null)
    {
        var mi = new MenuItem { Header = header, ToolTip = tip, InputGestureText = gesture ?? "" };
        mi.Click += (_, _) => click();
        parent.Items.Add(mi);
        return mi;
    }
}

/// <summary>
/// The shelf's Notes tab: a list of separate notes per project, each with a title. A note that holds a link shows an
/// open button, and any note can be dragged out as text (links also as a URL). Click a note to edit it.
/// </summary>
sealed class NotesPanel : Grid
{
    readonly Brush _ink, _muted, _hover;
    readonly Action<Action<string>> _beginNewProject;
    readonly DockPanel _listView, _editorView;
    readonly TextBox _quick, _title, _body;
    readonly TextBlock _titleHint, _count;
    readonly StackPanel _cards;
    readonly WrapPanel _chips;
    readonly Button _undo;
    readonly DispatcherTimer _undoTimer;
    ShelfProject? _project;
    ShelfNote? _editing, _pressed;
    (ShelfNote note, ShelfProject project, int index)? _deleted;
    bool _loading;
    Point _pressAt;

    /// <summary>True while a note is being dragged out, so the shelf doesn't take it back.</summary>
    public bool DraggingOut { get; private set; }
    public bool IsEditing => _editing != null;
    public ShelfNote? Editing => _editing;

    public NotesPanel(Brush ink, Brush muted, Brush hover, Action<Action<string>> beginNewProject)
    {
        _ink = ink;
        _muted = muted;
        _hover = hover;
        _beginNewProject = beginNewProject;

        // ---- list
        _listView = new DockPanel();
        var top = new DockPanel { Margin = new Thickness(12, 0, 8, 8) };
        var add = ShelfParts.IconButton("", "New note", _muted);
        add.Click += (_, _) => AddFromQuick();
        DockPanel.SetDock(add, Dock.Right);
        top.Children.Add(add);
        _quick = new TextBox { FontSize = 13 };
        _quick.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            AddFromQuick();
            e.Handled = true;
        };
        top.Children.Add(ShelfParts.WithPlaceholder(_quick, "Paste a link or type a title, then Enter", _muted, out _));
        DockPanel.SetDock(top, Dock.Top);
        _listView.Children.Add(top);

        var foot = new DockPanel { Margin = new Thickness(14, 4, 8, 10) };
        _undo = ShelfParts.TextButton("Undo", "Put the note back", _ink);
        _undo.Visibility = Visibility.Collapsed;
        _undo.Click += (_, _) => Undo();
        DockPanel.SetDock(_undo, Dock.Right);
        foot.Children.Add(_undo);
        _count = new TextBlock { Foreground = _muted, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        foot.Children.Add(_count);
        DockPanel.SetDock(foot, Dock.Bottom);
        _listView.Children.Add(foot);

        _cards = new StackPanel { Margin = new Thickness(8, 0, 8, 0) };
        _listView.Children.Add(new ScrollViewer { Content = _cards, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });

        _undoTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
        _undoTimer.Tick += (_, _) => { _undoTimer.Stop(); _deleted = null; UpdateFooter(); };

        // ---- editor
        _editorView = new DockPanel { Visibility = Visibility.Collapsed };
        var bar = new DockPanel { Margin = new Thickness(6, 0, 8, 6) };
        var back = ShelfParts.IconButton("", "Back to notes (Esc)", _muted);
        back.Click += (_, _) => CloseEditor();
        DockPanel.SetDock(back, Dock.Left);
        bar.Children.Add(back);
        var del = ShelfParts.IconButton("", "Delete note", _muted);
        del.Click += (_, _) => { if (_editing != null) Delete(_editing); };
        DockPanel.SetDock(del, Dock.Right);
        bar.Children.Add(del);
        _title = new TextBox { FontSize = 14, FontWeight = FontWeights.SemiBold };
        _title.TextChanged += (_, _) => Save();
        _title.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            _body!.Focus(); // created just below; this only runs later
            _body.CaretIndex = _body.Text.Length;
            e.Handled = true;
        };
        bar.Children.Add(ShelfParts.WithPlaceholder(_title, "Title", _muted, out _titleHint));
        DockPanel.SetDock(bar, Dock.Top);
        _editorView.Children.Add(bar);

        _chips = new WrapPanel { Margin = new Thickness(12, 0, 12, 2) };
        DockPanel.SetDock(_chips, Dock.Top);
        _editorView.Children.Add(_chips);

        _body = new TextBox
        {
            AcceptsReturn = true, AcceptsTab = true, TextWrapping = TextWrapping.Wrap, FontSize = 13,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalContentAlignment = VerticalAlignment.Top,
        };
        _body.TextChanged += (_, _) => { Save(); if (!_loading) RefreshLinks(); };
        var body = ShelfParts.WithPlaceholder(_body, "Write anything here. Links get an open button above.", _muted, out _);
        body.Margin = new Thickness(12, 4, 12, 12);
        _editorView.Children.Add(body);

        Children.Add(_listView);
        Children.Add(_editorView);
    }

    // ------------------------------------------------------------------ state → UI

    public void Refresh(ShelfProject project)
    {
        _project = project;
        if (_editing != null && !project.Notes.Contains(_editing)) ShowList(); // deleted, moved, or another project picked
        RebuildCards();
    }

    void RebuildCards()
    {
        _cards.Children.Clear();
        var notes = _project?.Notes ?? new List<ShelfNote>();
        foreach (var note in notes) _cards.Children.Add(Card(note));
        if (notes.Count == 0)
            _cards.Children.Add(new TextBlock
            {
                Text = "No notes yet. Paste a link or type a title above, or drop a link or some text onto the shelf.",
                Foreground = _muted, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(6, 8, 6, 0),
            });
        UpdateFooter();
    }

    void UpdateFooter()
    {
        if (_deleted is { } d)
        {
            _count.Text = $"Deleted “{d.note.DisplayTitle}”";
            _undo.Visibility = Visibility.Visible;
            return;
        }
        _undo.Visibility = Visibility.Collapsed;
        int n = _project?.Notes.Count ?? 0;
        _count.Text = n == 0 ? "" : $"{(n == 1 ? "1 note" : $"{n} notes")} · drag out to use · right-click for more";
    }

    Border Card(ShelfNote note)
    {
        var links = note.Links;
        var card = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(8, 6, 2, 6), Background = Brushes.Transparent, Cursor = Cursors.Hand, Margin = new Thickness(0, 0, 0, 2) };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var glyph = new TextBlock
        {
            Text = links.Count > 0 ? "" : "", FontFamily = ShelfParts.Icons, FontSize = 14, Foreground = _muted,
            Margin = new Thickness(2, 2, 10, 0), VerticalAlignment = VerticalAlignment.Top,
        };
        grid.Children.Add(glyph);

        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(new TextBlock { Text = note.DisplayTitle, Foreground = _ink, FontSize = 13, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        string preview = Preview(note);
        if (preview.Length > 0)
            texts.Children.Add(new TextBlock { Text = preview, Foreground = _muted, FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 1, 0, 0) });
        Grid.SetColumn(texts, 1);
        grid.Children.Add(texts);

        if (links.Count > 0)
        {
            string url = links[0];
            var open = ShelfParts.IconButton("", $"Open {Links.Label(url)}\n{url}", _muted);
            open.Click += (_, _) => Links.Open(url);
            Grid.SetColumn(open, 2);
            grid.Children.Add(open);
        }
        card.Child = grid;
        card.ToolTip = links.Count > 0 ? null : (note.Body.Length > 400 ? note.Body[..400] + "…" : note.Body.Length > 0 ? note.Body : null);

        card.MouseEnter += (_, _) => card.Background = _hover;
        card.MouseLeave += (_, _) => card.Background = Brushes.Transparent;
        card.PreviewMouseLeftButtonDown += (_, e) =>
        {
            _pressed = InsideButton(e.OriginalSource, card) ? null : note;
            _pressAt = e.GetPosition(this);
        };
        card.MouseLeftButtonUp += (_, _) =>
        {
            if (_pressed != note) return;
            _pressed = null;
            Open(note, focusTitle: false);
        };
        card.MouseMove += (_, e) =>
        {
            if (_pressed != note || e.LeftButton != MouseButtonState.Pressed) return;
            var pos = e.GetPosition(this);
            if (Math.Abs(pos.X - _pressAt.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(pos.Y - _pressAt.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            _pressed = null;
            DragOut(card, note);
        };
        card.MouseRightButtonUp += (_, e) =>
        {
            var menu = NoteMenu(note);
            menu.PlacementTarget = card;
            menu.IsOpen = true;
            e.Handled = true;
        };
        return card;
    }

    static bool InsideButton(object source, DependencyObject stop)
    {
        for (var d = source as DependencyObject; d != null && d != stop; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is ButtonBase) return true;
        return false;
    }

    /// <summary>A line under the title: the start of the text, with links shortened to host and path.</summary>
    static string Preview(ShelfNote note)
    {
        var lines = note.Body.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        if (string.IsNullOrWhiteSpace(note.Title) && lines.Count > 0)
        {
            var first = Links.Find(lines[0]);
            bool titleIsLink = first.Count == 1 && first[0] == lines[0];
            if (!titleIsLink) lines.RemoveAt(0);
        }
        var shown = lines.Take(3).Select(l =>
        {
            foreach (var link in Links.Find(l)) l = l.Replace(link, Links.Short(link));
            return l;
        });
        return string.Join(" · ", shown);
    }

    // ------------------------------------------------------------------ adding

    void AddFromQuick()
    {
        string text = _quick.Text.Trim();
        _quick.Clear();
        var links = Links.Find(text);
        string title = text, body = "";
        if (links.Count > 0)
        {
            foreach (var l in links) title = title.Replace(l, " ");
            title = string.Join(' ', title.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Trim(' ', '-', '–', ':', '|', '·');
            body = string.Join(Environment.NewLine, links);
        }
        var note = ShelfStore.AddNote(title, body, _project);
        Open(note, focusTitle: title.Length == 0);
    }

    /// <summary>
    /// Text dropped on the shelf becomes a note. A lone link opens straight away so it can be named.
    /// Returns true if the editor opened (the caller should bring the shelf forward).
    /// </summary>
    public bool AddDropped(string text)
    {
        text = text.Replace("\r\n", "\n").Trim();
        if (text.Length == 0) return false;
        var links = Links.Find(text);
        bool loneLink = links.Count == 1 && links[0] == text;
        var note = ShelfStore.AddNote("", text, _project);
        if (!loneLink) return false;
        Open(note, focusTitle: true);
        return true;
    }

    // ------------------------------------------------------------------ editing

    public void Open(ShelfNote note, bool focusTitle)
    {
        if (_editing != null && _editing != note) CloseEditor();
        _editing = note;
        _loading = true;
        _title.Text = note.Title;
        _body.Text = note.Body;
        _loading = false;
        RefreshLinks();
        _listView.Visibility = Visibility.Collapsed;
        _editorView.Visibility = Visibility.Visible;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (_editing != note) return;
            var box = focusTitle ? _title : _body;
            box.Focus();
            box.CaretIndex = box.Text.Length;
        });
    }

    /// <summary>Back to the list. A note left completely empty is dropped.</summary>
    public void CloseEditor()
    {
        var note = _editing;
        if (note == null) return;
        ShowList();
        if (note.Title.Trim().Length == 0 && note.Body.Trim().Length == 0 && ShelfStore.ProjectOf(note) != null)
            ShelfStore.RemoveNote(note); // raises Changed, which rebuilds the list
        else
            RebuildCards(); // edits don't raise Changed, so the cards are stale
    }

    void ShowList()
    {
        _editing = null;
        _editorView.Visibility = Visibility.Collapsed;
        _listView.Visibility = Visibility.Visible;
    }

    void Save()
    {
        if (_loading || _editing == null) return;
        ShelfStore.UpdateNote(_editing, _title.Text, _body.Text);
        if (_title.Text.Length == 0) UpdateTitleHint();
    }

    void RefreshLinks()
    {
        var links = Links.Find(_body.Text);
        _chips.Children.Clear();
        foreach (var url in links.Take(4))
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new TextBlock { Text = "", FontFamily = ShelfParts.Icons, FontSize = 11, Margin = new Thickness(0, 1, 6, 0), VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(new TextBlock { Text = "Open " + Links.Label(url), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 250 });
            var chip = new Button
            {
                Content = row, FontSize = 12, Padding = new Thickness(9, 4, 10, 4), Margin = new Thickness(0, 0, 6, 6),
                Background = _hover, BorderThickness = new Thickness(0), Foreground = _ink, ToolTip = url, Cursor = Cursors.Hand,
            };
            chip.Click += (_, _) => Links.Open(url);
            chip.ContextMenu = new ContextMenu();
            ShelfParts.Item(chip.ContextMenu, "Copy link", () => _ = FileActions.SetClipboardTextAsync(url));
            _chips.Children.Add(chip);
        }
        _chips.Visibility = _chips.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateTitleHint(links);
    }

    void UpdateTitleHint(List<string>? links = null)
    {
        links ??= Links.Find(_body.Text);
        if (links.Count == 0) { _titleHint.Text = "Title"; return; }
        string label = Links.Label(links[0]);
        _titleHint.Text = label == Links.Host(links[0]) || label.StartsWith("GitHub ") ? "Name this link" : $"Name this {label}";
    }

    // ------------------------------------------------------------------ actions

    void DragOut(DependencyObject source, ShelfNote note)
    {
        var data = new DataObject();
        string text = note.Body.Trim();
        data.SetText(text.Length > 0 ? text : note.DisplayTitle);
        var links = note.Links;
        if (links.Count > 0 && Links.ToUri(links[0]) is { } uri)
        {
            data.SetData("UniformResourceLocatorW", new MemoryStream(Encoding.Unicode.GetBytes(uri.AbsoluteUri + "\0")));
            data.SetData("UniformResourceLocator", new MemoryStream(Encoding.ASCII.GetBytes(uri.AbsoluteUri + "\0")));
        }
        DraggingOut = true;
        try { DragDrop.DoDragDrop(source, data, DragDropEffects.Copy | DragDropEffects.Link); }
        catch (Exception ex) { Log.Warn("Note drag failed: " + ex.Message); }
        finally { DraggingOut = false; }
    }

    ContextMenu NoteMenu(ShelfNote note)
    {
        var links = note.Links;
        var menu = new ContextMenu();
        foreach (var url in links.Take(4)) ShelfParts.Item(menu, "Open " + Links.Label(url), () => Links.Open(url), url);
        ShelfParts.Item(menu, "Edit", () => Open(note, focusTitle: false));
        menu.Items.Add(new Separator());
        if (links.Count > 0) ShelfParts.Item(menu, links.Count == 1 ? "Copy link" : "Copy links", () => _ = FileActions.SetClipboardTextAsync(string.Join(Environment.NewLine, links)));
        if (note.Body.Trim().Length > 0) ShelfParts.Item(menu, "Copy text", () => _ = FileActions.SetClipboardTextAsync(note.Body.Trim()));
        var move = new MenuItem { Header = "Move to project" };
        foreach (var p in ShelfStore.Projects.Where(p => p != _project))
        {
            string name = p.Name;
            ShelfParts.Item(move, name, () => ShelfStore.MoveNote(note, name));
        }
        if (move.Items.Count > 0) move.Items.Add(new Separator());
        ShelfParts.Item(move, "New project…", () => _beginNewProject(name => ShelfStore.MoveNote(note, name)));
        menu.Items.Add(move);
        menu.Items.Add(new Separator());
        ShelfParts.Item(menu, "Delete", () => Delete(note));
        return menu;
    }

    void Delete(ShelfNote note)
    {
        if (_editing == note) ShowList();
        if (ShelfStore.RemoveNote(note) is not { } where) return;
        // Empty notes vanish without an undo; there's nothing to get back.
        if (note.Title.Trim().Length == 0 && note.Body.Trim().Length == 0) return;
        _deleted = (note, where.project, where.index);
        _undoTimer.Stop();
        _undoTimer.Start();
        UpdateFooter();
    }

    void Undo()
    {
        _undoTimer.Stop();
        if (_deleted is not { } d) return;
        _deleted = null;
        ShelfStore.RestoreNote(d.note, d.project, d.index);
        UpdateFooter();
    }
}
