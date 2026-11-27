using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Proyecto_Laboratorios_Univalle.Data;
using Proyecto_Laboratorios_Univalle.Helpers;
using Proyecto_Laboratorios_Univalle.Models;
using Proyecto_Laboratorios_Univalle.Pages.LaboratoryOperations;
using Proyecto_Laboratorios_Univalle.Services.TeacherRequests;

namespace Proyecto_Laboratorios_Univalle.Pages.Docente;

/// <summary>Detalle de una solicitud/práctica del docente: estado, seguimiento, material (pedido vs aprobado) y acciones.</summary>
public class SolicitudModel : TeacherPageBase
{
    public SolicitudModel(ApplicationDbContext db, ITeacherRequestService requests) : base(db, requests) { }

    public TeacherPlanningRow Row { get; private set; } = null!;
    public int? Students { get; private set; }
    public string? Observations { get; private set; }
    public IReadOnlyList<RequestLineView> Lines { get; private set; } = [];
    public IReadOnlyList<ReviewEventView> History { get; private set; } = [];
    public bool JustSent { get; private set; }
    public bool HasDeparture { get; private set; }
    public int IncidentCount { get; private set; }

    /// <summary>Línea del reparto de material que la Inge decidió para esta práctica (vacío si no hay reparto).</summary>
    public sealed record AllocationLine(string ArticleName, string? Unit, decimal Requested, string RunsText);

    /// <summary>Reparto de material vigente de la práctica, por artículo (Entrega 3 del 27/11/2026).</summary>
    public IReadOnlyList<AllocationLine> Allocations { get; private set; } = [];

    /// <summary>Si el docente puede pedir un cambio de material (L-3) sobre esta práctica aprobada.</summary>
    public MaterialChangeEligibility? ChangeEligibility { get; private set; }

    /// <summary>Pedido de cambio de material pendiente de revisión (null si no hay).</summary>
    public PendingMaterialChangeView? PendingChange { get; private set; }

    public bool CanEdit => Row.Status == PlanningStatus.Observed && Window.IsOpen;
    public bool CanWithdraw => PlanningStatus.PendingReview.Contains(Row.Status);
    public bool CanPrint => Row.Status is PlanningStatus.Approved or PlanningStatus.Finalized;
    public string Code => L3Codes.Format(Row.Id, Row.Code);

    public async Task<IActionResult> OnGetAsync(int id, bool sent = false)
    {
        if (!await LoadAsync(id))
        {
            TempData.Error("La solicitud no existe.");
            return RedirectToPage("./Solicitudes");
        }
        JustSent = sent;
        return Page();
    }

    public async Task<IActionResult> OnPostWithdrawAsync(int id, string? reason)
    {
        var result = await Requests.WithdrawAsync(Teacher, id, reason);
        if (result.Ok) TempData.Success(result.Message); else TempData.Error(result.Message);
        return RedirectToPage(new { id });
    }

    /// <summary>El docente retira su pedido de cambio de material pendiente; la práctica sigue aprobada.</summary>
    public async Task<IActionResult> OnPostWithdrawChangeAsync(int id)
    {
        var result = await Requests.WithdrawMaterialChangeAsync(Teacher, id);
        if (result.Ok) TempData.Success(result.Message); else TempData.Error(result.Message);
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnGetFichaAsync(int id)
    {
        if (!await LoadAsync(id) || !CanPrint)
        {
            TempData.Warning("La ficha está disponible cuando la práctica está aprobada.");
            return RedirectToPage(new { id });
        }
        var approval = History.LastOrDefault(h => h.Action is PlanningReviewAction.Approved or PlanningReviewAction.ApprovedWithChanges);
        var pdf = PracticeSheetPdf.Generate(new PracticeSheet(
            Code, TeacherStatus.Text(Row.Status), Row.Practice, Row.Subject ?? "—", Row.Group ?? "—", Teacher.Name, Students,
            Row.Date, Row.TimeText, Row.PeriodsText, $"{Row.LabCode} · {Row.LabName}", Observations, Lines,
            approval?.UserName, approval == null ? null : BoliviaTime.ToLocal(approval.Date)));
        return File(pdf, "application/pdf", $"Ficha_{Code}.pdf");
    }

    private async Task<bool> LoadAsync(int id)
    {
        var row = await Project(Mine().Where(p => p.Id == id)).FirstOrDefaultAsync();
        if (row == null) return false;
        Row = row;
        var extra = await Mine().Where(p => p.Id == id)
            .Select(p => new
            {
                Students = p.StudentCount ?? (p.PracticeSchedule != null ? p.PracticeSchedule.StudentCount : null),
                p.Observations,
                HasDeparture = p.Departures.Any(),
                Incidents = p.Incidents.Count
            })
            .FirstAsync();
        Students = extra.Students;
        Observations = extra.Observations;
        HasDeparture = extra.HasDeparture;
        IncidentCount = extra.Incidents;
        Lines = await Requests.GetLinesAsync(id);
        History = await Requests.GetHistoryAsync(id);
        ChangeEligibility = await Requests.CanRequestMaterialChangeAsync(Teacher, id);
        PendingChange = await Requests.GetPendingMaterialChangeAsync(id);
        Allocations = await LoadAllocationsAsync(id);
        return true;
    }

    /// <summary>
    /// Reparto vigente por artículo: «2 de 07:35 a 09:25; 0 de 09:25 a 11:15», con lo pedido por el docente.
    /// La práctica ya se validó como propia en <see cref="LoadAsync"/>.
    /// </summary>
    private async Task<IReadOnlyList<AllocationLine>> LoadAllocationsAsync(int planningId)
    {
        var rows = await Db.MaterialAllocations.AsNoTracking()
            .Where(a => a.PlanningId == planningId && !a.IsDeleted)
            .Select(a => new
            {
                a.ArticleId,
                ArticleName = a.Article != null ? a.Article.Name : null,
                Unit = a.Article != null ? (a.Article.MeasurementUnit != null ? a.Article.MeasurementUnit.Name : a.Article.UnitOfMeasure) : null,
                a.ClassPeriod!.Order,
                a.ClassPeriod.StartTime,
                a.ClassPeriod.EndTime,
                a.Quantity
            })
            .ToListAsync();
        if (rows.Count == 0) return [];

        var articleIds = rows.Select(r => r.ArticleId).Distinct().ToList();
        var requested = await Db.PlanningRequirements.AsNoTracking()
            .Where(r => r.PlanningId == planningId && articleIds.Contains(r.ArticleId) && r.RequestedQuantity > 0)
            .GroupBy(r => r.ArticleId)
            .Select(g => new { g.Key, Total = g.Sum(x => x.RequestedQuantity!.Value) })
            .ToDictionaryAsync(x => x.Key, x => x.Total);

        return rows.GroupBy(r => r.ArticleId)
            .Select(g => new AllocationLine(
                g.First().ArticleName ?? "Artículo",
                g.First().Unit,
                requested.GetValueOrDefault(g.Key),
                Services.MaterialAllocationWindows.RunsText([.. g.Select(r => (r.Order, r.StartTime, r.EndTime, r.Quantity))])))
            .OrderBy(l => l.ArticleName)
            .ToList();
    }
}
