namespace Proyecto_Laboratorios_Univalle.Services.PlanningImport;

/// <summary>Cómo terminó la búsqueda del docente escrito en el Excel entre los docentes activos del sistema.</summary>
public enum TeacherNameMatchKind
{
    /// <summary>El texto escrito coincide exactamente con el nombre de un docente (sin títulos).</summary>
    Exact,
    /// <summary>Un único docente activo tiene TODAS las palabras escritas entre las suyas (suele faltar el segundo apellido).</summary>
    Contained,
    /// <summary>Una sola palabra de 3 letras o más (p. ej. el apellido) que exactamente un docente activo lleva entre las suyas.</summary>
    SingleWord,
    /// <summary>Hay varios docentes activos con exactamente ese nombre.</summary>
    MultipleExact,
    /// <summary>La palabra o el conjunto de palabras coincide con varios docentes activos.</summary>
    Ambiguous,
    /// <summary>Ningún docente activo coincide.</summary>
    NotFound,
    /// <summary>El texto no dejó ninguna palabra utilizable (solo títulos o signos, p. ej. «Ing.»).</summary>
    Empty
}

/// <summary>Resultado de buscar al docente escrito en el Excel entre los docentes activos del sistema.</summary>
/// <param name="Kind">Cómo se resolvió la búsqueda.</param>
/// <param name="Id">Persona del docente asignado (solo en <see cref="TeacherNameMatchKind.Exact"/>,
/// <see cref="TeacherNameMatchKind.Contained"/> y <see cref="TeacherNameMatchKind.SingleWord"/>).</param>
/// <param name="Name">Nombre completo del docente asignado.</param>
/// <param name="MatchedWord">Palabra (el apellido) que decidió la asignación en <see cref="TeacherNameMatchKind.SingleWord"/>.</param>
/// <param name="Candidates">Nombres completos de los docentes con el mismo nombre o la misma palabra
/// (<see cref="TeacherNameMatchKind.MultipleExact"/> y <see cref="TeacherNameMatchKind.Ambiguous"/>) o sugerencias
/// cercanas cuando nadie coincidió (<see cref="TeacherNameMatchKind.NotFound"/>).</param>
public sealed record TeacherNameMatch(
    TeacherNameMatchKind Kind,
    int? Id = null,
    string? Name = null,
    string? MatchedWord = null,
    IReadOnlyList<string>? Candidates = null);

/// <summary>
/// Cómo se identifica al docente escrito en el Excel entre los docentes activos del sistema, con la misma
/// normalización de nombres de la importación (<see cref="PlanningImportService.NormPerson"/>: sin títulos,
/// tildes ni mayúsculas). La usan la revisión fila por fila de la planificación y la preparación del generador.
/// </summary>
public static class TeacherNameMatcher
{
    /// <summary>Mínimo de letras que debe tener una palabra para usarse sola en la búsqueda por apellido.</summary>
    public const int MinSingleWordLength = 3;

    /// <summary>
    /// Orden en que se intenta: coincidencia exacta; todas las palabras escritas dentro del nombre de un único
    /// docente (dos palabras o más); una sola palabra de 3 letras o más que un único docente lleve entre las suyas
    /// (el apellido). Con varios candidatos es ambiguo y con nada es «no encontrado».
    /// </summary>
    public static TeacherNameMatch Resolve(IReadOnlyList<(int Id, string Name, string Key)> teachers, string written)
    {
        var key = PlanningImportService.NormPerson(written);
        if (key.Length == 0)
            return new(TeacherNameMatchKind.Empty);

        var exact = teachers.Where(t => t.Key == key).ToList();
        if (exact.Count == 1)
            return new(TeacherNameMatchKind.Exact, exact[0].Id, exact[0].Name);
        if (exact.Count > 1)
            return new(TeacherNameMatchKind.MultipleExact, Candidates: exact.Select(t => t.Name).OrderBy(n => n).ToList());

        var tokens = key.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var entries = teachers
            .Select(t => (t.Id, t.Name, Tokens: t.Key.Split(' ', StringSplitOptions.RemoveEmptyEntries)))
            .ToList();

        // Una sola palabra (el apellido, p. ej. «Ing. Pérez»): vale si es de 3 letras o más y exactamente un
        // docente activo la lleva entre las suyas; con varios es ambiguo y una palabra corta no se usa para buscar.
        if (tokens.Length == 1 && tokens[0].Length >= MinSingleWordLength)
        {
            var word = tokens[0];
            var withWord = entries.Where(t => t.Tokens.Contains(word)).ToList();
            if (withWord.Count == 1)
                return new(TeacherNameMatchKind.SingleWord, withWord[0].Id, withWord[0].Name, word);
            if (withWord.Count > 1)
                return new(TeacherNameMatchKind.Ambiguous, Candidates: withWord.Select(t => t.Name).OrderBy(n => n).ToList());
            return new(TeacherNameMatchKind.NotFound);
        }

        // Dos palabras o más dentro del nombre de un único docente (p. ej. falta el segundo apellido).
        var contained = tokens.Length >= 2
            ? entries.Where(t => tokens.All(x => t.Tokens.Contains(x))).ToList()
            : [];
        // Sugerencias para el error: primero las que comparten más palabras y entre esas, los nombres más cortos.
        var suggestions = entries
            .Select(t => (t.Name, Shared: tokens.Count(x => t.Tokens.Contains(x)), Total: t.Tokens.Length))
            .Where(t => t.Shared > 0)
            .OrderByDescending(t => t.Shared).ThenBy(t => t.Total)
            .Select(t => t.Name).ToList();

        return contained.Count == 1
            ? new(TeacherNameMatchKind.Contained, contained[0].Id, contained[0].Name, Candidates: suggestions)
            : new(TeacherNameMatchKind.NotFound, Candidates: suggestions);
    }

    /// <summary>Aviso cuando el docente se tomó por una sola palabra: «Se tomó a … por el apellido …».</summary>
    public static string NoticeText(TeacherNameMatch match) =>
        $"Se tomó a {match.Name} por el apellido «{match.MatchedWord}»";
}
