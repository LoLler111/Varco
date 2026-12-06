using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Varco.Core;
using Varco.Core.Audio;

namespace Varco.Unix.Mac;

/// <summary>
/// Audio fra i PC su macOS.
///  • Riproduzione (Mac centrale): una AudioQueue per PC sull'uscita predefinita. macOS non ha un mixer per programma:
///    il volume di ogni PC si regola sul PC che manda.
///  • Cattura (Mac che manda): un "process tap" di Core Audio (macOS 14.2 e successivi) su tutto ciò che esce, tranne
///    Varco, con le casse mute mentre la cattura è attiva (CATapMutedWhenTapped): come su Windows. Il tap si legge da un
///    dispositivo aggregato privato. La prima volta macOS chiede il permesso di registrare l'audio del sistema.
/// </summary>
internal sealed unsafe partial class MacAudio : IAudioPlatform
{
    private const string AudioToolbox = "/System/Library/Frameworks/AudioToolbox.framework/AudioToolbox";
    private const string CoreAudio = "/System/Library/Frameworks/CoreAudio.framework/CoreAudio";

    [StructLayout(LayoutKind.Sequential)]
    private struct StreamFormat
    {
        public double SampleRate;
        public uint FormatId, FormatFlags, BytesPerPacket, FramesPerPacket, BytesPerFrame, ChannelsPerFrame, BitsPerChannel, Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct QueueBuffer
    {
        public uint Capacity;
        public void* Data;
        public uint Size;
        public void* PacketDescriptions;
        public uint PacketDescriptionCapacity, PacketDescriptionCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AudioBuffer
    {
        public uint Channels, Size;
        public float* Data;
    }

    private static readonly uint LinearPcm = Mac.FourCC("lpcm");
    private const uint FlagIsFloat = 1, FlagIsPacked = 8, FlagIsNonInterleaved = 32;

    [LibraryImport(AudioToolbox)]
    private static partial int AudioQueueNewOutput(StreamFormat* format, nint callback, nint userData, nint runLoop, nint mode, uint flags, out nint queue);
    [LibraryImport(AudioToolbox)] private static partial int AudioQueueAllocateBuffer(nint queue, uint bytes, out QueueBuffer* buffer);
    [LibraryImport(AudioToolbox)] private static partial int AudioQueueEnqueueBuffer(nint queue, QueueBuffer* buffer, uint packets, nint descriptions);
    [LibraryImport(AudioToolbox)] private static partial int AudioQueueStart(nint queue, nint startTime);
    [LibraryImport(AudioToolbox)] private static partial int AudioQueueStop(nint queue, [MarshalAs(UnmanagedType.U1)] bool immediate);
    [LibraryImport(AudioToolbox)] private static partial int AudioQueueDispose(nint queue, [MarshalAs(UnmanagedType.U1)] bool immediate);

    [LibraryImport(CoreAudio)] private static partial int AudioHardwareCreateProcessTap(nint description, out uint tap);
    [LibraryImport(CoreAudio)] private static partial int AudioHardwareDestroyProcessTap(uint tap);
    [LibraryImport(CoreAudio)] private static partial int AudioHardwareCreateAggregateDevice(nint description, out uint device);
    [LibraryImport(CoreAudio)] private static partial int AudioHardwareDestroyAggregateDevice(uint device);
    [LibraryImport(CoreAudio)] private static partial int AudioDeviceCreateIOProcID(uint device, nint proc, nint clientData, out nint procId);
    [LibraryImport(CoreAudio)] private static partial int AudioDeviceDestroyIOProcID(uint device, nint procId);
    [LibraryImport(CoreAudio)] private static partial int AudioDeviceStart(uint device, nint procId);
    [LibraryImport(CoreAudio)] private static partial int AudioDeviceStop(uint device, nint procId);

    private static StreamFormat Float32Stereo48k => new()
    {
        SampleRate = AudioFormat.SampleRate, FormatId = LinearPcm, FormatFlags = FlagIsFloat | FlagIsPacked,
        BytesPerPacket = 8, FramesPerPacket = 1, BytesPerFrame = 8, ChannelsPerFrame = 2, BitsPerChannel = 32,
    };

    public IDisposable StartPlayer(Guid session, string displayName, PlayoutBuffer source) => new Player(displayName, source);

    public IDisposable StartCapture(Action<ReadOnlySpan<float>> onSamples)
    {
        try { return new Capture(onSamples); }
        catch (Exception ex) when (ex is InvalidOperationException or EntryPointNotFoundException or DllNotFoundException)
        {
            Log.Warn($"Audio: cattura non disponibile su questo Mac ({ex.Message}): l'audio di qui non va al PC centrale");
            return new Nothing();
        }
    }

    private sealed class Nothing : IDisposable { public void Dispose() { } }

    // ───────────────────────────── riproduzione ─────────────────────────────

    private sealed class Player : IDisposable
    {
        private const int Buffers = 3, BufferMs = 10;
        private readonly PlayoutBuffer _source;
        private readonly GCHandle _self;
        private nint _queue;
        private volatile bool _stopped;

        public Player(string name, PlayoutBuffer source)
        {
            _source = source;
            _self = GCHandle.Alloc(this);
            var format = Float32Stereo48k;
            var rc = AudioQueueNewOutput(&format, (nint)(delegate* unmanaged<nint, nint, QueueBuffer*, void>)&OnBuffer,
                GCHandle.ToIntPtr(_self), 0, 0, 0, out _queue);
            if (rc != 0)
            {
                _self.Free();
                Log.Warn($"Audio: riproduzione di {name} non avviata (AudioQueue {rc})");
                return;
            }
            var bytes = (uint)(AudioFormat.MsToFrames(BufferMs) * 8);
            for (var i = 0; i < Buffers; i++)
                if (AudioQueueAllocateBuffer(_queue, bytes, out var b) == 0) Fill(b);
            AudioQueueStart(_queue, 0);
            Log.Info($"Audio: riproduco {name}");
        }

        private void Fill(QueueBuffer* b)
        {
            _source.Read(new Span<float>(b->Data, (int)(b->Capacity / sizeof(float))), Environment.TickCount64);
            b->Size = b->Capacity;
            AudioQueueEnqueueBuffer(_queue, b, 0, 0);
        }

        [UnmanagedCallersOnly]
        private static void OnBuffer(nint user, nint queue, QueueBuffer* buffer)
        {
            try
            {
                var self = (Player)GCHandle.FromIntPtr(user).Target!;
                if (!self._stopped) self.Fill(buffer);
            }
            catch (Exception ex) { Log.Error("Riproduzione audio", ex); }
        }

        public void Dispose()
        {
            if (_queue == 0 || _stopped) return;
            _stopped = true;
            AudioQueueStop(_queue, true);
            AudioQueueDispose(_queue, true);
            _queue = 0;
            _self.Free();
        }
    }

    // ───────────────────────────── cattura ─────────────────────────────

    private sealed class Capture : IDisposable
    {
        private readonly Action<ReadOnlySpan<float>> _onSamples;
        private readonly GCHandle _self;
        private readonly BlockingCollection<float[]> _queue = new(boundedCapacity: 200);
        private readonly Thread _worker;
        private readonly double _rate;
        private readonly bool _nonInterleaved;
        private uint _tap, _device;
        private nint _proc;
        private double _resamplePos;
        private float _lastL, _lastR;

        public Capture(Action<ReadOnlySpan<float>> onSamples)
        {
            if (!OperatingSystem.IsMacOSVersionAtLeast(14, 2))
                throw new InvalidOperationException("serve macOS 14.2 o successivo");
            _onSamples = onSamples;
            _self = GCHandle.Alloc(this);
            var pool = Mac.objc_autoreleasePoolPush();
            try
            {
                _tap = CreateTap(out var tapUid);
                var format = Mac.AudioProperty<StreamFormat>(_tap, "tfmt")
                             ?? throw new InvalidOperationException("formato del tap sconosciuto");
                if (format.FormatId != LinearPcm || (format.FormatFlags & FlagIsFloat) == 0 || format.ChannelsPerFrame is < 1 or > 2)
                    throw new InvalidOperationException($"formato del tap inatteso ({format.ChannelsPerFrame} canali, flag {format.FormatFlags:X})");
                _rate = format.SampleRate;
                _nonInterleaved = (format.FormatFlags & FlagIsNonInterleaved) != 0;
                _device = CreateAggregate(tapUid);
                if (AudioDeviceCreateIOProcID(_device, (nint)(delegate* unmanaged<uint, nint, AudioBufferList*, nint, nint, nint, nint, int>)&OnIo,
                        GCHandle.ToIntPtr(_self), out _proc) != 0)
                    throw new InvalidOperationException("IOProc non creata");
                if (AudioDeviceStart(_device, _proc) != 0) throw new InvalidOperationException("dispositivo aggregato non avviato");
            }
            catch
            {
                Cleanup();
                throw;
            }
            finally { Mac.objc_autoreleasePoolPop(pool); }
            _worker = new Thread(() =>
            {
                foreach (var chunk in _queue.GetConsumingEnumerable())
                    try { _onSamples(chunk); } catch (Exception ex) { Log.Error("Cattura audio", ex); }
            }) { IsBackground = true, Name = "Varco.Audio.cattura" };
            _worker.Start();
            Log.Info($"Audio: catturo ciò che esce da questo Mac ({_rate:0} Hz) per il PC centrale; le casse restano mute");
        }

        /// <summary>Un tap stereo su tutti i processi tranne Varco, muto mentre lo si legge, privato (non lo vedono gli altri).</summary>
        private static uint CreateTap(out string uid)
        {
            var cls = Mac.Class("CATapDescription");
            if (cls == 0) throw new InvalidOperationException("CATapDescription non c'è");
            var self = Mac.AudioProperty<uint>(Mac.AudioSystemObject, "id2p", qualifier: (uint)Environment.ProcessId) ?? 0;
            var exclude = self != 0 ? Mac.NSArray(Mac.NSNumber(self)) : Mac.NSArray();
            var desc = Mac.Send(Mac.Send(cls, Mac.Sel("alloc")), Mac.Sel("initStereoGlobalTapButExcludeProcesses:"), exclude);
            if (desc == 0) throw new InvalidOperationException("descrizione del tap non creata");
            try
            {
                Mac.Send(desc, Mac.Sel("setName:"), Mac.NSString("Varco"));
                Mac.Send(desc, Mac.Sel("setPrivate:"), 1);
                Mac.Send(desc, Mac.Sel("setMuteBehavior:"), 2); // CATapMutedWhenTapped
                uid = Mac.FromNSString(Mac.Send(Mac.Send(desc, Mac.Sel("UUID")), Mac.Sel("UUIDString")))
                      ?? throw new InvalidOperationException("UUID del tap mancante");
                var rc = AudioHardwareCreateProcessTap(desc, out var tap);
                if (rc != 0) throw new InvalidOperationException($"tap non creato (errore {rc}: manca il permesso di registrare l'audio?)");
                return tap;
            }
            finally { Mac.Send(desc, Mac.Sel("release")); }
        }

        /// <summary>Dispositivo aggregato privato con il tap e l'uscita predefinita (che dà l'orologio).</summary>
        private static uint CreateAggregate(string tapUid)
        {
            var output = Mac.AudioProperty<uint>(Mac.AudioSystemObject, "dOut") ?? 0;
            var outputUid = output != 0 ? Mac.AudioProperty<nint>(output, "uid ") ?? 0 : 0; // CFString, da rilasciare
            try
            {
                var entries = new List<(string, nint)>
                {
                    ("uid", Mac.NSString($"com.github.loller111.varco.tap.{Guid.NewGuid():N}")),
                    ("name", Mac.NSString("Varco")),
                    ("private", Mac.NSNumber(1)),
                    ("stacked", Mac.NSNumber(0)),
                    ("tapautostart", Mac.NSNumber(1)),
                    ("taps", Mac.NSArray(Mac.NSDictionary(("uid", Mac.NSString(tapUid)), ("drift", Mac.NSNumber(1))))),
                };
                if (outputUid != 0)
                {
                    entries.Add(("master", outputUid));
                    entries.Add(("subdevices", Mac.NSArray(Mac.NSDictionary(("uid", outputUid)))));
                }
                var rc = AudioHardwareCreateAggregateDevice(Mac.NSDictionary([.. entries]), out var device);
                if (rc != 0) throw new InvalidOperationException($"dispositivo aggregato non creato (errore {rc})");
                return device;
            }
            finally { if (outputUid != 0) Mac.CFRelease(outputUid); }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct AudioBufferList
        {
            public uint Count;
            public AudioBuffer First; // seguito dagli altri
        }

        /// <summary>Thread in tempo reale di Core Audio: solo una copia, il resto sul thread di lavoro.</summary>
        [UnmanagedCallersOnly]
        private static int OnIo(uint device, nint now, AudioBufferList* input, nint inputTime, nint output, nint outputTime, nint user)
        {
            try
            {
                var self = (Capture)GCHandle.FromIntPtr(user).Target!;
                if (input is null || input->Count == 0) return 0;
                self.Take(&input->First, (int)input->Count);
            }
            catch { /* mai un'eccezione verso Core Audio */ }
            return 0;
        }

        private void Take(AudioBuffer* buffers, int count)
        {
            float* left, right;
            int frames, stride;
            if (_nonInterleaved || count > 1)
            {
                frames = (int)(buffers[0].Size / sizeof(float));
                left = buffers[0].Data;
                right = count > 1 ? buffers[1].Data : left;
                stride = 1;
            }
            else
            {
                var ch = (int)Math.Max(1, buffers[0].Channels);
                frames = (int)(buffers[0].Size / sizeof(float)) / ch;
                left = buffers[0].Data;
                right = ch > 1 ? left + 1 : left;
                stride = ch;
            }
            if (frames <= 0 || left is null) return;
            float[] chunk;
            if (Math.Abs(_rate - AudioFormat.SampleRate) < 1)
            {
                chunk = new float[frames * 2];
                for (var i = 0; i < frames; i++)
                {
                    chunk[2 * i] = left[i * stride];
                    chunk[2 * i + 1] = right[i * stride];
                }
            }
            else
            {
                // Uscita a 44,1 kHz (o altro): interpolazione lineare verso 48 kHz.
                var step = _rate / AudioFormat.SampleRate;
                var list = new List<float>((int)(frames / step) * 2 + 4);
                while (_resamplePos < frames)
                {
                    var i = (int)_resamplePos;
                    var t = (float)(_resamplePos - i);
                    var l0 = i == 0 ? _lastL : left[(i - 1) * stride];
                    var r0 = i == 0 ? _lastR : right[(i - 1) * stride];
                    list.Add(l0 + (left[i * stride] - l0) * t);
                    list.Add(r0 + (right[i * stride] - r0) * t);
                    _resamplePos += step;
                }
                _resamplePos -= frames;
                _lastL = left[(frames - 1) * stride];
                _lastR = right[(frames - 1) * stride];
                chunk = [.. list];
            }
            _queue.TryAdd(chunk); // coda piena (thread di lavoro fermo): meglio perdere un pezzo che bloccare Core Audio
        }

        private void Cleanup()
        {
            if (_device != 0 && _proc != 0)
            {
                AudioDeviceStop(_device, _proc);
                AudioDeviceDestroyIOProcID(_device, _proc);
            }
            _proc = 0;
            if (_device != 0) AudioHardwareDestroyAggregateDevice(_device);
            _device = 0;
            if (_tap != 0) AudioHardwareDestroyProcessTap(_tap);
            _tap = 0;
            if (_self.IsAllocated) _self.Free();
        }

        public void Dispose()
        {
            Cleanup();
            _queue.CompleteAdding();
            _worker?.Join(1000);
            Log.Info("Audio: cattura finita, le casse di questo Mac suonano di nuovo");
        }
    }
}
