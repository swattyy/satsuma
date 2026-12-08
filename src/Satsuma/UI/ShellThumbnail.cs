using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Satsuma.Native;

namespace Satsuma.UI;
/// <summary>Explorer-quality thumbnails (images, video frames, PDF pages, app icons) with alpha preserved.</summary>
public static class ShellThumbnail
{
    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItemImageFactory { [PreserveSig] int GetImage(Win32.SIZE size, int flags, out IntPtr phbm); }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    static extern void SHCreateItemFromParsingName(string path, IntPtr pbc, [MarshalAs(UnmanagedType.LPStruct)] Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory factory);

    [StructLayout(LayoutKind.Sequential)]
    struct BITMAP { public int bmType, bmWidth, bmHeight, bmWidthBytes; public short bmPlanes, bmBitsPixel; public IntPtr bmBits; }
    [DllImport("gdi32.dll")] static extern int GetObject(IntPtr h, int size, out BITMAP bmp);

    public static BitmapSource? Get(string path, int size)
    {
        try
        {
            SHCreateItemFromParsingName(path.TrimEnd('\\'), IntPtr.Zero, typeof(IShellItemImageFactory).GUID, out var factory);
            if (factory.GetImage(new Win32.SIZE(size, size), 0x1 /*BIGGERSIZEOK*/, out var hbmp) != 0 || hbmp == IntPtr.Zero) return null;
            try
            {
                GetObject(hbmp, Marshal.SizeOf<BITMAP>(), out var bm);
                if (bm.bmBitsPixel == 32 && bm.bmBits != IntPtr.Zero)
                {
                    // DIB sections are bottom-up; copy rows flipped, keeping the premultiplied alpha.
                    int stride = bm.bmWidthBytes;
                    var pixels = new byte[stride * bm.bmHeight];
                    for (int y = 0; y < bm.bmHeight; y++)
                        Marshal.Copy(bm.bmBits + y * stride, pixels, (bm.bmHeight - 1 - y) * stride, stride);
                    var src = BitmapSource.Create(bm.bmWidth, bm.bmHeight, 96, 96, PixelFormats.Pbgra32, null, pixels, stride);
                    src.Freeze();
                    return src;
                }
                var fallback = Imaging.CreateBitmapSourceFromHBitmap(hbmp, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                fallback.Freeze();
                return fallback;
            }
            finally { Win32.DeleteObject(hbmp); }
        }
        catch { return null; }
    }
}
