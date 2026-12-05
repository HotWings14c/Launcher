using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Launcher;

/// <summary>Gets the 48x48 Windows shell icon for any file, folder or shortcut.</summary>
static class IconHelper
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
    }

    [ComImport, Guid("46EB5926-582E-4017-9FDF-E8998DAA0950"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IImageList
    {
        [PreserveSig] int Add(IntPtr hbmImage, IntPtr hbmMask, ref int pi);
        [PreserveSig] int ReplaceIcon(int i, IntPtr hicon, ref int pi);
        [PreserveSig] int SetOverlayImage(int iImage, int iOverlay);
        [PreserveSig] int Replace(int i, IntPtr hbmImage, IntPtr hbmMask);
        [PreserveSig] int AddMasked(IntPtr hbmImage, int crMask, ref int pi);
        [PreserveSig] int Draw(IntPtr pimldp);
        [PreserveSig] int Remove(int i);
        [PreserveSig] int GetIcon(int i, int flags, ref IntPtr picon);
    }

    const uint SHGFI_SYSICONINDEX = 0x4000;
    const int SHIL_EXTRALARGE = 0x2; // 48x48
    const int ILD_TRANSPARENT = 0x1;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr SHGetFileInfo(string pszPath, uint dwFileAttributes, ref SHFILEINFO psfi, uint cbFileInfo, uint uFlags);

    [DllImport("shell32.dll")]
    static extern int SHGetImageList(int iImageList, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IImageList ppv);

    [DllImport("user32.dll")]
    static extern bool DestroyIcon(IntPtr hIcon);

    // One image list per thread: icons for the "Add programs" picker load on a background thread.
    [ThreadStatic] static IImageList? imageList;
    static readonly Dictionary<string, ImageSource?> cache = new(StringComparer.OrdinalIgnoreCase);
    static readonly object cacheLock = new();

    // ----- icons for Store apps and other shell items (e.g. "shell:AppsFolder\...")

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr phbm);
    }

    [StructLayout(LayoutKind.Sequential)] struct SIZE { public int cx, cy; }

    [StructLayout(LayoutKind.Sequential)]
    struct BITMAP { public int bmType, bmWidth, bmHeight, bmWidthBytes; public ushort bmPlanes, bmBitsPixel; public IntPtr bmBits; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    static extern void SHCreateItemFromParsingName(string path, IntPtr bindCtx, ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory item);

    [DllImport("gdi32.dll")] static extern int GetObject(IntPtr h, int size, out BITMAP bmp);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);

    /// <summary>Asks the shell for an item's picture, keeping its transparency.</summary>
    static ImageSource? ShellItemImage(string parsingName)
    {
        try
        {
            var iid = typeof(IShellItemImageFactory).GUID;
            SHCreateItemFromParsingName(parsingName, IntPtr.Zero, ref iid, out var factory);
            // SIIGBF_BIGGERSIZEOK | SIIGBF_ICONONLY
            if (factory.GetImage(new SIZE { cx = 48, cy = 48 }, 0x1 | 0x4, out var hbm) != 0 || hbm == IntPtr.Zero) return null;
            try
            {
                if (GetObject(hbm, Marshal.SizeOf<BITMAP>(), out var bmp) == 0 || bmp.bmBits == IntPtr.Zero || bmp.bmBitsPixel != 32) return null;
                var height = Math.Abs(bmp.bmHeight);
                BitmapSource src = BitmapSource.Create(bmp.bmWidth, height, 96, 96, PixelFormats.Pbgra32, null,
                    bmp.bmBits, bmp.bmWidthBytes * height, bmp.bmWidthBytes);
                // Bitmaps stored bottom-up need flipping.
                if (bmp.bmHeight > 0) src = new TransformedBitmap(src, new ScaleTransform(1, -1));
                src.Freeze();
                return src;
            }
            finally { DeleteObject(hbm); }
        }
        catch { return null; }
    }

    /// <summary>Loads a picture file (png/jpg/bmp/ico) at full quality, or an exe's icon.</summary>
    public static ImageSource? GetImage(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
            if (ext is ".exe" or ".dll" or ".lnk") return GetIcon(path);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.UriSource = new Uri(path);
            bitmap.DecodePixelWidth = 128;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch { return null; }
    }

    public static ImageSource? GetIcon(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        lock (cacheLock) { if (cache.TryGetValue(path, out var cached)) return cached; }

        ImageSource? result = null;
        if (path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
        {
            result = ShellItemImage(path);
            lock (cacheLock) cache[path] = result;
            return result;
        }
        try
        {
            if (imageList == null)
            {
                var iid = typeof(IImageList).GUID;
                SHGetImageList(SHIL_EXTRALARGE, ref iid, out imageList);
            }

            var info = new SHFILEINFO();
            if (imageList != null &&
                SHGetFileInfo(path, 0, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(), SHGFI_SYSICONINDEX) != IntPtr.Zero)
            {
                IntPtr hIcon = IntPtr.Zero;
                if (imageList.GetIcon(info.iIcon, ILD_TRANSPARENT, ref hIcon) == 0 && hIcon != IntPtr.Zero)
                {
                    try
                    {
                        var src = Imaging.CreateBitmapSourceFromHIcon(hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                        src.Freeze();
                        result = src;
                    }
                    finally { DestroyIcon(hIcon); }
                }
            }
        }
        catch { /* no icon: the tile shows a placeholder */ }

        // Some threads can't use the shell's image list; ask the shell item directly instead.
        if (result == null && (File.Exists(path) || Directory.Exists(path))) result = ShellItemImage(path);

        // Don't cache misses for paths that don't exist yet (e.g. while typing in the editor).
        if (result != null || AppEntry.TargetExists(path)) lock (cacheLock) cache[path] = result;
        return result;
    }
}
