using System.Globalization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Proyecto_Laboratorios_Univalle.Helpers;
using Proyecto_Laboratorios_Univalle.Services;

namespace Proyecto_Laboratorios_Univalle.Pages.LaboratoryOperations;

/// <summary>
/// Grilla semanal de conflictos de material (compartida entre laboratorios): leyenda filtrable,
/// grilla de periodos x días con las marcas de cada aviso y panel lateral con el detalle y las
/// acciones de resolución. También expone "Reducir cantidad", "Reponer día" y (Entrega 3) el
/// reparto de material por práctica y periodo con "Repartir material" y "Quitar reparto".
/// </summary>
[Authorize(Roles = AuthorizationHelper.ManagementRoles)]
public class ConflictosModel : PageModel
{
    private static readonly CultureInfo Cultura = new("es-ES");
    private static readonly string[] AdminRoles =
        AuthorizationHelper.AdminRoles.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    private static readonly string[] ManagerRoles =
        AuthorizationHelper.ManagementRoles.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private readonly IConflictGridService _grid;
    private readonly IConflictResolutionService _resolution;
    private readonly IDayRecoveryService _recoveries;
    private readonly IMaterialAllocationService _allocations;

    public ConflictosModel(IConflictGridService grid, IConflictResolutionService resolution, IDayRecoveryService recoveries,
        IMaterialAllocationService allocations)
    {
        _grid = grid;
        _resolution = resolution;
        _recoveries = recoveries;
        _allocations = allocations;
    }

    // ── Query ──
    [BindProperty(SupportsGet = true)]
    public int? ManagementId { get; set; }

    [BindProperty(SupportsGet = true)]
    public int? Week { get; set; }

    /// <summary>Fecha suelta (yyyy-MM-dd); la semana se elige por SelDate, Date o número.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Date { get; set; }

    /// <summary>Fecha del conflicto seleccionado; con ArticleId abre el panel de detalle.</summary>
    [BindProperty(SupportsGet = true)]
    public string? SelDate { get; set; }

    [BindProperty(SupportsGet = true)]
    public int? ArticleId { get; set; }

    /// <summary>Filtro por tipo ("Overlap", "Shortage"…); se ignora si no es válido.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Kind { get; set; }

    /// <summary>Vista de la pantalla: "bandeja" (por defecto) o "grilla" (la grilla semanal por periodos).</summary>
    [BindProperty(SupportsGet = true)]
    public string? Vista { get; set; }

    /// <summary>Bandeja elegida: "pendientes" (por defecto), "rotaciones", "resueltos" o "sinstock".</summary>
    [BindProperty(SupportsGet = true)]
    public string? Bandeja { get; set; }

    /// <summary>Grilla semanal armada por el servicio (null si no hay gestión académica).</summary>
    public ConflictWeekGrid? Grid { get; private set; }

    /// <summary>Editor del reparto de material del conflicto elegido (null si no hay panel o no hay demanda).</summary>
    public AllocationEditor? Allocation { get; private set; }

    /// <summary>Filtro de tipo ya parseado (null si Kind falta o es inválido).</summary>
    public ConflictKind? KindFilter =>
        Enum.TryParse<ConflictKind>(Kind, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed) && parsed != ConflictKind.None
            ? parsed
            : null;

    /// <summary>Vista normalizada: "grilla" o "bandeja" (por defecto).</summary>
    public string ViewName => string.Equals(Vista, "grilla", StringComparison.OrdinalIgnoreCase) ? "grilla" : "bandeja";

    /// <summary>Bandeja normalizada: pendientes por defecto, rotaciones, resueltos o sin stock.</summary>
    public ConflictTray TrayFilter => Bandeja?.Trim().ToLowerInvariant() switch
    {
        "rotaciones" => ConflictTray.Rotation,
        "resueltos" => ConflictTray.Resolved,
        "sinstock" => ConflictTray.NoStock,
        _ => ConflictTray.Pending
    };

    /// <summary>URL actual completa (path + query): destino del regreso tras reducir una cantidad.</summary>
    public string CurrentUrl => Request.Path + Request.QueryString;

    /// <summary>El rol habilita "Reponer día" (el servicio exige además día con prácticas y no suspendido).</summary>
    public bool CanRecover => ManagerRoles.Any(User.IsInRole);

    /// <summary>El rol habilita "Repartir material" y "Quitar reparto" (el servicio exige además gestión escribible).</summary>
    public bool CanAllocate => ManagerRoles.Any(User.IsInRole);

    public async Task OnGetAsync()
    {
        var rights = new ConflictUserRights(
            IsAdmin: AdminRoles.Any(User.IsInRole),
            CanManage: ManagerRoles.Any(User.IsInRole),
            IsSuperAdmin: User.IsInRole(AuthorizationHelper.RoleSuperAdmin));
        Grid = await _grid.BuildAsync(
            new ConflictGridQuery(ManagementId, Week, Date, SelDate, ArticleId, KindFilter, ViewName, TrayFilter),
            rights, CurrentUrl);
        // El editor del reparto solo se carga cuando hay panel seleccionado.
        if (Grid?.Selected is { } panel)
            Allocation = await _allocations.GetEditorAsync(panel.Item.Date, panel.Item.ArticleId);
    }

    /// <summary>Reduce la cantidad pedida del artículo en una planificación y vuelve a la pantalla.</summary>
    public async Task<IActionResult> OnPostReduceQuantityAsync(int planningId, int articleId, decimal newQuantity, string? returnTo)
    {
        var result = await _resolution.ReduceQuantityAsync(planningId, articleId, newQuantity);
        if (result.Ok) TempData.Success(result.Message);
        else TempData.Error(result.Message);
        return Url.IsLocalUrl(returnTo) ? LocalRedirect(returnTo) : RedirectToPage();
    }

    /// <summary>Guarda el reparto de material por práctica y periodo del artículo en un día (Entrega 3).</summary>
    public async Task<IActionResult> OnPostAllocateAsync(string date, int articleId, List<AllocationCellInput>? cells, string? returnTo)
    {
        if (!DateTime.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            TempData.Error("Elija una fecha válida para el reparto.");
            return Url.IsLocalUrl(returnTo) ? LocalRedirect(returnTo) : RedirectToPage();
        }
        var result = await _allocations.SaveAsync(parsed, articleId, cells ?? [], CancellationToken.None);
        if (result.Ok) TempData.Success(result.Message);
        else TempData.Error(result.Message);
        return Url.IsLocalUrl(returnTo) ? LocalRedirect(returnTo) : RedirectToPage();
    }

    /// <summary>Quita el reparto de material del artículo en un día: vuelve a lo pedido por el docente.</summary>
    public async Task<IActionResult> OnPostClearAllocationAsync(string date, int articleId, string? returnTo)
    {
        if (!DateTime.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            TempData.Error("Elija una fecha válida para quitar el reparto.");
            return Url.IsLocalUrl(returnTo) ? LocalRedirect(returnTo) : RedirectToPage();
        }
        var result = await _allocations.ClearAsync(parsed, articleId, CancellationToken.None);
        if (result.Ok) TempData.Success(result.Message);
        else TempData.Error(result.Message);
        return Url.IsLocalUrl(returnTo) ? LocalRedirect(returnTo) : RedirectToPage();
    }

    /// <summary>Vista previa (GET, solo lectura) del modal "Reponer día": fecha yyyy-MM-dd.</summary>
    public async Task<IActionResult> OnGetRecoveryPreviewAsync(int managementId, string date)
    {
        if (!CanRecover)
            return new JsonResult(new DayRecoveryPreview(false, "No tiene permiso para reponer días.", default, null, 0, [], []));
        if (!DateTime.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
            return new JsonResult(new DayRecoveryPreview(false, "Elija una fecha válida.", default, null, 0, [], []));
        return new JsonResult(await _recoveries.PreviewAsync(managementId, parsed));
    }

    /// <summary>Suspende el día elegido desde la grilla, crea la reposición y abre la grilla con los afectados.</summary>
    public async Task<IActionResult> OnPostRecoverDayAsync(int managementId, string date, string? reason, string? category)
    {
        if (!CanRecover)
        {
            TempData.Error("No tiene permiso para reponer días suspendidos.");
            return RedirectToPage(new { managementId, week = Week });
        }
        if (!DateTime.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            TempData.Error("Elija una fecha válida para reponer.");
            return RedirectToPage(new { managementId, week = Week });
        }
        var result = await _recoveries.SuspendByDateAsync(managementId, parsed, reason, category);
        if (result.Ok)
        {
            TempData.Success(result.Message);
            return RedirectToPage("./Grilla", new { managementId, recoveryId = result.RecoveryId });
        }
        TempData.Error(result.Message);
        return RedirectToPage(new { managementId, week = Week, kind = KindFilter, vista = ViewName, bandeja = Bandeja });
    }

    /// <summary>Línea breve de cada aviso del panel lateral, según el tipo de conflicto.</summary>
    public static string LineaBreve(ConflictItem item, CultureInfo cultura) => item.Kind switch
    {
        ConflictKind.Overlap => $"faltan {item.Shortage.ToString("0.##", cultura)} · {item.PeakText}",
        ConflictKind.Shortage => $"falta {item.Shortage.ToString("0.##", cultura)}",
        ConflictKind.Rotation => "alcanza turnando",
        _ => "sin existencias"
    };

    /// <summary>
    /// Texto compacto de los periodos que cubre una práctica en el panel: "P2–P5" si son
    /// contiguos, "P2, P4" si hay huecos; "Sin periodos" si la práctica no tiene horario.
    /// </summary>
    public static string PeriodosTexto(IReadOnlyList<int> orders)
    {
        if (orders.Count == 0) return "Sin periodos";
        var contiguos = orders[^1] - orders[0] + 1 == orders.Count;
        return contiguos ? $"P{orders[0]}–P{orders[^1]}" : string.Join(", ", orders.Select(o => $"P{o}"));
    }

    /// <summary>Línea del reparto vigente de una práctica: "PRA-00010: 2 de 07:35 a 09:25".</summary>
    public static string AllocationLine(AllocationPractice practice) =>
        $"{practice.Code}: {MaterialAllocationWindows.RunsText([.. practice.Values.Select(v => (v.Order, v.Start, v.End, v.Quantity))])}";

    /// <summary>Clase Font Awesome de una acción ("mdi …" ya trae su prefijo).</summary>
    public static string IconClass(string icon) => icon.StartsWith("mdi", StringComparison.Ordinal) ? icon : $"fas {icon}";
}
