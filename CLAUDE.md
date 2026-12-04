# Varco – note per lo sviluppo

## Rilasci e aggiornamento automatico (da rispettare a ogni pubblicazione)

Le app non usano mai l'API REST di GitHub (`api.github.com`) per gli aggiornamenti: senza token permette 60 richieste l'ora per indirizzo IP, in comune fra tutti i dispositivi della stessa rete. Leggono solo link di github.com senza quel limite, e quei link si costruiscono dal **tag** e dai **nomi fissi dei file**: se una release non rispetta le regole qui sotto, le copie installate non la vedono o non riescono a scaricarla. Non reintrodurre l'API (né `GithubSource` di Velopack) per comodità.

Come controlla (`src/Varco.Core/Update/Updater.cs`, nell'agent):
- Versione: richiesta HEAD a `https://github.com/LoLler111/Varco/releases/latest`; il tag si legge da dove rimanda
  (`…/releases/tag/v0.8.2`).
- File: `…/releases/download/<tag>/Varco.exe` e `…/releases/download/<tag>/Varco.exe.sig`; firma, versione firmata,
  hash e dimensione vengono verificati prima di installare.

Regole per ogni release (`scripts/release.ps1`):
1. Tag `vX.Y.Z`, e la firma deve essere per la stessa versione (lo script firma con la versione indicata).
2. **Mai pre-release** e mai lasciata in bozza: `releases/latest` considera solo l'ultima release pubblicata non
   pre-release.
3. Nella release devono esserci, con questi nomi esatti, `Varco.exe` e `Varco.exe.sig`, caricati insieme alla
   creazione (`gh release create <tag> Varco.exe Varco.exe.sig …`, come fa lo script). Non rinominarli
   (`UpdateSignature.ExeAssetName` / `SigAssetName`).
4. Serve la chiave privata di firma: senza, i PC rifiutano l'aggiornamento.
5. Se cambia il repository va aggiornato `Updater.GitHubFeed`.

Prova senza GitHub: `"UpdateFeedUrl"` in `%ProgramData%\Varco\config.json` (vedi README).
