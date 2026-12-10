using System.Runtime;

namespace Varco.Core;

/// <summary>
/// Restituisce al sistema la memoria dei buffer grandi (appunti con immagini, trascinamenti) appena non servono più.
///
/// Gli array oltre 85 KB finiscono nel Large Object Heap, che il GC libera solo con una raccolta completa. Quella parte
/// quando il processo alloca ancora: un agent che poi resta fermo (connessione disattivata, nessun PC collegato) si
/// terrebbe per ore centinaia di MB già inutili. Qualche secondo dopo l'ultimo buffer grande si fa quindi una raccolta
/// completa e compatta, che restituisce anche le pagine libere a Windows.
/// </summary>
public static class MemoryTrim
{
    /// <summary>Sotto questa dimensione non vale la pena: ci pensa il GC con i suoi tempi.</summary>
    public const long Threshold = 8 * 1024 * 1024;

    /// <summary>Attesa dopo l'ultimo buffer grande: copie ravvicinate (o i pezzi di un trasferimento) contano una volta.</summary>
    private const int DelayMs = 3000;

    private static readonly Timer Timer = new(_ => Collect(), null, Timeout.Infinite, Timeout.Infinite);

    /// <summary>Da chiamare quando si è finito con dati grandi <paramref name="bytes"/> byte.</summary>
    public static void After(long bytes)
    {
        if (bytes >= Threshold) Timer.Change(DelayMs, Timeout.Infinite);
    }

    private static void Collect()
    {
        try
        {
            var before = Environment.WorkingSet;
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            Log.Debug($"Memoria restituita dopo dati grandi: {before / (1024 * 1024)} → {Environment.WorkingSet / (1024 * 1024)} MB");
        }
        catch (Exception ex)
        {
            Log.Debug($"Raccolta della memoria non riuscita: {ex.Message}");
        }
    }
}
