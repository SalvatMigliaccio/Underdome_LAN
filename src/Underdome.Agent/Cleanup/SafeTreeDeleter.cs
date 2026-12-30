namespace Underdome.Agent.Cleanup;

/// <summary>
/// Cancellazione gestita di file e cartelle per la pulizia (piano 071, par. 5.2 passo 4 e par. 5.4) che <b>non segue mai</b> i
/// reparse point: giunzioni, collegamenti simbolici e punti di montaggio si rimuovono come collegamenti, senza entrare nella
/// destinazione. Ogni percorso toccato deve stare dentro (o coincidere con) la cartella confine indicata dal chiamante.
/// Errori di I/O propagati al chiamante (che decide nuovi tentativi e codice d'errore).
/// <para>
/// Piano 078, par. 5.5: dopo l'elenco dei figli di una cartella e prima di cancellarli, gli attributi della cartella si rileggono
/// senza seguire il collegamento; se nel frattempo e' diventata un reparse point o non e' piu' una cartella →
/// <see cref="IOException"/>. <b>Rischio residuo accettato</b>: resta una finestra tra la rilettura e la cancellazione di ciascun
/// figlio (l'enumerazione per handle richiederebbe import nativi nuovi). I passi che la usano (eliminazione del profilo, file dei
/// launcher) girano dopo il logout verificato del cliente, quando nessun suo processo puo' scambiare cartelle; da rivalutare se la
/// pulizia girasse con la sessione del cliente aperta.
/// </para>
/// </summary>
// Req: SC-06, SC-07, AG-12
internal static class SafeTreeDeleter
{
    /// <summary>
    /// Attributi dell'elemento senza seguire il collegamento (<see cref="FileSystemInfo.Attributes"/> legge il reparse point
    /// stesso), o <see langword="null"/> se l'elemento non esiste.
    /// </summary>
    public static FileAttributes? GetAttributesNoFollow(string path)
    {
        var attributes = new FileInfo(path).Attributes;
        return (int)attributes == -1 ? null : attributes;
    }

    /// <summary>Vero se <paramref name="path"/> coincide con <paramref name="boundary"/> o sta dentro (confronto senza maiuscole).</summary>
    public static bool IsInside(string path, string boundary)
    {
        var full = Trim(Path.GetFullPath(path));
        var root = Trim(Path.GetFullPath(boundary));
        return string.Equals(full, root, StringComparison.OrdinalIgnoreCase)
            || full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Cancella <paramref name="path"/> (file, cartella con tutto il contenuto, o collegamento) restando dentro
    /// <paramref name="boundary"/>. Elemento assente = nulla da fare. <see cref="InvalidOperationException"/> se il percorso esce
    /// dal confine.
    /// </summary>
    public static void Delete(string path, string boundary) => Delete(path, boundary, afterEnumerate: null);

    /// <inheritdoc cref="Delete(string, string)"/>
    /// <param name="afterEnumerate">
    /// Solo per i test (piano 078, criterio 7): chiamato con il percorso della cartella tra l'elenco dei figli e la rilettura degli
    /// attributi.
    /// </param>
    internal static void Delete(string path, string boundary, Action<string>? afterEnumerate)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentException.ThrowIfNullOrWhiteSpace(boundary);
        var full = Trim(Path.GetFullPath(path));
        var root = Trim(Path.GetFullPath(boundary));
        // Mai una radice di unita' o un percorso non locale come confine.
        if (!IsInside(full, root) || root.Length <= 3 || root.StartsWith(@"\\", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Cancellazione fuori dalla cartella consentita.");
        }

        DeleteCore(full, root, afterEnumerate);
    }

    private static void DeleteCore(string path, string root, Action<string>? afterEnumerate)
    {
        if (!IsInside(path, root))
        {
            throw new InvalidOperationException("Cancellazione fuori dalla cartella consentita.");
        }

        if (GetAttributesNoFollow(path) is not { } attributes)
        {
            return;
        }

        if ((attributes & FileAttributes.ReparsePoint) != 0)
        {
            // Collegamento: si rimuove solo il collegamento, mai il contenuto della destinazione.
            if ((attributes & FileAttributes.Directory) != 0)
            {
                Directory.Delete(path, recursive: false);
            }
            else
            {
                File.Delete(path);
            }

            return;
        }

        if ((attributes & FileAttributes.Directory) == 0)
        {
            if ((attributes & FileAttributes.ReadOnly) != 0)
            {
                File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
            }

            File.Delete(path);
            return;
        }

        // Cartella vera: prima il contenuto (elenco materializzato, nessuna ricorsione dentro i collegamenti), poi la cartella.
        var children = Directory.GetFileSystemEntries(path, "*", new EnumerationOptions
        {
            RecurseSubdirectories = false,
            AttributesToSkip = 0,
            IgnoreInaccessible = false,
            MatchType = MatchType.Simple,
            ReturnSpecialDirectories = false,
        });
        afterEnumerate?.Invoke(path);

        // Piano 078, par. 5.5: la cartella non deve essere diventata un collegamento tra l'elenco e la cancellazione dei figli.
        if (GetAttributesNoFollow(path) is not { } recheck
            || (recheck & FileAttributes.ReparsePoint) != 0
            || (recheck & FileAttributes.Directory) == 0)
        {
            throw new IOException("Cartella cambiata durante la cancellazione.");
        }

        foreach (var child in children)
        {
            DeleteCore(child, root, afterEnumerate);
        }

        if ((attributes & FileAttributes.ReadOnly) != 0)
        {
            new DirectoryInfo(path).Attributes = attributes & ~FileAttributes.ReadOnly;
        }

        Directory.Delete(path, recursive: false);
    }

    private static string Trim(string path) => path.Length > 3 ? path.TrimEnd(Path.DirectorySeparatorChar) : path;
}
