using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace AudioRouter;

internal sealed record AppAudio(
    AppDetails Details, float Volume, bool Muted, string[] ActiveEndpoints,
    bool CanRoute, int SessionCount, uint[] ProcessIds, string? PreferredEndpoint, string? AwaitingRoute)
{
    internal string? ActualEndpoint => ActiveEndpoints.Length == 1 ? ActiveEndpoints[0] : null;
}

internal sealed record AudioSnapshot(Endpoint[] Devices, AppAudio[] Apps, bool RoutingAvailable, bool Connected,
    string? DefaultEndpoint = null)
{
    internal static readonly AudioSnapshot Empty = new([], [], false, false);
}

internal sealed class AudioEngine : IDisposable
{
    private static readonly Guid EventContext = new("dd97e44c-9321-49f6-8ece-1a380a439ac3");
    private readonly BlockingCollection<Action> actions = new();
    private readonly Thread thread;
    private readonly Storage storage;
    private readonly AppMetadata metadata = new();
    private readonly Dictionary<string, EndpointMonitor> monitors = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Transfer> transfers = new(StringComparer.OrdinalIgnoreCase);
    private DeviceCatalog? catalog;
    private AudioPolicy? policy;
    private Endpoint[] devices = [];
    private bool connected;
    private int refreshQueued;
    private long revision;
    private string? systemDefault;
    private string? lastFailure;
    private volatile AudioSnapshot snapshot = AudioSnapshot.Empty;

    internal AudioSnapshot Current => snapshot;
    internal event Action? Changed;
    internal event Action<string>? Message;

    internal AudioEngine(Storage storage)
    {
        this.storage = storage;
        thread = new Thread(Run) { IsBackground = true, Name = "Windows Core Audio" };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
    }

    private bool Post(Action action)
    {
        try { actions.Add(action); return true; }
        catch (InvalidOperationException) { return false; }
    }

    internal void Refresh(bool reconnect = false)
    {
        if (reconnect)
        {
            Post(() => { Disconnect(); Scan(); Publish(); });
            return;
        }
        if (Interlocked.Exchange(ref refreshQueued, 1) != 0) return;
        Post(() =>
        {
            Interlocked.Exchange(ref refreshQueued, 0);
            Scan();
            Publish();
        });
    }

    private void Run()
    {
        int initialized = Native.RoInitialize(1);
        try
        {
            Native.Check(initialized);
            Scan();
            Publish();
            long nextScan = Environment.TickCount64 + 15000;
            while (!actions.IsCompleted)
            {
                if (actions.TryTake(out var action, (int)Math.Clamp(nextScan - Environment.TickCount64, 0, 15000)))
                {
                    try { action(); }
                    catch (Exception ex) { storage.Log("Операция Core Audio", ex); }
                }
                if (Environment.TickCount64 < nextScan) continue;
                Scan();
                Publish();
                nextScan = Environment.TickCount64 + 15000;
            }
        }
        catch (Exception ex) { storage.Log("Поток Core Audio", ex); }
        finally
        {
            Disconnect();
            if (initialized >= 0) Native.RoUninitialize();
        }
    }

    private void Disconnect()
    {
        foreach (var monitor in monitors.Values) monitor.Dispose();
        monitors.Clear();
        policy?.Dispose();
        policy = null;
        catalog?.Dispose();
        catalog = null;
        devices = [];
        systemDefault = null;
        connected = false;
    }

    private void Scan()
    {
        try
        {
            catalog ??= new DeviceCatalog(() => Refresh());
            devices = catalog.Discover();
            systemDefault = catalog.Default(AudioRole.Multimedia);
            connected = true;
            if (policy is null)
            {
                try { policy = new AudioPolicy(); }
                catch (Exception ex) { LogOnce("Маршрутизация Windows", ex); }
            }

            var available = devices.Where(x => x.Available).Select(x => x.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (string id in monitors.Keys.Where(id => !available.Contains(id)).ToArray())
                RemoveMonitor(id);

            foreach (string id in available)
            {
                try
                {
                    if (!monitors.TryGetValue(id, out var monitor))
                    {
                        monitor = new EndpointMonitor(this, id, catalog.Open(id));
                        monitors.Add(id, monitor);
                    }
                    monitor.Scan();
                }
                catch (Exception ex)
                {
                    RemoveMonitor(id);
                    LogOnce("Сессии устройства", ex);
                }
            }

            foreach (var item in transfers.Where(pair => Environment.TickCount64 > pair.Value.Deadline).ToArray())
                transfers.Remove(item.Key);
        }
        catch (Exception ex)
        {
            LogOnce("Устройства воспроизведения", ex);
            Disconnect();
        }
    }

    private void LogOnce(string area, Exception ex)
    {
        string signature = area + ex.HResult;
        if (signature == lastFailure) return;
        lastFailure = signature;
        storage.Log(area, ex);
    }

    private void RemoveMonitor(string id)
    {
        if (monitors.Remove(id, out var monitor)) monitor.Dispose();
    }

    private IEnumerable<TrackedSession> Sessions => monitors.Values.SelectMany(x => x.Sessions.Values);

    private TrackedSession[] Find(string key) =>
        Sessions.Where(session => string.Equals(session.App.Key, key, StringComparison.OrdinalIgnoreCase)).ToArray();

    private void Publish()
    {
        var apps = Sessions.GroupBy(x => x.App.Key, StringComparer.OrdinalIgnoreCase).Select(group =>
        {
            var members = group.ToArray();
            var active = members.Where(x => x.State == SessionState.Active).ToArray();
            var representative = members.OrderByDescending(x => x.Revision)
                .ThenByDescending(x => x.State == SessionState.Active).First();
            string[] actual = active.Select(x => x.Monitor.Id).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            string? preference = members.Select(x => x.Preference).Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(2).ToArray() is [var preferred] ? preferred : null;
            string? waiting = null;
            if (transfers.TryGetValue(group.Key, out var transfer))
            {
                string? expected = transfer.Target ?? systemDefault;
                if (expected is not null && actual is [var location] && Endpoint.Same(location, expected))
                    transfer.Confirm();
                if (!transfer.Confirmed && Environment.TickCount64 >= transfer.RemindAfter && actual.Length > 0)
                {
                    waiting = "Назначение сохранено. Если звук остаётся на прежнем устройстве, возобновите воспроизведение или откройте приложение заново.";
                    if (!transfer.Informed)
                    {
                        transfer.Informed = true;
                        Message?.Invoke(waiting);
                    }
                }
            }
            return new AppAudio(representative.App, representative.Volume, members.All(x => x.Muted), actual,
                members.All(x => x.Routable), members.Length, members.Select(x => x.Process.Pid).Distinct().ToArray(),
                preference, waiting);
        }).OrderBy(x => x.Details.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(x => x.Details.Key).ToArray();
        snapshot = new(devices, apps, policy is not null, connected, systemDefault);
        Changed?.Invoke();
    }

    internal void SetLevel(string key, int percent)
    {
        float level = Math.Clamp(percent, 0, 100) / 100f;
        Post(() => ChangeVolume(key, level, null));
    }

    internal void ToggleMute(string key) => Post(() =>
    {
        var sessions = Find(key);
        if (sessions.Length > 0) ChangeVolume(key, null, !sessions.All(x => x.Muted));
    });

    private void ChangeVolume(string key, float? level, bool? mute)
    {
        int failures = 0;
        foreach (var session in Find(key))
        {
            try { session.SetVolume(level, mute); }
            catch (Exception ex) { storage.Log("Громкость приложения", ex); failures++; }
        }
        if (transfers.TryGetValue(key, out var transfer))
        {
            transfer.Volume = level ?? transfer.Volume;
            transfer.Muted = mute ?? transfer.Muted;
        }
        if (failures != 0) Message?.Invoke("Часть аудиосессий не приняла изменение громкости.");
        Publish();
    }

    internal void Route(string key, string? endpoint) => Post(() => ApplyRoute(key, endpoint));

    private void ApplyRoute(string key, string? endpoint)
    {
        var current = Find(key);
        if (policy is null || current.Length == 0 || current.Any(x => !x.Routable) ||
            endpoint is not null && !devices.Any(x => x.Available && Endpoint.Same(x.Id, endpoint)))
        {
            Message?.Invoke("Устройство или маршрутизация этого приложения сейчас недоступны.");
            return;
        }

        var processes = current.Select(x => x.Process).DistinctBy(x => x.Pid).ToArray();
        var locks = new List<SafeProcessHandle>();
        var originals = new List<(uint Pid, AudioRole Role, string? Endpoint)>();
        var applied = new List<(uint Pid, AudioRole Role, string? Endpoint)>();
        try
        {
            foreach (var process in processes)
            {
                var handle = ProcessIdentity.Lock(process.Pid, out long born);
                locks.Add(handle);
                if (born == 0 || born != process.Born)
                    throw new InvalidOperationException("Состав процессов приложения изменился.");
                foreach (var role in AudioPolicy.Roles) originals.Add((process.Pid, role, policy.Read(process.Pid, role)));
            }

            foreach (var entry in originals)
            {
                if (Endpoint.Same(entry.Endpoint, endpoint)) continue;
                policy.Write(entry.Pid, entry.Role, endpoint);
                applied.Add(entry);
            }
            foreach (var entry in originals)
                if (!Endpoint.Same(policy.Read(entry.Pid, entry.Role), endpoint))
                    throw new InvalidOperationException("Windows не подтвердила сохранение назначения.");

            foreach (var session in current) session.SetPreference(endpoint);
            var app = Current.Apps.First(x => string.Equals(x.Details.Key, key, StringComparison.OrdinalIgnoreCase));
            if (applied.Count > 0 || !Endpoint.Same(app.ActualEndpoint, endpoint ?? systemDefault))
            {
                transfers[key] = new Transfer(endpoint, app.Volume, app.Muted);
                PlanRouteCheck();
            }
            Publish();
        }
        catch (Exception ex)
        {
            bool restored = true;
            foreach (var entry in applied.AsEnumerable().Reverse())
            {
                try { policy.Write(entry.Pid, entry.Role, entry.Endpoint); }
                catch (Exception rollback) { restored = false; storage.Log("Возврат назначения", rollback); }
            }
            storage.Log("Смена выхода приложения", ex);
            Message?.Invoke(restored ? "Не удалось изменить назначение для приложения." :
                "Windows приняла часть изменений. Проверьте назначение приложения в микшере Windows.");
            foreach (var session in current) session.ReadPreference();
            Publish();
        }
        finally { foreach (var handle in locks) handle.Dispose(); }
    }

    private void PlanRouteCheck()
    {
        _ = Task.Delay(4200).ContinueWith(_ => Refresh(), TaskScheduler.Default);
    }

    private sealed class Transfer(string? target, float volume, bool muted)
    {
        internal readonly string? Target = target;
        internal readonly long RemindAfter = Environment.TickCount64 + 4000;
        internal long Deadline = Environment.TickCount64 + 120000;
        internal float Volume = volume;
        internal bool Muted = muted;
        internal bool Confirmed { get; private set; }
        internal bool Informed;

        internal void Confirm()
        {
            if (Confirmed) return;
            Confirmed = true;
            Deadline = Math.Min(Deadline, Environment.TickCount64 + 20000);
        }
    }

    public void Dispose()
    {
        actions.CompleteAdding();
        if (thread.Join(1500)) actions.Dispose();
    }

    private sealed class EndpointMonitor : IDisposable
    {
        private readonly AudioEngine owner;
        private readonly ISessionManager manager;
        private readonly SessionNotice notice;
        private readonly bool registered;
        internal readonly string Id;
        internal readonly Dictionary<string, TrackedSession> Sessions = new(StringComparer.Ordinal);

        internal EndpointMonitor(AudioEngine owner, string id, ISessionManager manager)
        {
            this.owner = owner;
            this.manager = manager;
            Id = id;
            notice = new SessionNotice(Created);
            int registration = manager.RegisterSessionNotification(notice);
            registered = registration >= 0;
            if (!registered) owner.LogOnce("Подписка на создание сессий", Marshal.GetExceptionForHR(registration)!);
        }

        private void Created(nint pointer)
        {
            Marshal.AddRef(pointer);
            if (!owner.Post(() =>
            {
                try
                {
                    if (owner.monitors.TryGetValue(Id, out var current) && ReferenceEquals(current, this))
                    {
                        Attach(Marshal.GetObjectForIUnknown(pointer));
                        owner.Publish();
                    }
                }
                finally { Marshal.Release(pointer); }
            })) Marshal.Release(pointer);
        }

        internal void Scan()
        {
            Native.Check(manager.GetSessionEnumerator(out var enumerator));
            try
            {
                Native.Check(enumerator.GetCount(out int count));
                for (int i = 0; i < count; i++)
                    if (enumerator.GetSession(i, out var session) >= 0) Attach(session);
            }
            finally { Native.Release(enumerator); }

            foreach (var session in Sessions.Values.ToArray())
                if (!session.Refresh()) Remove(session);
        }

        private void Attach(object com)
        {
            bool retained = false;
            try
            {
                if (com is not ISessionControl control || com is not ISimpleAudioVolume volume ||
                    control.GetSessionInstanceIdentifier(out string id) < 0 || string.IsNullOrEmpty(id) ||
                    Sessions.ContainsKey(id) || control.GetState(out var state) < 0 || state == SessionState.Expired)
                    return;
                int pidResult = control.GetProcessId(out uint pid);
                if (pidResult < 0) return;
                bool system = control.IsSystemSoundsSession() == 0;
                if (!system && pid == 0) return;
                var process = system ? default : ProcessIdentity.Read(pid);
                control.GetDisplayName(out string displayName);
                var app = owner.metadata.Resolve(process, displayName, system);
                var session = new TrackedSession(owner, this, id, app, control, volume, process,
                    !system && pidResult == 0 && process.Born != 0 && (process.Path is not null || process.AppId is not null), state);
                Sessions.Add(id, session);
                retained = true;
                session.ApplyTransferredVolume();
            }
            catch (Exception ex) { owner.LogOnce("Подключение аудиосессии", ex); }
            finally { if (!retained) Native.Release(com); }
        }

        internal void Remove(TrackedSession session)
        {
            if (Sessions.TryGetValue(session.Id, out var current) && ReferenceEquals(current, session))
            {
                Sessions.Remove(session.Id);
                session.Dispose();
            }
        }

        public void Dispose()
        {
            if (registered) manager.UnregisterSessionNotification(notice);
            foreach (var session in Sessions.Values) session.Dispose();
            Sessions.Clear();
            Native.Release(manager);
        }
    }

    private sealed class TrackedSession : IDisposable
    {
        private readonly AudioEngine owner;
        private readonly ISessionControl control;
        private readonly ISimpleAudioVolume volume;
        private readonly SessionEvents events;
        private readonly bool registered;
        private bool disposed;
        private bool preferenceKnown;
        private Transfer? appliedTransfer;

        internal readonly EndpointMonitor Monitor;
        internal readonly string Id;
        internal readonly AppDetails App;
        internal readonly ProcessIdentity Process;
        internal readonly bool Routable;
        internal float Volume = 1;
        internal bool Muted;
        internal long Revision;
        internal SessionState State;
        internal string? Preference;

        internal TrackedSession(AudioEngine owner, EndpointMonitor monitor, string id, AppDetails app,
            ISessionControl control, ISimpleAudioVolume volume, ProcessIdentity process, bool routable, SessionState state)
        {
            this.owner = owner;
            this.control = control;
            this.volume = volume;
            Monitor = monitor;
            Id = id;
            App = app;
            Process = process;
            Routable = routable;
            State = state;
            events = new SessionEvents(VolumeChanged, LifecycleChanged);
            int registration = control.RegisterAudioSessionNotification(events);
            registered = registration >= 0;
            if (!registered) owner.LogOnce("Подписка на события сессии", Marshal.GetExceptionForHR(registration)!);
            // WaveOut can start between initial enumeration and callback registration.
            if (control.GetState(out var current) >= 0 && current != SessionState.Expired) State = current;
            ReadVolume();
            ReadPreference();
        }

        internal void ReadPreference()
        {
            if (!Routable || owner.policy is null) return;
            try { SetPreference(owner.policy.Read(Process.Pid, AudioRole.Multimedia)); }
            catch (Exception ex) { owner.LogOnce("Чтение назначения", ex); }
        }

        internal void SetPreference(string? endpoint)
        {
            Preference = endpoint;
            preferenceKnown = true;
        }

        internal void ApplyTransferredVolume()
        {
            if (!owner.transfers.TryGetValue(App.Key, out var transfer) || ReferenceEquals(appliedTransfer, transfer) ||
                !Endpoint.Same(Monitor.Id, transfer.Target ?? owner.systemDefault)) return;
            if (!preferenceKnown) ReadPreference();
            if (!preferenceKnown || !Endpoint.Same(Preference, transfer.Target)) return;
            SetVolume(transfer.Volume, transfer.Muted);
            appliedTransfer = transfer;
        }

        internal bool Refresh()
        {
            if (control.GetState(out var state) < 0 || state == SessionState.Expired) return false;
            if (Process.Born != 0)
            {
                using var handle = ProcessIdentity.Lock(Process.Pid, out long born);
                if (born != Process.Born) return false;
            }
            State = state;
            ReadVolume();
            return true;
        }

        private void ReadVolume()
        {
            if (volume.GetMasterVolume(out float level) >= 0)
            {
                if (Volume != level) Revision = ++owner.revision;
                Volume = level;
            }
            if (volume.GetMute(out bool muted) >= 0) Muted = muted;
        }

        internal void SetVolume(float? level, bool? muted)
        {
            if (level is float next)
            {
                Native.Check(volume.SetMasterVolume(next, EventContext));
                Volume = next;
                Revision = ++owner.revision;
            }
            if (muted is bool nextMute)
            {
                Native.Check(volume.SetMute(nextMute, EventContext));
                Muted = nextMute;
            }
        }

        private void VolumeChanged(float level, bool mute) => owner.Post(() =>
        {
            if (disposed) return;
            Volume = level;
            Muted = mute;
            Revision = ++owner.revision;
            if (owner.transfers.TryGetValue(App.Key, out var transfer))
            {
                transfer.Volume = level;
                transfer.Muted = mute;
            }
            owner.Publish();
        });

        private void LifecycleChanged(SessionState? changed) => owner.Post(() =>
        {
            if (disposed) return;
            if (changed is null or SessionState.Expired) Monitor.Remove(this);
            else
            {
                State = changed.Value;
                ReadVolume();
                if (State == SessionState.Active) ApplyTransferredVolume();
            }
            owner.Publish();
            if (changed is null) owner.Refresh();
        });

        public void Dispose()
        {
            disposed = true;
            if (registered) control.UnregisterAudioSessionNotification(events);
            Native.Release(control);
        }
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class SessionNotice(Action<nint> create) : ISessionNotification
    {
        public int OnSessionCreated(nint pointer) { if (pointer != 0) create(pointer); return 0; }
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class SessionEvents(Action<float, bool> changed, Action<SessionState?> lifecycle) : ISessionEvents
    {
        public int OnDisplayNameChanged(nint name, nint context) => 0;
        public int OnIconPathChanged(nint path, nint context) => 0;
        public int OnChannelVolumeChanged(uint count, nint levels, uint index, nint context) => 0;
        public int OnGroupingParamChanged(nint grouping, nint context) => 0;
        public int OnSimpleVolumeChanged(float level, bool mute, nint context)
        {
            if (context == 0 || Marshal.PtrToStructure<Guid>(context) != EventContext) changed(level, mute);
            return 0;
        }
        public int OnStateChanged(SessionState state) { lifecycle(state); return 0; }
        public int OnSessionDisconnected(int reason) { lifecycle(null); return 0; }
    }
}
