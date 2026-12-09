---
name: billing-rules
description: Regole di conteggio del tempo e calcolo dell'importo delle sessioni Underdome (tariffe, minimo 30 minuti, inizio al primo gioco, pause, riconciliazione). Usala per qualsiasi codice o test su sessioni, tempo, conto, tariffe o resoconti.
---

# Regole di conteggio e conto

Fonte: `docs/01-specifica-requisiti.md`, requisiti TR-01..07, decisioni D-06 e D-07.

## Regole
1. **Tariffa per postazione** (TR-01): configurabile dal pannello. Valori attuali: postazioni 1–10 a 3,00 €/h, postazione 11 (simulatore) a 4,00 €/h. La sessione salva la tariffa in vigore all'apertura (`RateCentsPerHourSnapshot`).
2. **Inizio del tempo** (TR-03): al primo evento `FirstGameStarted`, cioè al primo avvio di una voce del catalogo di tipo `Game`. Launcher e app (Discord) non contano. Il tempo tra accesso concesso e primo gioco non si paga.
3. **Una volta partito il tempo non si ferma** passando alla home, a Discord o chiudendo il gioco. Si ferma solo con la chiusura della sessione o con una pausa del gestore.
4. **Pause** (TR-05): intervalli `Paused`→`Resumed` decisi dal gestore, esclusi dal conteggio.
5. **Minimo** (TR-02): minuti fatturati = max(minuti effettivi, minimo). Minimo attuale 30, configurabile. Vale anche se la sessione si chiude senza che sia stato avviato alcun gioco: in quel caso si fatturano esattamente i minuti minimi.
6. **Formula**: `importo = round(tariffaOraria × minutiFatturati / 60, 2)` con arrotondamento a metà verso l'alto (`MidpointRounding.AwayFromZero`) sul centesimo. Calcolo in `decimal` o in centesimi interi, **mai `double`**.
7. **Minuti effettivi**: somma degli intervalli fatturabili, in secondi, convertita in minuti con decimali (non troncare al minuto prima della formula). La precisione di registrazione è il secondo.
8. **Fonte di verità** (TR-04): gli eventi di sessione salvati con timestamp UTC e numero di sequenza. Il server ricalcola sempre e non si fida dei valori mandati dal client.
9. **Interruzioni** (TR-06): se una postazione si spegne o si riavvia durante una sessione, l'intervallo senza heartbeat si segna come `Gap` e il gestore decide se fatturarlo. Di default si fattura, ma con avviso nel pannello.
10. **Correzioni** (PN-09): una correzione manuale crea un evento `Adjusted` con motivo e operatore. Non si modifica mai un evento esistente.

## Casi di test obbligatori (`Underdome.Domain.Tests`)

| Caso | Tariffa | Durata fatturabile | Atteso |
| --- | --- | --- | --- |
| Sotto il minimo | 3,00 €/h | 20 min | 1,50 € |
| Sotto il minimo, simulatore | 4,00 €/h | 20 min | 2,00 € |
| Esattamente il minimo | 3,00 €/h | 30 min | 1,50 € |
| Normale | 3,00 €/h | 1 h 40 min | 5,00 € |
| Simulatore con decimali | 4,00 €/h | 1 h 40 min | 6,67 € |
| Simulatore | 4,00 €/h | 50 min | 3,33 € |
| Normale | 3,00 €/h | 1 h 12 min | 3,60 € |
| Normale | 3,00 €/h | 2 h 05 min | 6,25 € |
| Nessun gioco avviato | 3,00 €/h | — | 1,50 € (minimo) |
| Pausa esclusa | 3,00 €/h | 60 min di cui 15 in pausa | 45 min → 2,25 € |
| Tariffa cambiata durante la sessione | 3,00 → 5,00 €/h | 60 min | 3,00 € (vale lo snapshot) |
| Eventi duplicati dopo riconnessione | 3,00 €/h | 60 min con eventi ripetuti | 3,00 € (idempotente) |
| Tempo prima del primo gioco | 3,00 €/h | 10 min di attesa + 40 min di gioco | 40 min → 2,00 € |

Il calcolo vive in `Underdome.Domain` come funzione pura (es. `BillingCalculator.Calculate(SessionEvents, BillingPolicy) -> BillingResult`) che riceve il tempo da un `TimeProvider` iniettato per le sessioni ancora aperte.
