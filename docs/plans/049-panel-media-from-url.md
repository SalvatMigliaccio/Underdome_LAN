# 049 – Pannello: copertina e logo da indirizzo internet nella finestra "Aggiungi/Modifica gioco"

## 1. Obiettivo

Nella finestra "Aggiungi/Modifica gioco" della scheda `CATALOGO`, accanto al caricamento da file, Max può incollare l'indirizzo `https://` di un'immagine per la copertina e per il logo (D-35). Il pannello chiede al server di scaricarla (`POST /api/media/from-url`, piano 048) e ne mostra l'anteprima come per un file caricato.

## 2. Requisiti

- **D-35**: copertine e loghi anche da indirizzo internet.
- **PN-10**: copertine e loghi nella finestra "Aggiungi gioco".
- **FE-11**: il browser del pannello non scarica nulla da siti esterni; tutto passa dal server.
- **PN-14**: solo `Admin`; `Operator` in sola lettura.
- **PN-15**: touch ≥ 44 px, tablet e telefono.
- **PN-16**: design system.
- **NF-10**: testi in `i18n/it.ts`.
- Milestone: estensione della **M3 – Pannello MVP**, casella 4 (vedi piano 048, §2).

## 3. Lato

**Server – frontend del pannello**: `web/panel/src/features/catalog/`, `web/panel/src/i18n/it.ts`.

## 4. Implementatore

**`frontend-engineer`**. Dipende dal piano **048**: l'endpoint e i codici di errore devono esistere e avere i test verdi. Non tocca codice .NET.

`security-reviewer` dedicato non serve: niente rete in uscita dal browser, niente nuove autorizzazioni. Il piano rientra comunque nella revisione del 048 per verificare che l'anteprima usi solo `/api/media/{sha256}`.

## 5. Progettazione

### 5.1 API (`catalogApi.ts`)

- `fetchMediaFromUrl(url: string, client: ApiClient = apiClient): Promise<MediaUploadResponse>` chiama `client.post<MediaUploadResponse>('/api/media/from-url', { url })`. `apiClient` aggiunge già CSRF e `credentials: 'same-origin'`. La risposta ha lo stesso tipo `MediaUploadResponse` del caricamento.
- `validateRemoteUrl(raw: string, messages): string | null` è un controllo preliminare sul client, mentre la verifica vera la fa il server. Esegue `trim` e poi controlla:
  - la stringa non è vuota (`messages.urlEmpty`);
  - la lunghezza è ≤ `MAX_REMOTE_URL_LENGTH = 2048`, uguale al predefinito del server (`messages.urlTooLong`);
  - `new URL()` la interpreta (`messages.urlInvalid`);
  - `protocol === 'https:'` (`messages.urlHttpsRequired`);
  - `username` e `password` sono vuoti (`messages.urlCredentials`).
- `remoteFetchErrorMessage(err: unknown): string` converte `ApiError.code` nel testo di `it.catalog.media.remoteErrors[code]`. Se il codice è sconosciuto usa `err.message` del server, poi `it.catalog.media.urlFetchFailed`. Per `http-error` e `too-large` usa il messaggio del server, che contiene lo stato HTTP o il limite in MB; per gli altri codici usa il testo locale (NF-10).

### 5.2 Componenti

- **`MediaUrlForm.tsx`** (nuovo) – modulo compatto:
  - un `TextInput` del design system con `type="url"`, `inputMode="url"`, `autoComplete="off"`, `spellCheck={false}`, segnaposto `it.catalog.media.urlPlaceholder` ("https://…/immagine.jpg") e `aria-label` `it.catalog.media.urlAria(label)`;
  - il pulsante primario "Scarica" e il pulsante secondario "Annulla", entrambi alti almeno 44 px;
  - `Invio` nel campo equivale a "Scarica", `Esc` ad "Annulla".

  Mentre scarica, campo e pulsanti sono disabilitati e compare il testo `it.catalog.media.urlDownloading` ("Il server sta scaricando l'immagine…"), con `aria-live="polite"`.

  Props: `label`, `disabled`, `onFetched(media)`, `onCancel()`, `onBusyChange(busy)`, `fetchFn = fetchMediaFromUrl`.

  Sequenza: la validazione del client fallisce → errore sotto il campo e nessuna chiamata. La chiamata riesce → `onFetched(media)` e il campo si svuota e si chiude. La chiamata fallisce → messaggio da `remoteFetchErrorMessage` in `role="alert"`; il campo resta aperto con il testo, così Max può correggerlo.
- **`MediaDropzone.tsx`** (modificato):
  - **Pulsante secondario "Da indirizzo web".** Sotto il riquadro, quando non c'è anteprima, e tra le azioni "Sostituisci"/"Rimuovi" quando c'è, compare `it.catalog.media.fromUrl`, con un'icona del design system se esiste un'icona adatta, altrimenti solo testo. Il pulsante apre `MediaUrlForm` (Q83).
  - **Stato occupato condiviso.** Lo scaricamento usa lo stesso `uploading` del caricamento da file. Quindi `onUploadingChange(true/false)` blocca "Salva nel catalogo" come oggi, e durante lo scaricamento il file picker e il trascinamento sono disabilitati.
  - **Esito.** Dopo uno scaricamento riuscito si chiama lo stesso `onUploaded(media)`: l'anteprima resta `<img src="/api/media/{sha256}">`, invariata (CSP `img-src 'self'`). **Mai** `<img src={urlEsterno}>`.
  - **Trascinamento di un link** (Q83, se approvato). In `handleDrop`, se `dataTransfer.files` è vuoto, si legge `dataTransfer.getData('text/uri-list')`, cioè la prima riga che non inizia con `#`, oppure `text/plain`. Se il valore passa `validateRemoteUrl`, si avvia subito lo scaricamento, mostrando lo stesso stato di `MediaUrlForm`. Se non la passa, compare l'errore. Non si legge mai `text/html`.
  - **Testo di aiuto.** Il testo di `label` resta quello di oggi. Sotto il riquadro si aggiunge la riga `it.catalog.media.dropHint` ("Trascina un file o un'immagine da un'altra scheda, oppure incolla un indirizzo web").
- **`CatalogItemModal.tsx`**: nessuna modifica di logica oltre al passaggio delle props. Copertina e logo hanno ciascuno il proprio `MediaDropzone` con il proprio modulo dell'indirizzo, indipendenti.
- **`CatalogPage.css`**: nuove classi `catalog-dropzone__url-form`, `catalog-dropzone__url-row`, `catalog-dropzone__hint`, solo con token del design system. Sul telefono il campo va a capo sopra i pulsanti (`flex-wrap`). Niente `style={{…}}`, niente colori letterali, niente emoji.

### 5.3 Testi (`i18n/it.ts`, in `catalog.media`)

| Chiave | Testo |
| --- | --- |
| `fromUrl` | Da indirizzo web |
| `urlPlaceholder` | https://…/immagine.jpg |
| `urlAria` | `(label) => \`Indirizzo web per ${label}\`` |
| `urlSubmit` | Scarica |
| `urlCancel` | Annulla |
| `urlDownloading` | Il server sta scaricando l'immagine… |
| `urlEmpty` | Incolla l'indirizzo dell'immagine. |
| `urlTooLong` | L'indirizzo è troppo lungo. |
| `urlInvalid` | L'indirizzo non è valido. Incolla l'indirizzo completo dell'immagine. |
| `urlHttpsRequired` | Sono ammessi solo indirizzi sicuri che iniziano con https://. |
| `urlCredentials` | L'indirizzo non può contenere nome utente o password. |
| `urlFetchFailed` | Non è stato possibile scaricare l'immagine. Riprova o carica il file. |
| `dropHint` | Trascina un file o un'immagine da un'altra scheda, oppure incolla un indirizzo web. |
| `remoteErrors` | Mappa `Record<string, string>` con un testo per ciascun codice del piano 048 §5.8: `invalid-url`, `https-required`, `credentials-in-url`, `port-not-allowed`, `host-not-allowed`, `address-not-allowed`, `remote-fetch-disabled`, `not-an-image`, `unsupported-format`, `rate-limited`, `busy`, `too-many-redirects`, `dns-failed`, `tls-failed`, `connection-failed`, `no-internet`, `timeout`. I testi sono uguali a quelli del server. |

### 5.4 Ruoli e accessibilità

- **`Operator`**: la finestra di modifica non è raggiungibile (piano 026); se `MediaDropzone` riceve `disabled`, anche "Da indirizzo web" e il modulo sono disabilitati o nascosti.
- **Focus**: all'apertura di `MediaUrlForm` il focus va sul campo; dopo "Annulla" o un successo torna al pulsante "Da indirizzo web".
- **Mockup**: il mockup `docs/design/mockup/GestoreCatalogo.dc.html` non prevede questo controllo. Prima di implementare, la sessione principale verifica con l'utente se aggiornare il canvas "Mockup UI postazioni – Underdome" (Q83). In ogni caso lo stile segue i pulsanti secondari e i campi già presenti nella finestra.

### 5.5 File da creare e modificare

- **Creare**: `web/panel/src/features/catalog/MediaUrlForm.tsx`, `MediaUrlForm.test.tsx`, `catalogApi.remote.test.ts`.
- **Modificare**: `catalogApi.ts`, `MediaDropzone.tsx`, `MediaDropzone.test.tsx`, `CatalogPage.css`, `web/panel/src/i18n/it.ts`.

## 6. Criteri di accettazione

1. Nella finestra "Aggiungi/Modifica gioco", copertina e logo hanno ciascuno il pulsante "Da indirizzo web". Il pulsante apre un campo con "Scarica"; un indirizzo valido chiama `POST /api/media/from-url` con `{ url }` e, se riesce, l'anteprima compare da `/api/media/{sha256}`. Salvando la voce, `coverMediaId`/`logoMediaId` contengono l'`id` ricevuto. [D-35, PN-10, FE-11]
2. Il pannello non carica mai immagini da indirizzi esterni: nel DOM non c'è nessun `<img>` con `src` diverso da `/api/media/…`. [FE-11]
3. La validazione sul client blocca indirizzi vuoti, non validi, non `https`, con credenziali o più lunghi di 2048 caratteri, con un messaggio in italiano e senza chiamare il server. [D-35, NF-10]
4. Ogni codice di errore del server (piano 048 §5.8) produce un messaggio in italiano preso da `it.ts`. Codici sconosciuti usano il messaggio del server o il testo generico. `no-internet` e `dns-failed` invitano a caricare da file. [D-35, NF-10]
5. Durante lo scaricamento "Salva nel catalogo", il file picker e il trascinamento sono disabilitati e compare lo stato di avanzamento. A scaricamento finito, comunque vada, i controlli tornano attivi. [PN-10]
6. Se Q83 è approvata: trascinare nel riquadro un'immagine o un link `https` da un'altra scheda del browser avvia lo scaricamento dal server. Un link non valido mostra l'errore; un file trascinato continua a usare `POST /api/media`. [D-35, PN-10]
7. Per `Operator` o con `disabled`, il pulsante "Da indirizzo web" non è utilizzabile. [PN-14]
8. I target touch sono ≥ 44 px e il layout è corretto su tablet e telefono. Solo token del design system: zero colori letterali, zero `style={…}`, zero emoji, tutte le stringhe in `it.ts`. ESLint e TypeScript `strict` sono puliti. [PN-15, PN-16, NF-10]
9. Il caricamento da file funziona come prima: i test del piano 026 restano verdi. [PN-10]

## 7. Casi di test

Tutti Vitest + Testing Library, con `describe('D-35 …')` / `describe('PN-10 …')` e `fetchFn`/`uploadFn` finti.

| Criterio | File | Input | Atteso |
| --- | --- | --- | --- |
| 1 | `MediaDropzone.test.tsx` | Clic su "Da indirizzo web", inserimento di `https://cdn.example.com/x.jpg`, clic su "Scarica"; `fetchFn` risolve `{ id: 'm1', sha256: 'ab…' }` | `fetchFn` è chiamata con l'indirizzo; `onUploaded` riceve la risposta; l'anteprima è `<img src="/api/media/ab…">`; il modulo si chiude. |
| 1 | `CatalogItemModal.test.tsx` | Copertina da indirizzo e logo da file, poi "Salva nel catalogo" | `POST /api/catalog` con `coverMediaId = 'm1'` e il `logoMediaId` del caricamento. |
| 1 | `catalogApi.remote.test.ts` | `fetchMediaFromUrl('https://a.com/x.png')` con un client finto | `post('/api/media/from-url', { url: 'https://a.com/x.png' })`. |
| 2 | `MediaDropzone.test.tsx` | Dopo uno scaricamento riuscito e dopo uno fallito | Nessun `img[src^="https://"]` nel DOM. |
| 3 | `catalogApi.remote.test.ts` (tabella) | `''`, `'   '`, `'ciao'`, `'http://a.com/x.png'`, `'https://u:p@a.com/x.png'`, indirizzo di 2049 caratteri, `'https://a.com/x.png'` | I primi sei danno il messaggio atteso; l'ultimo restituisce `null`. In `MediaUrlForm.test.tsx`, `fetchFn` non viene chiamata per quelli non validi. |
| 4 | `MediaUrlForm.test.tsx` (tabella) | `fetchFn` rifiuta con `ApiError` di codice `no-internet` (503), `address-not-allowed`, `not-an-image`, `unsupported-format`, `timeout`, `rate-limited`, codice sconosciuto `xyz` con messaggio del server, errore di rete senza codice | Testi rispettivi da `it.catalog.media.remoteErrors`; per `xyz` il messaggio del server; per l'errore di rete `urlFetchFailed`. Sempre `role="alert"`, e il campo conserva il testo. |
| 5 | `MediaDropzone.test.tsx` | `fetchFn` con promessa pendente | `onUploadingChange(true)`; pulsanti e file picker disabilitati; testo `urlDownloading` visibile. Dopo la risoluzione o il rifiuto, `onUploadingChange(false)` e controlli riattivati. |
| 6 | `MediaDropzone.test.tsx` | Drop con `files` vuoto e `text/uri-list` = `"# commento\nhttps://a.com/x.png"`; drop con `text/plain` = `"javascript:alert(1)"`; drop di un `File` PNG | Il primo chiama `fetchFn('https://a.com/x.png')`; il secondo dà l'errore `urlHttpsRequired`/`urlInvalid` senza chiamata; il terzo chiama `uploadFn`. |
| 7 | `MediaDropzone.test.tsx` | `disabled={true}` | Il pulsante "Da indirizzo web" è disabilitato o assente; il modulo non si apre. |
| 8 | `npm run build` + `npm test` + ESLint | Suite web completa | Verde; i controlli esistenti su colori letterali, `style={`, emoji e stringhe fuori da `it.ts` sono superati. |
| 9 | Suite esistente | `MediaDropzone.test.tsx`, `CatalogItemModal.test.tsx`, `qa-catalog.test.tsx` | Tutti verdi senza modifiche ai casi esistenti. |

**Collaudo sul tablet, con l'utente:** incollare il link di una copertina col touch, verificare la tastiera a schermo (`inputMode="url"`), lo scaricamento con l'anteprima, il messaggio senza internet e il layout su telefono.

Casi obbligatori di `billing-rules`: non applicabili.

## 8. Vincoli e rischi

- **FE-11 e CSP**: l'anteprima deve passare solo dal server. Mostrare il link esterno direttamente violerebbe `img-src 'self'` e mostrerebbe un'immagine non verificata.
- **Trascinamento da altre schede**: browser diversi espongono `text/uri-list`, `text/plain` o un `File` in modi diversi. Il comportamento va verificato sul browser del tablet; se non è affidabile, resta il campo.
- **Messaggi duplicati**: i testi di errore esistono sia sul server sia in `it.ts`. Il pannello usa quelli di `it.ts` per codice (NF-10) e quelli del server solo come ripiego. Se si aggiunge un codice sul server, va aggiunto anche qui.
- **Nessun annullamento**: l'utente non può interrompere lo scaricamento, che dura al massimo `TotalTimeoutSeconds` (20 s predefiniti).
- **Anticheat, privilegi, segreti**: nessun impatto. Il link non viene salvato né registrato nel pannello.

## 9. Fuori ambito

- Endpoint, protezione SSRF, audit e configurazione del server: piano **048**.
- Ricerca di copertine su servizi esterni e "Usa immagine Steam" (Q78).
- Incolla di un'immagine dagli appunti (Ctrl+V di un file immagine).
- Avvisi sulle proporzioni (copertina non 16:9, logo senza trasparenza).
- Modifiche alla scheda `CATALOGO` fuori dalla finestra.

## 10. Domande decise

Valgono anche Q78–Q82 del piano 048. Domande specifiche di questo piano:

| # | Domanda | Proposta consigliata | Alternative |
| --- | --- | --- | --- |
| Q83 | **Come si presenta l'opzione nella finestra?** E il mockup va aggiornato prima? | **(A)** Sotto ogni riquadro (copertina e logo) un pulsante "Da indirizzo web" che apre un campo con "Scarica". In più, trascinare un'immagine da un'altra scheda del browser la fa scaricare dal server. Il mockup sul canvas si aggiorna dopo, sulla base dell'implementazione. | **(B)** Campo dell'indirizzo sempre visibile sotto ogni riquadro: più immediato, ma la finestra diventa più lunga, soprattutto sul telefono. **(C)** Come (A) ma senza trascinamento dei link: meno comodo, meno casi da collaudare. **(D)** Aggiornare prima il mockup sul canvas "Mockup UI postazioni – Underdome" e implementare dopo. |

## 11. Stato

`approvato` (2026-12-15). L'utente ha approvato tutte le proposte consigliate: Q78 = A (solo incolla un link), Q79 = A (salva subito, usata al salvataggio della voce), Q80 = A (rifiuto formati non supportati), Q81 = A (qualunque sito https pubblico con protezioni), Q82 = valori consigliati, Q83 = A (pulsante "Da indirizzo web" più trascinamento).

`implementato` (2026-12-15, `frontend-engineer`). Lint, format check, typecheck, `npm run build` e `npm test` in `web/` verdi (panel 44 file / 245 test).

Note di implementazione:
- `MediaUrlForm` non usa un `<form>`: il riquadro sta dentro il `<form>` della finestra e un modulo annidato non è valido. Il contenitore è un `div`; `Invio` nel campo è intercettato (non invia "Salva nel catalogo") ed `Esc` annulla senza chiudere la finestra.
- `remoteFetchErrorMessage` usa il testo locale per i 17 codici di §5.3; per `http-error`, `too-large` e i codici sconosciuti usa il messaggio del server (`ApiError.detail`), altrimenti `urlFetchFailed` (anche per l'errore di rete senza codice).
- Scostamento sui testi: `dns-failed` riprende il testo del server e aggiunge "in quel caso carica l'immagine da file", perché il criterio 4 chiede che inviti a caricare da file e il testo del server non lo fa. Gli apostrofi seguono lo stile tipografico di `it.ts`.
- Con `disabled` il pulsante "Da indirizzo web", il modulo e la riga di aiuto sono nascosti e il trascinamento è ignorato.
- `CatalogItemModal` ha la nuova prop facoltativa `fetchMediaFn`, passata ai due `MediaDropzone` (solo passaggio di props, come da §5.2). Aggiunto `readDroppedUrl` in `catalogApi.ts` per leggere `text/uri-list`/`text/plain` (mai `text/html`).
- Mockup sul canvas da aggiornare dopo, come da Q83 = A.

File toccati: `web/panel/src/features/catalog/catalogApi.ts`, `MediaUrlForm.tsx` (nuovo), `MediaDropzone.tsx`, `CatalogItemModal.tsx`, `CatalogPage.css`, `web/panel/src/i18n/it.ts`; test `catalogApi.remote.test.ts` (nuovo), `MediaUrlForm.test.tsx` (nuovo), `MediaDropzone.test.tsx`, `CatalogItemModal.test.tsx` (solo casi aggiunti, nessun caso esistente modificato).

`testato` (2026-12-18, `qa-engineer`). Verifica indipendente dal piano: criteri 1 `MediaDropzone.test.tsx`, `CatalogItemModal.test.tsx`, `catalogApi.remote.test.ts`; 2 nessun `img[src^="https://"]`; 3 `catalogApi.remote.test.ts` e `MediaUrlForm.test.tsx`; 4 `MediaUrlForm.test.tsx` (codici, sconosciuto, errore di rete, `role="alert"`); 5–7 `MediaDropzone.test.tsx`; 8 lint, typecheck e build verdi; 9 test del piano 026 invariati e verdi (panel 245).

- Scostamenti (contenitore `div` invece di `<form>` annidato, testo di `dns-failed` con l'invito a caricare da file) coerenti con NF-10 e il criterio 4. Mockup sul canvas da aggiornare (Q83).
- Suite: `./scripts/ci.ps1` verde (build Release 0 avvisi; xUnit 2 450 passati, 0 falliti, 1 saltato [`PublishedStation_HasOnlyAllowedNativeBinaries_AndNoDrivers`, senza `artifacts/station`]: Domain 740, Agent 303, Agent.IntegrationTests 19, Shell 126, Server 1 262; Vitest 400 [design-system 90, client-ui 65, panel 245]; Pester 202, 0 falliti; PSScriptAnalyzer pulito); `dotnet test Underdome.sln` ripetuto 5 volte di fila: 5 su 5 verdi, ognuna con 2 450 passati, 0 falliti, 1 saltato.
- Da collaudare sul PC pilota: guida `docs/guides/pilot-m4-agent-shell.md` §12 (esiti in `docs/06-collaudo-pilota.md`): sezione "Copertine da internet" di `pilot-pc-checklist` (tastiera `inputMode="url"`, anteprima, messaggio senza internet, layout su telefono).

**Stato finale: `chiuso` (2026-12-29).** M4 chiusa: QA verificato, revisione di sicurezza approvata con riserve (rilievi rimandati a M6 in `docs/02-piano-di-lavoro.md`), prova generale tablet + PC di Max riuscita (`docs/06-collaudo-pilota.md`).
