using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Varco.Core;
using Varco.Core.Clipboard;
using Varco.Core.Config;
using Varco.Core.Control;
using Varco.Core.Input;

namespace Varco.Unix;

/// <summary>
/// L'agent di Linux e macOS: lo stesso <see cref="VarcoHost"/> di Windows, con l'input e gli appunti del sistema.
/// Gira con l'utente collegato (non come servizio di sistema), avviato da systemd --user o da launchd (vedi <see cref="Autostart"/>).
/// </summary>
internal static class UnixAgent
{
    public sealed record Options(string ConfigDir, string Pipe, int? Port, int? DiscoveryPort, bool Console, bool NoInput, bool Verbose,
        bool Installed = false);

    public static async Task<int> RunAsync(Options o)
    {
        Log.ToConsole = o.Console;
        Log.Verbose = o.Verbose;
        Log.Init(Path.Combine(o.ConfigDir, "logs"), "agent.log");

        // Un solo agent per utente: il file resta bloccato finché l'agent gira.
        Directory.CreateDirectory(o.ConfigDir);
        FileStream lockFile;
        try
        {
            lockFile = new FileStream(Path.Combine(o.ConfigDir, o.NoInput ? $"agent-{o.Port}.lock" : "agent.lock"),
                FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            Log.Warn("Un altro agent Varco è già in esecuzione per questo utente: esco");
            return 1;
        }
        using var _ = lockFile;

        Log.Info($"Agent Varco {VarcoHost.CurrentVersion.ToString(3)} avviato su {Platform.Describe()} " +
                 $"(utente {Environment.UserName}, config {o.ConfigDir})");

        IInputPlatform platform;
        IClipboardPlatform? clipboard = null;
        Varco.Core.Audio.IAudioPlatform? audio = null;
        Func<long> lastInput = () => 0;
        Action<InputMode, Guid?>? onMode = null;
        Action<InputCoordinator>? attach = null;
        IDisposable? toDispose = null;
        IDesktop? desktop = null;
        Linux.X11Input? x11 = null;
        try
        {
            if (o.NoInput) platform = new NullInput();
            else if (OperatingSystem.IsLinux())
            {
                Platform.EnsureX11();
                var x = Linux.X11Input.Open();
                platform = x;
                x11 = x;
                desktop = new Linux.LinuxDesktop(x);
                toDispose = x;
                lastInput = () => x.LastPhysicalInputMs;
                onMode = x.OnModeChanged;
                attach = c => x.Coordinator = c;
                try { clipboard = Linux.X11Clipboard.Open(); }
                catch (Exception ex) { Log.Error("Appunti X11 non disponibili", ex); }
                audio = new Linux.LinuxAudio(o.ConfigDir);
            }
            else if (OperatingSystem.IsMacOS())
            {
                var m = Mac.MacInput.Open();
                platform = m;
                desktop = new Mac.MacDesktop();
                toDispose = m;
                lastInput = () => m.LastPhysicalInputMs;
                onMode = m.OnModeChanged;
                attach = c => m.Coordinator = c;
                try { clipboard = new Mac.MacClipboard(); }
                catch (Exception ex) { Log.Error("Appunti macOS non disponibili", ex); }
                audio = new Mac.MacAudio();
            }
            else throw new PlatformNotSupportedException("Su Windows si usa Varco.exe");
        }
        catch (Exception ex) when (ex is InvalidOperationException or PlatformNotSupportedException or DllNotFoundException)
        {
            Log.Error($"Mouse e tastiera non disponibili: {ex.Message}");
            System.Console.Error.WriteLine(ex.Message);
            return 2;
        }

        var store = new ConfigStore(o.ConfigDir);
        await using var host = new VarcoHost(store, platform, o.Port, o.DiscoveryPort, clipboard,
            fileAccess: clipboard is null ? null : Varco.Core.Files.DirectFileAccess.Instance, audio: audio);
        attach?.Invoke(host.Coordinator);
        if (host.Clipboard is { } sync && clipboard is not null) ConnectFiles(host, sync, clipboard);
        if (onMode is not null) host.Coordinator.ModeChanged += onMode;
        host.LastPhysicalInput = lastInput;
        host.LockWorkstation = Platform.LockScreen;
        host.Coordinator.AlternateEscapeVk = 0x1B; // Ctrl+Alt+Esc, vedi InputCoordinator.AlternateEscapeVk
        if (x11 is not null)
        {
            // Se il desktop ha già preso i tasti multimediali Varco li vede ma non può fermarli: mandati al PC che suona
            // agirebbero anche qui. Allora restano su questo PC (vedi X11Input.MediaKeysGrabbed).
            host.Coordinator.MediaKeysFollowAudio = () => x11.MediaKeysGrabbed && store.Current.MediaKeysFollowAudio;
        }

        var exit = new TaskCompletionSource();
        using var control = new ControlServer(host, o.Pipe);
        control.Start();
        await host.StartAsync();

        // Aggiornamenti automatici solo per l'agent avviato da systemd o launchd (varco install), non in sviluppo.
        if (o.Installed && !o.NoInput)
        {
            if (UnixUpdate.CannotUpdateReason() is { } why) Log.Info($"Aggiornamenti automatici non disponibili: {why}");
            else host.EnableUpdates(UnixUpdate.AssetName, path => UnixUpdate.Install(path, () => exit.TrySetResult()),
                UnixUpdate.AutoInstall, OperatingSystem.IsMacOS() ? UnixUpdate.MacWaitingMessage : null);
        }

        using var watch = new Watcher(host);
        using var desktopWatch = desktop is null ? null : new DesktopWatch(desktop, host, store, lastInput);
        using var standby = desktop is null || desktopWatch is null ? null : new MonitorStandby(
            OperatingSystem.IsMacOS() ? Mac.AvServiceMonitors.Enumerate : Linux.I2cMonitors.Enumerate,
            desktop, () => store.Current.MonitorStandby, () => store.Current.KeepScreenOnWithAudio, () => desktopWatch.Playing,
            Path.Combine(o.ConfigDir, "monitor-standby.txt"));
        if (standby is not null) host.Coordinator.ModeChanged += standby.OnModeChanged;
        System.Console.CancelKeyPress += (_, e) => { e.Cancel = true; exit.TrySetResult(); };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => exit.TrySetResult();
        using var term = System.Runtime.InteropServices.PosixSignalRegistration.Create(System.Runtime.InteropServices.PosixSignal.SIGTERM,
            ctx => { ctx.Cancel = true; exit.TrySetResult(); });

        await exit.Task;
        Log.Info("Agent Varco in chiusura");
        toDispose?.Dispose();
        (clipboard as IDisposable)?.Dispose();
        return 0;
    }

    /// <summary>
    /// Avvisi e risveglio: una richiesta di collegamento diventa una notifica del desktop (si risponde con varco accept),
    /// e un salto dell'orologio vuol dire che il PC è stato in standby: si riaprono subito le connessioni.
    /// </summary>
    /// <summary>File copiati su un altro PC: su Linux si scaricano quando un programma incolla, su macOS subito (fino a 1 GB).</summary>
    private static void ConnectFiles(VarcoHost host, Varco.Core.Clipboard.ClipboardSync sync, IClipboardPlatform clipboard)
    {
        const long MacEagerLimit = 1L << 30;
        var receiver = new FileReceiver(host, FileReceiver.DefaultCacheRoot());
        if (clipboard is Linux.X11Clipboard x) x.Files = receiver;
        sync.FilesOffered += (peer, offer) =>
        {
            receiver.Offered(peer, offer);
            if (clipboard is Linux.X11Clipboard xc) xc.SetFiles(offer.Id);
            else if (clipboard is Mac.MacClipboard mc)
            {
                // macOS vuole file già presenti sul disco: senza un'app con il suo ciclo di eventi non si può rispondere
                // a richiesta come su Linux. Allora li scarico subito, se non sono troppi.
                if (offer.TotalBytes > MacEagerLimit)
                {
                    Log.Info($"File copiati su un altro PC non scaricati: {FileReceiver.Describe(offer)}, oltre 1 GB");
                    FileReceiver.Notify($"{FileReceiver.Describe(offer)} copiati su un altro PC: troppi da scaricare negli appunti (oltre 1 GB)");
                    return;
                }
                receiver.MaterializeAsync(offer.Id).ContinueWith(t =>
                {
                    if (t.IsCompletedSuccessfully && t.Result is { Length: > 0 } paths && receiver.Latest?.Offer.Id == offer.Id)
                        mc.SetFiles(paths);
                }, TaskScheduler.Default);
            }
        };
    }

    private sealed class Watcher : IDisposable
    {
        private readonly VarcoHost _host;
        private readonly Timer _timer;
        private Guid? _notified;
        private string? _updateNotified;
        private DateTime _lastTick = DateTime.UtcNow;

        public Watcher(VarcoHost host)
        {
            _host = host;
            _timer = new Timer(_ => Tick(), null, 1000, 1000);
        }

        private void Tick()
        {
            try
            {
                var now = DateTime.UtcNow;
                if (now - _lastTick > TimeSpan.FromSeconds(10))
                {
                    Log.Info($"Orologio avanti di {(now - _lastTick).TotalSeconds:0} s: ripresa dallo standby");
                    _host.OnResume();
                }
                _lastTick = now;

                if (_host.Updater?.Status is { State: "Waiting", Latest: { } latest } && OperatingSystem.IsMacOS() && _updateNotified != latest)
                {
                    _updateNotified = latest;
                    Platform.Notify($"Varco {latest} disponibile", "Per installarlo scrivi «varco update» in un terminale.");
                }

                var pair = _host.GetStatus().IncomingPair;
                if (pair is null) { _notified = null; return; }
                if (_notified == pair.RequestId) return;
                _notified = pair.RequestId;
                var text = $"{pair.PeerName} vuole collegarsi a questo PC. Codice: {pair.Code}. " +
                           "Se è uguale a quello sull'altro PC, scrivi «varco accept» in un terminale.";
                Log.Info(text);
                Platform.Notify("Varco: richiesta di collegamento", text);
            }
            catch (Exception ex) { Log.Error("Controllo periodico", ex); }
        }

        public void Dispose() => _timer.Dispose();
    }

    /// <summary>Pipe di controllo per la riga di comando: una riga JSON per richiesta, come la tray di Windows.</summary>
    private sealed class ControlServer(VarcoHost host, string path) : IDisposable
    {
        private readonly CancellationTokenSource _cts = new();

        public void Start()
        {
            // Socket rimasto da un agent chiuso male: è nostro (abbiamo il blocco), lo tolgo.
            if (Path.IsPathRooted(path) && File.Exists(path)) File.Delete(path);
            _ = Task.Run(Loop);
        }

        private async Task Loop()
        {
            while (!_cts.IsCancellationRequested)
            {
                NamedPipeServerStream pipe;
                try
                {
                    pipe = new NamedPipeServerStream(path, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                        PipeTransmissionMode.Byte, ControlProtocol.Options);
                    await pipe.WaitForConnectionAsync(_cts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { return; }
                catch (Exception ex)
                {
                    Log.Error("Pipe di controllo", ex);
                    await Task.Delay(1000).ConfigureAwait(false);
                    continue;
                }
                _ = Task.Run(() => Serve(pipe));
            }
        }

        private async Task Serve(NamedPipeServerStream pipe)
        {
            await using (pipe)
            {
                try
                {
                    using var reader = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
                    var line = await reader.ReadLineAsync(_cts.Token).ConfigureAwait(false);
                    if (line is null) return;
                    var req = JsonSerializer.Deserialize<ControlRequest>(line, ControlProtocol.Json) ?? new ControlRequest();
                    var resp = await host.HandleAsync(req).ConfigureAwait(false);
                    await pipe.WriteAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(resp, ControlProtocol.Json) + "\n"), _cts.Token).ConfigureAwait(false);
                    await pipe.FlushAsync(_cts.Token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or OperationCanceledException or JsonException)
                {
                    Log.Debug($"Client pipe: {ex.Message}");
                }
            }
        }

        public void Dispose()
        {
            _cts.Cancel();
            try { if (Path.IsPathRooted(path)) File.Delete(path); } catch { }
        }
    }

    /// <summary>Senza mouse e tastiera: per provare la rete con più agent sullo stesso PC.</summary>
    private sealed class NullInput : IInputPlatform
    {
        public void Post(Action action) => action();
        public IReadOnlyList<Rect> GetMonitors() => [new Rect(0, 0, 1920, 1080)];
        public (int X, int Y) GetCursorPos() => (0, 0);
        public void SetCursorPos(int x, int y) { }
        public void InjectMoveTo(int x, int y) { }
        public void InjectButton(Varco.Core.Protocol.MouseButton button, bool down) { }
        public void InjectWheel(int delta, bool horizontal) { }
        public void InjectKey(ushort vk, ushort scan, Varco.Core.Protocol.KeyFlags flags) { }
    }
}
