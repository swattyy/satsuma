using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Satsuma.Core;
using Satsuma.Native;
using Satsuma.Ops.Tools;
using Satsuma.Overlay;
using Satsuma.Wheel;
using SkiaSharp;
using static Satsuma.Native.Win32;
using Rectangle = System.Windows.Shapes.Rectangle;
using ShapePath = System.Windows.Shapes.Path;

namespace Satsuma.UI;

/// <summary>Grabs a screen area into a Skia bitmap (physical pixels).</summary>
public static class ScreenCapture
{
    public static SKBitmap? Capture(RECT r)
    {
        int w = r.Width, h = r.Height;
        if (w <= 0 || h <= 0) return null;
        IntPtr screen = IntPtr.Zero, mem = IntPtr.Zero, dib = IntPtr.Zero, old = IntPtr.Zero;
        try
        {
            screen = GetDC(IntPtr.Zero);
            mem = CreateCompatibleDC(screen);
            var bmi = new BITMAPINFOHEADER { biSize = Marshal.SizeOf<BITMAPINFOHEADER>(), biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32, biCompression = BI_RGB };
            dib = CreateDIBSection(mem, ref bmi, DIB_RGB_COLORS, out var bits, IntPtr.Zero, 0);
            old = SelectObject(mem, dib);
            if (!BitBlt(mem, 0, 0, w, h, screen, r.Left, r.Top, SRCCOPY | CAPTUREBLT)) return null;
            var bmp = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque));
            unsafe { Buffer.MemoryCopy((void*)bits, (void*)bmp.GetPixels(), (long)w * h * 4, (long)w * h * 4); }
            return bmp;
        }
        catch (Exception ex)
        {
            Log.Warn("Screen capture failed: " + ex.Message);
            return null;
        }
        finally
        {
            if (old != IntPtr.Zero) SelectObject(mem, old);
            if (dib != IntPtr.Zero) DeleteObject(dib);
            if (mem != IntPtr.Zero) DeleteDC(mem);
            if (screen != IntPtr.Zero) ReleaseDC(IntPtr.Zero, screen);
        }
    }

    public static SKBitmap Crop(SKBitmap src, SKRectI r)
    {
        r.Intersect(new SKRectI(0, 0, src.Width, src.Height));
        var dst = new SKBitmap(new SKImageInfo(Math.Max(1, r.Width), Math.Max(1, r.Height), SKColorType.Bgra8888, SKAlphaType.Opaque));
        using var c = new SKCanvas(dst);
        c.DrawBitmap(src, r, new SKRect(0, 0, dst.Width, dst.Height));
        return dst;
    }
}

/// <summary>Shows a result bubble (the same one conversions use) at the pointer.</summary>
public static class Notify
{
    public static void Done(string title, string subtitle, IReadOnlyList<string>? outputs = null, string? glyph = null)
    {
        GetCursorPos(out var pt);
        OverlayThread.Instance.Post(() => new Hud(pt, title, glyph ?? Glyphs.Check, null, default).Complete(title, subtitle, outputs ?? Array.Empty<string>()));
    }

    public static void Fail(string title, string message)
    {
        GetCursorPos(out var pt);
        OverlayThread.Instance.Post(() => new Hud(pt, title, Glyphs.Info, null, default).Fail(title, message));
    }
}

/// <summary>
/// Full-screen picker over a frozen screenshot of one monitor: drag a box, release to take it. Esc or right-click cancels.
/// </summary>
public sealed class SnipWindow : Window
{
    readonly SKBitmap _shot;
    readonly RECT _screen;
    readonly Canvas _canvas = new() { Background = Brushes.Transparent, Cursor = Cursors.Cross };
    readonly ShapePath _shade = new() { Fill = new SolidColorBrush(Color.FromArgb(110, 0, 0, 0)), IsHitTestVisible = false };
    readonly Rectangle _frame = new() { Stroke = new SolidColorBrush(Color.FromRgb(255, 122, 26)), StrokeThickness = 2, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    readonly Border _sizeTag;
    readonly TextBlock _sizeText = new() { Foreground = Brushes.White, FontSize = 12 };
    readonly TaskCompletionSource<SKRectI?> _tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    Point? _start;
    Rect _sel;

    SnipWindow(SKBitmap shot, RECT screen, string hint)
    {
        _shot = shot;
        _screen = screen;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        Topmost = true;
        ShowInTaskbar = false;
        Title = "Satsuma snip";
        Background = Brushes.Black;
        // Rough DIP placement; SourceInitialized snaps it to the monitor's exact physical pixels.
        float s = DpiScaleAt(new POINT(screen.Left + 1, screen.Top + 1));
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = screen.Left / s; Top = screen.Top / s; Width = screen.Width / s; Height = screen.Height / s;

        var grid = new Grid();
        grid.Children.Add(new Image { Source = ToolWindow.ToSource(shot), Stretch = Stretch.Fill });
        grid.Children.Add(_canvas);
        _canvas.Children.Add(_shade);
        _canvas.Children.Add(_frame);
        _sizeTag = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(200, 20, 20, 20)), CornerRadius = new CornerRadius(5), Padding = new Thickness(7, 3, 7, 3),
            Child = _sizeText, Visibility = Visibility.Collapsed, IsHitTestVisible = false,
        };
        _canvas.Children.Add(_sizeTag);
        grid.Children.Add(new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(215, 24, 22, 26)), CornerRadius = new CornerRadius(10), Padding = new Thickness(16, 9, 16, 9),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 28, 0, 0), IsHitTestVisible = false,
            Child = new TextBlock { Text = hint, Foreground = Brushes.White, FontSize = 13.5 },
        });
        Content = grid;

        SourceInitialized += (_, _) => SnapToScreen();
        DpiChanged += (_, _) => SnapToScreen();
        Loaded += (_, _) => { SnapToScreen(); Redraw(); Ui.ForceForeground(this); };
        _canvas.SizeChanged += (_, _) => Redraw();
        _canvas.MouseLeftButtonDown += (_, e) => { _start = e.GetPosition(_canvas); _sel = new Rect(_start.Value, _start.Value); _canvas.CaptureMouse(); Redraw(); };
        _canvas.MouseMove += (_, e) => { if (_start is Point p0) { _sel = new Rect(p0, e.GetPosition(_canvas)); Redraw(); } };
        _canvas.MouseLeftButtonUp += (_, _) => Finish();
        _canvas.MouseRightButtonUp += (_, _) => Cancel();
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Cancel(); };
        Deactivated += (_, _) => { if (_start == null) Cancel(); };
        Closed += (_, _) => _tcs.TrySetResult(null);
    }

    void SnapToScreen()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero) SetWindowPos(hwnd, HWND_TOPMOST, _screen.Left, _screen.Top, _screen.Width, _screen.Height, SWP_NOACTIVATE);
    }

    void Redraw()
    {
        var all = new Rect(0, 0, _canvas.ActualWidth, _canvas.ActualHeight);
        bool has = _start != null && _sel.Width >= 1 && _sel.Height >= 1;
        _shade.Data = has ? new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(all), new RectangleGeometry(_sel)) : new RectangleGeometry(all);
        _frame.Visibility = _sizeTag.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        if (!has) return;
        Canvas.SetLeft(_frame, _sel.X - 1); Canvas.SetTop(_frame, _sel.Y - 1);
        _frame.Width = _sel.Width + 2; _frame.Height = _sel.Height + 2;
        var px = ToPixels(_sel);
        _sizeText.Text = $"{px.Width} × {px.Height}";
        Canvas.SetLeft(_sizeTag, _sel.X);
        Canvas.SetTop(_sizeTag, _sel.Y > 30 ? _sel.Y - 28 : _sel.Bottom + 6);
    }

    SKRectI ToPixels(Rect r)
    {
        double kx = _shot.Width / Math.Max(1, _canvas.ActualWidth), ky = _shot.Height / Math.Max(1, _canvas.ActualHeight);
        return new SKRectI((int)Math.Floor(r.Left * kx), (int)Math.Floor(r.Top * ky), (int)Math.Ceiling(r.Right * kx), (int)Math.Ceiling(r.Bottom * ky));
    }

    void Finish()
    {
        _canvas.ReleaseMouseCapture();
        if (_start == null) return;
        var px = ToPixels(_sel);
        if (px.Width < 4 || px.Height < 4) { _start = null; Redraw(); return; } // a click, not a box: keep waiting
        _tcs.TrySetResult(px);
        Close();
    }

    void Cancel()
    {
        _tcs.TrySetResult(null);
        Close();
    }

    /// <summary>Freezes the monitor under the pointer and lets the user drag a box. Returns the screenshot and the box, or null.</summary>
    public static async Task<(SKBitmap shot, SKRectI box)?> PickAsync(string hint)
    {
        GetCursorPos(out var pt);
        var mon = MonitorAt(pt);
        var shot = ScreenCapture.Capture(mon);
        if (shot == null) return null;
        var w = new SnipWindow(shot, mon, hint);
        w.Show();
        var box = await w._tcs.Task;
        if (box == null) { shot.Dispose(); return null; }
        return (shot, box.Value);
    }
}

/// <summary>The two snip commands: save a picture to the shelf, or copy the text inside a box.</summary>
public static class Snipper
{
    static bool _busy;

    public static void SnipToShelf() => _ = SnipToShelfAsync();
    public static void SnipText() => _ = SnipTextAsync();

    public static async Task SnipToShelfAsync()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            var picked = await SnipWindow.PickAsync("Drag a box to snip it to the shelf.   Esc cancels");
            if (picked is not var (shot, box)) return;
            using var _ = shot;
            using var cropped = ScreenCapture.Crop(shot, box);
            var project = ShelfStore.Active;
            string folder = ShelfStore.FolderFor(project.Name);
            Directory.CreateDirectory(folder);
            string path = Ops.OutputPaths.Unique(folder, $"Snip {DateTime.Now:yyyy-MM-dd HH.mm.ss}", "png");
            byte[] png;
            using (var img = SKImage.FromBitmap(cropped))
            using (var data = img.Encode(SKEncodedImageFormat.Png, 100))
                png = data.ToArray();
            await File.WriteAllBytesAsync(path, png);
            ShelfStore.Add(new[] { path }, project);
            bool copied = TryCopyImage(png, path);
            FloatShelf.ShowPassive();
            Notify.Done("Snip saved to " + project.Name, copied ? "Also on the clipboard, ready to paste" : "Click to show in folder", new[] { path }, Glyphs.Camera);
        }
        catch (Exception ex)
        {
            Log.Error("Snip failed", ex);
            Notify.Fail("Couldn't snip", ex.Message);
        }
        finally { _busy = false; }
    }

    public static async Task SnipTextAsync()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            var picked = await SnipWindow.PickAsync("Drag a box around the text to copy.   Esc cancels");
            if (picked is not var (shot, box)) return;
            using var _ = shot;
            using var cropped = ScreenCapture.Crop(shot, box);
            string text = await RecognizeAsync(cropped);
            if (text.Length == 0) { Notify.Fail("No text found", "Try a slightly bigger box around the text."); return; }
            await FileActions.SetClipboardTextAsync(text);
            string preview = text.Replace("\r", "").Replace('\n', ' ');
            Notify.Done("Text copied", preview.Length > 60 ? preview[..57] + "…" : preview, null, Glyphs.Text);
        }
        catch (Ops.OpException ex) { Notify.Fail("Couldn't read text", ex.Message); }
        catch (Exception ex)
        {
            Log.Error("Text snip failed", ex);
            Notify.Fail("Couldn't read text", ex.Message);
        }
        finally { _busy = false; }
    }

    /// <summary>OCR for small screen areas: Windows OCR misses small text, so upscale first.</summary>
    public static async Task<string> RecognizeAsync(SKBitmap bmp)
    {
        var (result, _) = await ImageTools.OcrUpscaledAsync(bmp);
        return string.Join(Environment.NewLine, result.Lines.Select(l => l.Text)).Trim();
    }

    /// <summary>Puts a picture on the clipboard as an image (for chat apps) and as a file (for Explorer and mail).</summary>
    public static bool TryCopyImage(byte[] png, string? file)
    {
        try
        {
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.StreamSource = new MemoryStream(png);
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.EndInit();
            bi.Freeze();
            var data = new DataObject();
            data.SetImage(bi);
            data.SetData("PNG", new MemoryStream(png));
            if (file != null) data.SetFileDropList(new System.Collections.Specialized.StringCollection { file });
            for (int attempt = 0; attempt < 5; attempt++)
            {
                try { Clipboard.SetDataObject(data, true); return true; }
                catch (COMException) { Thread.Sleep(60); }
            }
        }
        catch (Exception ex) { Log.Warn("Copy image failed: " + ex.Message); }
        return false;
    }
}
