# 026 – Scheda `CATALOGO`: tabella giochi/app, ordinamento, modale "Aggiungi gioco" e upload immagini

## 1. Obiettivo

Implementare la scheda **`CATALOGO`** di `web/panel` fedele al mockup `docs/design/mockup/GestoreCatalogo.dc.html`: elenco di giochi, launcher e app con anteprima copertina, ordinamento, assegnazione dinamica alle postazioni, e modale "Aggiungi / Modifica gioco" con upload drag-and-drop / file picker per copertina (16:9) e logo (PNG trasparente).

## 2. Requisiti

- Milestone: **M3 – Pannello MVP**, casella 4 ("Catalogo con finestra 'Aggiungi gioco' e caricamento immagini (PN-10)").
- **PN-10** (aggiungere, modificare, eliminare, ordinare voci catalogo; assegnarle alle postazioni; caricare copertine e loghi; tutti i campi della finestra "Aggiungi gioco"), **FE-11** (upload immagini dal pannello), **PN-14** (solo `Admin` modifica; `Operator` vede in sola lettura), **PN-15** (target touch ≥ 44 px, usabile da tablet e telefono), **PN-16** (design system Underdome), **NF-09** (chip postazioni dinamici dal database, mai 11 hardcoded), **NF-10** (testi in `i18n/it.ts`).

## 3. Lato

**Server – frontend pannello** (`web/panel/src/features/catalog/`).

## 4. Implementatore

**`frontend-engineer`**. Dipende da **019**, **022** e **023**. Non richiede revisione `security-reviewer` dedicata.

## 5. Progettazione

### 5.1 Struttura dei componenti (`web/panel/src/features/catalog/`)

```text
web/panel/src/features/catalog/
├─ catalogApi.ts               # getCatalog, createItem, updateItem, deleteItem, reorderCatalog, updateAssignments, uploadMedia (FormData multipart)
├─ CatalogPage.tsx             # intestazione "❯ ❯ CATALOGO · X GIOCHI, Y LAUNCHER E APP" + pulsante "+ Aggiungi gioco" (solo Admin) + DataTable fedele a GestoreCatalogo.dc.html (senza banner "DA APPROVARE", che è Fase 2 / Q41)
├─ CatalogTable.tsx            # colonne: # (ordine + pulsanti su/giù per Admin), COPERTINA (miniatura 72×40 16:9 da /api/media/{sha256} o segnaposto tratteggiato), NOME, TIPO (Gioco/Launcher/App), LAUNCHER, POSTAZIONI (riepilogo compatto es. "01–11" o "01–10"), INSTALLATO (es. "8/11" da StationInstalledItems), AZIONI (Modifica / Elimina con conferma)
├─ CatalogItemModal.tsx        # modale fedele a GestoreCatalogo.dc.html:
│                              #   - Nome (input testo)
│                              #   - Tipo (3 pulsanti segmentati touch ≥ 44px: Gioco / Launcher / App)
│                              #   - Launcher (select: Steam / Epic Games / Riot Client / Battle.net / Nessuno)
│                              #   - Comando di avvio (placeholder "steam://rungameid/… oppure percorso .exe")
│                              #   - Argomenti opzionali (campo avanzato collassabile o opzionale)
│                              #   - Eseguibile del gioco (uno o più nomi/percorsi, separati da virgola o nuova riga, con testo di aiuto "Serve a riconoscere il gioco in esecuzione e a far partire il tempo"; obbligatorio se Tipo = Gioco)
│                              #   - Descrizione breve (una riga sotto il nome nella card)
│                              #   - MediaDropzone × 2: "Copertina · trascina o scegli un'immagine (16:9)" e "Logo · PNG trasparente"
│                              #   - Selettore postazioni: chip touch ≥ 52×44px per ogni postazione dal DB (con pulsanti rapidi "Tutte" / "Nessuna")
│                              #   - Footer: "Annulla" + "Salva nel catalogo"
├─ MediaDropzone.tsx           # supporto drag-and-drop e <input type="file" accept="image/png,image/jpeg,image/webp">, controllo preliminare formato/dimensione client-side (5 MB), upload immediato via POST /api/media con stato caricamento, anteprima <img> da /api/media/{sha256} + pulsante "Rimuovi"
├─ stationRangeFormat.ts       # formatta dinamicamente l'elenco postazioni assegnate: es. [1..11] -> "01–11", [1,2,3,11] -> "01–03, 11", [] -> "Nessuna"
└─ CatalogPage.css
```

### 5.2 Comportamento ruoli, realtime e accessibilità

- **Ruolo `Operator`**: visualizza l'elenco completo del catalogo in sola lettura con avviso discreto che le modifiche sono riservate all'amministratore; pulsanti `+ Aggiungi gioco`, `Modifica`, `Elimina` e riordino sono nascosti/disabilitati.
- **Realtime**: iscriversi a `CatalogUpdated` su `RealtimeContext` per ricaricare automaticamente l'elenco se un altro operatore `Admin` modifica il catalogo.
- **Compatibilità CSP**: le anteprime immagini usano `/api/media/{sha256}` (coperto da `img-src 'self'`), niente inline `style={{...}}`, niente colori letterali, niente emoji.

## 6. Criteri di accettazione

1. `CatalogPage` carica `GET /api/catalog` e mostra intestazione con conteggi reali (`X GIOCHI, Y LAUNCHER E APP`), tabella con miniature copertina, tipo, launcher e intervallo postazioni formattato (`01–11`). Il banner Fase 2 `DA APPROVARE` non è presente in M3 (Q41). [PN-10, NF-09]
2. Un `Admin` può aprire la modale `+ Aggiungi gioco`, compilare tutti i campi previsti da `PN-10`, caricare copertina e logo via `POST /api/media`, scegliere le postazioni con i chip touch e salvare (`POST /api/catalog`). [PN-10, FE-11]
3. Se `Tipo = Gioco` senza eseguibile del gioco, il form blocca il salvataggio con messaggio di validazione chiaro in italiano; gli errori del server (es. `LaunchCommand` non ammesso o file non PNG/JPEG/WebP) vengono mostrati chiaramente. [PN-10, TR-03, NF-10]
4. Un `Admin` può modificare una voce esistente (`PUT /api/catalog/{id}`), riordinare le voci con i pulsanti su/giù (`PUT /api/catalog/order`) ed eliminare una voce previa conferma (`DELETE /api/catalog/{id}`). [PN-10]
5. Un `Operator` non-admin vede la tabella in sola lettura senza controlli mutativi attivi. [PN-14]
6. I chip delle postazioni nella modale derivano dinamicamente da `GET /api/stations` (mai 11 hardcoded); layout responsive tablet/telefono con target touch ≥ 44 px, zero colori letterali, zero `style={{...}}`. [PN-15, PN-16, NF-09]

## 7. Casi di test

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | Vitest `CatalogPage.test.tsx` + `stationRangeFormat.test.ts` | Mock 4 giochi + 5 launcher/app; range `[1..11]`, `[1..10]`, `[1,2,4,5,11]` | Intestazione `"4 GIOCHI, 5 LAUNCHER E APP"`; `"01–11"`, `"01–10"`, `"01–02, 04–05, 11"`; nessun banner `DA APPROVARE`. |
| 2 | Vitest `CatalogItemModal.test.tsx` | Compilazione completa "Fortnite" + upload PNG in `MediaDropzone` + deselezione chip `11` + Salva | `POST /api/media` chiamato con `FormData`; `POST /api/catalog` inviato con `coverMediaId` e `stationIds` (10 postazioni). |
| 3 | Vitest `CatalogItemModal.test.tsx` + `MediaDropzone.test.tsx` | Salva `Gioco` senza eseguibile; upload file `.svg` o > 5 MB | Errori di validazione visibili in italiano; nessuna chiamata invalida inviata. |
| 4 | Vitest `CatalogPage.test.tsx` | Click `Modifica` → salva; click sposta giù; click `Elimina` → conferma | `PUT /api/catalog/{id}`, `PUT /api/catalog/order`, `DELETE /api/catalog/{id}` invocati correttamente. |
| 5 | Vitest `CatalogPage.test.tsx` | Utente autenticato con ruolo `Operator` | Pulsanti `+ Aggiungi gioco`, `Modifica`, `Elimina`, riordino non presenti. |
| 6 | Vitest + `build.ps1` | Mock con 3 postazioni (verifica dinamicità) + suite completa web | Renderizza esattamente 3 chip; 0 colori letterali, 0 `style={`, 0 errori a11y/TS/ESLint. |

Casi obbligatori di `billing-rules`: non applicabili.

## 8. Vincoli e rischi

- **Formati immagine**: validare anche lato client `accept="image/png,image/jpeg,image/webp"` e dimensione ≤ 5 MB per feedback immediato, ricordando che la verifica di sicurezza reale è lato server sui magic byte (piano `019`).
- **Riordino touch su tablet**: i pulsanti su/giù ≥ 44 px sono molto più affidabili e accessibili del drag-and-drop nativo su touchscreen.

## 9. Fuori ambito

- Sezione "Da approvare" per giochi scaricati dai clienti (`PN-11`, `DL-02`, Fase 2 / M8).
- Visualizzazione del catalogo sulle postazioni 10-foot (`web/client-ui`, M5).

## 10. Stato

`implementato, in attesa di qa-engineer` (2026-12-12). Scheda `CATALOGO` completa in `web/panel/src/features/catalog/` e collegata in `App.tsx`.

**Verifica `qa-engineer` (2026-12-12): esito verificato.** Allineamento 1:1 con gli endpoint del piano 019, tutti i criteri 1–6 passati, zero colori letterali/inline styles/emoji/stringhe fuori da `i18n/it.ts`/numeri hardcoded; aggiunti 9 test indipendenti in `web/panel/src/features/catalog/qa-catalog.test.tsx`; suite `web/` verde (**237/237** test Vitest, 0 errori).

**Stato finale: `chiuso` (2026-12-12).** Verificato da `qa-engineer`; non richiede `security-reviewer` dedicato (Q37). Collaudo visivo/touch sul tablet Surface Pro 5 da eseguire con l'utente.

## Domande decise

Nessuna domanda nuova (tutte coperte da `Q36`–`Q42`, `Q49`, `Q50`).
