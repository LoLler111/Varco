using Varco.Core;
using Varco.Core.Audio;

namespace Varco.Unix.Linux;

/// <summary>
/// Audio fra i PC su Linux, con PulseAudio o PipeWire (vedi <see cref="Pulse"/>).
///  • Riproduzione (PC centrale): un flusso per PC, che nel mixer (pavucontrol, impostazioni del suono) si chiama
///    "Varco: Audio NOME-PC" e ha il suo volume.
///  • Cattura (PC che manda): Varco crea un'uscita virtuale (module-null-sink), la rende predefinita e ci sposta i flussi
///    dei programmi; ciò che arriva lì si legge dal suo "monitor" e va al centrale. Così le casse vere restano mute, come
///    su Windows. Finita la cattura i flussi tornano dov'erano e l'uscita virtuale sparisce. Un file segnaposto ricorda
///    l'uscita predefinita di prima, per rimettere tutto a posto se l'agent si chiude male.
/// </summary>
internal sealed class LinuxAudio : IAudioPlatform
{
    public const string CaptureSink = "varco_capture";
    private readonly string _markerPath;

    public LinuxAudio(string configDir)
    {
        _markerPath = Path.Combine(configDir, "audio-capture.txt");
        try { Capture.CleanLeftovers(_markerPath); }
        catch (Exception ex) { Log.Error("Pulizia dell'audio lasciato da un agent chiuso male", ex); }
    }

    public IDisposable StartCapture(Action<ReadOnlySpan<float>> onSamples) => new Capture(onSamples, _markerPath);

    public IDisposable StartPlayer(Guid session, string displayName, PlayoutBuffer source) => new Player(displayName, source);

    /// <summary>Un thread audio che si riapre se PulseAudio cade o si riavvia, senza riempire il log.</summary>
    private abstract class Loop : IDisposable
    {
        protected readonly ManualResetEventSlim Stop = new();
        private readonly Thread _thread;
        private readonly string _what;

        protected Loop(string what)
        {
            _what = what;
            _thread = new Thread(Run) { IsBackground = true, Name = $"Varco.Audio.{what}", Priority = ThreadPriority.AboveNormal };
        }

        protected void Begin() => _thread.Start();

        private void Run()
        {
            string? last = null;
            while (!Stop.IsSet)
            {
                try
                {
                    Work();
                    last = null;
                }
                catch (Exception ex) when (ex is IOException or DllNotFoundException)
                {
                    if (ex.Message != last) Log.Warn($"Audio ({_what}): {ex.Message}; riprovo");
                    last = ex.Message;
                    Stop.Wait(1000);
                }
                catch (Exception ex)
                {
                    Log.Error($"Audio ({_what})", ex);
                    Stop.Wait(1000);
                }
            }
        }

        protected abstract void Work();

        public virtual void Dispose()
        {
            Stop.Set();
            _thread.Join(2000);
        }
    }

    private sealed class Player : Loop
    {
        private readonly string _name;
        private readonly PlayoutBuffer _source;

        public Player(string name, PlayoutBuffer source) : base("riproduzione")
        {
            _name = name;
            _source = source;
            Begin();
        }

        protected override void Work()
        {
            using var s = new Pulse.Stream(Pulse.StreamPlayback, null, _name, AudioFormat.SampleRate, AudioFormat.Channels, 10);
            var buf = new float[AudioFormat.MsToFrames(10) * AudioFormat.Channels];
            while (!Stop.IsSet)
            {
                _source.Read(buf, Environment.TickCount64);
                s.Write(buf); // si blocca quando PulseAudio ha già abbastanza audio: è lui a dare il ritmo
            }
        }
    }

    private sealed class Capture : Loop
    {
        private readonly Action<ReadOnlySpan<float>> _onSamples;
        private readonly string _markerPath;
        private readonly Timer _mover;
        private readonly object _gate = new();
        private readonly Dictionary<int, string> _movedFrom = [];
        private string? _module, _previousDefault;
        private bool _closed;

        public Capture(Action<ReadOnlySpan<float>> onSamples, string markerPath) : base("cattura")
        {
            _onSamples = onSamples;
            _markerPath = markerPath;
            Setup();
            _mover = new Timer(_ => MoveStreams(), null, 0, 1000);
            Begin();
        }

        private void Setup()
        {
            _previousDefault = Pulse.DefaultSink();
            _module = Pulse.Ctl("load-module", "module-null-sink", $"sink_name={CaptureSink}",
                "sink_properties=device.description=Varco")?.Trim();
            if (string.IsNullOrEmpty(_module))
            {
                Log.Warn("Audio: uscita virtuale non creata (pactl assente o PulseAudio/PipeWire non raggiungibile): le casse di qui restano accese");
                return;
            }
            try { File.WriteAllText(_markerPath, _previousDefault ?? ""); }
            catch (Exception ex) { Log.Warn($"Audio: file segnaposto non scritto ({ex.Message})"); }
            Pulse.Ctl("set-default-sink", CaptureSink);
            Log.Info($"Audio: i programmi suonano su un'uscita virtuale (al posto di {_previousDefault ?? "quella predefinita"}) e il suono va al PC centrale");
        }

        /// <summary>I flussi nuovi vanno da soli all'uscita predefinita, ma PulseAudio ricorda l'uscita di alcuni programmi.</summary>
        private void MoveStreams()
        {
            lock (_gate)
            {
                if (_closed || _module is null) return;
                var sinks = Pulse.Sinks();
                var target = sinks.FirstOrDefault(kv => kv.Value == CaptureSink).Key;
                if (!sinks.ContainsValue(CaptureSink)) return;
                foreach (var s in Pulse.SinkInputs() ?? [])
                {
                    if (s.Pid == Environment.ProcessId || s.Sink == target) continue;
                    if (sinks.TryGetValue(s.Sink, out var from)) _movedFrom[s.Id] = from;
                    Pulse.Ctl("move-sink-input", s.Id.ToString(), CaptureSink);
                }
            }
        }

        protected override void Work()
        {
            using var s = new Pulse.Stream(Pulse.StreamRecord, _module is null ? null : CaptureSink + ".monitor",
                "Varco: audio per il PC centrale", AudioFormat.SampleRate, AudioFormat.Channels, 10);
            var buf = new float[AudioFormat.MsToFrames(10) * AudioFormat.Channels];
            while (!Stop.IsSet)
            {
                s.Read(buf);
                _onSamples(buf);
            }
        }

        public override void Dispose()
        {
            base.Dispose();
            _mover.Dispose();
            lock (_gate)
            {
                if (_closed) return;
                _closed = true;
                if (_module is null) return;
                Restore(_previousDefault, _movedFrom);
                try { File.Delete(_markerPath); } catch { }
                Log.Info("Audio: i programmi suonano di nuovo sulle casse di questo PC");
            }
        }

        /// <summary>Uscita predefinita di prima, flussi dove stavano, uscita virtuale tolta.</summary>
        private static void Restore(string? previousDefault, Dictionary<int, string> movedFrom)
        {
            var sinks = Pulse.Sinks();
            if (!string.IsNullOrEmpty(previousDefault) && sinks.ContainsValue(previousDefault))
                Pulse.Ctl("set-default-sink", previousDefault);
            var captureIndex = sinks.FirstOrDefault(kv => kv.Value == CaptureSink).Key;
            foreach (var s in Pulse.SinkInputs() ?? [])
            {
                if (s.Sink != captureIndex || s.Pid == Environment.ProcessId) continue;
                var to = movedFrom.TryGetValue(s.Id, out var from) && sinks.ContainsValue(from) ? from : previousDefault;
                if (!string.IsNullOrEmpty(to)) Pulse.Ctl("move-sink-input", s.Id.ToString(), to);
            }
            // Quello che resta lo sposta PulseAudio sull'uscita predefinita, togliendo il modulo. Lo cerco per nome: dopo un
            // riavvio di PulseAudio il numero salvato potrebbe essere di un altro modulo.
            foreach (var line in (Pulse.Ctl("list", "short", "modules") ?? "").Split('\n'))
            {
                var parts = line.Split('\t');
                if (parts.Length >= 3 && parts[1] == "module-null-sink" && parts[2].Contains($"sink_name={CaptureSink}"))
                    Pulse.Ctl("unload-module", parts[0]);
            }
        }

        public static void CleanLeftovers(string markerPath)
        {
            if (!File.Exists(markerPath)) return;
            Log.Info("Audio: uscita virtuale lasciata da un agent chiuso male, rimetto le casse com'erano");
            Restore(File.ReadAllText(markerPath).Trim(), []);
            File.Delete(markerPath);
        }
    }
}
