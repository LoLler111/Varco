<img src="assets/varco.svg" width="96" alt="Logo di Varco: due schermi separati da un varco a V attraversato dal cursore">

# Varco

Un solo mouse e una sola tastiera per 2–4 PC sulla stessa rete locale, via cavo o Wi-Fi: Windows, e anche [Linux (X11) e macOS](#linux-e-macos).

**Sito:** [loller111.github.io/Varco](https://loller111.github.io/Varco/) · [English](https://loller111.github.io/Varco/en/)
Funziona come Mouse Without Borders, ma con un obiettivo preciso: **quando la connessione cade, si ricollega da sola**.
Ci riesce dopo uno standby, un cambio di rete, un riavvio o un cavo staccato, senza "Refresh connections".

## Come si usa

1. Apri `Varco.exe` con un doppio clic e premi **Installa**. Windows chiede una conferma, poi basta.
2. Fai lo stesso sull'altro PC.
3. I PC si trovano da soli. Nella finestra di Varco l'altro PC compare sotto *PC trovati nella rete*: premi **Collega**.
4. Sull'altro PC compare una richiesta con un codice di 6 cifre. Se è uguale a quello che vedi, premi **Accetta**. Fatto.
5. Se i PC sulla scrivania sono in ordine diverso, trascina gli schermi nella finestra di Varco.

- **Ctrl+Alt+F12** riporta sempre mouse e tastiera sul PC fisico (via di fuga).
- **Mouse e tastiera del PC comandato:** appena li tocchi, quel PC torna a usare i suoi e il mouse dell'altro PC torna a casa. Fanno eccezione Ctrl, Maiusc, Alt e i tasti multimediali: puoi tenere premuto Ctrl sulla tastiera del portatile e zoomare con la rotella del mouse dell'altro PC, o alzare il volume dal portatile, senza che il mouse cambi PC.
- **Ctrl+Alt+Canc** mentre comandi un altro PC va a quel PC: schermata di sicurezza, accesso dalla schermata di blocco, Gestione attività. Sul tuo PC la schermata di sicurezza compare per un attimo e Varco la chiude da solo. Funziona anche **Ctrl+Alt+Fine**, come in Desktop remoto, senza quel lampo. Serve Varco 0.6 sul PC comandato.
- Quando spegni o riavvii un PC, Varco è l'ultimo a chiudersi: se compare la schermata **Chiusura app in corso** puoi premere *Arresta comunque* o *Annulla* da un altro PC. Varco si chiude solo dopo, e gli altri PC riprendono subito mouse e tastiera. Per provarlo serve un'app che blocchi davvero lo spegnimento: il Blocco note di Windows 11 salva da solo e non lo fa. C'è `scripts\prova-arresto.ps1`, una finestra che lo blocca finché è aperta.
- Mentre comandi un altro PC, il cursore del tuo **sparisce**: resta fermo al centro dello schermo, invisibile, e ricompare quando torni. Quando torni (o passi a un terzo PC) sparisce anche il cursore rimasto sul PC che comandavi, e ricompare appena qualcuno muove il suo mouse o torni a comandarlo. Per questo secondo caso serve Varco 0.6.1 sul PC comandato.
- Se tocchi il mouse o la tastiera del PC comandato, il controllo passa a quel PC. Non contano i programmi che simulano mouse e tastiera, come Desktop remoto o la sessione avanzata di Hyper-V aperti sul PC comandato.
- **Bordi meno sensibili:** negli angoli di ogni monitor non si passa all'altro PC, così la X di una finestra massimizzata non ti porta via per sbaglio. Con **Bloc Scorr** acceso il cursore resta sul PC dove si trova. Mentre un'app a schermo intero (gioco, presentazione) è in primo piano sul PC che stai usando, il bordo non fa passare. Se vuoi, in *Avanzate* puoi anche chiedere una breve sosta contro il bordo prima di passare. Ogni regola si spegne in *Avanzate*, e ogni PC usa le proprie per i propri bordi.
- Mentre comandi un altro PC, i **monitor del tuo PC vanno in standby** dopo il tempo di spegnimento dello schermo impostato in Windows, e si riaccendono quando torni (qualche secondo, per alcuni monitor). Serve un monitor esterno con DDC/CI attivo; un video, una presentazione o della musica in corso li tengono accesi (utile anche se le casse sono collegate al monitor). Il PC comandato invece si spegne da solo, con i tempi di Windows, quando non lo usi, ma non mentre suona musica o un video: lo stai ascoltando o guardando anche se non lo tocchi, e le casse collegate al monitor si spegnerebbero con lui. Si può disattivare in *Avanzate*.
- **Bloc Maiusc, Bloc Num e Bloc Scorr** seguono la tastiera che stai usando: quando passi a un altro PC, lui prende lo stato del tuo, e se li premi mentre lo comandi cambiano su tutti e due. Così le spie della tastiera sono sempre giuste. Serve Varco 0.5.2 su tutti e due i PC.
- **Appunti condivisi:** copi su un PC e incolli su un altro. Passano testo, testo formattato (HTML, RTF), immagini e **file e cartelle** copiati in Esplora risorse. I file passano solo quando li incolli, con la barra di avanzamento di Windows, e non hanno limiti di dimensione. Restano fuori i contenuti che i gestori di password segnano come privati. Testo e immagini richiedono Varco 0.5 su tutti e due i PC, i file Varco 0.5.1. Si può spegnere tutto in *Avanzate*.
- **Trascinare file da uno schermo all'altro:** prendi file o cartelle in Esplora risorse e portali oltre il bordo, verso l'altro PC, tenendo premuto il pulsante. Il cursore passa con i file al seguito; rilasciali sopra una cartella o sul desktop e Windows li copia, con la sua barra di avanzamento. I file sul PC di partenza non si toccano mai (è sempre una copia). Serve Varco 0.6 su tutti e due i PC e gli appunti condivisi attivi.
- Si trascinano anche **testo e immagini**, per esempio da un browser o da Word: rilasciali in un documento, in una chat o sul desktop (un'immagine diventa un file). Passano fino a circa 900 KB compressi; per cose più grandi usa copia e incolla. Serve Varco 0.7.1 su tutti e due i PC.
- **Blocco di gruppo:** quando blocchi un PC a mano (Win+L, *Start → Blocca*, *Ctrl+Alt+Canc → Blocca*) si bloccano anche gli altri PC collegati. Lo sblocco resta separato su ogni PC. Il blocco automatico per inattività non blocca gli altri PC: il PC che usi da un altro si blocca da solo quando non lo comandi, e non deve bloccare quello su cui stai lavorando. Varco lo riconosce dall'input fisico: chi blocca a mano ha appena usato mouse o tastiera di quel PC. Si spegne in *Avanzate*, su ogni PC. Serve Varco 0.8 su tutti i PC.
- **Play/pausa e cambio brano al PC che suona:** play/pausa, brano precedente e successivo vanno al PC da cui esce la musica, anche se in quel momento stai usando un altro PC. Se non suona niente, vanno al PC che ha smesso per ultimo (negli ultimi 10 minuti), così il secondo play/pausa riprende la musica messa in pausa dal primo. Altrimenti vanno dove va la tastiera. Volume e muto regolano sempre il PC che stai usando, anche se la musica suona su un altro (fino alla 0.9.4 seguivano anche loro la musica); con *Audio fra i PC* acceso regolano il PC centrale, da cui si sente tutto. Si spegne in *Avanzate*. Serve Varco 0.8 su tutti e due i PC.
- **Audio fra i PC** (in *Avanzate*, spento di serie): scegli un PC centrale, quello con le cuffie o le casse, e uno a uno i PC di cui ascoltare l'audio. Ciò che esce da quei PC (musica, video, chiamate) si sente dal PC centrale, con circa un decimo di secondo di ritardo. Nel Mixer volume di Windows del centrale ogni PC ha il suo cursore, *Audio NOME-PC*. Intanto le casse dei PC che mandano l'audio restano mute (tornano come prima quando smettono o quando il centrale si scollega), e i tasti del volume regolano il centrale, mentre play/pausa vanno sempre al PC che suona. Va in una sola direzione: il microfono non passa. Si imposta da qualsiasi PC e vale per tutto il gruppo. Serve Varco 0.8 su tutti i PC.
- **Scala dello schermo** (in *Avanzate*, spenta di serie): il cursore sul PC comandato usa sempre la velocità e l'accelerazione del PC con il mouse fisico, al pixel. Fra un monitor 1080p e uno 4K lo stesso gesto attraversa però mezza finestra in meno. Con *Compensa la scala dello schermo* il PC comandato moltiplica gli spostamenti per il rapporto fra le scale dei due monitor (100%, 150%…). Vale per i PC che comandi da quello dove la accendi. Serve Varco 0.8 sul PC comandato.
- **PC che non si vedono:** se due PC non riescono a collegarsi direttamente (il router non passa fra cavo e Wi-Fi, un firewall) ma sono collegati tutti e due a un terzo PC del gruppo, dopo qualche secondo si collegano tramite lui. Mouse, tastiera e appunti passano, cifrati fra i due PC: il terzo vede solo byte cifrati. I file no: copia e incolla di file e trascinamento fra quei due PC non funzionano finché si collegano tramite un altro. Varco continua a cercare il collegamento diretto e appena c'è lo usa. La finestra e la *Diagnostica* dicono *collegato tramite…*. Serve Varco 0.8 su tutti e tre i PC.
- **Applica a tutti i PC** (in *Avanzate*): copia su tutti i PC del gruppo le opzioni di *Avanzate* del PC dove lo premi: appunti condivisi, monitor in standby, schermo acceso con l'audio, regole dei bordi, blocco di gruppo, play/pausa al PC che suona, scala dello schermo e aggiornamenti automatici. I PC spenti le ricevono appena si collegano, anche tramite un altro PC. Dopo, ogni PC può cambiarle di nuovo per conto suo; se due PC le applicano mentre non si vedono, quando si ritrovano vince l'ultimo. I PC collegati più avanti tengono le loro. *Audio fra i PC* vale già per tutto il gruppo e resta fuori. Serve Varco 0.9 su tutti i PC.
- **Diagnostica** (in *Avanzate*): per ogni PC latenza, cavo o Wi-Fi, indirizzi in uso, cadute nelle ultime 24 ore e motivo dell'ultima. **Esporta log** crea uno zip con i log e la configurazione senza la chiave di gruppo, da allegare a una segnalazione.
- **Rimuovi** (per un PC spento) cambia la chiave del gruppo: il PC rimosso, se si riaccende, non si ricollega più. Gli altri PC ricevono la chiave nuova, anche quelli spenti in quel momento, appena si riaccendono. Un PC rimosso si ricollega con **Collega**, come la prima volta.
- **Aggiornamenti automatici:** Varco controlla le [release su GitHub](https://github.com/LoLler111/Varco/releases) qualche minuto dopo l'avvio e poi ogni 6 ore circa. Le nuove versioni si installano da sole, senza conferme, appena nessun PC sta usando mouse e tastiera di un altro. Se non vuoi aspettare, **Aggiorna subito** installa la nuova versione su tutti i PC collegati. Si possono spegnere, o forzare un controllo, in *Avanzate*.
- Per aggiornare a mano: apri il nuovo `Varco.exe` e premi **Aggiorna**. I PC già collegati restano collegati.
- Per disinstallare: *Impostazioni → App → App installate → Varco → Disinstalla*.

`Varco.exe` si scarica dalle [release](https://github.com/LoLler111/Varco/releases/latest) oppure si crea con `scripts\publish.ps1` (un solo file di circa 50 MB, .NET incluso).

### Cosa fa il setup
- Copia `Varco.exe` in `C:\Program Files\Varco`.
- Registra il servizio *Varco* (avvio automatico, riavvio se cade).
- Crea una regola del firewall per Varco valida su tutti i tipi di rete.
- Avvia l'icona a ogni accesso e aggiunge Varco al menu Start e ad *App installate*.

### Collegamento fra PC
Ogni PC nasce con una propria chiave di gruppo. Quando ne colleghi due:
1. Si scambiano chiavi effimere. Chi avvia si impegna prima sulla propria chiave pubblica (commitment), così nessuno può mettersi in mezzo e far coincidere i codici.
2. Entrambi mostrano lo stesso codice di 6 cifre, derivato da tutto lo scambio.
3. Il PC che riceve la richiesta deve premere **Accetta**: nessuno può controllare il tuo PC senza il tuo consenso.
4. Sul canale cifrato, il gruppo con più PC passa la sua chiave all'altro. Da quel momento si riconnettono da soli per sempre.

### Rimuovere un PC
Chi conosce la chiave di gruppo fa parte del gruppo, quindi «Rimuovi» cambia la chiave:
1. Il PC dove premi «Rimuovi» crea una chiave nuova e la manda (`GroupKeyChange`, sul canale cifrato) ai PC collegati, che la adottano e dimenticano il PC rimosso.
2. La chiave vecchia resta valida, ma solo per i PC del gruppo che in quel momento erano spenti (elenco *in attesa*, in `RetiredKeys` nella configurazione). Quando uno di loro si riaccende si presenta con la chiave vecchia: l'altro lato la accetta perché il suo ID è in elenco, gli passa quella nuova e lo toglie dall'elenco.
3. Il PC rimosso non è in nessun elenco: con la chiave vecchia non passa più.

Un PC del gruppo che non si accende per più di un anno va ricollegato con «Collega». Le versioni precedenti alla 0.6 ignorano il messaggio: restano collegate con la chiave vecchia (sono *in attesa*) e ricevono quella nuova appena si aggiornano. Se due PC scollegati fra loro rimuovono ciascuno un PC diverso, quando si ritrovano vince il cambio più recente.

## Linux e macOS

Su Linux e macOS Varco è un programma da terminale, `varco`: un agent che gira in background, con la stessa rete, gli stessi
abbinamenti e gli stessi appunti di Windows, e una riga di comando al posto della finestra. Si collega con i PC Windows e fra
Linux e Mac, in qualsiasi combinazione. Serve Varco 0.9 sugli altri PC.

1. Scarica dalle [release](https://github.com/LoLler111/Varco/releases/latest) il file giusto (`varco-linux-x64`,
   `varco-linux-arm64`, `varco-macos-arm64` per i Mac con Apple Silicon, `varco-macos-x64` per quelli Intel), rinominalo
   `varco` e mettilo in una cartella del PATH, per esempio `~/.local/bin`. Rendilo eseguibile: `chmod +x ~/.local/bin/varco`.
   Su macOS, se l'hai scaricato con il browser, togli la quarantena: `xattr -d com.apple.quarantine ~/.local/bin/varco`.
2. `varco install` lo fa partire a ogni accesso (unità `systemd --user` su Linux, LaunchAgent su macOS) e lo avvia subito.
3. `varco status` mostra i PC trovati nella rete. `varco pair NOME-PC` (o un indirizzo IP) avvia il collegamento e mostra il
   codice: sull'altro PC premi **Accetta**. Se la richiesta arriva al Mac o al PC Linux compare una notifica: controlla il
   codice con `varco status` e rispondi con `varco accept` o `varco reject`.
4. `varco layout SINISTRA DESTRA ...` mette in ordine i PC da sinistra a destra (il nome `.` è questo PC). Si possono anche
   trascinare gli schermi nella finestra di Varco su un PC Windows: la disposizione è di tutto il gruppo.

- **Ctrl+Alt+Esc** riporta mouse e tastiera sul Mac o sul PC Linux che stai usando (Ctrl+Alt+F12 su Linux non arriva: X11
  lo usa per cambiare console). Sui PC Windows la via di fuga resta Ctrl+Alt+F12.
- `varco set OPZIONE on|off` cambia le opzioni di *Avanzate* (`clipboard`, `corners`, `delay`, `fullscreen`, `scrolllock`,
  `grouplock`, `mediakeys`, `pointerscale`, `standby`, `keepscreen`, `autoupdate`); `varco apply-to-group` le copia su tutti i PC.
- **File:** quelli copiati nel gestore dei file (Nautilus, Dolphin, Thunar, Finder) si incollano sugli altri PC, e viceversa.
  Su Linux Varco li scarica in `~/.cache/varco/files` quando un programma incolla (con file grandi il programma aspetta la
  fine del download, con un avviso); su macOS li scarica appena copiati, fino a 1 GB, in `~/Library/Caches/varco/files`.
  Si tengono le ultime tre copie. I caratteri che Windows non accetta nei nomi (`:` `?` `*` …) diventano `_`.
- **Audio:** `varco audio CENTRALE PC1 PC2` fa sentire dal PC centrale l'audio degli altri, come su Windows (`varco audio off`
  lo spegne, `varco status` dice dove va). Su Linux serve PulseAudio o PipeWire con `pactl`: il PC che manda sposta i
  programmi su un'uscita virtuale "Varco", così le sue casse tacciono, e alla fine rimette tutto com'era. Sul Mac la
  cattura vuole macOS 14.2 o successivo e chiede il permesso di registrare l'audio; la riproduzione va su tutti.
- **Monitor in standby e schermo acceso:** come su Windows, con DDC/CI. Su Linux serve il modulo `i2c-dev` e il permesso
  sui file `/dev/i2c-*` (gruppo `i2c`, o la regola udev del pacchetto `ddcutil`); sul Mac solo con Apple Silicon. Il blocco
  di gruppo parte anche bloccando il Mac o il PC Linux (su Linux serve `loginctl`, cioè systemd-logind). I tasti
  play/pausa e cambio brano vanno al PC che suona; se il desktop li ha già presi per sé (succede con alcuni ambienti) restano qui.
- **Aggiornamenti:** l'agent controlla le release come Varco.exe e, se il file è scrivibile, sostituisce sé stesso e
  riparte (`varco update` subito, `varco update --all` anche sugli altri PC). Su macOS, per non perdere i permessi di
  *Monitoraggio input* e *Accessibilità*, scarica la versione nuova e avvisa: va installata a mano.
  Poi `address add|remove`, `forget`, `pause`, `resume`, `reconnect`: `varco help` li elenca tutti.
- Log in `~/.config/varco/logs` su Linux e `~/Library/Application Support/Varco/logs` su macOS (`varco logs` stampa la
  cartella). `varco uninstall` toglie l'avvio automatico.
- **Linux:** serve una sessione X11 (Xorg). Su Wayland un programma non può leggere e muovere il cursore di tutto il desktop:
  scegli *Xorg* o *GNOME su Xorg* nella schermata di accesso. Servono le librerie `libX11`, `libXi`, `libXtst`, `libXfixes`
  e `libXrandr`, presenti in ogni desktop X11. Passano testo, HTML, RTF, immagini PNG e file negli appunti.
- **macOS:** la prima volta il sistema chiede due permessi in *Impostazioni di Sistema → Privacy e sicurezza*:
  *Monitoraggio input* (per leggere mouse e tastiera) e *Accessibilità* (per comandarli). Dopo averli dati, `varco start`.
  I permessi valgono per quel file: con una versione nuova vanno ridati. Passano testo, HTML, RTF, immagini PNG e file.
  Il tasto Windows corrisponde a ⌘ e Alt a ⌥, come quando si collega una tastiera da PC a un Mac. Le scorciatoie si fanno
  con i tasti del sistema che comandi: Ctrl+C su Windows, ⌘C sul Mac (Win+C con una tastiera da PC).

## Architettura

Un solo file, `Varco.exe`, con più ruoli:

```
Varco.exe              → setup (se non è installato) oppure icona nella tray
Varco.exe --service    → servizio Windows (LocalSystem): tiene vivo l'agent
Varco.exe --agent      → rete + input, come SYSTEM nella sessione dell'utente
                          (funziona anche su schermata di blocco, UAC, Ctrl+Alt+Canc)
Varco.exe --uninstall  → disinstallazione
```

```
┌──────────── PC ───────────────────────────────────────────────────────┐
│ Varco.exe --service   (sessione 0)                                     │
│   └─ avvia e sorveglia ▼  (CreateProcessAsUser nella sessione attiva)  │
│ Varco.exe --agent     (SYSTEM, sessione dell'utente)                   │
│   ├─ WindowsInput: hook LL + SendInput, segue il desktop attivo        │
│   ├─ InputCoordinator: Local / Controlling / Controlled               │
│   ├─ WindowsClipboard + ClipboardSync: appunti e offerte di file      │
│   ├─ FilePipeServer: dati dei file incollati per l'icona              │
│   ├─ NetworkNode: discovery UDP, TCP cifrato, heartbeat, riconnessione │
│   ├─ Abbinamento: richieste in arrivo, codice di conferma              │
│   └─ pipe "Varco.Control" ◄── Varco.exe (icona e file virtuali)        │
└───────────────────────────────────────────────────────────────────────┘
```

| Progetto | Contenuto |
|---|---|
| `src/Varco.Core` | Rete, cifratura, abbinamento, protocollo, layout, logica dell'input. Non dipende da Windows ed è coperto dai test. |
| `src/Varco.Agent` | Parti Win32: hook, iniezione, cambio di desktop, appunti, notifiche di standby, pipe di controllo. |
| `src/Varco.Service` | Servizio che tiene l'agent vivo nella sessione della console. |
| `src/Varco.App` | `Varco.exe`: setup, icona nella tray, finestre (WinForms) e smistamento dei ruoli. |
| `src/Varco.Unix` | `varco` per Linux e macOS: agent (X11 con XInput2 e XTest; CoreGraphics e NSPasteboard su macOS), riga di comando e avvio automatico. |
| `tests/Varco.Tests` | Test su crittografia, riconnessione e abbinamento reali su loopback, geometria, layout, coordinatore, appunti condivisi e aggiornamenti firmati. |
| `tools/Varco.Release` | Chiave, firma e verifica delle release (usato da `scripts/release.ps1`). |
### Riconnessione: perché qui non si blocca

| Problema di Mouse Without Borders | Soluzione in Varco |
|---|---|
| Trova i PC per nome (DNS/NetBIOS) | Ogni PC ha un GUID. Lo trova tramite beacon UDP firmati, sugli ultimi indirizzi riusciti salvati e sugli indirizzi manuali. |
| Socket "mezzi aperti" dopo standby o cavo staccato | Heartbeat applicativo ogni 500 ms: dopo 3 s di silenzio la connessione è chiusa (il valore tollera i picchi del Wi-Fi). |
| Nessuno ritenta da solo | Per ogni PC c'è un ciclo che ritenta. L'attesa cresce da 0,5 s a un massimo di 5 s e si azzera a ogni segnale: beacon, cambio di rete, risveglio, caduta della connessione. |
| Dipende da chi torna online per primo | Entrambi i lati compongono. Se nascono due connessioni, la scelta è deterministica: nella finestra di gara vince quella aperta dall'ID più basso, altrimenti la più recente. |
| Socket rimasti vecchi dopo lo standby | Al risveglio tutte le connessioni vengono chiuse e riaperte. |
| Il firewall blocca dopo che la rete diventa "Pubblica" | Le regole del firewall valgono per tutti i profili. |
| Il router non inoltra i broadcast tra cavo e Wi-Fi | Ogni 30 s (e dopo un cambio di rete) Varco annuncia sé stesso in unicast a ogni indirizzo della sottorete, e chi riceve un annuncio risponde direttamente. Basta che passi in una direzione. |
| Due PC non si raggiungono proprio, nemmeno in unicast | Se tutti e due sono collegati a un terzo PC del gruppo, dopo 8 s si collegano tramite lui (vedi sotto). Il collegamento diretto si continua a cercare e appena riesce sostituisce l'inoltro. |
| Tasti incastrati quando cade la connessione | Il PC comandato rilascia tutti i tasti e i pulsanti premuti. Il cursore torna sul PC fisico. |
| Una porta occupata o il DNS non pronto all'avvio lasciano fuori un PC | Se le porte sono occupate si liberano quelle già aperte e si riprova ogni 5 s. Gli indirizzi manuali scritti come nome si traducono in sottofondo e si ritentano finché il DNS risponde. |

### Inoltro tramite un altro PC
- Ogni PC manda ai PC collegati direttamente l'elenco dei suoi collegamenti diretti (`PeerList`): così A sa che C, che non vede, è collegato a B.
- Dopo 8 s senza collegamento con C, A chiede a B un tunnel (`RelayOpen`); B lo apre verso C solo se è collegato direttamente a tutti e due. Per non aprire due tunnel in parallelo, ci prova solo il PC con l'ID più basso.
- Il tunnel è uno stream sopra le connessioni A–B e B–C: i byte viaggiano in `RelayData` e B li gira senza leggerli. Sopra il tunnel A e C fanno lo stesso handshake e usano la stessa cifratura di una connessione diretta, con la chiave di gruppo e chiavi effimere nuove: B non può decifrare il traffico.
- Una connessione diretta vince sempre su un tunnel, e un tunnel non sostituisce mai una connessione diretta. Mentre A e C sono collegati tramite B, i loro cicli di riconnessione continuano a provare quella diretta.
- Se cade la connessione con B, i tunnel che passavano da lui si chiudono subito (`RelayClose`), senza aspettare il timeout dell'heartbeat. Solo i collegamenti diretti fanno da tramite: niente catene.
- I file viaggiano su connessioni TCP dedicate fra i due PC, quindi tramite un altro PC non passano.

### Appunti
- Una finestra invisibile dell'agent riceve `WM_CLIPBOARDUPDATE`. Gli appunti sono della window station (`WinSta0`), quindi funzionano anche mentre l'input passa alla schermata di blocco.
- Si condividono `CF_UNICODETEXT`, `HTML Format`, `Rich Text Format`, `PNG` e `CF_DIB`, compressi con Brotli. Il limite è 96 MB non compressi.
- I dati viaggiano a pezzi da 32 KB in una coda a bassa priorità della connessione: fra un pezzo e l'altro passano mouse e tastiera, così un'immagine copiata non fa scattare il cursore.
- **Compatibilità:** ogni PC annuncia le proprie funzioni con un messaggio `Capabilities` appena connesso. Le versioni fino alla 0.4.0 non lo mandano, e quindi non ricevono appunti. Ignorano comunque i messaggi che non conoscono.
- **Niente rimbalzi:** le scritture fatte da Varco non vengono rimandate indietro. Un'impronta SHA-256 evita di rispedire un contenuto appena ricevuto.
- **Chi invia:** non manda gli appunti un PC che sta comandando un altro. In quel momento le copie locali arrivano da programmi, non dall'utente.
- **Prima il mouse:** i pezzi di appunti partono dopo i messaggi di mouse e tastiera, e in viaggio ce ne sono pochi alla volta: ognuno è seguito da un `Ping`, e il prossimo parte quando torna il `Pong`. Mentre si usa il mouse si parte da 64 KB e si cresce solo finché la latenza resta bassa, altrimenti un'immagine grande riempirebbe i buffer di rete e il cursore resterebbe indietro (con una rete da 4 MB/s, 60 ms su Windows e fino a 2 secondi su Linux; così circa 10 e 25 ms). Tutte le versioni rispondono ai `Ping`, quindi funziona anche verso i PC non aggiornati.
- **Memoria:** gli appunti si leggono solo se c'è almeno un PC collegato che li riceve. Con la connessione disattivata o senza PC collegati una copia non costa nulla: prima un'immagine copiata (uno screenshot in 4K sono 33 MB, e diventavano più di 100 fra lettura e preparazione) restava nella memoria dell'agent anche per ore, perché il GC di .NET libera i blocchi grandi solo quando il processo torna ad allocare. Dopo appunti grandi (oltre 8 MB, inviati o ricevuti) l'agent fa una raccolta completa e restituisce la memoria al sistema.
- **Privacy:** si rispettano i formati `ExcludeClipboardContentFromMonitorProcessing`, `Clipboard Viewer Ignore` e `CanUploadToCloudClipboard = 0`, usati dai gestori di password.

### File
Funzionano come in Desktop remoto: si copiano in Esplora risorse su un PC e si incollano con Ctrl+V su un altro.
Oppure si trascinano oltre il bordo dello schermo (vedi sotto).

1. Il PC A legge `CF_HDROP` e crea un'**offerta**: nomi relativi, dimensioni e date, anche delle cartelle (al massimo 20.000 elementi). L'offerta viaggia negli appunti come formato `Varco.Files`. Nessun dato viene ancora trasferito.
2. L'agent del PC B passa l'offerta all'icona con un'attesa lunga sulla pipe di controllo (`filesOffer`). L'icona mette negli appunti un `IDataObject` con `FileGroupDescriptorW`, `FileContents` e `Preferred DropEffect` = copia. Deve farlo l'icona perché Esplora risorse, che gira come utente, deve poter chiamare l'oggetto COM, e l'agent è SYSTEM. L'oggetto vive su un thread STA dedicato.
3. Quando l'utente incolla, Esplora risorse chiede un `IStream` per ogni file. L'icona lo legge dalla pipe `Varco.Files` dell'agent. L'agent apre una **connessione TCP dedicata** verso A (marcatore `VRCF`, poi lo stesso handshake e la stessa cifratura delle connessioni normali) e chiede "elemento N dell'offerta X dalla posizione P".
4. A apre il file **con i permessi dell'utente collegato** (`WTSQueryUserToken` e impersonazione). Così un altro PC ottiene solo ciò che quell'utente poteva leggere, e funzionano anche le unità di rete mappate.

Dettagli:
- **Niente limiti di dimensione:** i dati passano a flusso, a pezzi da 64 KB, senza essere caricati in memoria. Si riprende da metà con `IStream::Seek`.
- **Il mouse viene prima:** il file usa una connessione diversa da quella di mouse e tastiera. Se nel frattempo il mouse è in uso verso quel PC e la latenza sale oltre 15 ms, l'invio rallenta.
- **Sicurezza:** chi riceve può chiedere solo gli elementi di un'offerta esistente, mai un percorso. I nomi in arrivo vengono rifiutati se sono assoluti, contengono `..` o caratteri vietati. Se un file cambia durante la copia, l'incolla fallisce invece di lasciare un file troncato.
- **Compatibilità:** i PC con i file annunciano la capacità `Files`. A un PC con la 0.5 arrivano solo gli eventuali altri formati, così non si svuotano i suoi appunti.
- Chiudendo l'icona gli appunti si svuotano. Non si usa mai `OleFlushClipboard`, che scaricherebbe tutti i file.
- **Percorsi lunghi:** nei file virtuali il percorso relativo può avere al massimo 259 caratteri (limite di `FILEDESCRIPTORW`). Per gli elementi più profondi si accorciano i nomi delle cartelle che li contengono, a partire dalla più lunga: *Documentazione tecnica del progetto* diventa *Documentazio~3F2A* (inizio del nome e impronta del percorso completo). Tutto ciò che stava in quella cartella resta insieme, nella cartella accorciata. Resta fuori solo ciò che non ci sta nemmeno così.

#### Trascinamento fra schermi
Esplora risorse gira come utente e non può trascinare file su una finestra di SYSTEM, né riceverli da lei: per questo le due finestre che servono sono dell'icona.
1. Sul PC A il pulsante sinistro è premuto e il cursore spinge contro il bordo verso B. L'agent chiede all'icona (attesa lunga `dragEvents`) di mettere sotto il cursore una finestrella invisibile. Se Esplora risorse sta trascinando dei file, ci passa sopra e l'icona ne legge i percorsi (`dragFiles`). La finestrella non accetta mai il rilascio.
2. L'agent di A crea un'offerta, come per una copia, e al movimento successivo contro il bordo passa a B come sempre, ma con il pulsante ancora premuto. Manda a B `DragFiles` con l'offerta. Su A il trascinamento viene annullato con Esc, poi il pulsante viene rilasciato sopra la finestra che nasconde il cursore: lì non cade niente.
3. L'agent di B passa l'offerta alla sua icona, che mette sotto il cursore un'altra finestrella invisibile e risponde `dragReady`. Nel frattempo i movimenti in arrivo da A si accumulano. Poi l'agent preme il pulsante sopra la finestrella, da cui parte un trascinamento OLE con gli stessi file virtuali dell'incolla, e applica i movimenti accumulati.
4. Il rilascio del pulsante su A arriva a B e lascia cadere i file: Esplora risorse li copia chiedendo i dati ad A, come per l'incolla.

Testo e immagini (da un browser, da Word) seguono la stessa strada. Se nella finestrella non arrivano file, l'icona legge dall'oggetto OLE gli stessi formati degli appunti condivisi (`CF_UNICODETEXT`, `HTML Format`, `Rich Text Format`, `PNG`, `CF_DIB`) e i "file senza percorso" (`FileGroupDescriptorW` + `FileContents`, come le immagini trascinate da Chrome o Edge), fino a 8 MB, e li manda all'agent con `dragData`. Viaggiano nello stesso messaggio `DragFiles`, compressi e con un primo byte (`0xDA`) diverso da quello di un'offerta di file, solo verso i PC che annunciano la capacità `DragData` (0.7.1). Sul PC di arrivo l'icona fa partire il trascinamento da un oggetto OLE in memoria. Se arriva un solo file immagine senza un formato immagine, lo offre anche come PNG e `CF_DIB`.

Se il pulsante viene rilasciato prima che il trascinamento parta, o se la connessione cade, il trascinamento si annulla. L'offerta compressa deve stare sotto i 900 KB (decine di migliaia di nomi): oltre, si usa copia e incolla. I PC con la 0.6 annunciano la capacità `DragFiles`; verso i PC più vecchi non si prova nemmeno.

### Sicurezza
- **Chiave di gruppo:** 160 bit casuali, creata automaticamente e mai mostrata all'utente.
- **Handshake:** ECDH P-256 effimero, chiavi derivate con HKDF usando la chiave di gruppo come salt, conferma reciproca con HMAC. Garantisce forward secrecy.
- **Traffico:** cifrato con AES-256-GCM, contatore come nonce, una chiave per direzione.
- **Beacon UDP:** quelli del gruppo sono firmati con HMAC e gli estranei li ignorano. Esiste anche un annuncio pubblico (ID, nome, porta), che serve solo a far comparire il PC nella lista *PC trovati*.
- **Configurazione:** `%ProgramData%\Varco\config.json`, con ACL ristretta a SYSTEM e amministratori. Contiene l'identità del PC e la chiave di gruppo, quindi a ogni salvataggio se ne scrive anche una copia con gli stessi permessi (`config.json.bak`): se il file risulta illeggibile, per esempio dopo un'interruzione di corrente, si riparte da quella e l'originale resta in `config.json.guasto`.
- **Aggiornamenti:** ogni release contiene `Varco.exe` e `Varco.exe.sig`. Il `.sig` riporta versione, SHA-256 e dimensione dell'exe ed è firmato con ECDSA P-256. La chiave pubblica è dentro Varco. La privata sta sul PC di chi pubblica e, se si pubblica da GitHub, in un secret dell'environment `release`, che si usa solo con l'approvazione del proprietario. L'agent (SYSTEM) scarica in `%ProgramData%\Varco\updates`, una cartella accessibile solo a SYSTEM e amministratori, ricontrolla firma e hash subito prima di avviare `Varco.exe --install --update` e non accetta mai versioni uguali o più vecchie. Un exe non firmato con quella chiave non viene installato, nemmeno se qualcuno riesce a caricarlo nella pagina delle release.

### Come avviene un aggiornamento
1. L'agent trova una versione più recente, la scarica e la verifica. Se in quel momento stai usando un altro PC, aspetta e riprova ogni minuto. Mentre aspetta, **Aggiorna subito** (nella finestra principale e in *Avanzate*) manda a tutti i PC collegati il messaggio `InstallUpdate`: ognuno installa subito l'ultima release firmata, scaricandola se non l'ha ancora fatto, e il PC da cui è partita la richiesta si aggiorna per ultimo, dopo 3 secondi. Il messaggio sa solo far saltare l'attesa: quello che si installa resta la release firmata su GitHub. Funziona sui PC che hanno già la versione 0.5.6 o successiva.
2. Avvia il nuovo exe con `--install --update`. Il nuovo exe ferma il servizio, sposta da parte l'exe in uso (`Varco.old-*.exe`, che un'icona aperta tiene bloccato), copia quello nuovo e riavvia il servizio. Se qualcosa va storto rimette a posto il vecchio e riavvia comunque il servizio.
3. L'icona nella tray si accorge che l'agent è più nuovo, avvia la nuova versione e si chiude. Compare la notifica *Varco aggiornato*.

I PC del gruppo si aggiornano ognuno per conto proprio, quindi per qualche ora possono avere versioni diverse: il protocollo di rete deve restare compatibile tra una versione e la successiva.

### Ctrl+Alt+Canc
Il vero Ctrl+Alt+Canc non arriva mai agli hook: Windows lo gestisce da sé, sul PC fisico, e apre la schermata di sicurezza sul desktop Winlogon. Mentre si comanda un altro PC l'agent lo riconosce così: il desktop di input passa da `Default` a `Winlogon` mentre Ctrl e Alt sono premuti (o rilasciati da meno di mezzo secondo, perché durante il cambio di desktop nessun hook vede i rilasci) e Win no. AltGr non conta: Windows lo manda come Ctrl sinistro finto (scancode 0x21D) più Alt destro, e finché quel Ctrl finto è giù l'Alt destro non vale come Alt. Così una richiesta UAC che compare mentre si scrive @ non viene scambiata per Ctrl+Alt+Canc. Allora rilascia Ctrl e Alt sul PC comandato, gli manda `SecureAttention` e chiude la schermata locale con un Esc iniettato sul desktop Winlogon. Per accorciare il lampo, mentre si comanda un altro PC con Ctrl e Alt fisici premuti il desktop si controlla ogni 10 ms invece che ogni 100 (al massimo per 5 secondi). Il primo Esc parte 40 ms dopo il cambio di desktop, preceduto dal rilascio iniettato di Ctrl e Alt (altrimenti diventerebbe Ctrl+Alt+Esc). Poi si riprova ogni 60 ms, e dal quinto tentativo ogni 200 ms, finché il desktop torna `Default`, perché la schermata ci mette un attimo a essere pronta. Un Esc partito quando il desktop è già tornato normale non arriva a nessuno: il thread di iniezione è ancora sul desktop Winlogon e `SendInput` fallisce. Nel log restano i tempi: quanto dopo Ctrl+Alt è comparsa la schermata e dopo quanti millisecondi e quanti Esc si è chiusa. Anche **Ctrl+Alt+Fine** manda `SecureAttention`, che il PC comandato accetta solo da chi lo sta comandando. Un programma può simulare Ctrl+Alt+Canc solo con `SendSAS`, e solo se è un servizio e il criterio *SoftwareSASGeneration* lo permette. Per questo lo esegue il servizio Varco: l'agent segnala l'evento `Global\Varco.SAS`, accessibile solo a SYSTEM. All'avvio il servizio aggiunge al criterio il permesso per i servizi (valore 1, lasciando il resto com'era) e la disinstallazione lo toglie. Se un criterio di gruppo aziendale lo vieta, Windows lo rimette e Ctrl+Alt+Fine non fa nulla.

### Cursore nascosto
Mentre si comanda un altro PC, sul PC fisico il cursore resta parcheggiato al centro. Per nasconderlo l'agent mette sotto il cursore una finestrella trasparente (alfa 1/255), sempre in primo piano, che risponde a `WM_SETCURSOR` con «nessun cursore». I cursori di sistema non si toccano: se Varco si chiudesse male, la finestra sparirebbe e il cursore tornerebbe visibile da solo. La finestra vive sul thread degli hook, quindi segue anche la schermata di blocco e l'UAC, e ogni secondo torna in primo piano.

Windows applica «nessun cursore» qualche millisecondo dopo che il cursore è arrivato sopra la finestra: spostandolo subito al centro lo si vedrebbe lì per un attimo. Quindi, quando si passa a un altro PC, la finestra copre per un momento sia il bordo sia il centro: il cursore sparisce sul bordo e solo dopo (10-30 ms) viene portato al centro, senza uscire dalla finestra. In quell'intervallo i movimenti si misurano dal bordo.

La stessa finestra nasconde il cursore del PC comandato quando il controllo passa altrove (`Leave`, o il PC che comandava si scollega): lì il cursore resterebbe fermo sul bordo. Si mette dopo le iniezioni ancora in coda, dove il cursore si è fermato davvero, e sparisce al primo evento del mouse fisico di quel PC, prima di un eventuale clic, oppure quando un altro PC torna a comandarlo.

Se l'agent si chiude o va in crash, Windows distrugge le sue finestre e il cursore ricompare da solo (e il servizio riavvia l'agent). Se si bloccasse senza chiudersi, Windows dopo poco smette di aspettare i suoi hook e il mouse torna a muoversi: basta spostarlo di qualche centimetro per uscire dalla finestrella (64 pixel) e rivedere il cursore.

### Monitor in standby mentre si comanda un altro PC
Windows non spegne mai lo schermo del PC che comanda: l'input fisico che Varco blocca negli hook conta lo stesso come «utente presente». Azzera il timer di inattività e riaccende anche un monitor spento con `SC_MONITORPOWER` (misurato). Quindi l'agent conta da solo: legge «Spegni lo schermo dopo» dal piano di alimentazione attivo (con l'alimentatore o a batteria) e, passato quel tempo da quando il controllo è andato a un altro PC, manda i monitor in standby via DDC/CI (VCP `D6` = 4). Windows non sa nulla di questo standby, quindi i tasti mandati all'altro PC non lo interrompono. Non succede se un programma chiede di tenere acceso lo schermo (`ES_DISPLAY_REQUIRED`, letto con `CallNtPowerInformation(SystemExecutionState)`), se esce del suono (letto come sul PC comandato, vedi sotto: le casse sono spesso collegate al monitor, con il jack e l'alimentazione USB, e si spegnerebbero con lui), né se in Windows lo schermo non si spegne mai. Il suono si legge solo quando sarebbe ora dello standby, e si riprova al giro dopo.

Quando il controllo torna qui l'agent manda `D6` = 1, aspetta 1,2 secondi e rilegge; lo ripete finché il monitor non risponde «acceso». Il DDC/CI dei monitor in standby è a singhiozzo: la prima transazione dopo una pausa spesso fallisce, le successive ravvicinate riescono. Per questo ogni lettura e scrittura si ripete fino a 3 volte a 40 ms di distanza, sempre con almeno 60 ms tra due comandi (MCCS ne chiede 50): con un comando isolato ogni 300-700 ms un LG 32" restava spento, così si riaccende subito. Se un monitor non si riaccende, il log dice l'ultimo esito (comando rifiutato con il codice d'errore, nessuna risposta, o la modalità dichiarata). Mai `D6` = 5, da cui si esce solo col tasto. Finché ci sono monitor in standby esiste `monitor-standby.txt` nella cartella della configurazione: se l'agent si chiude male, quello nuovo li riaccende all'avvio. Le chiamate DDC/CI sono lente e girano su un thread a parte. I monitor senza DDC/CI (lo schermo dei portatili) restano accesi.

### Schermo acceso sul PC comandato che suona musica o video

Windows tiene acceso lo schermo solo per i programmi che lo chiedono: i lettori video lo fanno, quelli di musica no, quindi un PC che suona musica spegne lo schermo (e si blocca) per inattività. Su un PC usato da un altro PC con Varco questo non va bene: chi lo usa da lontano lo sta ascoltando anche se non lo tocca, e se le casse sono collegate al monitor (jack e alimentazione USB) si spengono con lo schermo. L'agent considera il PC «remoto» mentre è comandato e anche dopo, quando il controllo è passato altrove, finché nessuno usa il suo mouse o la sua tastiera (input non iniettato visto dagli hook) e finché non è lui a comandare un altro PC. Su un PC remoto ogni 10 secondi legge il livello del suono in uscita su tutti i dispositivi audio attivi (`IAudioMeterInformation`, 20 letture a 50 ms per non scambiare una pausa per silenzio; un lettore in pausa ha il flusso aperto ma livello zero). Se esce del suono chiama `SetThreadExecutionState(ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED)` senza `ES_CONTINUOUS`: azzera i timer di inattività una volta, come un tocco del mouse. Finita la musica Windows riparte a contare da lì, con i suoi tempi. Si disattiva in *Avanzate* («Tieni acceso lo schermo mentre suona musica o un video», `KeepScreenOnWithAudio` nella configurazione): la stessa opzione vale anche per lo standby dei monitor del PC che comanda. I video senza audio non servono: i lettori video tengono già acceso lo schermo da soli. Non ferma un salvaschermo vecchio stile, che Windows conta solo sull'input.

### Audio fra i PC

Impostazione di gruppo (`AudioRouting` nella configurazione: PC centrale, PC che mandano, ora del cambio), passata a ogni connessione e a ogni cambio con `AudioRoutingMsg`; fra due cambi vince il più recente, e chi cambia usa un'ora sempre successiva a quella che aveva, anche con l'orologio indietro. Un PC manda il suo audio finché è nell'elenco e il centrale è collegato.

- **Cattura:** WASAPI in loopback sull'uscita predefinita, a 48 kHz stereo float con `AUTOCONVERTPCM` (Windows converte dal formato del dispositivo). Il loopback si prende prima del volume e del muto dell'uscita (misurato), quindi Varco mette in muto le casse mentre manda l'audio e il suono si sente solo dal centrale. Il muto si toglie solo se l'ha messo Varco; il dispositivo messo in muto si scrive in `audio-muted.txt`, e se l'agent cade quello nuovo lo toglie all'avvio. Cambiando uscita predefinita la cattura (e il muto) si spostano.
- **Compressione:** Opus a 128 kbit/s in pacchetti da 20 ms, con [Concentus](https://github.com/lostromb/concentus) in C# puro (licenza in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)) (la factory potrebbe caricare una `opus.dll` trovata nel PATH, e l'agent gira come SYSTEM). Dopo un secondo di silenzio assoluto non parte più nulla finché non torna il suono.
- **Rete:** `AudioFrame` sulla connessione cifrata di sempre, quindi anche tramite un altro PC. In una coda a parte che tiene solo gli ultimi 10 pacchetti (200 ms): se la rete si blocca, alla ripresa parte l'audio recente, non quello vecchio.
- **Riproduzione:** sul centrale una sessione WASAPI per ogni PC, con id fisso ricavato dall'id del PC (Windows ne ricorda volume e muto) e nome *Audio NOME-PC*. Fra rete e scheda audio c'è una riserva che parte da 40 ms: sale di 20 ms (fino a 300) quando si svuota mentre arrivano ancora pacchetti, scende di nuovo dopo 20 secondi tranquilli, e butta l'eccesso quando per un secondo non scende mai all'obiettivo (audio accumulato all'avvio, orologi delle schede audio leggermente diversi). La riproduzione si chiude dopo 30 secondi senza pacchetti.
- **Tasti multimediali:** sul centrale il suono riprodotto da Varco non conta come «qui suona musica» (si leggono i livelli delle singole sessioni, saltando quelle dell'agent). I tasti del volume diretti a un PC che manda l'audio vanno al centrale, perché il volume di quel PC non cambia ciò che si sente.

### Porte
- TCP 47800: connessioni
- UDP 47801: rilevamento

Il rilevamento funziona tra cavo e Wi-Fi se i PC sono sulla stessa rete (stessa sottorete). Altrimenti, in *Avanzate*, si collega un PC tramite indirizzo IP.

## Sviluppo

```powershell
dotnet build Varco.slnx
dotnet test tests/Varco.Tests
```

Due agent sullo stesso PC, senza mouse e tastiera, più la finestra collegata al primo:

```powershell
$exe = "src\Varco.App\bin\Debug\net10.0-windows\Varco.exe"
& $exe --agent --console --no-input --config .\dev\A --port 48800
& $exe --agent --console --no-input --config .\dev\B --port 48810 --pipe Varco.Dev.B
& $exe --tray
```

I due agent si trovano da soli e il secondo compare in *PC trovati nella rete*.
Lanciato a mano come utente normale, l'agent funziona solo sul desktop normale: per la schermata di blocco serve il servizio.
Log: `%ProgramData%\Varco\logs\` (`agent.log`, `service.log`, `setup.log`).

Su Linux (servono `-p:EnableWindowsTargeting=true` per compilare anche le parti di Windows, e un server X: va bene `Xvfb`):

```bash
dotnet build Varco.slnx -p:EnableWindowsTargeting=true && dotnet test Varco.slnx --no-build
dotnet run --project src/Varco.Unix -- agent --console --config ./dev/A
dotnet run --project src/Varco.Unix -- status --config ./dev/A
```

`scripts\publish.ps1 -Unix` crea anche gli eseguibili per Linux e macOS (si possono creare da qualsiasi sistema).

### Pubblicare una nuova versione

```powershell
powershell -ExecutionPolicy Bypass -File scripts\release.ps1 -Version 0.4.0 -Notes "Cosa cambia"
```

Lo script vuole il working tree pulito, lancia i test, crea `Varco.exe` (e i `varco-*` per Linux e macOS) con quella versione, firma `Varco.exe` con `%USERPROFILE%\.varco\varco-update-key.pem` e crea il tag e la release su GitHub con tutti i file.

Si può pubblicare anche da GitHub, senza il PC: *Actions → release → Run workflow*, con versione e note. Il workflow (`.github/workflows/release.yml`) lancia lo stesso script su Windows. La chiave è il secret `VARCO_UPDATE_KEY` dell'environment `release`, non del repository: l'environment accetta solo `master` e chiede l'approvazione del proprietario (*Required reviewers*), quindi la chiave non arriva a nessun job finché il proprietario non preme *Approve and deploy* nella pagina dell'esecuzione. Per prepararlo, in *Settings → Environments*: crea `release`, aggiungi te stesso fra i *Required reviewers* (senza *Prevent self-review*, se sei l'unico), limita *Deployment branches and tags* a `master` e aggiungi il secret `VARCO_UPDATE_KEY` con tutto il contenuto del file `.pem`, righe `BEGIN` ed `END` comprese.
**Conserva una copia della chiave privata in un posto sicuro**: senza quella chiave i PC già installati non accettano più aggiornamenti e andrebbero reinstallati a mano con una versione che contiene una chiave nuova.
`tools/Varco.Release` crea la chiave (`keygen`), firma (`sign`) e verifica (`verify`).
GitHub Actions (`.github/workflows/build.yml`) compila e lancia i test a ogni push, ma non firma nulla.

Per provare un aggiornamento senza GitHub: in `%ProgramData%\Varco\config.json` imposta `"UpdateFeedUrl"` su un server locale che risponde come l'API delle release di GitHub.

### Logo e icone
Il disegno vive in `src/Varco.App/VarcoIcon.cs`, su una griglia 128×128 identica a `assets/varco.svg`. Sotto i 32 px si usa la versione senza cursore, `assets/varco-small.svg`.
Dopo aver modificato il disegno, rigenera `assets/varco.ico` e le anteprime:

```powershell
dotnet run --project tools/Varco.IconGen
```

## Limiti noti e prossimi passi
- **Ctrl+Alt+Canc** vero mentre si comanda un altro PC: Varco lo riconosce dal passaggio del tuo PC alla schermata di sicurezza. Se il tuo PC era già sulla schermata di blocco, quel passaggio non c'è e il Ctrl+Alt+Canc resta lì: usa Ctrl+Alt+Fine.
- File: si incollano o si trascinano in Esplora risorse e nei programmi che accettano file virtuali. Testo e immagini trascinati passano fino a circa 900 KB compressi (un solo messaggio); le immagini WebP arrivano come file, senza la versione PNG per Word o Paint.
- Le cadute della diagnostica si contano da quando l'agent è partito: dopo un riavvio o un aggiornamento ripartono da zero.
- Audio fra i PC: passa tutto ciò che esce dal PC, non le singole app, e il microfono non passa (servirebbe un driver audio virtuale firmato). Un'app che usa le casse in modo esclusivo (alcuni programmi audio professionali) non viene catturata.
- Linux e macOS: niente trascinamento di file fra schermi (si usa copia e incolla) e niente Wayland. Sul Mac i file copiati
  altrove oltre 1 GB non arrivano negli appunti, e il volume di ogni PC si regola sul PC che manda (macOS non ha un mixer
  per programma). La parte macOS è stata compilata ma non ancora provata su un Mac vero: segnala ciò che non va.
- Wake-on-LAN.
