namespace AudioRouter;

internal sealed record Endpoint(string Id, string Name, uint Form, bool Available)
{
    internal static bool Same(string? first, string? second) =>
        string.Equals(first, second, StringComparison.OrdinalIgnoreCase);
}

internal sealed class DeviceCatalog : IDisposable
{
    private readonly IDeviceEnumerator enumerator;
    private readonly DeviceNotice notice;
    private readonly bool registered;

    internal DeviceCatalog(Action changed)
    {
        enumerator = (IDeviceEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(Native.DeviceEnumeratorClass, true)!)!;
        notice = new DeviceNotice(changed);
        registered = enumerator.RegisterEndpointNotificationCallback(notice) >= 0;
    }

    internal Endpoint[] Discover()
    {
        Native.Check(enumerator.EnumAudioEndpoints(Native.Render, 15, out var collection));
        try
        {
            Native.Check(collection.GetCount(out uint count));
            var endpoints = new List<Endpoint>();
            for (uint index = 0; index < count; index++)
            {
                if (collection.Item(index, out var device) < 0) continue;
                try
                {
                    if (device.GetId(out string id) < 0 || device.GetState(out uint state) < 0) continue;
                    string name = "Аудиоустройство";
                    uint form = uint.MaxValue;
                    if (device.OpenPropertyStore(0, out var store) >= 0)
                    {
                        try
                        {
                            if (store.GetValue(Native.EndpointName, out var nameValue) >= 0)
                            {
                                try
                                {
                                    if (nameValue.Type == 31)
                                        name = System.Runtime.InteropServices.Marshal.PtrToStringUni(nameValue.Pointer) ?? name;
                                }
                                finally { Native.PropVariantClear(ref nameValue); }
                            }
                            if (store.GetValue(Native.EndpointForm, out var formValue) >= 0)
                            {
                                try { if (formValue.Type == 19) form = formValue.Number; }
                                finally { Native.PropVariantClear(ref formValue); }
                            }
                        }
                        finally { Native.Release(store); }
                    }
                    endpoints.Add(new Endpoint(id, name, form, state == 1));
                }
                finally { Native.Release(device); }
            }
            return endpoints.OrderByDescending(x => x.Available).ThenBy(x => x.Name).ToArray();
        }
        finally { Native.Release(collection); }
    }

    internal string? Default(AudioRole role)
    {
        if (enumerator.GetDefaultAudioEndpoint(Native.Render, role, out var device) < 0) return null;
        try { return device.GetId(out string id) >= 0 ? id : null; }
        finally { Native.Release(device); }
    }

    internal ISessionManager Open(string id)
    {
        Native.Check(enumerator.GetDevice(id, out var device));
        try
        {
            Native.Check(device.Activate(typeof(ISessionManager).GUID, 23, 0, out var manager));
            return (ISessionManager)manager;
        }
        finally { Native.Release(device); }
    }

    public void Dispose()
    {
        if (registered) enumerator.UnregisterEndpointNotificationCallback(notice);
        Native.Release(enumerator);
    }

    [System.Runtime.InteropServices.ComVisible(true)]
    private sealed class DeviceNotice(Action changed) : IDeviceNotification
    {
        public int OnDeviceStateChanged(string id, uint state) { changed(); return 0; }
        public int OnDeviceAdded(string id) { changed(); return 0; }
        public int OnDeviceRemoved(string id) { changed(); return 0; }
        public int OnDefaultDeviceChanged(int flow, AudioRole role, string? id) { if (flow == Native.Render) changed(); return 0; }
        public int OnPropertyValueChanged(string id, PropertyKey key)
        {
            if (key == Native.EndpointName || key == Native.EndpointForm) changed();
            return 0;
        }
    }
}
