---
name: requirements-traceability
description: Come citare e tracciare gli ID dei requisiti Underdome (AG, FE, PN, TR, SC, MN, WL, NF, SV, CV, DL, RT) in codice, test, commit e documentazione. Usala quando implementi, testi o chiudi una funzionalità.
---

# Tracciabilità dei requisiti

I requisiti stanno in `docs/01-specifica-requisiti.md` e hanno ID stabili.

| Prefisso | Area |
| --- | --- |
| CV | Ciclo di vita della postazione |
| FE | Frontend della postazione |
| AG | Agente e shell |
| SV | Server |
| PN | Pannello del gestore |
| TR | Tariffe e conteggio |
| WL | Wake-on-LAN |
| MN | Manutenzione e aggiornamenti |
| DL | Download dei clienti |
| SC | Sicurezza |
| RT | Rete e router |
| NF | Non funzionali |
| D-xx | Decisioni (`docs/03-decisioni.md`) |

## Regole
- **Commit**: ID tra parentesi quadre in fondo al titolo, es. `feat(agent): restart shell within 3s [AG-08]`.
- **Test**: ID nel nome o nel tratto (`[Trait("Req", "TR-02")]` in xUnit, `describe('FE-05 …')` in Vitest, `Describe 'SC-07 …'` in Pester).
- **Codice**: commento `// Req: AG-11` solo dove una scelta non ovvia nasce da un requisito (per esempio perché non si usa un hook).
- **Piano**: spunta le caselle in `docs/02-piano-di-lavoro.md` solo quando test e verifiche sono fatti.
- **Matrice**: `docs/05-tracciabilita.md` (gestita da `qa-engineer`): `| Requisito | Dove è implementato | Test / collaudo | Stato |`.
- **Requisiti nuovi o cambiati**: non inventarli. Se emerge un bisogno nuovo, proponilo all'utente con un ID nuovo nella sezione giusta. Se l'utente approva, aggiorna la specifica e scrivi la data della modifica in fondo al file.
