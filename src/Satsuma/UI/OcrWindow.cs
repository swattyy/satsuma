using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Satsuma.Ops.Tools;
using SkiaSharp;
using Rectangle = System.Windows.Shapes.Rectangle;

namespace Satsuma.UI;

/// <summary>
/// Pick which text to copy from an image: every word Windows finds gets a faint box; drag a box (or click words)
/// to choose. Recognized values such as MAC and IP addresses get one-click copy buttons.
/// </summary>
public sealed partial class OcrWindow : ToolWindow
{
    sealed record Word(int Line, string Text, Rect Box, Rectangle Shape);

    readonly double _k; // display px per image px
    readonly Canvas _canvas = new() { Background = Brushes.Transparent, Cursor = Cursors.Cross };
    readonly Rectangle _band = new()
    {
        Stroke = new SolidColorBrush(Color.FromRgb(255, 122, 26)), StrokeThickness = 1.5, StrokeDashArray = new DoubleCollection { 4, 3 },
        Fill = new SolidColorBrush(Color.FromArgb(30, 255, 122, 26)), IsHitTestVisible = false, Visibility = Visibility.Collapsed,
    };
    readonly TextBox _text = new()
    {
        AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 64, MaxHeight = 150,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontFamily = new FontFamily("Cascadia Mono, Consolas, Segoe UI"), FontSize = 13,
    };
    readonly TextBlock _status;
    readonly WrapPanel _chips = new() { Margin = new Thickness(0, 8, 0, 0) };
    readonly List<Word> _words = new();
    readonly HashSet<Word> _selected = new();
    // Orange reads on both white labels and dark screenshots.
    static readonly Brush WordStroke = new SolidColorBrush(Color.FromArgb(150, 255, 122, 26));
    static readonly Brush WordFill = new SolidColorBrush(Color.FromArgb(22, 255, 122, 26));
    static readonly Brush PickedFill = new SolidColorBrush(Color.FromArgb(105, 255, 122, 26));
    static readonly Brush PickedStroke = new SolidColorBrush(Color.FromRgb(255, 122, 26));
    Point? _start;
    bool _dragging;

    /// <summary>The text to copy when the window was confirmed.</summary>
    public string Result { get; private set; } = "";

    public OcrWindow(string file, SKBitmap bmp) : base("Copy text", $"{System.IO.Path.GetFileName(file)} · drag a box around the text you want", "Copy", 760)
    {
        double maxW = 700, maxH = 420;
        _k = Math.Min(1.5, Math.Min(maxW / bmp.Width, maxH / bmp.Height));
        double dw = bmp.Width * _k, dh = bmp.Height * _k;
        float s = (float)Math.Min(1, dw * 1.5 / bmp.Width);
        using (var preview = ImageTools.Resample(bmp, Math.Max(1, (int)(bmp.Width * s)), Math.Max(1, (int)(bmp.Height * s))))
            _canvas.Children.Add(new Image { Source = ToSource(preview), Width = dw, Height = dh, Stretch = Stretch.Fill });
        _canvas.Width = dw;
        _canvas.Height = dh;
        _canvas.Children.Add(_band);
        Body.Children.Add(new Border { Child = _canvas, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 10) });

        _status = Hint("Reading text…");
        _status.Margin = new Thickness(0, 0, 0, 6);
        Body.Children.Add(_status);
        Body.Children.Add(_text);
        Body.Children.Add(_chips);
        _text.TextChanged += (_, _) => { Result = _text.Text; RefreshChips(); };
        Primary.IsEnabled = false;

        _canvas.MouseLeftButtonDown += OnDown;
        _canvas.MouseMove += OnMove;
        _canvas.MouseLeftButtonUp += OnUp;

        _ = RecognizeAsync(bmp.Copy());
    }

    async Task RecognizeAsync(SKBitmap bmp)
    {
        try
        {
            var (result, map) = await ImageTools.OcrUpscaledAsync(bmp);
            int line = 0;
            foreach (var l in result.Lines)
            {
                foreach (var w in l.Words)
                {
                    var r = map.ToImage(w.BoundingRect);
                    var box = new Rect(r.Left * _k, r.Top * _k, r.Width * _k, r.Height * _k);
                    box.Inflate(2, 2);
                    var shape = new Rectangle { Width = box.Width, Height = box.Height, Stroke = WordStroke, StrokeThickness = 1, Fill = WordFill, RadiusX = 2, RadiusY = 2, IsHitTestVisible = false };
                    Canvas.SetLeft(shape, box.X);
                    Canvas.SetTop(shape, box.Y);
                    _canvas.Children.Insert(_canvas.Children.Count - 1, shape); // under the selection band
                    _words.Add(new Word(line, w.Text, box, shape));
                }
                line++;
            }
            if (_words.Count == 0)
            {
                _status.Text = "No text found in this image.";
                return;
            }
            _status.Text = "Drag a box over the text you want, or click a word (Ctrl+click adds, double-click takes the line). With nothing picked, Copy takes everything.";
            Primary.IsEnabled = true;
            UpdateSelection();
            _text.Focus();
            _text.SelectAll();
        }
        catch (Exception ex)
        {
            _status.Text = ex is Ops.OpException ? ex.Message : "Couldn't read text: " + ex.Message;
        }
        finally { bmp.Dispose(); }
    }

    // ------------------------------------------------------------------ picking

    Word? WordAt(Point p) => _words.FirstOrDefault(w => w.Box.Contains(p));

    void OnDown(object sender, MouseButtonEventArgs e)
    {
        var p = e.GetPosition(_canvas);
        if (e.ClickCount == 2 && WordAt(p) is Word hit)
        {
            if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) _selected.Clear();
            foreach (var w in _words.Where(w => w.Line == hit.Line)) _selected.Add(w);
            UpdateSelection();
            _start = null;
            return;
        }
        _start = p;
        _dragging = false;
        _canvas.CaptureMouse();
    }

    void OnMove(object sender, MouseEventArgs e)
    {
        if (_start is not Point p0 || e.LeftButton != MouseButtonState.Pressed) return;
        var p = e.GetPosition(_canvas);
        if (!_dragging && (Math.Abs(p.X - p0.X) > 4 || Math.Abs(p.Y - p0.Y) > 4)) _dragging = true;
        if (!_dragging) return;
        var band = new Rect(p0, p);
        _band.Visibility = Visibility.Visible;
        Canvas.SetLeft(_band, band.X); Canvas.SetTop(_band, band.Y);
        _band.Width = band.Width; _band.Height = band.Height;
        bool add = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        if (!add) _selected.Clear();
        foreach (var w in _words)
        {
            var overlap = Rect.Intersect(w.Box, band);
            if (!overlap.IsEmpty && overlap.Width * overlap.Height >= 0.35 * w.Box.Width * w.Box.Height) _selected.Add(w);
        }
        UpdateSelection();
    }

    void OnUp(object sender, MouseButtonEventArgs e)
    {
        _canvas.ReleaseMouseCapture();
        if (_start is not Point p0) return;
        _start = null;
        _band.Visibility = Visibility.Collapsed;
        if (_dragging) return;
        var hit = WordAt(p0);
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            if (hit != null && !_selected.Remove(hit)) _selected.Add(hit);
        }
        else
        {
            _selected.Clear();
            if (hit != null) _selected.Add(hit);
        }
        UpdateSelection();
    }

    void UpdateSelection()
    {
        foreach (var w in _words)
        {
            bool on = _selected.Contains(w);
            w.Shape.Fill = on ? PickedFill : WordFill;
            w.Shape.Stroke = on ? PickedStroke : WordStroke;
        }
        var pick = _selected.Count > 0 ? _words.Where(_selected.Contains) : _words;
        _text.Text = string.Join(Environment.NewLine, pick.GroupBy(w => w.Line).Select(g => string.Join(" ", g.Select(w => w.Text))));
        Subtitle = _selected.Count == 0 ? $"{_words.Count} words found · copying all of them" : $"{_selected.Count} of {_words.Count} words picked";
    }

    // ------------------------------------------------------------------ smart values

    [GeneratedRegex(@"(?<![0-9A-Fa-f])(?:[0-9A-Fa-f]{2}[:\-. ]?){5}[0-9A-Fa-f]{2}(?![0-9A-Fa-f])")] private static partial Regex MacRx();
    [GeneratedRegex(@"\b(?:(?:25[0-5]|2[0-4]\d|1?\d?\d)\.){3}(?:25[0-5]|2[0-4]\d|1?\d?\d)\b")] private static partial Regex IpRx();
    [GeneratedRegex(@"[\w.+-]+@[\w-]+(?:\.[\w-]+)+")] private static partial Regex EmailRx();
    [GeneratedRegex(@"\bhttps?://[^\s<>""']+|\bwww\.[^\s<>""']+")] private static partial Regex UrlRx();

    /// <summary>Values worth a one-click copy, as (label, value) pairs.</summary>
    public static List<(string label, string value)> FindValues(string text)
    {
        var found = new List<(string, string)>();
        foreach (Match m in MacRx().Matches(text))
        {
            var hex = new string(m.Value.Where(Uri.IsHexDigit).ToArray()).ToUpperInvariant();
            // Twelve digits with no letters is far more likely a number (phone, serial) than a MAC.
            if (hex.Length == 12 && hex.Any(char.IsLetter) && hex.Any(char.IsDigit))
                found.Add(("MAC", string.Join(":", Enumerable.Range(0, 6).Select(i => hex.Substring(i * 2, 2)))));
        }
        foreach (Match m in IpRx().Matches(text)) found.Add(("IP", m.Value));
        foreach (Match m in EmailRx().Matches(text)) found.Add(("Email", m.Value));
        foreach (Match m in UrlRx().Matches(text)) found.Add(("Link", m.Value.TrimEnd('.', ',', ')')));
        return found.Distinct().Take(6).ToList();
    }

    void RefreshChips()
    {
        _chips.Children.Clear();
        foreach (var (label, value) in FindValues(_text.Text))
        {
            var panel = new StackPanel { Orientation = Orientation.Horizontal };
            panel.Children.Add(new TextBlock { Text = label, Opacity = 0.65, Margin = new Thickness(0, 0, 8, 0), FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
            panel.Children.Add(new TextBlock { Text = value, FontFamily = new FontFamily("Cascadia Mono, Consolas, Segoe UI"), FontWeight = FontWeights.SemiBold });
            var b = new Button { Content = panel, Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 8, 6), ToolTip = "Copy " + value };
            b.Click += (_, _) => { Result = value; Accept(); };
            _chips.Children.Add(b);
        }
    }
}
