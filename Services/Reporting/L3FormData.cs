namespace Proyecto_Laboratorios_Univalle.Services.Reporting;

/// <summary>
/// Renglón de la tabla del FORM L3.3: producto, cantidad total, unidad, devolución y saldo. <paramref name="Returned"/>
/// y <paramref name="Balance"/> quedan null (en blanco para llenar a mano) mientras la práctica no tenga salida;
/// <paramref name="Note"/> es una franja opcional bajo el producto (reparto por periodos o «antes N» en un cambio).
/// </summary>
public sealed record L3FormLine(string Product, decimal Quantity, string Unit, decimal? Returned, decimal? Balance, string? Note = null);

/// <summary>
/// Datos del formulario oficial FORM L3.3 v3.0 «Solicitud de insumos y utensilios gastronómicos» armados desde la
/// planificación (con o sin salida L-3). <see cref="StatusBanner"/> es null si la práctica está aprobada o finalizada;
/// si no, el texto del recuadro de aviso que va arriba del formulario.
/// </summary>
public sealed record L3FormData
{
    public const string DefaultCampus = "Cochabamba-Tiquipaya";
    public const string DefaultFaculty = "Gastronomia y Turismo";
    public const string DefaultDepartment = "Gastronomía";

    /// <summary>Código visible de la práctica (SOL3-0565 o PRA-00012); se usa para el nombre del archivo.</summary>
    public required string Code { get; init; }
    public required string LaboratoryTitle { get; init; }
    public string Campus { get; init; } = DefaultCampus;
    public string Faculty { get; init; } = DefaultFaculty;
    public string Department { get; init; } = DefaultDepartment;
    public string? Career { get; init; }
    public string? Subject { get; init; }
    public required string ScheduleDate { get; init; }
    public string? Practice { get; init; }
    public string? Description { get; init; }
    public string? Group { get; init; }
    public string? SubjectCode { get; init; }
    public string? Teacher { get; init; }
    public required string Day { get; init; }
    public string? Schedule { get; init; }
    public string? Laboratory { get; init; }
    public string? DeliveredBy { get; init; }
    public string? ReceivedBy { get; init; }
    public required string Management { get; init; }
    public required string RequestNumber { get; init; }
    public IReadOnlyList<L3FormLine> Lines { get; init; } = [];
    /// <summary>
    /// Misceláneos (artículos consumibles, <c>ArticleType.Consumable</c>): papel film, aluminio, manteca, bolsas…
    /// La Inge los recibe con otro formulario aparte del L-3; si hay, el PDF agrega una segunda hoja con esta tabla.
    /// </summary>
    public IReadOnlyList<L3FormLine> MiscLines { get; init; } = [];
    public string? StatusBanner { get; init; }
    /// <summary>Aclaración corta junto al banner («Este L-3 no es definitivo…»).</summary>
    public string? StatusNote { get; init; }
    /// <summary>true = banner de alerta fuerte (rechazada o cancelada); false = aviso naranja.</summary>
    public bool BannerIsDanger { get; init; }
}
