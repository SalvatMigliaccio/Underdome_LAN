# 065 – Shell: audio dell'interfaccia senza clic (condizionato)

## 1. Obiettivo

Permettere al frontend di suonare i suoni di navigazione (059) anche quando il cliente usa solo il controller, impostando nella shell un'opzione fissa di WebView2 sulla politica di autoplay.

**Piano condizionato**: si esegue solo se Q103 = A **e** il collaudo del 059 sul PC pilota mostra che, con il solo controller, i suoni restano muti. Altrimenti si chiude come "non necessario".

## 2. Requisiti

- Milestone: **M5**, casella 2.
- **FE-05** (suono tra i segni del focus), **SC-01**, **SC-12** (nessun indebolimento delle protezioni del browser della shell), **AG-11** (nessun hook), **NF-09** (non è configurazione della sala: costante di sicurezza nel codice, come le altre impostazioni di WebView2 del 042).

## 3. Lato

**Postazione**: `src/Underdome.Shell/Hosting/WebViewConfigurator.cs`, `tests/Underdome.Shell.Tests`.

## 4. Implementatore

**`windows-agent-engineer`**. Dopo il collaudo del 059.

## 5. Progettazione

- `WebViewConfigurator`: `CoreWebView2EnvironmentOptions.AdditionalBrowserArguments = "--autoplay-policy=no-user-gesture-required"`, costante `private const string` nel codice. **Nessun** altro argomento; non si legge da configurazione, variabili d'ambiente o riga di comando (le `WEBVIEW2_*` restano cancellate, piano 051).
- Test esistenti che verificano `AdditionalBrowserArguments` vuoto: aggiornati per verificare che sia **esattamente** quella stringa.
- `docs/04-progettazione-tecnica.md` §5, "Protezioni della postazione", riga "Shell Release": aggiungere l'argomento ammesso.

## 6. Criteri di accettazione

1. L'ambiente WebView2 nasce con il solo argomento `--autoplay-policy=no-user-gesture-required`. [FE-05]
2. Nessun'altra fonte (configurazione, ambiente, riga di comando) può aggiungere argomenti. [SC-12, SC-01]
3. Sul PC pilota, usando solo il controller dopo l'avvio della shell, i suoni di navigazione si sentono. [FE-05]

## 7. Casi di test

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | xUnit `WebViewConfiguratorTests` | creazione delle opzioni | `AdditionalBrowserArguments == "--autoplay-policy=no-user-gesture-required"`. Trait `FE-05` |
| 2 | xUnit | `WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS` impostata nel processo di test; chiave `Shell:WebView:AdditionalBrowserArguments` in un `appsettings` di prova | argomenti invariati. Trait `SC-12` |
| 3 | Collaudo sul PC pilota | riavvio della shell, solo controller | suoni udibili (guida `docs/guides/pilot-m5-client-ui.md`) |

## 8. Vincoli e rischi

- L'argomento riguarda solo la riproduzione audio senza gesto; non apre rete né file. La shell carica solo il frontend locale (virtual host, CSP del 043).
- `security-reviewer`: sì (opzioni del browser della shell).
- Anticheat: nessun impatto.

## 9. Fuori ambito

- Volume regolabile, disattivazione dei suoni dal pannello.

## 10. Stato

`approvato` (2026-12-29). Risposte dell'utente a Q97–Q106: tutte le opzioni consigliate (A), approvate in blocco.

## 11. Domande decise

Vedi **Q103** nel piano 059.

**Stato a fine M5 (2026-12-29): non implementato.** Piano condizionale (Q103): si applica solo se sul PC pilota WebView2 tiene muti i suoni finché non si usa mouse o tastiera. Da decidere dopo il collaudo M5.
