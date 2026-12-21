namespace Varco.Core.Net;

/// <summary>
/// Quanti byte voluminosi (appunti) possono essere in viaggio su una connessione, cioè inviati e non ancora confermati.
///
/// Mandare i pezzi dopo i messaggi normali non basta: una volta consegnati al sistema operativo non si possono più
/// scavalcare. Con una rete da 4 MB/s, copiando un'immagine grande, i movimenti del mouse aspettavano dietro 60 ms di
/// dati su Windows e quasi due secondi su Linux, che allarga molto di più il buffer di invio. Qui se ne tengono in
/// viaggio pochi:
///  • mouse in uso: si parte da <see cref="Min"/> e si cresce solo finché il ritardo aggiunto resta piccolo,
///    quindi un cavo veloce o una VPN lontana si sfruttano comunque;
///  • mouse fermo: almeno <see cref="Idle"/>, abbastanza per saturare una rete locale.
/// </summary>
internal sealed class BulkWindow
{
    internal const int Min = 64 * 1024;
    internal const int Idle = 512 * 1024;
    internal const int Max = 2 * 1024 * 1024;
    /// <summary>Ritardo aggiunto dai dati in coda (ms) sotto cui la finestra cresce, e sopra cui si dimezza.</summary>
    private const double GrowBelowMs = 10, ShrinkAboveMs = 25;

    private readonly object _gate = new();
    private readonly Queue<(long Mark, int Bytes)> _inFlight = new();
    private long _bytes;
    private long _lastMark = long.MinValue;
    private int _size = Min;
    private double _baseRttMs = double.MaxValue;

    /// <summary>Si può mandare un altro pezzo? Con niente in viaggio sempre: non ci si può bloccare.</summary>
    public bool HasRoom(bool pointerInUse)
    {
        lock (_gate) return _bytes < (pointerInUse ? _size : Math.Max(_size, Idle));
    }

    /// <summary>
    /// Un pezzo di <paramref name="bytes"/> byte parte ora. Restituisce il timestamp del ping che lo segue: quello attuale,
    /// ma sempre diverso dai precedenti, così ogni conferma riguarda un pezzo solo.
    /// </summary>
    public long Sent(int bytes, long now)
    {
        lock (_gate)
        {
            _lastMark = Math.Max(now, _lastMark + 1);
            _inFlight.Enqueue((_lastMark, bytes));
            _bytes += bytes;
            return _lastMark;
        }
    }

    /// <summary>È arrivato un pong. True se conferma un pezzo, false se risponde a un normale ping di controllo.</summary>
    public bool Acknowledge(long mark, double rttMs)
    {
        lock (_gate)
        {
            // Le risposte arrivano nell'ordine dei ping: può essere solo il più vecchio in viaggio.
            if (!_inFlight.TryPeek(out var oldest) || oldest.Mark != mark) return false;
            _inFlight.Dequeue();
            var full = _bytes >= _size;
            _bytes -= oldest.Bytes;
            _baseRttMs = Math.Min(_baseRttMs, rttMs);
            var added = rttMs - _baseRttMs;
            if (added > ShrinkAboveMs) _size = Math.Max(Min, _size / 2);
            // Si cresce solo se la finestra era davvero il limite, altrimenti il ritardo basso non dimostra niente.
            else if (added < GrowBelowMs && full) _size = Math.Min(Max, _size + oldest.Bytes);
            return true;
        }
    }

    /// <summary>Latenza di un ping normale: la più bassa vista è quella della rete senza dati in coda.</summary>
    public void ObserveRtt(double rttMs)
    {
        lock (_gate) _baseRttMs = Math.Min(_baseRttMs, rttMs);
    }
}
