# Underdome.Contracts — condiviso

**Lato:** condiviso tra server (tablet), agente e shell (postazione).

DTO e messaggi scambiati sui due canali:
- agente ↔ server: hub SignalR cifrato, aperto dall'agente (AG-02, AG-03, AG-04, SC-13);
- shell ↔ agente: named pipe locale (AG-08, AG-10).

Regole: solo tipi dati e costanti di protocollo, nessuna logica e nessuna dipendenza da infrastruttura. Ogni messaggio idempotente porta un ID evento per la riconsegna dopo una disconnessione (TR-04).
