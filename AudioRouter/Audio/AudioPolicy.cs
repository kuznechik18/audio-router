using System.Runtime.InteropServices;

namespace AudioRouter;

internal sealed class AudioPolicy : IDisposable
{
    private static readonly Guid InterfaceId = new("ab3d4648-e242-459f-b02f-541c70306324");
    private const string Prefix = @"\\?\SWD#MMDEVAPI#";
    private const string RenderSuffix = "#{e6327cad-dcec-4949-ae8a-991e976a79d2}";
    private readonly nint factory;
    private readonly SetEndpoint set;
    private readonly GetEndpoint get;

    internal static readonly AudioRole[] Roles = [AudioRole.Multimedia, AudioRole.Console, AudioRole.Communications];

    internal AudioPolicy()
    {
        const string className = "Windows.Media.Internal.AudioPolicyConfig";
        Native.Check(Native.WindowsCreateString(className, (uint)className.Length, out nint name));
        try { Native.Check(Native.RoGetActivationFactory(name, InterfaceId, out factory)); }
        finally { Native.WindowsDeleteString(name); }

        try
        {
            nint table = Marshal.ReadIntPtr(factory);
            // IInspectable's six slots, followed by nineteen audio-policy slots.
            set = Marshal.GetDelegateForFunctionPointer<SetEndpoint>(Marshal.ReadIntPtr(table, 25 * nint.Size));
            get = Marshal.GetDelegateForFunctionPointer<GetEndpoint>(Marshal.ReadIntPtr(table, 26 * nint.Size));
        }
        catch
        {
            Marshal.Release(factory);
            throw;
        }
    }

    internal string? Read(uint pid, AudioRole role)
    {
        int hr = get(factory, pid, Native.Render, role, out nint value);
        try
        {
            if (hr == unchecked((int)0x80070490) || hr == unchecked((int)0x8002802B)) return null;
            Native.Check(hr);
            if (value == 0) return null;
            nint text = Native.WindowsGetStringRawBuffer(value, out uint size);
            string id = Marshal.PtrToStringUni(text, checked((int)size)) ?? "";
            return Unpack(id);
        }
        finally { if (value != 0) Native.WindowsDeleteString(value); }
    }

    internal void Write(uint pid, AudioRole role, string? id)
    {
        nint value = 0;
        if (id is not null)
        {
            string path = Prefix + id + RenderSuffix;
            Native.Check(Native.WindowsCreateString(path, (uint)path.Length, out value));
        }
        try { Native.Check(set(factory, pid, Native.Render, role, value)); }
        finally { if (value != 0) Native.WindowsDeleteString(value); }
    }

    internal static string? Unpack(string id)
    {
        if (id.Length == 0) return null;
        if (id.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) &&
            id.EndsWith(RenderSuffix, StringComparison.OrdinalIgnoreCase))
            return id[Prefix.Length..^RenderSuffix.Length];
        return id;
    }

    public void Dispose() => Marshal.Release(factory);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int SetEndpoint(nint instance, uint pid, int flow, AudioRole role, nint id);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetEndpoint(nint instance, uint pid, int flow, AudioRole role, out nint id);
}
