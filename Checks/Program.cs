using AudioRouter;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

Console.OutputEncoding = new UTF8Encoding(false);
if (args is ["--stream", var stopFile]) return SilentStream.Play(stopFile);
if (args is ["--ui", var imagePath]) return UiChecks.Run(Path.GetFullPath(imagePath));

bool integration = args.Contains("--windows");
bool write = args.Contains("--allow-test-app-changes");
int failures = 0;
int passed = 0;
int skipped = 0;
void Check(string name, bool condition)
{
    Console.WriteLine((condition ? "PASS " : "FAIL ") + name);
    if (condition) passed++; else failures++;
}
void Skip(string reason) { skipped++; Console.WriteLine("SKIP " + reason); }

string directory = Path.Combine(Path.GetTempPath(), "AudioRouter-checks-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(directory);
try
{
    var store = new Storage(directory);
    if (!integration)
    {
        Check("настройки по умолчанию и видимые ползунки", store.Load() == new Preferences());
        var saved = new Preferences("a", "b", "Наушники", "Колонки", false, true);
        store.Save(saved);
        Check("повторная загрузка двух идентификаторов и скрытых ползунков", new Storage(directory).Load() == saved);
        store.Save(new());
        Check("сброс только локального JSON", store.Load() == new Preferences());
        File.WriteAllText(Path.Combine(directory, "settings.json"), "{bad");
        Check("повреждённый JSON и диагностический журнал", store.Load() == new Preferences() &&
            File.Exists(Path.Combine(directory, "audio-router.log")));

        Endpoint[] devices = [new("s", "Колонки", 1, true), new("h", "Наушники", 3, true), new("x", "USB", 3, false)];
        Check("предложения по типу устройства", SettingsWindow.Suggest(devices) == ("h", "s"));
        Check("отключённые устройства исключены из предложений", SettingsWindow.Suggest([devices[2]]) == (null, null));
        Check("декодирование SWD-идентификатора", AudioPolicy.Unpack(
            @"\\?\SWD#MMDEVAPI#{0.0.0.00000000}.{e7a07502-3d9b-4847-a942-af7ac1cce777}#{e6327cad-dcec-4949-ae8a-991e976a79d2}") ==
            "{0.0.0.00000000}.{e7a07502-3d9b-4847-a942-af7ac1cce777}");
        Check("пустое назначение и регистр идентификатора",
            AudioPolicy.Unpack("") is null && Endpoint.Same("AbC", "abc"));
        var details = new AppDetails("id", "Приложение", null);
        Check("различение назначения, молчащей сессии и активного выхода",
            new AppAudio(details, 1, false, [], true, 1, [1], "s", null).ActualEndpoint is null &&
            new AppAudio(details, 1, false, ["s"], true, 1, [1], "h", null).ActualEndpoint == "s" &&
            new AppAudio(details, 1, false, ["s", "h"], true, 2, [1, 2], "h", null).ActualEndpoint is null);
    }
    else
    {
        Console.WriteLine($"Windows {Environment.OSVersion.Version}; x64={Environment.Is64BitProcess}; .NET {Environment.Version}");
        Native.Check(Native.RoInitialize(1));
        try
        {
            using var engine = new AudioEngine(store);
            bool connected = Until(() => engine.Current.Connected, 8000);
            Check("подключение к Core Audio", connected);
            if (connected)
            {
                var snapshot = engine.Current;
                Check("фабрика индивидуальной маршрутизации Windows", snapshot.RoutingAvailable);
                var available = snapshot.Devices.Where(x => x.Available).ToArray();
                string? initialDefault = snapshot.DefaultEndpoint;
                Console.WriteLine($"Устройства: {snapshot.Devices.Length}, активные: {available.Length}, приложений в начале: {snapshot.Apps.Length}");
                foreach (var endpoint in available) Console.WriteLine("Устройство: " + endpoint.Name);
                if (initialDefault is null) Skip("потоки и громкость: Windows не предоставила устройство воспроизведения по умолчанию.");
                else CheckStreams(engine, directory, available, initialDefault, write, Check, Skip);
            }
            else Skip("интеграция аудиосессий: Core Audio недоступно.");
        }
        finally { Native.RoUninitialize(); }
        string log = Path.Combine(store.Folder, "audio-router.log");
        if (File.Exists(log)) Console.WriteLine(File.ReadAllText(log));
    }
}
finally { Directory.Delete(directory, true); }
Console.WriteLine($"PASS={passed} FAIL={failures} SKIP={skipped}");
return failures == 0 ? 0 : 1;

static bool Until(Func<bool> met, int limit)
{
    var clock = Stopwatch.StartNew();
    do
    {
        if (met()) return true;
        Thread.Sleep(45);
    }
    while (clock.ElapsedMilliseconds < limit);
    return met();
}

static void CheckStreams(AudioEngine engine, string directory, Endpoint[] endpoints, string initialDefault, bool write,
    Action<string, bool> check, Action<string> skip)
{
    using var first = new TestProcess(directory, "stream-a");
    using var second = new TestProcess(directory, "stream-b");
    first.Start();
    second.Start();
    AppAudio? App(TestProcess process) => engine.Current.Apps.FirstOrDefault(x => x.ProcessIds.Contains((uint)process.Id));
    bool detected = Until(() => App(first)?.ActiveEndpoints.Length > 0 && App(second)?.ActiveEndpoints.Length > 0, 5500);
    check("две аудиосессии появляются по событию Core Audio", detected);
    if (!detected)
    {
        Console.WriteLine($"До обновления: сессии={App(first)?.SessionCount}/{App(second)?.SessionCount}, активные выходы={App(first)?.ActiveEndpoints.Length}/{App(second)?.ActiveEndpoints.Length}, всего={engine.Current.Apps.Length}");
        engine.Refresh();
        detected = Until(() => App(first)?.ActiveEndpoints.Length > 0 && App(second)?.ActiveEndpoints.Length > 0, 4000);
        Console.WriteLine($"После обновления: сессии={App(first)?.SessionCount}/{App(second)?.SessionCount}, активные выходы={App(first)?.ActiveEndpoints.Length}/{App(second)?.ActiveEndpoints.Length}, всего={engine.Current.Apps.Length}");
    }
    if (!detected)
    {
        Console.WriteLine($"Коды тестовых процессов: {first.ExitCode}, {second.ExitCode}");
        skip("громкость, mute и маршрутизация: нет двух тестовых сессий.");
        return;
    }
    var a = App(first)!;
    var b = App(second)!;
    check("два процесса видны под разными идентификаторами приложений", a.Details.Key != b.Details.Key);
    check("Windows Shell вернула иконки тестовых приложений", a.Details.Icon?.Length > 0 && b.Details.Icon?.Length > 0);
    if (!write) { skip("изменения тестовых приложений отключены."); return; }

    using var catalog = new DeviceCatalog(() => { });
    string?[] defaults = AudioPolicy.Roles.Select(catalog.Default).ToArray();
    using var policy = engine.Current.RoutingAvailable ? new AudioPolicy() : null;
    uint pid = (uint)first.Id;
    var original = policy is null ? [] : AudioPolicy.Roles.Select(role => (Role: role, Id: policy.Read(pid, role))).ToArray();
    string? target = endpoints.FirstOrDefault(x => !Endpoint.Same(x.Id, initialDefault))?.Id;
    Guid context = Guid.NewGuid();

    try
    {
        engine.SetLevel(a.Details.Key, 37);
        check("ползунок изменяет реальную громкость сессии", Until(() => Math.Abs(ReadLevel(catalog, initialDefault, pid) - 0.37f) < 0.01f, 5500));
        check("громкость второго приложения сохранена", Math.Abs(ReadLevel(catalog, initialDefault, (uint)second.Id) - b.Volume) < 0.01f);
        engine.ToggleMute(a.Details.Key);
        check("отключение и состояние mute через ISimpleAudioVolume", Until(() => App(first)?.Muted == true &&
            WithVolume(catalog, initialDefault, pid, v => v.GetMute(out var muted) >= 0 && muted), 3500));
        engine.ToggleMute(a.Details.Key);
        check("восстановление звука с прежним уровнем", Until(() => App(first)?.Muted == false &&
            Math.Abs(ReadLevel(catalog, initialDefault, pid) - 0.37f) < 0.01f, 3500));
        check("независимый клиент Core Audio изменил громкость",
            WithVolume(catalog, initialDefault, pid, v => v.SetMasterVolume(0.52f, context) >= 0));
        check("уведомление об изменении из другого клиента", Until(() => App(first) is { } current &&
            Math.Abs(current.Volume - 0.52f) < 0.01f, 3500));
        check("независимый клиент Core Audio переключил mute", WithVolume(catalog, initialDefault, pid,
            v => v.SetMute(true, context) >= 0));
        check("уведомление о внешнем изменении mute", Until(() => App(first)?.Muted == true, 3500));
        WithVolume(catalog, initialDefault, pid, v => v.SetMute(false, context) >= 0);
        check("внешнее снятие mute синхронизировано", Until(() => App(first)?.Muted == false, 3500));

        if (policy is not null)
        {
            string desired = target ?? initialDefault;
            engine.Route(a.Details.Key, desired);
            check("индивидуальное назначение сохранено для всех ролей", Until(() => AudioPolicy.Roles
                .All(role => Endpoint.Same(policy.Read((uint)first.Id, role), desired)), 6000));
            check("глобальный выход и фактический выход второго приложения сохранены",
                defaults.SequenceEqual(AudioPolicy.Roles.Select(catalog.Default), StringComparer.OrdinalIgnoreCase) &&
                Endpoint.Same(App(second)?.ActualEndpoint, b.ActualEndpoint));

            if (target is null) skip("фактический переход туда и обратно: один доступный выход.");
            else
            {
                bool immediate = Until(() => Endpoint.Same(App(first)?.ActualEndpoint, target), 6500);
                Console.WriteLine("Немедленный переход открытого потока WaveOut: " + (immediate ? "подтверждён" : "не произошёл"));
                first.Stop();
                first.Start();
                check("Windows запомнила назначение после перезапуска тестового приложения", Until(() =>
                    App(first) is not null && Endpoint.Same(policy.Read((uint)first.Id, AudioRole.Multimedia), target), 6000));
                check("новый поток появился на целевом устройстве", Until(() => Endpoint.Same(App(first)?.ActualEndpoint, target), 6500));
                if (Endpoint.Same(App(first)?.ActualEndpoint, target))
                    check("уровень 52% при смене устройства", Math.Abs(App(first)!.Volume - 0.52f) < 0.01f);
            }

            engine.Route(a.Details.Key, null);
            check("возврат к системному устройству для одного приложения", Until(() => AudioPolicy.Roles
                .All(role => policy.Read((uint)first.Id, role) is null), 6000));
            if (target is not null)
            {
                first.Stop();
                first.Start();
                check("новый поток после сброса использует системный выход", Until(() =>
                    Endpoint.Same(App(first)?.ActualEndpoint, initialDefault), 6500));
            }
        }
        else skip("индивидуальная маршрутизация API отсутствует.");

        second.Stop();
        using var sibling = new TestProcess(directory, "stream-a", "stop-sibling");
        sibling.Start();
        bool grouped = Until(() => App(first)?.ProcessIds.Contains((uint)sibling.Id) == true, 5500);
        check("два процесса одного EXE сгруппированы в одной строке", grouped);
        if (grouped)
        {
            engine.SetLevel(a.Details.Key, 44);
            check("ползунок управляет обеими сессиями группы", Until(() =>
                Math.Abs(ReadLevel(catalog, initialDefault, (uint)first.Id) - 0.44f) < 0.01f &&
                Math.Abs(ReadLevel(catalog, initialDefault, (uint)sibling.Id) - 0.44f) < 0.01f, 4000));
            engine.SetLevel(a.Details.Key, (int)Math.Round(a.Volume * 100));
            Until(() => Math.Abs(ReadLevel(catalog, initialDefault, (uint)sibling.Id) - a.Volume) < 0.01f, 2000);
        }
    }
    finally
    {
        if (first.IsRunning)
        {
            foreach (var role in original) policy!.Write((uint)first.Id, role.Role, role.Id);
            foreach (string endpoint in endpoints.Select(x => x.Id))
            {
                WithVolume(catalog, endpoint, (uint)first.Id, v =>
                    v.SetMasterVolume(a.Volume, context) >= 0 && v.SetMute(a.Muted, context) >= 0);
            }
        }
    }

    int stoppedPid = first.Id;
    first.Stop();
    check("завершившийся процесс исчезает из списка", Until(() =>
        engine.Current.Apps.All(x => !x.ProcessIds.Contains((uint)stoppedPid)), 17000));
}

static float ReadLevel(DeviceCatalog catalog, string endpoint, uint pid)
{
    float level = float.NaN;
    WithVolume(catalog, endpoint, pid, v => v.GetMasterVolume(out level) >= 0);
    return level;
}

static bool WithVolume(DeviceCatalog catalog, string endpoint, uint pid, Func<ISimpleAudioVolume, bool> inspect)
{
    var manager = catalog.Open(endpoint);
    try
    {
        Native.Check(manager.GetSessionEnumerator(out var sessions));
        try
        {
            Native.Check(sessions.GetCount(out int count));
            for (int i = 0; i < count; i++)
            {
                if (sessions.GetSession(i, out object com) < 0) continue;
                try
                {
                    if (com is ISessionControl control && control.GetProcessId(out uint owner) >= 0 &&
                        owner == pid && control.GetState(out var state) >= 0 && state == SessionState.Active &&
                        com is ISimpleAudioVolume v)
                        return inspect(v);
                }
                finally { Native.Release(com); }
            }
        }
        finally { Native.Release(sessions); }
    }
    finally { Native.Release(manager); }
    return false;
}

internal sealed class TestProcess : IDisposable
{
    private readonly string executable;
    private readonly string stopFile;
    private Process? process;
    internal int Id => process!.Id;
    internal bool IsRunning => process is { HasExited: false };
    internal int? ExitCode => process is { HasExited: true } exited ? exited.ExitCode : null;

    internal TestProcess(string root, string name, string stopName = "stop")
    {
        string directory = Path.Combine(root, name);
        if (!Directory.Exists(directory))
        {
            Directory.CreateDirectory(directory);
            foreach (string file in Directory.EnumerateFiles(AppContext.BaseDirectory))
                File.Copy(file, Path.Combine(directory, Path.GetFileName(file)));
        }
        executable = Path.Combine(directory, "AudioRouter.Checks.exe");
        stopFile = Path.Combine(directory, stopName);
    }

    internal void Start()
    {
        File.Delete(stopFile);
        var info = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true };
        info.ArgumentList.Add("--stream");
        info.ArgumentList.Add(stopFile);
        process = Process.Start(info) ?? throw new InvalidOperationException("Не удалось запустить тестовый процесс.");
    }

    internal void Stop()
    {
        if (process is null) return;
        File.WriteAllText(stopFile, "");
        if (!process.WaitForExit(3000)) { process.Kill(); process.WaitForExit(); }
        process.Dispose();
        process = null;
    }

    public void Dispose() => Stop();
}

internal static class SilentStream
{
    internal static int Play(string stop)
    {
        var format = new WaveFormat { Tag = 1, Channels = 2, SampleRate = 48000, AvgBytes = 192000, Align = 4, Bits = 16 };
        int result = waveOutOpen(out nint output, uint.MaxValue, in format, 0, 0, 0);
        if (result != 0) return result;
        byte[] zero = new byte[48000];
        nint buffer = Marshal.AllocHGlobal(zero.Length);
        int size = Marshal.SizeOf<WaveHeader>();
        nint header = Marshal.AllocHGlobal(size);
        bool prepared = false;
        try
        {
            Marshal.Copy(zero, 0, buffer, zero.Length);
            Marshal.StructureToPtr(new WaveHeader { Data = buffer, Length = (uint)zero.Length, Flags = 12, Loops = 480 }, header, false);
            result = waveOutPrepareHeader(output, header, size);
            if (result != 0) return result;
            prepared = true;
            result = waveOutWrite(output, header, size);
            if (result != 0) return result;
            var clock = Stopwatch.StartNew();
            while (!File.Exists(stop) && clock.Elapsed < TimeSpan.FromMinutes(2)) Thread.Sleep(50);
            return 0;
        }
        finally
        {
            waveOutReset(output);
            if (prepared) waveOutUnprepareHeader(output, header, size);
            waveOutClose(output);
            Marshal.FreeHGlobal(header);
            Marshal.FreeHGlobal(buffer);
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WaveFormat
    {
        internal ushort Tag, Channels;
        internal uint SampleRate, AvgBytes;
        internal ushort Align, Bits, Extra;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveHeader
    {
        internal nint Data;
        internal uint Length, Recorded;
        internal nint User;
        internal uint Flags, Loops;
        internal nint Next, Reserved;
    }

    [DllImport("winmm.dll")] private static extern int waveOutOpen(out nint output, uint device, in WaveFormat format, nint callback, nint caller, uint flags);
    [DllImport("winmm.dll")] private static extern int waveOutPrepareHeader(nint output, nint header, int size);
    [DllImport("winmm.dll")] private static extern int waveOutWrite(nint output, nint header, int size);
    [DllImport("winmm.dll")] private static extern int waveOutUnprepareHeader(nint output, nint header, int size);
    [DllImport("winmm.dll")] private static extern int waveOutReset(nint output);
    [DllImport("winmm.dll")] private static extern int waveOutClose(nint output);
}
