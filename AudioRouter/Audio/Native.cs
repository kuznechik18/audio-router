using System.Runtime.InteropServices;

namespace AudioRouter;

public enum AudioRole { Console, Multimedia, Communications }
public enum SessionState { Inactive, Active, Expired }

[StructLayout(LayoutKind.Sequential)]
public readonly record struct PropertyKey(Guid Format, uint Id);

[StructLayout(LayoutKind.Explicit, Size = 24)]
internal struct PropertyValue
{
    [FieldOffset(0)] internal ushort Type;
    [FieldOffset(8)] internal nint Pointer;
    [FieldOffset(8)] internal uint Number;
}

[ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IDeviceEnumerator
{
    [PreserveSig] int EnumAudioEndpoints(int flow, uint mask, out IDeviceCollection devices);
    [PreserveSig] int GetDefaultAudioEndpoint(int flow, AudioRole role, out IDevice device);
    [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IDevice device);
    [PreserveSig] int RegisterEndpointNotificationCallback(IDeviceNotification callback);
    [PreserveSig] int UnregisterEndpointNotificationCallback(IDeviceNotification callback);
}

[ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IDeviceCollection
{
    [PreserveSig] int GetCount(out uint count);
    [PreserveSig] int Item(uint index, out IDevice device);
}

[ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IDevice
{
    [PreserveSig] int Activate(in Guid iid, uint clsctx, nint parameters, [MarshalAs(UnmanagedType.IUnknown)] out object value);
    [PreserveSig] int OpenPropertyStore(uint access, out IPropertyStore store);
    [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    [PreserveSig] int GetState(out uint state);
}

[ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPropertyStore
{
    [PreserveSig] int GetCount(out uint count);
    [PreserveSig] int GetAt(uint index, out PropertyKey key);
    [PreserveSig] int GetValue(in PropertyKey key, out PropertyValue value);
}

[ComVisible(true), Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IDeviceNotification
{
    [PreserveSig] int OnDeviceStateChanged([MarshalAs(UnmanagedType.LPWStr)] string id, uint state);
    [PreserveSig] int OnDeviceAdded([MarshalAs(UnmanagedType.LPWStr)] string id);
    [PreserveSig] int OnDeviceRemoved([MarshalAs(UnmanagedType.LPWStr)] string id);
    [PreserveSig] int OnDefaultDeviceChanged(int flow, AudioRole role, [MarshalAs(UnmanagedType.LPWStr)] string? id);
    [PreserveSig] int OnPropertyValueChanged([MarshalAs(UnmanagedType.LPWStr)] string id, PropertyKey key);
}

[ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface ISessionManager
{
    [PreserveSig] int GetAudioSessionControl(nint sessionGuid, uint flags, out nint control);
    [PreserveSig] int GetSimpleAudioVolume(nint sessionGuid, uint flags, out nint volume);
    [PreserveSig] int GetSessionEnumerator(out ISessionEnumerator enumerator);
    [PreserveSig] int RegisterSessionNotification(ISessionNotification callback);
    [PreserveSig] int UnregisterSessionNotification(ISessionNotification callback);
}

[ComVisible(true), Guid("641DD20B-4D41-49CC-ABA3-174B9477BB08"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface ISessionNotification
{
    [PreserveSig] int OnSessionCreated(nint session);
}

[ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface ISessionEnumerator
{
    [PreserveSig] int GetCount(out int count);
    [PreserveSig] int GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object session);
}

// Includes the inherited IAudioSessionControl slots in ABI order.
[ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface ISessionControl
{
    [PreserveSig] int GetState(out SessionState state);
    [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string name);
    [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string name, in Guid context);
    [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string path);
    [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string path, in Guid context);
    [PreserveSig] int GetGroupingParam(out Guid grouping);
    [PreserveSig] int SetGroupingParam(in Guid grouping, in Guid context);
    [PreserveSig] int RegisterAudioSessionNotification(ISessionEvents callback);
    [PreserveSig] int UnregisterAudioSessionNotification(ISessionEvents callback);
    [PreserveSig] int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
    [PreserveSig] int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
    [PreserveSig] int GetProcessId(out uint pid);
    [PreserveSig] int IsSystemSoundsSession();
    [PreserveSig] int SetDuckingPreference([MarshalAs(UnmanagedType.Bool)] bool optOut);
}

[ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface ISimpleAudioVolume
{
    [PreserveSig] int SetMasterVolume(float level, in Guid context);
    [PreserveSig] int GetMasterVolume(out float level);
    [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool muted, in Guid context);
    [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool muted);
}

[ComVisible(true), Guid("24918ACC-64B3-37C1-8CA9-74A66E9957A8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface ISessionEvents
{
    [PreserveSig] int OnDisplayNameChanged(nint name, nint context);
    [PreserveSig] int OnIconPathChanged(nint path, nint context);
    [PreserveSig] int OnSimpleVolumeChanged(float volume, [MarshalAs(UnmanagedType.Bool)] bool muted, nint context);
    [PreserveSig] int OnChannelVolumeChanged(uint count, nint volume, uint index, nint context);
    [PreserveSig] int OnGroupingParamChanged(nint grouping, nint context);
    [PreserveSig] int OnStateChanged(SessionState state);
    [PreserveSig] int OnSessionDisconnected(int reason);
}

internal static class Native
{
    internal const int Render = 0;
    internal static readonly Guid DeviceEnumeratorClass = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    internal static readonly PropertyKey EndpointName = new(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 14);
    internal static readonly PropertyKey EndpointForm = new(new Guid("1da5d803-d492-4edd-8c23-e0c0ffee7f0e"), 0);

    internal static void Check(int hr)
    {
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);
    }

    internal static void Release(object? obj)
    {
        if (obj is not null && Marshal.IsComObject(obj)) Marshal.ReleaseComObject(obj);
    }

    [DllImport("ole32.dll")] internal static extern int PropVariantClear(ref PropertyValue value);
    [DllImport("combase.dll")] internal static extern int RoInitialize(uint mode);
    [DllImport("combase.dll")] internal static extern void RoUninitialize();
    [DllImport("combase.dll")] internal static extern int RoGetActivationFactory(nint name, in Guid iid, out nint factory);
    [DllImport("combase.dll", CharSet = CharSet.Unicode)] internal static extern int WindowsCreateString(string text, uint length, out nint value);
    [DllImport("combase.dll")] internal static extern int WindowsDeleteString(nint value);
    [DllImport("combase.dll")] internal static extern nint WindowsGetStringRawBuffer(nint value, out uint length);
}
