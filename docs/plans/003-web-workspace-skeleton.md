# 003 – Workspace web (design-system, client-ui, panel)

## 1. Obiettivo

Creare il workspace npm `web/` con il pacchetto condiviso `design-system` (token di `docs/design/tokens.css`) e le due app Vite + React + TypeScript strict `client-ui` e `panel`, come scheletri che compilano, passano lint e test.

## 2. Requisiti

- Milestone: **M1 – Fondamenta del repository**, caselle 2, 3 e 4 (parte web).
- **D-03** stack React + TypeScript + Vite.
- **FE-01, PN-16** design system condiviso tra postazione e pannello (solo token, nessun componente in M1).
- **NF-10** testi visibili in italiano in file separati, fin dallo scheletro.
- **FE-11** (come vincolo) nessuna risorsa scaricata da internet a runtime: niente CDN per font o script.
- `docs/04-progettazione-tecnica.md` §1 (dipendenze: `client-ui` → `design-system`, `panel` → `design-system`, mai tra loro) e §5 (il frontend della postazione si carica da file locali).

## 3. Lato

`web/design-system`: **condiviso**. `web/client-ui`: **postazione**. `web/panel`: **server**.

## 4. Implementatore

**`frontend-engineer`**. Dipende dal piano **001** solo per i file di radice (`.gitignore`, `.editorconfig`, `.gitattributes`, eventuale repository git). Può procedere in parallelo al piano 002.

## 5. Progettazione

### 5.1 Struttura

```
web/
├─ package.json            # "private": true, "license": "MIT" (Q02), workspaces, script
├─ package-lock.json       # versionato
├─ .npmrc                  # Q13
├─ .nvmrc                  # Q12
├─ tsconfig.base.json      # opzioni TypeScript comuni
├─ eslint.config.js        # flat config unica per il workspace (Q14)
├─ .prettierrc.json  .prettierignore   # Q15
├─ design-system/
│  ├─ package.json         # "name": "@underdome/design-system", "private": true
│  ├─ src/tokens.css       # copia di docs/design/tokens.css (Q19)
│  ├─ src/base.css         # import di tokens.css (+ fonts.css se Q18): reset minimo, font e colori di base solo da token
│  ├─ src/fonts.css        # solo se Q18 = sì
│  ├─ src/index.ts         # export vuoto (pacchetto pronto per i componenti di M3/M5)
│  └─ src/tokens.test.ts
├─ client-ui/
│  ├─ package.json         # "name": "@underdome/client-ui", dipendenza "@underdome/design-system": "*"
│  ├─ index.html           # lang="it"
│  ├─ vite.config.ts       # base: './', server.port da Q20, strictPort
│  ├─ src/main.tsx  src/App.tsx  src/i18n/it.ts
│  └─ src/App.test.tsx  src/config.test.ts
└─ panel/
   ├─ package.json         # "name": "@underdome/panel", dipendenza "@underdome/design-system": "*"
   ├─ index.html           # lang="it"
   ├─ vite.config.ts       # base: '/', server.port e proxy da Q20, strictPort
   ├─ src/main.tsx  src/App.tsx  src/i18n/it.ts
   └─ src/App.test.tsx  src/config.test.ts
```

I `README.md` esistenti restano.

### 5.2 `web/package.json` (radice del workspace)

- `"workspaces": ["design-system", "client-ui", "panel"]`, `"engines"` secondo Q12, `"type": "module"`.
- Script:
  - `build`: `npm run build --workspaces --if-present`
  - `typecheck`: `npm run typecheck --workspaces --if-present`
  - `lint`: `eslint .`
  - `format`: `prettier --write .` · `format:check`: `prettier --check .`
  - `test`: `npm run test --workspaces --if-present`
- Ogni pacchetto: `test` = `vitest run` (non in modalità watch: lo script di test del piano 004 lo chiama senza `-- --run`), `typecheck` = `tsc --noEmit -p …` (o `tsc -b` con i tsconfig del template Vite), le app anche `dev` = `vite` e `build` = `tsc -b && vite build`.
- Dipendenze di sviluppo nella radice (versioni esatte, Q13): `typescript`, `vite`, `@vitejs/plugin-react`, `vitest`, `jsdom`, `@testing-library/react`, `@testing-library/jest-dom`, `@testing-library/user-event`, `eslint` + plugin di Q14, `prettier`, `@types/react`, `@types/react-dom`, `@types/node`. Dipendenze runtime delle app: `react`, `react-dom` (19.x). Nient'altro (Q17).

### 5.3 TypeScript

`tsconfig.base.json`: `strict: true`, `noUncheckedIndexedAccess: true`, `noImplicitOverride: true`, `noFallthroughCasesInSwitch: true`, `noUnusedLocals: true`, `noUnusedParameters: true`, `verbatimModuleSyntax: true`, `isolatedModules: true`, `moduleResolution: "bundler"`, `target`/`lib` ES2022 + DOM, `jsx: "react-jsx"`, `skipLibCheck: true`. `exactOptionalPropertyTypes` **non** attivo (Q21). Ogni pacchetto estende la base.

### 5.4 Design system

- `src/tokens.css` è una **copia byte per byte** di `docs/design/tokens.css` (a parte la normalizzazione dei fine riga); `docs/design/tokens.css` resta la fonte (Q19). Il test 7 di §7 fallisce se i due file divergono.
- `package.json` con `"exports": { ".": "./src/index.ts", "./tokens.css": "./src/tokens.css", "./base.css": "./src/base.css" }` (più `./fonts.css` se Q18). Nessun passo di build: le app importano i sorgenti tramite Vite.
- `base.css`: `@import "./tokens.css";` (e `fonts.css`), `body` con `background: var(--ud-green-night)`, `color: var(--ud-text)`, `font-family: var(--ud-font-sans)`. Nessun colore letterale.
- Se Q18 = sì: font in locale tramite `@fontsource/share-tech-mono` e `@fontsource-variable/inter` (licenza OFL), importati in `fonts.css`; i file dei font finiscono nella `dist` delle app. Nessun `fonts.googleapis.com`.

### 5.5 App

- `main.tsx`: `import '@underdome/design-system/base.css'`, `createRoot(...).render(<StrictMode><App/></StrictMode>)`.
- `src/i18n/it.ts`: oggetto `as const` con i testi (NF-10), es. `client-ui`: `{ appTitle: 'UNDERDOME', placeholder: 'Postazione in preparazione' }`; `panel`: `{ appTitle: 'PANNELLO GESTIONE' }`. Nessuna libreria i18n (Q17).
- `App.tsx`: un `<main>` con un `<h1>` che mostra `it.appTitle`. Stili solo con `var(--ud-…)`. Nessuna logica, nessun router, nessuna chiamata di rete.
- `client-ui/vite.config.ts`: `base: './'` (la shell caricherà i file da disco locale, §5), `build.outDir: 'dist'`, `server.port` secondo Q20 con `strictPort: true`.
- `panel/vite.config.ts`: `base: '/'`, `server.port` secondo Q20, `strictPort: true`, `server.proxy` per `/api`, `/hubs` (con `ws: true`) e `/health` verso `https://localhost:5443` con `secure: false` (certificato di sviluppo, Q10). Il target del proxy si legge da variabile d'ambiente `UNDERDOME_SERVER_URL` con default `https://localhost:5443` (configurazione di sviluppo, non di prodotto).
- Vitest: `environment: 'jsdom'`, file di setup con `@testing-library/jest-dom/vitest`. Configurazione dentro `vite.config.ts` (sezione `test`) o `vitest.config.ts` per pacchetto.

### 5.6 Test segnaposto (Vitest)

Ogni `describe` inizia con l'ID del requisito.

| File | `describe` | Test |
| --- | --- | --- |
| `design-system/src/tokens.test.ts` | `FE-01 / PN-16 token condivisi` | (a) `src/tokens.css` uguale a `docs/design/tokens.css` (lettura con `fs`, percorso relativo al file di test, fine riga normalizzati); (b) contiene le variabili `--ud-green-phosphor`, `--ud-green-accent`, `--ud-green-military`, `--ud-green-night`, `--ud-black`, `--ud-yellow`, `--ud-hazard`, `--ud-text`, `--ud-font-mono`, `--ud-font-sans`, `--ud-dur`. |
| `design-system/src/no-literal-colors.test.ts` | `FE-01 / PN-16 nessun colore fuori dai token` | Scansione di `client-ui/src`, `panel/src`, `design-system/src` (escluso `tokens.css`) per `.ts`, `.tsx`, `.css`: nessuna occorrenza di `#rgb`/`#rrggbb`/`#rrggbbaa`, `rgb(`, `rgba(`, `hsl(`. (Sostituisce Stylelint, vedi Q16.) |
| `client-ui/src/App.test.tsx` | `NF-10 testi della postazione da risorse` | Render di `<App/>`: `getByRole('heading', { name: it.appTitle })` presente. |
| `client-ui/src/config.test.ts` | `D-03 build caricabile da disco locale` | La configurazione Vite esportata ha `base === './'`. |
| `panel/src/App.test.tsx` | `NF-10 testi del pannello da risorse` | Render di `<App/>`: heading `PANNELLO GESTIONE` da `it.appTitle`. |
| `panel/src/config.test.ts` | `D-03 pannello servito dal server` | `base === '/'`; il proxy contiene `/api` e `/hubs`. |

## 6. Criteri di accettazione

1. `cd web; npm ci` installa senza errori da `package-lock.json` versionato. [D-03]
2. `npm run build` (in `web/`) produce `client-ui/dist` e `panel/dist` senza errori né warning di TypeScript. [D-03]
3. `npm run typecheck`, `npm run lint` e `npm run format:check` terminano con codice 0. [D-03]
4. `npm test` esegue tutti i test di 5.6 in modalità non interattiva e passano. [FE-01, PN-16, NF-10, D-03]
5. TypeScript `strict` e le opzioni di 5.3 sono attive in tutti e tre i pacchetti. [D-03]
6. `client-ui/dist/index.html` referenzia le risorse con percorsi relativi (`./assets/…`). [D-03, §5 progettazione]
7. `web/design-system/src/tokens.css` coincide con `docs/design/tokens.css`. [FE-01, PN-16]
8. Nessun colore letterale in `client-ui/src`, `panel/src` e `design-system/src` (tranne `tokens.css`). [FE-01, PN-16]
9. I testi visibili delle due app vengono da `src/i18n/it.ts`, non sono scritti nel JSX. [NF-10]
10. Nessuna risorsa esterna: `index.html` e CSS non contengono URL `http(s)://` verso CDN o Google Fonts; i font (se Q18) sono nella `dist`. [FE-11]
11. `client-ui` e `panel` dipendono da `@underdome/design-system` e **non** l'uno dall'altro. [§1 progettazione]
12. `npm run dev --workspace @underdome/client-ui` e `… @underdome/panel` partono sulle porte di Q20; se la porta è occupata falliscono invece di cambiarla. [NF-09]
13. Dipendenze limitate a quelle di 5.2 (più `@fontsource*` se Q18). [D-03]

## 7. Casi di test

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | Comando (qa) | `npm ci` in `web/` | Codice 0 |
| 2 | Comando (qa) | `npm run build` | Codice 0, cartelle `dist` presenti |
| 3 | Comando (qa) | `npm run typecheck`, `npm run lint`, `npm run format:check` | Codice 0 |
| 4 | Vitest | `npm test` | 6 file di test, tutti verdi |
| 5 | Ispezione (qa) | `tsconfig*.json` | Opzioni di 5.3 ereditate |
| 6 | Ispezione (qa) | `client-ui/dist/index.html` | `src="./assets/…"`, `href="./assets/…"` |
| 7 | Vitest | `tokens.test.ts` | Verde; modificando un valore in uno dei due file → rosso |
| 8 | Vitest | `no-literal-colors.test.ts`; prova negativa: aggiungere `color: #fff` in `App.tsx` | Verde; con la prova negativa → rosso |
| 9 | Vitest + ispezione | `App.test.tsx`; `Grep` di testo italiano nei `.tsx` | Verde; nessun testo fisso nel JSX |
| 10 | Ispezione (qa) | `Grep "https?://" web/*/index.html web/*/src` (escluso il target del proxy in `vite.config.ts`) | Nessuna occorrenza |
| 11 | Ispezione (qa) | `package.json` delle app | Solo `@underdome/design-system` come dipendenza interna |
| 12 | Manuale (qa) | Avvio dei due `dev`; poi secondo avvio dello stesso | Porte attese; il secondo avvio fallisce con "port in use" |
| 13 | Ispezione (qa) | `package.json` | Solo i pacchetti previsti |

Casi obbligatori di `billing-rules`: non applicabili.

## 8. Vincoli e rischi

- **Catena di fornitura npm**: versioni esatte e lock file versionato; se Q13 approva `ignore-scripts=true`, verificare che `esbuild` (usato da Vite) funzioni senza script di post-installazione e segnalarlo se non è così, senza disattivare la regola in silenzio.
- **Design system**: solo token, niente colori sparsi (CLAUDE.md, skill `underdome-design-system`). Il font monospazio è provvisorio (punto aperto della specifica): la scelta di Q18 deve rendere banale cambiarlo.
- **Postazione offline (FE-11)**: nessun CDN; il pannello e la postazione funzionano senza internet.
- **WebView2**: `base: './'` è necessario perché la shell carichi `dist` da disco (§5); la Content Security Policy e il blocco della navigazione arrivano in M4/M5.
- Nessun impatto su anticheat o privilegi in questo piano.

## 9. Fuori ambito

- Componenti del design system, schermate, navigazione col gamepad (M3, M5).
- Router, gestione dello stato, client SignalR, bridge WebView2 e relativi mock (M3–M5).
- Content Security Policy di produzione per `client-ui`.
- Servire `panel/dist` dal server (M2/M3).

## 10. Domande decise

Approvate dall'utente il 2026-12-09 così come proposte.

| # | Domanda | Decisione |
| --- | --- | --- |
| Q12 | Versione di Node da dichiarare. Sul PC c'è Node 26.13 (LTS da ottobre 2026). | `.nvmrc` con `26` e `"engines": { "node": ">=26 <27" }`, con `engine-strict=true` in `.npmrc`. |
| Q13 | Come fissare le versioni npm e ridurre i rischi della catena di fornitura. | Versioni esatte (`save-exact=true`), `package-lock.json` versionato, `npm ci` negli script, `ignore-scripts=true` in `.npmrc` (eccezioni solo esplicite). Pacchetti all'ultima versione stabile al momento dell'implementazione (React 19, Vite e TypeScript stabili, non la preview nativa di TypeScript). |
| Q14 | Configurazione ESLint. | Flat config unica: `typescript-eslint` `strictTypeChecked` + `stylisticTypeChecked`, `eslint-plugin-react-hooks`, `eslint-plugin-react-refresh`, `eslint-plugin-jsx-a11y` (utile per focus e touch), `eslint-config-prettier` per non litigare con Prettier. |
| Q15 | Stile di Prettier. | `printWidth: 100`, `singleQuote: true`, `semi: true`, `trailingComma: "all"`, `endOfLine: "lf"`; il resto di default. |
| Q16 | Stylelint per vietare i colori fuori dai token? | No in M1: un test Vitest che scandisce i sorgenti (5.6) copre anche gli stili inline nel TSX, che Stylelint non vede. Si può aggiungere più avanti se gli stili crescono. |
| Q17 | Router, gestione dello stato, client SignalR, libreria i18n: ora o dopo? | Tutto rimandato. Testi in un modulo TypeScript tipizzato (`it.ts`) senza libreria; router e stato si decidono in M3 (pannello) e M5 (postazione, probabilmente senza router: le schermate seguono lo stato dell'agente); `@microsoft/signalr` in M3. |
| Q18 | Font in locale già in M1? | Sì: `@fontsource/share-tech-mono` e `@fontsource-variable/inter` (OFL) nel design system, perché le postazioni non devono scaricare nulla da internet. Quando confermerete il font del sito si cambia un pacchetto. |
| Q19 | Token: copia o riferimento diretto a `docs/design/tokens.css`? | Copia in `web/design-system/src/tokens.css` con un test che fallisce se diverge da `docs/design/tokens.css`, che resta la fonte. Alternativa: importare direttamente il file da `docs/` (nessuna copia, ma il pacchetto dipende da una cartella di documentazione). |
| Q20 | Porte di sviluppo di Vite e proxy verso il server. | `client-ui` 5173, `panel` 5174, `strictPort`; il pannello in sviluppo inoltra `/api`, `/hubs` e `/health` a `https://localhost:5443` (D-25). |
| Q21 | Opzioni TypeScript oltre a `strict`. | `noUncheckedIndexedAccess`, `noImplicitOverride`, `noUnusedLocals`, `noUnusedParameters`, `verbatimModuleSyntax`; **non** `exactOptionalPropertyTypes` (attrito con molte librerie React). |
| Q26 | ESLint 10 o 9? `eslint-plugin-jsx-a11y` 6.10.2 dichiara come peer solo ESLint fino a `^9`, che npm segnala come non più supportato. | **ESLint 10** con `overrides` in `web/package.json` (`eslint-plugin-jsx-a11y` → `$eslint`), deciso dall'utente il 2026-12-09. Togliere l'override quando esce una versione del plugin compatibile con ESLint 10. |

Domande trasversali (Q01..Q10, Q25) nel piano 001.

## 11. Stato

`implementato, in attesa di qa-engineer` (2026-12-09)

Note di implementazione (`frontend-engineer`):
- TypeScript **6.0.3**: `latest` su npm è la 7.x, cioè il compilatore nativo, escluso da Q13; inoltre `typescript-eslint` 8.75 accetta solo `typescript <6.1.0`.
- ESLint **10.16.0** con `overrides` in `web/package.json` per `eslint-plugin-jsx-a11y` 6.10.2, che dichiara come peer solo `eslint ^9` (la 9.x è segnalata da npm come non più supportata). Le regole a11y sono state verificate funzionanti con una prova negativa.
- `@eslint/js` aggiunto alle dipendenze di sviluppo (serve per `js.configs.recommended` nella flat config).
- `build` delle app = `tsc --noEmit -p tsconfig.json && vite build` (un solo tsconfig per pacchetto, niente `tsc -b`).
- `@fontsource-variable/inter` registra la famiglia `Inter Variable`: `fonts.css` dichiara `@font-face` con famiglia `Inter` (come in `--ud-font-mono`/`--ud-font-sans`) puntando ai file woff2 del pacchetto, solo sottoinsiemi latin e latin-ext.
- Vite 8 usa rolldown con binari nativi come dipendenze opzionali: nessun `esbuild` installato, funziona con `ignore-scripts=true`.

`verificato` (2026-12-10, `qa-engineer`). Esito per criterio:
- 1: `npm ci` con codice 0, 0 vulnerabilità.
- 2: `npm run build` (con `build.ps1`) crea `client-ui/dist` e `panel/dist` senza errori.
- 3: `typecheck`, `lint` e `format:check` terminano con codice 0.
- 4: Vitest: 6 file e 20 test passati (design-system 13, client-ui 3, panel 4).
- 5: le opzioni di 5.3 sono in `tsconfig.base.json` e i tre pacchetti le ereditano; `exactOptionalPropertyTypes` non è attivo.
- 6: `client-ui/dist/index.html` usa `./assets/…`.
- 7: SHA-256 della copia uguale a quello della fonte (`69cba09e…61c51`). Prova negativa (valore cambiato in `web/design-system/src/tokens.css`): `tokens.test.ts` diventa rosso; file ripristinato con lo stesso hash.
- 8: prova negativa `style={{ color: '#fff' }}` in `client-ui/src/App.tsx`: `no-literal-colors.test.ts` diventa rosso e indica la riga; file ripristinato, hash `ee85b901…a1258` uguale prima e dopo.
- 9: nel JSX non c'è testo fisso; i testi vengono da `i18n/it.ts`.
- 10: nessun URL `http(s)://` in `index.html`, `src` e CSS; i font woff/woff2 sono nella `dist` con `url(./…)`.
- 11: le app dipendono solo da `@underdome/design-system`.
- 12: i due server di sviluppo ascoltano su 5173 e 5174. Con la porta occupata da un altro processo (su `127.0.0.1` e `::1`) Vite termina con "Port … is already in use" e codice 1. Un secondo `dev` dello stesso progetto viene fermato prima da Vite 8 ("Found another Vite dev process"). Alla fine nessun processo resta acceso.
- 13: le dipendenze sono quelle di 5.2, più `@eslint/js`, `typescript-eslint` e `@fontsource*` (Q14, Q18), e l'override di Q26.
- Note da sistemare più avanti (non bloccanti): il `<title>` di `index.html` ("Underdome", "Underdome – Pannello") è testo visibile fuori da `it.ts`; `panel/src/App.css` contiene la classe `.app__subtitle`, che non si usa.

**Stato finale: `chiuso` (2026-12-10).** CI locale verde nel repository e su un clone pulito (`ci.ps1`: 6 xUnit, 20 Vitest, 52 Pester, PSScriptAnalyzer senza problemi).
