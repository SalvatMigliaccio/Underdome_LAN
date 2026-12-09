# tests

- `Underdome.Domain.Tests` — stati, eventi di sessione, calcolo importo (TR-02: 20 min → 1,50 €/2,00 €; 1 h 40 min → 5,00 €/6,67 €; nessun gioco → minimo).
- `Underdome.Server.Tests` — API, hub, persistenza, Wake-on-LAN.
- `Underdome.Agent.Tests` — coda offline, riconoscimento processi, comandi.

xUnit. I test web stanno nei rispettivi pacchetti (`web/*`, Vitest); quelli PowerShell in `scripts/lockdown` (Pester).
