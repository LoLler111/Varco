using Varco.Core;
using Varco.Core.Config;
using Varco.Core.Input;

namespace Varco.Unix;

/// <summary>Quello che serve sapere e fare sul desktop per blocco di gruppo, schermo acceso, standby e tasti multimediali.</summary>
internal interface IDesktop
{
    /// <summary>Lo schermo è bloccato? Null se il desktop non lo dice.</summary>
    bool? IsLocked();
    /// <summary>Come un tocco del mouse: azzera il conto dell'inattività (schermo e blocco). Chiamato ogni 10 secondi.</summary>
    void KeepAwake();
    /// <summary>Finito il motivo per tenere sveglio lo schermo (macOS rilascia la sua richiesta).</summary>
    void StopKeepAwake() { }
    /// <summary>Dopo quanti secondi di inattività il sistema spegne lo schermo; 0 = mai o sconosciuto.</summary>
    int DisplayTimeoutSeconds();
    /// <summary>Un programma chiede di tenere acceso lo schermo (video, presentazione).</summary>
    bool DisplayRequired();
    /// <summary>Esce del suono da questo PC, senza contare quello riprodotto da Varco? Lento (fino a un secondo).</summary>
    bool IsAudioPlaying(Func<bool> stop);
}

/// <summary>
/// I controlli periodici che su Windows fanno SessionLockWatcher, AudioActivity e MediaKeepAwake:
///  • blocco di gruppo: lo schermo si è appena bloccato → l'host decide se bloccare gli altri PC (chi l'ha bloccato a mano
///    ha appena usato mouse e tastiera di questo PC);
///  • tasti multimediali al PC che suona: gli altri PC sanno se da qui esce del suono;
///  • schermo acceso mentre suona musica su questo PC usato da un altro PC (vedi <see cref="MediaKeepAwakePolicy"/>).
/// </summary>
internal sealed class DesktopWatch : IDisposable
{
    private readonly IDesktop _desktop;
    private readonly VarcoHost _host;
    private readonly ConfigStore _store;
    private readonly Func<long> _lastPhysicalInput;
    private readonly MediaKeepAwakePolicy _keepAwake = new();
    private readonly List<Thread> _threads = [];
    private readonly ManualResetEventSlim _stop = new();
    private bool? _locked;
    private bool _playing, _keeping;

    public DesktopWatch(IDesktop desktop, VarcoHost host, ConfigStore store, Func<long> lastPhysicalInput)
    {
        _desktop = desktop;
        _host = host;
        _store = store;
        _lastPhysicalInput = lastPhysicalInput;
        host.Coordinator.ModeChanged += (mode, _) => _keepAwake.OnModeChanged(mode, Environment.TickCount64);
        Start("blocco", OperatingSystem.IsMacOS() ? 1000 : 2000, CheckLock);
        Start("audio", 2000, CheckAudio);
        Start("schermo", 10_000, CheckKeepAwake);
    }

    private void Start(string what, int everyMs, Action check)
    {
        var t = new Thread(() =>
        {
            while (!_stop.Wait(everyMs))
                try { check(); } catch (Exception ex) { Log.Error($"Controllo periodico ({what})", ex); }
        }) { IsBackground = true, Name = $"Varco.{what}" };
        _threads.Add(t);
        t.Start();
    }

    private void CheckLock()
    {
        var locked = _desktop.IsLocked();
        if (locked is null) return;
        var was = _locked;
        _locked = locked;
        if (locked == true && was == false)
        {
            Log.Info("Schermo bloccato");
            _host.OnSessionLocked(_lastPhysicalInput());
        }
    }

    private void CheckAudio()
    {
        var playing = _host.HasConnectedPeers && _desktop.IsAudioPlaying(() => _stop.IsSet);
        if (playing == _playing) return;
        _playing = playing;
        _host.SetLocalAudio(playing);
    }

    /// <summary>Lo stato dell'audio letto per ultimo (per lo standby dei monitor, che lo vuole senza aspettare).</summary>
    public bool Playing => _playing;

    private void CheckKeepAwake()
    {
        var keep = _store.Current.KeepScreenOnWithAudio && _keepAwake.IsRemote(_lastPhysicalInput())
                   && (_playing || _desktop.IsAudioPlaying(() => _stop.IsSet));
        if (keep) _desktop.KeepAwake();
        if (keep == _keeping) return;
        _keeping = keep;
        if (!keep) _desktop.StopKeepAwake();
        Log.Info(keep
            ? "Musica o video in riproduzione su questo PC usato da un altro PC: lo schermo resta acceso"
            : "Riproduzione finita o PC di nuovo usato da qui: spegnimento dello schermo con i tempi del sistema");
    }

    public void Dispose()
    {
        _stop.Set();
        foreach (var t in _threads) t.Join(2000);
        if (_keeping) _desktop.StopKeepAwake();
    }
}
