# 022 – Componenti condivisi `web/design-system` per il pannello (e postazione)

## 1. Obiettivo

Costruire in `web/design-system` il set completo di asset, token e componenti React accessibili e touch-friendly (target ≥ 44 px) nello stile Underdome ("terminale da bunker"), senza colori letterali né emoji né stili inline, pronti per costruire tutte le schermate del pannello (`023`–`027`) e riutilizzabili per la postazione in M5.

## 2. Requisiti

- Milestone: **M3 – Pannello MVP** (fondamenta grafiche per tutte le 4 caselle).
- **PN-15** (pensato per touch del tablet ≥ 44 px, usabile anche da telefono), **PN-16** (stesso design system del frontend: palette e font di Underdome), **FE-01** (palette, font, logo e tono condivisi da `docs/design/design-system.md` e `docs/design/tokens.css`), **NF-10** (nessun testo hardcoded non localizzabile dentro componenti generici: tutte le etichette arrivano via props).

## 3. Lato

**Condiviso** (`docs/design/tokens.css` se approvato Q53, `web/design-system/`).

## 4. Implementatore

**`frontend-engineer`**. Dipende solo da M1 (`003`); può procedere in parallelo ai piani server `016`–`020`. Non richiede revisione `security-reviewer` dedicata.

## 5. Progettazione

### 5.1 Token e asset condivisi

- **Token CSS (Q53)**: aggiungere in `docs/design/tokens.css` e sincronizzare identicamente in `web/design-system/src/tokens.css` (verificato da `tokens.test.ts`):
  - `--ud-backdrop: rgba(0, 0, 0, .7);` (sfondo scuro modali, da `GestoreCatalogo.dc.html` riga 78)
  - `--ud-ring-yellow: rgba(244, 221, 22, .5);` e `--ud-ring-yellow-fade: rgba(244, 221, 22, 0);` (anello pulsante richieste di accesso, da `Gestore.dc.html` riga 18)
  - `--ud-touch-min: 44px;` (dimensione minima target touch, `PN-15`)
- **Logo**: copiare `docs/design/assets/underdome-logo.png` in `web/design-system/src/assets/underdome-logo.png` (esportato come URL/componente `UnderdomeLogo` con `alt` configurabile) e aggiungere un test in `web/design-system` che verifica la corrispondenza binaria con `docs/design/assets/underdome-logo.png` (come `tokens.test.ts` per i token).
- **Regole inderogabili**:
  - **Zero colori letterali** (`#hex`, `rgb(...)`, `rgba(...)`, `hsl(...)`) fuori da `tokens.css` (già imposto da `no-literal-colors.test.ts`).
  - **Zero emoji** nei componenti: usare solo i componenti SVG a tratto in `Icons.tsx`.
  - **Zero prop `style={{...}}` inline** in JSX (compatibilità CSP rigida `style-src 'self'` senza `'unsafe-inline'`, piano `020` / Q51).
  - Rispettare `prefers-reduced-motion` per tutte le animazioni (anello pulsante, `pop` modale, hover).
  - Focus visibile (`:focus-visible`) con bordo `--ud-green-phosphor` su ogni elemento interattivo.

### 5.2 Componenti da esportare da `@underdome/design-system`

Struttura in `web/design-system/src/`:

```text
web/design-system/src/
├─ assets/underdome-logo.png
├─ tokens.css  base.css  fonts.css  components.css
├─ index.ts
└─ components/
   ├─ UnderdomeLogo.tsx      # <img> del logo (altezza via variante 'panel' | 'kiosk' | 'login')
   ├─ HazardStripe.tsx       # striscia pericolo (variante 'sm' 8px pannello | 'lg' 16px postazione)
   ├─ SectionHeading.tsx     # prefisso "❯ ❯ " in monospazio maiuscolo, level h1|h2|h3, opzionale glow
   ├─ Button.tsx             # varianti: 'primary' | 'secondary' | 'ghost' | 'danger' | 'subtle' | 'chip' | 'chip-active', min-height 44px, stato loading/disabled
   ├─ StatusBadge.tsx        # pill con testo sempre esplicito + tono semantico ('phosphor' | 'accent' | 'muted' | 'yellow' | 'hazard' | 'slate')
   ├─ Card.tsx               # superficie nera radius 10px, barra superiore opzionale colorata per tono, bordo standard o 'alert' (giallo) con animazione anello opzionale
   ├─ PanelHeader.tsx        # barra nera: logo, titolo glow, nav tabs (con indicatore attivo bordo verde 3px + badge numerico opzionale), slot destro (operatore, orologio, azioni)
   ├─ Modal.tsx              # dialog accessibile (role="dialog", aria-modal="true", chiusura Esc / backdrop, pulsante X SVG, header con barra 6px verde, footer azioni, animazione pop)
   ├─ FormField.tsx          # label + controllo + testo di aiuto + messaggio errore accessibile (aria-describedby)
   ├─ Input.tsx              # TextInput, Select, TextArea (min-height 44px, sfondo --ud-black-raised, bordo --ud-green-dim, focus phosphor)
   ├─ DataTable.tsx          # wrapper scroll orizzontale su mobile + tabella stilizzata (bordo --ud-green-dim, header mono muted)
   ├─ PinPad.tsx             # tastierino numerico touch 3×4 (cifre 0–9, Cancella, Invia; tasti ≥ 56×56px), pallini PIN mascherati, supporto tastiera fisica (0-9, Backspace, Enter), mai esporre le cifre in attributi DOM
   └─ Icons.tsx              # SVG a tratto (stroke="currentColor", strokeWidth=2, aria-hidden="true"): IconMore, IconClose, IconLock, IconLogout, IconBell, IconVolumeOn, IconVolumeOff, IconPower, IconBolt, IconPlay, IconPause, IconStop, IconWrench, IconUpload, IconCheck, IconAlert, IconWifiOff, IconDownload, IconArrowUp, IconArrowDown, IconPlus, IconTrash, IconEdit, IconCopy
```

Esportare in `web/design-system/package.json` anche `"./components.css": "./src/components.css"` (oppure importarlo dentro `base.css` così basta un solo import!). Importarlo dentro `base.css` rende l'uso immediato e coerente per sia `panel` sia `client-ui`.

### 5.3 File da creare / modificare

- Modificare: `docs/design/tokens.css`, `web/design-system/src/tokens.css`, `web/design-system/src/base.css`, `web/design-system/src/index.ts`, `web/design-system/package.json` (se servono peerDependencies `react` / `react-dom` o `@types/react` già nel workspace root; verificare `tsconfig.json` per `jsx: "react-jsx"`).
- Creare: `web/design-system/src/assets/underdome-logo.png`, `web/design-system/src/components.css`, tutti i file in `web/design-system/src/components/*.tsx`, e i test Vitest + Testing Library in `web/design-system/src/components/*.test.tsx` + `logo.test.ts`.

## 6. Criteri di accettazione

1. `web/design-system/src/tokens.css` coincide byte-per-byte con `docs/design/tokens.css`, e `no-literal-colors.test.ts` passa con 0 violazioni su tutto `web/`. [FE-01, PN-16]
2. `web/design-system/src/assets/underdome-logo.png` coincide con `docs/design/assets/underdome-logo.png`. [FE-01]
3. Tutti i componenti interattivi (`Button`, `Input`, `Select`, tasti `PinPad`, tab `PanelHeader`, pulsante chiusura `Modal`) usano elementi HTML nativi (`<button>`, `<input>`, `<select>`, `<nav>`) con classe CSS che impone target touch ≥ 44 px (`min-height: var(--ud-touch-min)`). [PN-15]
4. `PinPad` accetta input sia da tocco/click sia da tastiera fisica (0–9, Backspace, Enter), maschera il PIN a schermo (solo indicatori) e non mette mai il valore del PIN in testo visibile o attributi `data-*`/`aria-label`. [PN-14, SC-14]
5. `Modal` rispetta accessibilità (`role="dialog"`, `aria-modal="true"`, `aria-labelledby`), chiude con `Escape` e ripristina il focus alla chiusura. [PN-15]
6. Nessuna emoji nei sorgenti e nessun attributo `style={{...}}` inline nei componenti (compatibile con CSP `style-src 'self'`). [PN-16, SC-13]
7. `npm --prefix web run lint`, `typecheck`, `format:check`, `build` e `test` sono tutti verdi (incluso `eslint-plugin-jsx-a11y`). [D-03]

## 7. Casi di test

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | Vitest `tokens.test.ts` + `no-literal-colors.test.ts` | Scansione sorgenti `web/` | 0 colori letterali; `tokens.css` allineato a `docs/design/tokens.css`. |
| 2 | Vitest `logo.test.ts` | Confronto buffer PNG | Identico a `docs/design/assets/underdome-logo.png`. |
| 3 | Vitest `Button.test.tsx`, `PanelHeader.test.tsx`, `Input.test.tsx` | Render di tutte le varianti + `StatusBadge` | Elementi nativi, etichetta testuale sempre presente nei badge, classi touch applicate, tab attiva marcata `aria-current="page"`. |
| 4 | Vitest `PinPad.test.tsx` (`user-event`) | Click su cifre `1,2,3,4,5,6` + `Invia`; input tastiera `9,8,7,6,5,4` + `Backspace` + `Enter` | Callback `onSubmit` chiamata col PIN atteso; DOM non contiene il testo `"123456"` in chiaro. |
| 5 | Vitest `Modal.test.tsx` | Apertura modale, pressione `Escape`, click su pulsante Chiudi | `role="dialog"` presente; `onClose` invocato su `Escape` e click X. |
| 6 | Vitest `design-system-rules.test.ts` | Scansione statica sorgenti `design-system/src` e `panel/src` | Zero `style={` nei TSX e zero emoji nei file di componenti. |
| 7 | `./scripts/build.ps1` + `./scripts/test.ps1` | Build e test completi workspace web | Tutto verde con 0 warning ESLint/a11y/TypeScript. |

Casi obbligatori di `billing-rules`: non applicabili.

## 8. Vincoli e rischi

- **Test `no-literal-colors.test.ts` esistente**: qualunque `rgba(...)` o `#hex` scritto in `components.css` farebbe fallire subito la CI; ogni colore/trasparenza deve provenire da `tokens.css`.
- **Test `tokens.test.ts` esistente**: se si aggiungono i 3 token in `tokens.css` (Q53), aggiornare insieme sia `docs/design/tokens.css` sia `web/design-system/src/tokens.css`.
- **Vite + workspace**: configurare `tsconfig.json` di `web/design-system` perché esporti correttamente i tipi TS e gli asset PNG importati da `@underdome/panel`.

## 9. Fuori ambito

- Componenti specifici della postazione 10-foot (legenda controller, card gioco con animazione scanner 1920×1080 — arrivano in M5).
- Logica applicativa e chiamate API del pannello (piani `023`–`027`).

## 10. Stato

`implementato, in attesa di qa-engineer` (2026-12-11). L'utente ha approvato in blocco tutte le proposte delle domande aperte (Q36–Q53) e confermato l'allineamento dei mockup.

**Verifica `qa-engineer` (2026-12-11): esito verificato.** Tutti i criteri 1–7 passati (`tokens.css` identico byte-per-byte con i 4 token Q53, 0 colori letterali, 0 emoji, 0 `style={{...}}`, logo binario identico, `PinPad`, `Modal`, target touch ≥ 44 px, `prefers-reduced-motion`, 39 export verificati); aggiunti 17 test indipendenti in `qa-design-system.test.ts` e `qa-components.test.tsx`. Suite `web/` verde (`lint` incl. `jsx-a11y`, `typecheck`, `format:check`, `build`, Vitest **97/97** passati).

**Stato finale: `chiuso` (2026-12-11).** Verificato da `qa-engineer`; non richiede `security-reviewer` dedicato (Q37).

## Domande decise

Domande trasversali (`Q36`–`Q42`) nel piano `016`. Specifica di questo piano:

| # | Domanda | Proposta consigliata |
| --- | --- | --- |
| Q53 | **Token di trasparenza mancanti in `docs/design/tokens.css` (`no-literal-colors.test.ts`).** I mockup usano `rgba(0,0,0,.7)` per il backdrop delle modali e `rgba(244,221,22,.5)` per l'anello pulsante delle richieste, ma i test vietano colori letterali fuori da `tokens.css`. | Aggiungere in `docs/design/tokens.css` (e sincronizzare in `web/design-system/src/tokens.css`) i token `--ud-backdrop`, `--ud-ring-yellow`, `--ud-ring-yellow-fade` e `--ud-touch-min: 44px`. |
