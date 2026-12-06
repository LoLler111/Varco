using System.Text.RegularExpressions;
using Varco.Core;

namespace Varco.Unix.Mac;

/// <summary>
/// Blocco dello schermo, tempi di spegnimento e audio su macOS:
///  • blocco: il dizionario della sessione di WindowServer (CGSSessionScreenIsLocked);
///  • schermo acceso: una richiesta di IOKit, come fanno i lettori video (PreventUserIdleDisplaySleep);
///  • spegnimento dello schermo: pmset (displaysleep, in minuti);
///  • audio: Core Audio, per ogni processo dove si può (macOS 14.2), altrimenti per l'uscita predefinita.
/// </summary>
internal sealed unsafe partial class MacDesktop : IDesktop
{
    private readonly object _gate = new();
    private uint _assertion;
    private (int Seconds, long At) _timeout = (0, long.MinValue);
    private static readonly bool PerProcessAudio = OperatingSystem.IsMacOSVersionAtLeast(14, 2);

    public bool? IsLocked()
    {
        var dict = Mac.CGSessionCopyCurrentDictionary();
        if (dict == 0) return null;
        var key = Mac.CFString("CGSSessionScreenIsLocked");
        try
        {
            var value = Mac.CFDictionaryGetValue(dict, key);
            return value != 0 && value == Mac.BooleanTrue;
        }
        finally
        {
            Mac.CFRelease(key);
            Mac.CFRelease(dict);
        }
    }

    public void KeepAwake()
    {
        lock (_gate)
        {
            if (_assertion != 0) return;
            var type = Mac.CFString("PreventUserIdleDisplaySleep");
            var name = Mac.CFString("Varco: musica su un PC usato da un altro PC");
            try
            {
                if (Mac.IOPMAssertionCreateWithName(type, 255, name, out var id) == 0) _assertion = id;
                else Log.Warn("macOS: richiesta di tenere acceso lo schermo rifiutata");
            }
            finally
            {
                Mac.CFRelease(type);
                Mac.CFRelease(name);
            }
        }
    }

    public void StopKeepAwake()
    {
        lock (_gate)
        {
            if (_assertion == 0) return;
            Mac.IOPMAssertionRelease(_assertion);
            _assertion = 0;
        }
    }

    public int DisplayTimeoutSeconds()
    {
        var now = Environment.TickCount64;
        if (now - _timeout.At < 60_000) return _timeout.Seconds;
        var text = Platform.Output("pmset", "-g") ?? "";
        var m = DisplaySleepRegex().Match(text);
        var seconds = m.Success && int.TryParse(m.Groups[1].Value, out var minutes) ? minutes * 60 : 0;
        _timeout = (seconds, now);
        return seconds;
    }

    [GeneratedRegex(@"^\s*displaysleep\s+(\d+)", RegexOptions.Multiline)]
    private static partial Regex DisplaySleepRegex();

    /// <summary>Qualche programma (non Varco) chiede di tenere acceso lo schermo: video, presentazioni.</summary>
    public bool DisplayRequired()
    {
        if (Mac.IOPMCopyAssertionsStatus(out var status) != 0 || status == 0) return false;
        var key = Mac.CFString("PreventUserIdleDisplaySleep");
        try
        {
            var n = Mac.CFDictionaryGetValue(status, key);
            int count = 0;
            if (n == 0 || !Mac.CFNumberGetValue(n, Mac.kCFNumberSInt32Type, &count)) return false;
            lock (_gate) if (_assertion != 0) count--;
            return count > 0;
        }
        finally
        {
            Mac.CFRelease(key);
            Mac.CFRelease(status);
        }
    }

    /// <summary>
    /// Su macOS 14.2 e successivi Core Audio dice per ogni processo se sta mandando suono alle uscite: si conta chiunque
    /// tranne Varco (l'audio degli altri PC sul centrale). Prima, solo se l'uscita predefinita è in uso da qualcuno.
    /// I lettori in pausa chiudono l'uscita dopo pochi secondi.
    /// </summary>
    public bool IsAudioPlaying(Func<bool> stop)
    {
        if (PerProcessAudio)
        {
            foreach (var p in Mac.AudioObjectList(Mac.AudioSystemObject, "prs#"))
            {
                if (Mac.AudioProperty<int>(p, "ppid") == Environment.ProcessId) continue;
                if (Mac.AudioProperty<uint>(p, "piro") is > 0) return true;
            }
            return false;
        }
        return Mac.AudioProperty<uint>(Mac.AudioSystemObject, "dOut") is { } device and not 0
               && Mac.AudioProperty<uint>(device, "gone") is > 0;
    }
}
