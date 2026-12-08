using Microsoft.Win32.SafeHandles;
using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;

namespace AudioRouter;

internal sealed record AppDetails(string Key, string Name, byte[]? Icon);
internal readonly record struct ProcessIdentity(uint Pid, long Born, string? Path, string? AppId)
{
    internal string Key => AppId is not null ? "pkg:" + AppId :
        Path is not null ? "exe:" + Path : $"pid:{Pid}:{Born}";

    internal static ProcessIdentity Read(uint pid)
    {
        using var handle = Lock(pid, out long born);
        if (handle.IsInvalid) return new(pid, 0, null, null);
        var path = new StringBuilder(1024);
        uint size = (uint)path.Capacity;
        string? executable = QueryFullProcessImageName(handle, 0, path, ref size) ? path.ToString() : null;
        uint length = 0;
        string? appId = null;
        if (GetApplicationUserModelId(handle, ref length, null) == 122 && length is > 1 and < 1024)
        {
            var aumid = new StringBuilder((int)length);
            if (GetApplicationUserModelId(handle, ref length, aumid) == 0) appId = aumid.ToString();
        }
        return new(pid, born, executable, appId);
    }

    // Holding the process object open prevents its ID from being recycled during policy calls.
    internal static SafeProcessHandle Lock(uint pid, out long born)
    {
        var handle = OpenProcess(0x1000, false, pid);
        born = 0;
        if (!handle.IsInvalid && GetProcessTimes(handle, out long creation, out long exit, out _, out _) && exit == 0)
            born = creation;
        return handle;
    }

    [DllImport("kernel32.dll")] private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] private static extern bool GetProcessTimes(SafeProcessHandle process, out long create, out long exit, out long kernel, out long user);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(SafeProcessHandle handle, uint flags, StringBuilder name, ref uint length);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetApplicationUserModelId(SafeProcessHandle process, ref uint length, StringBuilder? value);
}

internal sealed class AppMetadata
{
    private readonly Dictionary<string, AppDetails> cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<string> order = new();

    internal AppDetails Resolve(ProcessIdentity identity, string? sessionName, bool systemSounds)
    {
        if (systemSounds) return new("system", "Системные звуки", null);
        string key = identity.Key;
        if (cache.TryGetValue(key, out var cached)) return cached;

        string? name = null;
        byte[]? image = null;
        try
        {
            if (identity.AppId is { } aumid)
                (name, image) = ShellResources.Read(@"shell:AppsFolder\" + aumid);
            if (identity.Path is { } path)
            {
                if (string.IsNullOrWhiteSpace(name))
                {
                    var version = FileVersionInfo.GetVersionInfo(path);
                    name = new[] { version.FileDescription, version.ProductName, sessionName }
                        .FirstOrDefault(IsFriendly);
                }
                image ??= ShellResources.ReadExecutableIcon(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ExternalException or ArgumentException) { }
        name = IsFriendly(name) ? name : IsFriendly(sessionName) ? sessionName : null;
        name ??= identity.Path is { } fallback ? Path.GetFileNameWithoutExtension(fallback) : $"Приложение {identity.Pid}";
        name = name.Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (name.Length > 120) name = name[..120];
        var details = new AppDetails(key, name, image);
        if (cache.Count == 128) cache.Remove(order.Dequeue());
        cache.Add(key, details);
        order.Enqueue(key);
        return details;
    }

    private static bool IsFriendly(string? name) => !string.IsNullOrWhiteSpace(name) && !name.StartsWith('@');
}

internal static class ShellResources
{
    internal static byte[]? ReadExecutableIcon(string path)
    {
        int hr = SHDefExtractIconW(path, 0, 0, out nint handle, 0, 96);
        if (handle == 0) return null;
        try
        {
            if (hr != 0) return null;
            using var icon = Icon.FromHandle(handle);
            using var bitmap = icon.ToBitmap();
            using var output = new MemoryStream();
            bitmap.Save(output, ImageFormat.Png);
            return output.ToArray();
        }
        finally { DestroyIcon(handle); }
    }

    internal static (string? Name, byte[]? Image) Read(string path)
    {
        if (SHCreateItemFromParsingName(path, 0, typeof(IShellItem).GUID, out var item) < 0) return default;
        try
        {
            string? name = null;
            if (path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
                item.GetDisplayName(0, out name);
            if (item is not IShellItemImageFactory factory ||
                factory.GetImage(new Size(96, 96), 0x5, out nint image) < 0)
                return (name, null);
            try
            {
                using var bitmap = Bitmap.FromHbitmap(image);
                // FromHbitmap can lose the alpha channel. Copy the original 32-bit DIB when available.
                using var withAlpha = CopyAlphaBitmap(image);
                using var output = new MemoryStream();
                (withAlpha ?? bitmap).Save(output, ImageFormat.Png);
                return (name, output.ToArray());
            }
            finally { DeleteObject(image); }
        }
        finally { Native.Release(item); }
    }

    private static Bitmap? CopyAlphaBitmap(nint handle)
    {
        if (GdiGetObject(handle, Marshal.SizeOf<DibSection>(), out var data) != Marshal.SizeOf<DibSection>() ||
            data.Bitmap.Bits == 0 || data.Bitmap.BitsPixel != 32 ||
            data.Bitmap.Width is < 1 or > 512 || data.Bitmap.Height is < 1 or > 512) return null;
        int width = data.Bitmap.Width;
        int height = data.Bitmap.Height;
        int length = width * 4;
        byte[] row = new byte[length];
        var output = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
        var target = output.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, output.PixelFormat);
        bool hasAlpha = false;
        try
        {
            for (int y = 0; y < height; y++)
            {
                int sourceY = data.Header.Height < 0 ? y : height - 1 - y;
                Marshal.Copy(data.Bitmap.Bits + sourceY * data.Bitmap.Stride, row, 0, length);
                for (int a = 3; a < length && !hasAlpha; a += 4) hasAlpha = row[a] != 0;
                Marshal.Copy(row, 0, target.Scan0 + y * target.Stride, length);
            }
        }
        finally { output.UnlockBits(target); }
        if (hasAlpha) return output;
        output.Dispose();
        return null;
    }

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        [PreserveSig] int BindToHandler(nint bind, in Guid handler, in Guid id, out nint result);
        [PreserveSig] int GetParent(out IShellItem parent);
        [PreserveSig] int GetDisplayName(uint kind, [MarshalAs(UnmanagedType.LPWStr)] out string name);
    }

    [ComImport, Guid("BCC18B79-BA16-442F-80C4-8A59C30C463B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(Size size, uint flags, out nint bitmap);
    }

    [StructLayout(LayoutKind.Sequential)] private struct NativeBitmap
    {
        internal int Type, Width, Height, Stride;
        internal ushort Planes, BitsPixel;
        internal nint Bits;
    }

    [StructLayout(LayoutKind.Sequential)] private struct BitmapHeader
    {
        internal uint Size;
        internal int Width, Height;
        internal ushort Planes, BitCount;
        internal uint Compression, SizeImage;
        internal int XPels, YPels;
        internal uint ColorsUsed, ColorsImportant;
    }

    [StructLayout(LayoutKind.Sequential)] private struct DibSection
    {
        internal NativeBitmap Bitmap;
        internal BitmapHeader Header;
        internal uint Red, Green, Blue;
        internal nint Section;
        internal uint Offset;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHCreateItemFromParsingName(string path, nint bind, in Guid iid, out IShellItem item);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHDefExtractIconW(string path, int index, uint flags, out nint large, nint small, uint sizes);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(nint icon);
    [DllImport("gdi32.dll", EntryPoint = "GetObjectW")] private static extern int GdiGetObject(nint handle, int size, out DibSection result);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint handle);
}
