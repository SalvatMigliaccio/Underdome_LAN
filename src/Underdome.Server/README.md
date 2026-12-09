# Underdome.Server — SERVER (tablet Surface Pro 5)

**Lato:** server. Gira come servizio di Windows sul tablet (SV-01), solo in LAN (SV-04).

Responsabilità:
- API REST e hub SignalR per il pannello (PN-*) e per gli agenti (SC-13);
- persistenza EF Core + SQLite: postazioni, profili, tariffe, sessioni, eventi, catalogo, operatori, registro (SV-02, NF-06);
- calcolo del conto tramite `Underdome.Domain` (TR-02);
- Wake-on-LAN in broadcast (WL-01..03), backup giornaliero (SV-03), porta configurabile (SV-05);
- serve i file statici compilati di `web/panel` e le immagini del catalogo (FE-11).

Il server non apre mai connessioni verso le postazioni: le riceve dagli agenti e invia solo il magic packet.
Dipende da: `Underdome.Contracts`, `Underdome.Domain`.
