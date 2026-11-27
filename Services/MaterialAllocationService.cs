using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Proyecto_Laboratorios_Univalle.Data;
using Proyecto_Laboratorios_Univalle.Helpers;
using Proyecto_Laboratorios_Univalle.Models;
using Proyecto_Laboratorios_Univalle.Pages.LaboratoryOperations;
using Proyecto_Laboratorios_Univalle.Services.Notifications;

namespace Proyecto_Laboratorios_Univalle.Services;

/// <summary>Celda del reparto: cuántas unidades del artículo usa una práctica en un periodo de clase.</summary>
public sealed record AllocationCellInput(int PlanningId, int ClassPeriodId, decimal Quantity);

/// <summary>Periodo de clase del editor de reparto, con su franja horaria («07:35–08:25»).</summary>
public sealed record AllocationPeriod(int Id, int Order, TimeSpan Start, TimeSpan End)
{
    public string Label => $"{Start:hh\\:mm}–{End:hh\\:mm}";
}

/// <summary>Valor vigente de un periodo para una práctica: el reparto, o lo pedido si no tiene reparto.</summary>
public sealed record AllocationValue(int ClassPeriodId, int Order, TimeSpan Start, TimeSpan End, decimal Quantity);

/// <summary>
/// Fila del editor: una práctica del día que pide el artículo, con sus periodos permitidos (los que cruzan su
/// horario; todos si no tiene) y el valor vigente por periodo.
/// </summary>
public sealed record AllocationPractice(
    int PlanningId,
    int ManagementId,
    string Code,
    string? GroupName,
    string? LaboratoryCode,
    string TimeText,
    string Status,
    decimal Requested,
    bool HasRows,
    IReadOnlyList<int> AllowedOrders,
    IReadOnlyList<AllocationValue> Values);

/// <summary>
/// Datos del modal «Repartir material» de un artículo en un día: la matriz práctica × periodo de la Entrega 3.
/// </summary>
/// <param name="Step">Paso del input de cantidad (<see cref="QuantityRules.Step"/>): «1» o «any».</param>
/// <param name="HasAllocation">True si alguna práctica del día ya tiene reparto.</param>
/// <param name="CanEdit">False cuando la gestión de alguna práctica está completada (solo consulta).</param>
public sealed record AllocationEditor(
    DateTime Date,
    int ArticleId,
    string ArticleCode,
    string ArticleName,
    string? Unit,
    string Step,
    ArticleStockInfo Stock,
    IReadOnlyList<AllocationPeriod> Periods,
    IReadOnlyList<AllocationPractice> Practices,
    bool HasAllocation,
    bool CanEdit,
    string? ReadOnlyReason);

public interface IMaterialAllocationService
{
    /// <summary>Matriz práctica × periodo para repartir un artículo en un día (null si el día no demanda el artículo).</summary>
    Task<AllocationEditor?> GetEditorAsync(DateTime date, int articleId, CancellationToken ct = default);

    /// <summary>Guarda el reparto: borrado lógico del anterior, filas nuevas y avisos a los docentes reducidos.</summary>
    Task<ConflictResolutionResult> SaveAsync(DateTime date, int articleId, IReadOnlyList<AllocationCellInput> cells, CancellationToken ct = default);

    /// <summary>Quita el reparto del día (borrado lógico) y avisa a los docentes que tenían reducción.</summary>
    Task<ConflictResolutionResult> ClearAsync(DateTime date, int articleId, CancellationToken ct = default);
}

/// <summary>
/// Reparto de material por práctica y periodo (Entrega 3): la Inge decide cuántas unidades del artículo usa cada
/// práctica en cada periodo de clase. No toca lo pedido por el docente (<see cref="PlanningRequirement"/>) y vale
/// también para prácticas aprobadas. Las filas se reemplazan con borrado lógico para conservar el historial.
/// </summary>
public sealed class MaterialAllocationService : IMaterialAllocationService
{
    private static readonly CultureInfo Cultura = new("es-ES");

    private readonly ApplicationDbContext _context;
    private readonly IArticleAvailabilityService _availability;
    private readonly IAcademicManagementService _managements;
    private readonly IMemoryCache? _cache;

    /// <param name="cache">Opcional: invalida las semanas con conflictos de las gestiones involucradas al repartir.</param>
    public MaterialAllocationService(ApplicationDbContext context, IArticleAvailabilityService availability,
        IAcademicManagementService managements, IMemoryCache? cache = null)
    {
        _context = context;
        _availability = availability;
        _managements = managements;
        _cache = cache;
    }

    // ==================== Editor ====================

    public async Task<AllocationEditor?> GetEditorAsync(DateTime date, int articleId, CancellationToken ct = default)
    {
        var day = await LoadDayAsync(date, articleId, ct);
        if (day is null || day.Practices.Count == 0) return null;

        // La unión de los periodos de las prácticas del día, con Id, Order y franja.
        var unionOrders = day.Practices
            .SelectMany(p => day.AllowedPeriodIds[p.Id])
            .Select(id => day.PeriodById[id].Order)
            .Distinct()
            .OrderBy(o => o)
            .ToList();

        var practices = day.Practices.Select(p =>
        {
            var rows = day.Rows.GetValueOrDefault(p.Id) ?? [];
            var allowedOrders = day.AllowedPeriodIds[p.Id].Select(id => day.PeriodById[id].Order).OrderBy(o => o).ToList();
            return new AllocationPractice(
                p.Id,
                day.Management.GetValueOrDefault(p.Id),
                day.Codes.GetValueOrDefault(p.Id) ?? L3Codes.Format(p.Id),
                p.GroupName,
                p.LaboratoryCode,
                p.TimeText,
                PlanningStatus.Label(p.Status),
                day.Requested.GetValueOrDefault(p.Id),
                rows.Count > 0,
                allowedOrders,
                ValuesOf(p.Id, day, rows));
        }).ToList();

        return new AllocationEditor(
            day.Date, articleId, day.ArticleCode, day.ArticleName, day.Unit, QuantityRules.Step(day.Unit),
            day.Stock, unionOrders.Select(o => day.PeriodByOrder[o]).ToList(), practices,
            day.Rows.Values.Any(r => r.Count > 0),
            day.Writable,
            day.Writable ? null : PlanningContextLoader.ReadOnlyMessage);
    }

    /// <summary>Valor vigente por periodo: el reparto si la práctica tiene filas; lo pedido en cada periodo permitido si no.</summary>
    private static List<AllocationValue> ValuesOf(int planningId, DayArticle day, IReadOnlyList<AllocationValue> rows)
    {
        if (rows.Count > 0) return [.. rows.OrderBy(r => r.Order)];
        var requested = day.Requested.GetValueOrDefault(planningId);
        return day.AllowedPeriodIds[planningId]
            .Select(id => day.PeriodById[id])
            .OrderBy(p => p.Order)
            .Select(p => new AllocationValue(p.Id, p.Order, p.Start, p.End, requested))
            .ToList();
    }

    // ==================== Guardar ====================

    public async Task<ConflictResolutionResult> SaveAsync(DateTime date, int articleId, IReadOnlyList<AllocationCellInput> cells, CancellationToken ct = default)
    {
        if (cells.Count == 0)
            return new(false, "Indique cuántas unidades recibe cada práctica en cada periodo.");

        var day = await LoadDayAsync(date, articleId, ct);
        if (day is null || day.Practices.Count == 0)
            return new(false, "Ese día ninguna práctica pide el artículo: vuelve a abrir el reparto.");
        if (!day.Writable)
            return new(false, PlanningContextLoader.ReadOnlyMessage);
        if (day.Stock.Available is not decimal stock)
            return new(false, $"{day.ArticleName} no tiene stock registrado: no se puede repartir.");

        // Las celdas cubren EXACTAMENTE las prácticas del día que piden el artículo.
        var dayIds = day.Practices.Select(p => p.Id).ToHashSet();
        var cellIds = cells.Select(c => c.PlanningId).ToHashSet();
        if (!cellIds.SetEquals(dayIds))
            return new(false, "La lista de prácticas cambió; vuelve a abrir el reparto.");

        if (cells.GroupBy(c => (c.PlanningId, c.ClassPeriodId)).Any(g => g.Count() > 1))
            return new(false, "Hay un periodo repetido para una práctica; vuelve a abrir el reparto.");

        foreach (var cell in cells)
        {
            // Cada celda corresponde a un periodo permitido de su práctica.
            if (!day.AllowedPeriodIds[cell.PlanningId].Contains(cell.ClassPeriodId))
            {
                var period = day.PeriodById.GetValueOrDefault(cell.ClassPeriodId);
                return new(false, period is null
                    ? "El periodo elegido no existe en el catálogo; vuelve a abrir el reparto."
                    : $"El periodo P{period.Order} ({period.Label}) no cruza el horario de {day.Codes.GetValueOrDefault(cell.PlanningId) ?? "la práctica"}.");
            }

            var pedido = day.Requested[cell.PlanningId];
            if (cell.Quantity < 0 || cell.Quantity > pedido)
                return new(false, $"La cantidad de {day.Codes.GetValueOrDefault(cell.PlanningId) ?? "la práctica"} debe estar entre 0 y {pedido.ToString("0.##", Cultura)}.");
            if (decimal.Round(cell.Quantity, 2) != cell.Quantity)
                return new(false, "Las cantidades del reparto admiten hasta 2 decimales.");
            var quantityError = QuantityRules.Validate(cell.Quantity, day.Unit, day.ArticleName);
            if (quantityError != null)
                return new(false, quantityError);
        }

        // Total por periodo ≤ stock disponible.
        foreach (var group in cells.GroupBy(c => c.ClassPeriodId).OrderBy(g => day.PeriodById[g.Key].Order))
        {
            var total = group.Sum(c => c.Quantity);
            if (total > stock)
            {
                var period = day.PeriodById[group.Key];
                return new(false, $"En P{period.Order} ({period.Label}) asignaste {total.ToString("0.##", Cultura)} y hay {stock.ToString("0.##", Cultura)}.");
            }
        }

        // 1. Borrado lógico de las filas activas anteriores de esas prácticas y ese artículo.
        await SoftDeleteActiveRowsAsync(dayIds, articleId, ct);

        // 2. Inserción de las nuevas (también las celdas en 0: en ese periodo no le toca).
        foreach (var cell in cells)
            _context.MaterialAllocations.Add(new MaterialAllocation
            {
                PlanningId = cell.PlanningId,
                ArticleId = articleId,
                ClassPeriodId = cell.ClassPeriodId,
                Quantity = cell.Quantity
            });

        // 3. Avisos solo a las prácticas cuyo reparto quedó por debajo de lo pedido en algún periodo.
        await TeacherNotifier.AddAsync(_context, BuildSaveNotices(day, cells), ct);

        // 4. SaveChanges: filas y avisos confirman juntos.
        await _context.SaveChangesAsync(ct);
        _context.ChangeTracker.Clear();

        // 5. Invalidación de las semanas con conflictos de las gestiones involucradas.
        InvalidateConflictWeeks(dayIds.Select(id => day.Management[id]));

        return new(true, $"Reparto de {day.ArticleName} guardado para el {day.Date.ToString("dd/MM/yyyy", Cultura)}.");
    }

    // ==================== Quitar ====================

    public async Task<ConflictResolutionResult> ClearAsync(DateTime date, int articleId, CancellationToken ct = default)
    {
        var day = await LoadDayAsync(date, articleId, ct);
        if (day is null || day.Practices.Count == 0)
            return new(false, "Ese día ninguna práctica pide el artículo.");
        if (!day.Writable)
            return new(false, PlanningContextLoader.ReadOnlyMessage);

        var dayIds = day.Practices.Select(p => p.Id).ToHashSet();
        var removed = await SoftDeleteActiveRowsAsync(dayIds, articleId, ct);
        if (removed == 0)
            return new(true, "No había reparto vigente para quitar.");

        // Aviso a quienes tenían reducción: vuelve a lo pedido.
        var notices = new List<TeacherNotice>();
        foreach (var planningId in day.Practices.Select(p => p.Id))
        {
            var requested = day.Requested.GetValueOrDefault(planningId);
            if (!HasReduction(planningId, day)) continue;
            notices.Add(new TeacherNotice(
                day.Teacher[planningId], planningId, day.Management[planningId], "Reparto de material",
                $"Se quitó el reparto de {day.ArticleName} en {day.Codes.GetValueOrDefault(planningId)}: vuelve a lo pedido ({requested.ToString("0.##", Cultura)}).",
                "fas fa-undo text-warning"));
        }
        await TeacherNotifier.AddAsync(_context, notices, ct);

        await _context.SaveChangesAsync(ct);
        _context.ChangeTracker.Clear();

        InvalidateConflictWeeks(dayIds.Select(id => day.Management[id]));

        return new(true, $"Se quitó el reparto de {day.ArticleName} del {day.Date.ToString("dd/MM/yyyy", Cultura)}.");
    }

    // ==================== Compartido ====================

    /// <summary>Todos los datos del día: demanda, prácticas del panel, pedido, filas activas, periodos y permisos.</summary>
    private sealed record DayArticle(
        DateTime Date,
        string ArticleCode,
        string ArticleName,
        string? Unit,
        ArticleStockInfo Stock,
        IReadOnlyList<WeekPractice> Practices,
        Dictionary<int, decimal> Requested,
        Dictionary<int, List<AllocationValue>> Rows,
        Dictionary<int, int> Management,
        Dictionary<int, int> Teacher,
        Dictionary<int, string> Codes,
        Dictionary<int, List<int>> AllowedPeriodIds,
        Dictionary<int, AllocationPeriod> PeriodById,
        Dictionary<int, AllocationPeriod> PeriodByOrder,
        bool Writable);

    private async Task<DayArticle?> LoadDayAsync(DateTime date, int articleId, CancellationToken ct)
    {
        var day = await _availability.GetArticleDayAsync(date.Date, articleId);
        if (day is null) return null;

        var planningIds = day.Demand.Practices.Select(p => p.PracticeId).Distinct().ToList();

        // Lo pedido por el docente (varias líneas del mismo artículo se suman): el reparto no lo toca.
        var requested = planningIds.Count == 0 ? new Dictionary<int, decimal>() : await _context.PlanningRequirements.AsNoTracking()
            .Where(r => planningIds.Contains(r.PlanningId) && r.ArticleId == articleId && r.RequestedQuantity > 0)
            .GroupBy(r => r.PlanningId)
            .Select(g => new { g.Key, Total = g.Sum(x => x.RequestedQuantity!.Value) })
            .ToDictionaryAsync(x => x.Key, x => x.Total, ct);

        // Repartos activos de esas prácticas para el artículo, con el periodo completo.
        var rows = planningIds.Count == 0 ? [] : await _context.MaterialAllocations.AsNoTracking()
            .Where(a => planningIds.Contains(a.PlanningId) && a.ArticleId == articleId && !a.IsDeleted)
            .Select(a => new { a.PlanningId, a.ClassPeriodId, a.ClassPeriod!.Order, a.ClassPeriod.StartTime, a.ClassPeriod.EndTime, a.Quantity })
            .ToListAsync(ct);
        var rowsByPlanning = rows
            .GroupBy(r => r.PlanningId)
            .ToDictionary(
                g => g.Key,
                g => g.OrderBy(r => r.Order)
                    .Select(r => new AllocationValue(r.ClassPeriodId, r.Order, r.StartTime, r.EndTime, r.Quantity))
                    .ToList());

        // Datos reales de las planificaciones (gestión, docente y código visible).
        var info = planningIds.Count == 0 ? [] : await _context.Plannings.AsNoTracking()
            .Where(p => planningIds.Contains(p.Id))
            .Select(p => new { p.Id, p.ManagementId, p.TeacherPersonId, p.Code })
            .ToListAsync(ct);
        var management = info.ToDictionary(x => x.Id, x => x.ManagementId);
        var teacher = info.ToDictionary(x => x.Id, x => x.TeacherPersonId);
        var codes = info.ToDictionary(x => x.Id, x => L3Codes.Format(x.Id, x.Code));

        var article = await _context.Articles.AsNoTracking()
            .Where(a => a.Id == articleId)
            .Select(a => new { a.Code, a.Name, Unit = a.MeasurementUnit != null ? a.MeasurementUnit.Name : a.UnitOfMeasure })
            .FirstOrDefaultAsync(ct);
        if (article is null) return null;

        var stock = (await _availability.GetStockAsync([articleId], null)).GetValueOrDefault(articleId)
            ?? ArticleStockInfo.NotRegistered(articleId);

        // Catálogo de periodos y periodos permitidos por práctica (cruzan su horario; todos si no tiene).
        var periods = await _context.ClassPeriods.AsNoTracking()
            .OrderBy(p => p.Order)
            .Select(p => new AllocationPeriod(p.Id, p.Order, p.StartTime, p.EndTime))
            .ToListAsync(ct);
        var periodById = periods.ToDictionary(p => p.Id);
        var periodByOrder = periods.ToDictionary(p => p.Order);
        var allowed = new Dictionary<int, List<int>>();
        foreach (var p in day.Practices)
            allowed[p.Id] = !p.StartTime.HasValue
                ? periods.Select(x => x.Id).ToList()
                : periods.Where(x => p.StartTime < x.End && (p.EndTime ?? p.StartTime) > x.Start).Select(x => x.Id).ToList();

        // Gestión escribible: todas las prácticas del reparto deben poder modificarse.
        var writable = true;
        foreach (var id in planningIds)
            writable &= await PlanningContextLoader.IsWritableAsync(_managements, id);

        return new DayArticle(
            day.Demand.Date, article.Code, article.Name, article.Unit, stock,
            day.Practices, requested, rowsByPlanning, management, teacher, codes,
            allowed, periodById, periodByOrder, writable);
    }

    /// <summary>Filas activas con borrado lógico (IsDeleted + DeletedDate); devuelve cuántas se marcaron.</summary>
    private async Task<int> SoftDeleteActiveRowsAsync(HashSet<int> planningIds, int articleId, CancellationToken ct)
    {
        var previous = await _context.MaterialAllocations.AsTracking()
            .Where(a => planningIds.Contains(a.PlanningId) && a.ArticleId == articleId && !a.IsDeleted)
            .ToListAsync(ct);
        var now = DateTime.UtcNow;
        foreach (var row in previous)
        {
            row.IsDeleted = true;
            row.DeletedDate = now;
        }
        return previous.Count;
    }

    /// <summary>
    /// Avisos «Reparto de material» solo a las prácticas cuyo reparto quedó por debajo de lo pedido en algún
    /// periodo: «Reparto de {Artículo} en {CÓDIGO}: {N} de 07:35 a 09:25; 0 de 09:25 a 11:15 (pediste {M})».
    /// </summary>
    private static List<TeacherNotice> BuildSaveNotices(DayArticle day, IReadOnlyList<AllocationCellInput> cells)
    {
        var byPlanning = cells.GroupBy(c => c.PlanningId)
            .ToDictionary(g => g.Key, g => g.ToDictionary(c => c.ClassPeriodId, c => c.Quantity));

        var notices = new List<TeacherNotice>();
        foreach (var planningId in day.Practices.Select(p => p.Id))
        {
            var requested = day.Requested.GetValueOrDefault(planningId);
            var sent = byPlanning.GetValueOrDefault(planningId) ?? [];
            // Valor efectivo por periodo permitido: la celda enviada, o 0 si falta (en ese periodo no le toca).
            var values = day.AllowedPeriodIds[planningId]
                .Select(id => day.PeriodById[id])
                .OrderBy(p => p.Order)
                .Select(p => (p.Order, p.Start, p.End, Quantity: sent.GetValueOrDefault(p.Id)))
                .ToList();
            if (!values.Any(v => v.Quantity < requested)) continue;   // ninguna reducción: no se avisa

            var runs = MaterialAllocationWindows.RunsText(values);
            notices.Add(new TeacherNotice(
                day.Teacher[planningId], planningId, day.Management[planningId], "Reparto de material",
                $"Reparto de {day.ArticleName} en {day.Codes.GetValueOrDefault(planningId)}: {runs} (pediste {requested.ToString("0.##", Cultura)})",
                "fas fa-boxes text-info"));
        }
        return notices;
    }

    /// <summary>La práctica tenía reducción: algún periodo permitido sin fila, o con fila por debajo de lo pedido.</summary>
    private static bool HasReduction(int planningId, DayArticle day)
    {
        var rows = day.Rows.GetValueOrDefault(planningId) ?? [];
        if (rows.Count == 0) return false;
        var requested = day.Requested.GetValueOrDefault(planningId);
        return rows.Any(r => r.Quantity < requested) || rows.Count < day.AllowedPeriodIds[planningId].Count;
    }

    private void InvalidateConflictWeeks(IEnumerable<int> managementIds)
    {
        if (_cache is null) return;
        foreach (var managementId in managementIds.Distinct())
            ConflictGridService.InvalidateWeeks(_cache, managementId);
    }
}
