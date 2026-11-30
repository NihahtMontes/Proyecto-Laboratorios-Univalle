using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Proyecto_Laboratorios_Univalle.Data;
using Proyecto_Laboratorios_Univalle.Helpers;
using Proyecto_Laboratorios_Univalle.Models;
using Proyecto_Laboratorios_Univalle.Pages.LaboratoryOperations;
using Proyecto_Laboratorios_Univalle.Services.Reporting;
using Proyecto_Laboratorios_Univalle.Services.TeacherRequests;

namespace Proyecto_Laboratorios_Univalle.Pages.Docente;

/// <summary>Detalle de una solicitud/práctica del docente: estado, seguimiento, material (pedido vs aprobado) y acciones.</summary>
public class SolicitudModel : TeacherPageBase
{
    private readonly IL3FormBuilder _l3Form;
    private readonly Services.IReportService _reports;

    public SolicitudModel(ApplicationDbContext db, ITeacherRequestService requests, IL3FormBuilder l3Form,
        Services.IReportService reports) : base(db, requests)
    {
        _l3Form = l3Form;
        _reports = reports;
    }

    /// <summary>Reprogramaciones y reposiciones de esta práctica (origen → destino), del L-9.</summary>
    public IReadOnlyList<Services.L9MovementStep> Movements { get; private set; } = [];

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
    /// <summary>El L-3 (FORM L3.3) se baja en cualquier estado salvo rechazada o retirada; si no está aprobada lleva un aviso.</summary>
    public bool CanPrint => Row.Status is not (PlanningStatus.Rejected or PlanningStatus.Cancelled);

    /// <summary>La práctica pidió alguna vez un cambio de material: se ofrece el L-3 propuesto por el último pedido.</summary>
    public bool HasMaterialChange => History.Any(h => h.Action == PlanningReviewAction.MaterialChangeRequested);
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

    /// <summary>L-3 oficial (FORM L3.3) de la práctica propia, en PDF.</summary>
    public async Task<IActionResult> OnGetL3Async(int id)
    {
        if (!await LoadAsync(id))
        {
            TempData.Error("La solicitud no existe.");
            return RedirectToPage("./Solicitudes");
        }
        if (!CanPrint)
        {
            TempData.Warning("El L-3 no está disponible para una solicitud rechazada o retirada.");
            return RedirectToPage(new { id });
        }
        var data = await _l3Form.BuildForPlanningAsync(id);
        if (data == null)
        {
            TempData.Error("La solicitud no existe.");
            return RedirectToPage("./Solicitudes");
        }
        return File(_l3Form.Render(data), "application/pdf", $"L3_{data.Code}.pdf");
    }

    /// <summary>L-3 propuesto por el último pedido de cambio de material de la práctica propia, en PDF.</summary>
    public async Task<IActionResult> OnGetL3CambioAsync(int id)
    {
        if (!await LoadAsync(id))
        {
            TempData.Error("La solicitud no existe.");
            return RedirectToPage("./Solicitudes");
        }
        var data = await _l3Form.BuildForMaterialChangeAsync(id);
        if (data == null)
        {
            TempData.Warning("Esta práctica no tiene pedidos de cambio de material.");
            return RedirectToPage(new { id });
        }
        return File(_l3Form.Render(data), "application/pdf", $"L3_cambio_{data.Code}.pdf");
    }

    /// <summary>Enlace viejo «Ficha PDF» (marcadores o avisos guardados): ahora entrega el L-3 oficial.</summary>
    public Task<IActionResult> OnGetFichaAsync(int id) => OnGetL3Async(id);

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
        Movements = await _reports.GetMovementHistoryAsync(id);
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
