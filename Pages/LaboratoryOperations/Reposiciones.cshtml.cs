using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Proyecto_Laboratorios_Univalle.Data;
using Proyecto_Laboratorios_Univalle.Helpers;
using Proyecto_Laboratorios_Univalle.Models;
using Proyecto_Laboratorios_Univalle.Models.Enums;
using Proyecto_Laboratorios_Univalle.Services;

namespace Proyecto_Laboratorios_Univalle.Pages.LaboratoryOperations;

/// <summary>Bandeja y avance de reposiciones de días suspendidos; Supervisor/Admin/SuperAdmin pueden trasladar bloques.</summary>
[Authorize(Roles = AuthorizationHelper.ManagementRoles)]
public class ReposicionesModel : PageModel
{
    private static readonly string[] ManagerRoles = AuthorizationHelper.ManagementRoles
        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private readonly ApplicationDbContext _context;
    private readonly IAcademicManagementService _managements;
    private readonly IConflictGridService _conflicts;

    public ReposicionesModel(ApplicationDbContext context, IAcademicManagementService managements, IConflictGridService conflicts)
    {
        _context = context;
        _managements = managements;
        _conflicts = conflicts;
    }

    [BindProperty(SupportsGet = true)] public int? ManagementId { get; set; }
    [BindProperty(SupportsGet = true)] public int? RecoveryId { get; set; }
    /// <summary>Filtro por categoría del motivo (una de DayRecoveryReasonCategories.All; vacío = todas).</summary>
    [BindProperty(SupportsGet = true)] public string? Category { get; set; }
    /// <summary>Categorías con al menos una reposición en la gestión, con su cantidad.</summary>
    public IReadOnlyList<(string Name, int Count)> CategoryCounts { get; private set; } = [];
    public int TotalRecoveries { get; private set; }
    public AcademicManagementSummary? Management { get; private set; }
    public IReadOnlyList<AcademicManagementSummary> Managements { get; private set; } = [];
    public bool CanRecover => ManagerRoles.Any(User.IsInRole) && Management?.IsEditable == true;
    public IReadOnlyList<RecoveryRow> Recoveries { get; private set; } = [];
    public RecoveryRow? Selected { get; private set; }
    public IReadOnlyList<PendingGroup> Groups { get; private set; } = [];
    /// <summary>Bloques ya repuestos de la reposición seleccionada (desde Reschedulings).</summary>
    public IReadOnlyList<RescheduledRow> RescheduledRows { get; private set; } = [];

    public sealed record RecoveryRow(int Id, DateTime Date, string Reason, DayRecoveryStatus Status, int Pending, int Recovered, string? Category = null)
    {
        public int Total => Pending + Recovered;
    }
    /// <summary>Línea de material de un bloque (artículo, cantidad pedida y unidad).</summary>
    public sealed record MaterialLine(string Article, decimal Quantity, string? Unit);
    /// <summary>
    /// Bloque pendiente de reponer con su material: <paramref name="DeliveredCode"/> es la salida L-3 del origen que
    /// sigue abierta (material con el docente), o null.
    /// </summary>
    public sealed record PendingPlanning(int Id, string Code, string Name, string Subject, string Group,
        string Teacher, int PeriodCount, string Periods, string PreviousStatus,
        IReadOnlyList<MaterialLine>? Material = null, string? DeliveredCode = null)
    {
        public IReadOnlyList<MaterialLine> Lines => Material ?? [];
        public decimal Units => Lines.Sum(l => l.Quantity);
    }
    public sealed record PendingGroup(string Laboratory, IReadOnlyList<PendingPlanning> Plannings);
    /// <summary>
    /// Bloque ya repuesto: <paramref name="Issues"/> son los conflictos de material del destino en la fecha nueva,
    /// <paramref name="NoStockCount"/> los artículos sin stock registrado y <paramref name="L3Status"/> el estado de su L-3.
    /// </summary>
    public sealed record RescheduledRow(int PlanningId, string Code, string Subject, string Group,
        DateTime Date, string Periods, string Laboratory, string Reason,
        int DestinationPlanningId = 0, string? DestinationCode = null,
        IReadOnlyList<PlanningConflictTag>? Issues = null, int NoStockCount = 0, string L3Status = "Por entregar")
    {
        public IReadOnlyList<PlanningConflictTag> MaterialIssues => Issues ?? [];
    }

    public async Task<IActionResult> OnGetAsync()
    {
        Managements = await _managements.ListAsync();
        Management = await _managements.ResolveAsync(ManagementId);
        ManagementId = Management?.Id;
        if (Management == null) return Page();

        var recoveries = await _context.DayRecoveries.AsNoTracking()
            .Where(r => r.ManagementId == Management.Id)
            .OrderByDescending(r => r.Date)
            .Select(r => new { r.Id, r.Date, r.Reason, r.Status, r.ReasonCategory })
            .ToListAsync();
        var pendingDates = await _context.Plannings.AsNoTracking()
            .Where(p => p.ManagementId == Management.Id && p.Status == PlanningStatus.PendingRecovery)
            .Select(p => p.ScheduledDate).ToListAsync();
        var pending = pendingDates.GroupBy(d => d.Date).ToDictionary(g => g.Key, g => g.Count());
        var moved = await _context.Reschedulings.AsNoTracking()
            .Where(r => r.DayRecoveryId != null && r.DayRecovery!.ManagementId == Management.Id)
            .GroupBy(r => r.DayRecoveryId!.Value)
            .Select(g => new { Id = g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Id, g => g.Count);

        const string noCategory = "Sin categoría";
        TotalRecoveries = recoveries.Count;
        CategoryCounts = recoveries.GroupBy(r => r.ReasonCategory ?? noCategory)
            .Select(g => (Name: g.Key, Count: g.Count()))
            .OrderBy(c => c.Name == noCategory ? 1 : 0).ThenBy(c => c.Name).ToList();
        if (!string.IsNullOrWhiteSpace(Category) && CategoryCounts.All(c => c.Name != Category))
            Category = null;
        Recoveries = recoveries
            .Where(r => string.IsNullOrWhiteSpace(Category) || (r.ReasonCategory ?? noCategory) == Category)
            .Select(r => new RecoveryRow(r.Id, r.Date, r.Reason, r.Status,
                pending.GetValueOrDefault(r.Date.Date), moved.GetValueOrDefault(r.Id), r.ReasonCategory)).ToList();
        Selected = Recoveries.FirstOrDefault(r => r.Id == RecoveryId)
            ?? Recoveries.FirstOrDefault(r => r.Status == DayRecoveryStatus.InProgress)
            ?? Recoveries.FirstOrDefault();
        if (Selected == null) return Page();

        var from = Selected.Date.Date;
        var to = from.AddDays(1);

        // Lo ya repuesto de esta reposición: cada Rescheduling apunta al bloque destino aplicado.
        var rescheduled = await _context.Reschedulings.AsNoTracking()
            .Where(x => x.DayRecoveryId == Selected.Id)
            .OrderBy(x => x.DestinationLaboratory!.Code).ThenBy(x => x.DestinationDate).ThenBy(x => x.DestinationStartPeriod!.Order)
            .Select(x => new
            {
                x.OriginPlanningId,
                OriginCode = x.OriginPlanning != null ? x.OriginPlanning.Code : null,
                x.DestinationPlanningId,
                DestinationCode = x.DestinationPlanning.Code,
                x.DestinationDate,
                StartOrder = x.DestinationStartPeriod != null ? (int?)x.DestinationStartPeriod.Order : null,
                x.DestinationPeriodCount,
                Laboratory = x.DestinationLaboratory != null
                    ? x.DestinationLaboratory.Code + " · " + x.DestinationLaboratory.Name : "Sin laboratorio",
                Subject = x.DestinationPlanning.Subject != null
                    ? x.DestinationPlanning.Subject.Name : x.DestinationPlanning.PracticeName,
                Group = x.DestinationPlanning.GroupName,
                x.Reason
            })
            .ToListAsync();
        // Material del destino en la fecha nueva: etiquetas de conflicto de esas semanas y estado de su L-3.
        var destinationIds = rescheduled.Select(x => x.DestinationPlanningId).Distinct().ToList();
        var mondays = rescheduled.Select(x => x.DestinationDate.Date.AddDays(-(((int)x.DestinationDate.DayOfWeek + 6) % 7)))
            .Distinct().ToList();
        var tags = mondays.Count == 0
            ? new Dictionary<int, IReadOnlyList<PlanningConflictTag>>()
            : await _conflicts.GetPlanningTagsAsync(mondays);
        var destinationL3 = await DepartureStatusAsync(destinationIds);
        RescheduledRows = rescheduled.Select(x =>
        {
            var own = tags.GetValueOrDefault(x.DestinationPlanningId) ?? [];
            var issues = own.Where(t => t.Involved && t.Kind != ConflictKind.NoStock && t.Kind != ConflictKind.None)
                .GroupBy(t => t.Key).Select(g => g.First()).ToList();
            var noStock = own.Where(t => t.Kind == ConflictKind.NoStock).Select(t => t.ArticleId).Distinct().Count();
            var l3 = destinationL3.GetValueOrDefault(x.DestinationPlanningId);
            return new RescheduledRow(x.OriginPlanningId, L3Codes.Format(x.OriginPlanningId, x.OriginCode),
                x.Subject ?? "Sin materia", x.Group ?? "—", x.DestinationDate.Date,
                x.StartOrder is int order && x.DestinationPeriodCount > 0
                    ? PlanningSlot.PeriodsText(order, x.DestinationPeriodCount) : "Sin periodos",
                x.Laboratory, x.Reason, x.DestinationPlanningId, L3Codes.Format(x.DestinationPlanningId, x.DestinationCode),
                issues, noStock,
                l3 == null ? "Por entregar" : l3.Value.Status is LoanStatus.Returned ? "Devuelto" : "Entregado");
        }).ToList();

        if (Selected.Pending == 0) return Page();

        var rows = await _context.Plannings.AsNoTracking()
            .Where(p => p.ManagementId == Management.Id && p.Status == PlanningStatus.PendingRecovery
                && p.ScheduledDate >= from && p.ScheduledDate < to)
            .OrderBy(p => p.Laboratory!.Code).ThenBy(p => p.ScheduledDate)
            .Select(p => new
            {
                p.Id, p.Code, p.PracticeName, p.GroupName, p.TeacherPersonId, p.PeriodCount, p.StatusBeforeRecovery,
                StartOrder = p.StartPeriod != null ? (int?)p.StartPeriod.Order : null,
                Subject = p.Subject != null ? p.Subject.Name : "Sin materia",
                Laboratory = p.Laboratory != null ? p.Laboratory.Code + " · " + p.Laboratory.Name : "Sin laboratorio"
            }).ToListAsync();
        var teacherIds = rows.Select(p => p.TeacherPersonId).Distinct().ToList();
        var teachers = await _context.Interns.AsNoTracking().Where(t => teacherIds.Contains(t.Id))
            .ToDictionaryAsync(t => t.Id, t => t.Name);

        // Material de cada bloque (una consulta para todos) y si su L-3 ya se entregó y sigue abierto.
        var planningIds = rows.Select(p => p.Id).ToList();
        var material = (await _context.PlanningRequirements.AsNoTracking()
                .Where(r => planningIds.Contains(r.PlanningId))
                .Select(r => new
                {
                    r.PlanningId,
                    Article = r.Article != null ? r.Article.Name : "Artículo",
                    Unit = r.Article != null ? (r.Article.MeasurementUnit != null ? r.Article.MeasurementUnit.Name : r.Article.UnitOfMeasure) : null,
                    Quantity = r.RequestedQuantity ?? r.ExpectedQuantity
                })
                .ToListAsync())
            .Where(r => r.Quantity > 0)
            .GroupBy(r => r.PlanningId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<MaterialLine>)g
                .GroupBy(r => (r.Article, r.Unit))
                .Select(a => new MaterialLine(a.Key.Article, a.Sum(r => r.Quantity), a.Key.Unit))
                .OrderBy(l => l.Article).ToList());
        var originL3 = await DepartureStatusAsync(planningIds);

        Groups = rows.GroupBy(p => p.Laboratory).Select(g => new PendingGroup(g.Key, g.Select(p =>
        {
            var l3 = originL3.GetValueOrDefault(p.Id);
            return new PendingPlanning(p.Id, L3Codes.Format(p.Id, p.Code), p.PracticeName, p.Subject,
                p.GroupName ?? "—", teachers.GetValueOrDefault(p.TeacherPersonId, "—"), p.PeriodCount ?? 0,
                p.StartOrder is int order && p.PeriodCount is int count
                    ? PlanningSlot.PeriodsText(order, count) : "Sin periodos",
                PlanningStatus.Label(p.StatusBeforeRecovery ?? PlanningStatus.PendingRecovery),
                material.GetValueOrDefault(p.Id),
                l3 is { Status: LoanStatus.Active or LoanStatus.Overdue } ? l3.Value.Code : null);
        }).ToList())).ToList();
        return Page();
    }

    /// <summary>Salida L-3 más reciente no anulada de cada planificación (código y estado), sin N+1.</summary>
    private async Task<Dictionary<int, (string Code, LoanStatus Status)?>> DepartureStatusAsync(IReadOnlyCollection<int> planningIds)
    {
        if (planningIds.Count == 0) return [];
        var departures = await _context.Departures.AsNoTracking()
            .Where(d => d.PlanningId != null && planningIds.Contains(d.PlanningId.Value) && d.Status != LoanStatus.Cancelled)
            .Select(d => new { PlanningId = d.PlanningId!.Value, d.Id, d.Code, d.Status })
            .ToListAsync();
        return departures.GroupBy(d => d.PlanningId)
            .ToDictionary(g => g.Key, g =>
            {
                var last = g.OrderByDescending(d => d.Id).First();
                return ((string Code, LoanStatus Status)?)(last.Code ?? $"SAL-{last.Id:00000}", last.Status);
            });
    }
}
