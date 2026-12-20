using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace EqDual.Core.Presets;

/// <summary>Una mediciÃ³n del repositorio pÃºblico de AutoEq (un audÃ­fono medido por una fuente).</summary>
/// <param name="Path">Carpeta relativa a <c>results/</c>, ya decodificada (p. ej. <c>oratory1990/in-ear/Truthear Gate</c>).</param>
public sealed record AutoEqEntry(string Name, string Source, string? Rig, string Path)
{
    /// <summary>Texto para mostrar la fuente: Â«oratory1990Â» o Â«crinacle Â· 711Â».</summary>
    public string SourceLabel => Rig is null ? Source : $"{Source} Â· {Rig}";
}

/// <summary>
/// Ãndice de AutoEq (<c>results/INDEX.md</c> de github.com/jaakkopasanen/AutoEq): lectura y bÃºsqueda. Las
/// descargas las hace quien lo usa; aquÃ­ solo hay lÃ³gica pura.
/// </summary>
public static partial class AutoEqIndex
{
    public const string IndexUrl = "https://raw.githubusercontent.com/jaakkopasanen/AutoEq/master/results/INDEX.md";
    private const string ResultsUrl = "https://raw.githubusercontent.com/jaakkopasanen/AutoEq/master/results/";

    // Fuentes con mediciones mÃ¡s fiables primero (a igualdad de nombre)
    private static readonly string[] PreferredSources = ["oratory1990", "crinacle", "Rtings", "Innerfidelity", "Headphone.com Legacy"];

    public static IReadOnlyList<AutoEqEntry> Parse(string markdown)
    {
        var entries = new List<AutoEqEntry>();
        foreach (var raw in markdown.Split('\n'))
        {
            var m = EntryRegex().Match(raw.Trim());
            if (!m.Success) continue;
            var path = Uri.UnescapeDataString(m.Groups[2].Value).TrimStart('.', '/');
            if (path.Length == 0 || path.Contains("..")) continue;
            entries.Add(new AutoEqEntry(m.Groups[1].Value.Trim(), m.Groups[3].Value.Trim(),
                m.Groups[4].Success ? m.Groups[4].Value.Trim() : null, path));
        }
        return entries;
    }

    /// <summary>
    /// Mediciones cuyo nombre contiene todas las palabras buscadas (sin importar mayÃºsculas ni tildes). Primero el
    /// nombre exacto, luego los que empiezan por lo buscado, y a igualdad las fuentes preferidas.
    /// </summary>
    public static IReadOnlyList<AutoEqEntry> Search(IReadOnlyList<AutoEqEntry> entries, string query, int limit = 50)
    {
        var q = Fold(query);
        var words = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return [];
        return entries
            .Select(e => (Entry: e, Name: Fold(e.Name)))
            .Where(x => words.All(w => x.Name.Contains(w, StringComparison.Ordinal)))
            .OrderBy(x => x.Name == q ? 0 : x.Name.StartsWith(q, StringComparison.Ordinal) ? 1 : 2)
            .ThenBy(x => x.Name.Length)
            .ThenBy(x => SourceRank(x.Entry.Source))
            .ThenBy(x => x.Entry.Name, StringComparer.OrdinalIgnoreCase)
            .Take(limit)
            .Select(x => x.Entry)
            .ToList();
    }

    /// <summary>URL del <c>ParametricEQ.txt</c> de una mediciÃ³n (el mismo formato que lee Equalizer APO).</summary>
    public static string ParametricUrl(AutoEqEntry e)
    {
        var segments = e.Path.Split('/').Append($"{e.Path.Split('/')[^1]} ParametricEQ.txt");
        return ResultsUrl + string.Join('/', segments.Select(Uri.EscapeDataString));
    }

    private static int SourceRank(string source)
    {
        var i = Array.FindIndex(PreferredSources, s => s.Equals(source, StringComparison.OrdinalIgnoreCase));
        return i < 0 ? PreferredSources.Length : i;
    }

    /// <summary>MinÃºsculas, sin tildes y con la puntuaciÃ³n como espacios: Â«Truthear  GATEÂ» â‰ˆ Â«truthear gateÂ».</summary>
    private static string Fold(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var c in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            sb.Append(char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : ' ');
        }
        return string.Join(' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    // - [Nombre](./fuente/banco/Nombre) by fuente on banco
    [GeneratedRegex(@"^- \[(.+?)\]\((\./.+)\) by (.+?)(?: on (.+))?$")]
    private static partial Regex EntryRegex();
}
