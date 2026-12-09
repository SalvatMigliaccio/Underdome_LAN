# Underdome.Domain — condiviso (logica pura)

**Lato:** usato dal server come fonte di verità (SV-02) e dall'agente per il conteggio offline (AG-02, TR-04).

Contiene:
- macchina a stati della postazione e transizioni ammesse (CV-01, CV-02, CV-03);
- sessioni come sequenza di eventi: accesso, primo gioco, pause, chiusura (TR-03, TR-04, TR-05, TR-06);
- calcolo dell'importo in centesimi interi, minimo configurabile (TR-01, TR-02; skill `billing-rules`).

Regole: codice puro e deterministico, niente I/O, niente `DateTime.Now` (l'orario entra come parametro), niente `double` per gli importi. Test in `tests/Underdome.Domain.Tests`.
