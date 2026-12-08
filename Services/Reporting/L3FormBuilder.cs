using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Proyecto_Laboratorios_Univalle.Data;
using Proyecto_Laboratorios_Univalle.Models;
using Proyecto_Laboratorios_Univalle.Models.Enums;
using Proyecto_Laboratorios_Univalle.Pages.LaboratoryOperations;

namespace Proyecto_Laboratorios_Univalle.Services.Reporting;

/// <summary>Arma el FORM L3.3 (solicitud de insumos) desde la planificación y lo imprime en PDF.</summary>
public interface IL3FormBuilder
{
    /// <summary>L-3 de la práctica con su material vigente; con salida, completa entregado/recibido, devolución y saldo.</summary>
    Task<L3FormData?> BuildForPlanningAsync(int planningId);

    /// <summary>L-3 propuesto por el pedido de cambio de material más reciente (null si la práctica nunca pidió uno).</summary>
    Task<L3FormData?> BuildForMaterialChangeAsync(int planningId);

    /// <summary>PDF del formulario con el escudo institucional de <c>wwwroot/images/univalle-l3.jpeg</c>.</summary>
    byte[] Render(L3FormData data);
}

public sealed class L3FormBuilder : IL3FormBuilder
{
    private static readonly CultureInfo EsBo = new("es-BO");
    private readonly ApplicationDbContext _context;
    private readonly IWebHostEnvironment _env;

    public L3FormBuilder(ApplicationDbContext context, IWebHostEnvironment env)
    {
        _context = context;
        _env = env;
    }

    public async Task<L3FormData?> BuildForPlanningAsync(int planningId)
    {
        var header = await LoadHeaderAsync(planningId);
        if (header == null) return null;
        var plan = header.Plan;

        var requirements = await LoadRequirementsAsync(planningId);

        // Salida vigente: la más reciente no anulada. Sin salida, devolución/saldo y entregado/recibido quedan en blanco.
        var departure = await _context.Departures.AsNoTracking()
            .Include(d => d.Items)
            .Include(d => d.CreatedBy)
            .Include(d => d.Borrower)
            .Where(d => d.PlanningId == planningId && d.Status != LoanStatus.Cancelled)
            .OrderByDescending(d => d.DepartureDate).ThenByDescending(d => d.Id)
            .FirstOrDefaultAsync();

        var delivered = new Dictionary<int, (decimal Returned, decimal Balance)>();
        if (departure != null)
        {
            var articleByUnit = requirements.Where(r => r.EquipmentUnitId != null)
                .GroupBy(r => r.EquipmentUnitId!.Value)
                .ToDictionary(g => g.Key, g => g.First().ArticleId);
            foreach (var item in departure.Items.Where(i => !i.IsRemoved))
            {
                int? articleId = item.ArticleId
                    ?? (item.EquipmentUnitId is int unitId && articleByUnit.TryGetValue(unitId, out var linked) ? linked : null);
                if (articleId is not int id) continue;
                var current = delivered.GetValueOrDefault(id);
                delivered[id] = (current.Returned + (item.ReturnedQuantity ?? 0), current.Balance + (item.Balance ?? 0));
            }
        }

        var notes = await LoadAllocationNotesAsync(planningId);
        // Los consumibles (misceláneos) van a su propia hoja; el resto queda en Lines.
        var grouped = requirements
            .GroupBy(r => r.ArticleId)
            .Select(g =>
            {
                var first = g.First();
                var quantity = g.Sum(r => r.Quantity);
                decimal? returned = null, balance = null;
                if (departure != null)
                {
                    var d = delivered.GetValueOrDefault(g.Key);
                    returned = d.Returned;
                    balance = d.Balance;
                }
                var line = new L3FormLine(first.Name, quantity, first.Unit, returned, balance, notes.GetValueOrDefault(g.Key));
                return (Line: line, first.IsMisc);
            })
            .Where(x => x.Line.Quantity > 0)
            .ToList();
        var lines = grouped.Where(x => !x.IsMisc).Select(x => x.Line)
            .OrderBy(l => l.Product, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        var miscLines = grouped.Where(x => x.IsMisc).Select(x => x.Line)
            .OrderBy(l => l.Product, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        var requestNumber = L3Codes.Format(plan.Id, plan.Code);
        if (departure != null) requestNumber += $" · {departure.Code ?? $"SAL-{departure.Id:00000}"}";

        var (banner, danger) = StatusBanner(plan.Status);
        return header.Data with
        {
            DeliveredBy = departure?.CreatedBy?.FullName?.Trim().ToUpper(EsBo),
            ReceivedBy = departure?.Borrower?.FullName?.Trim().ToUpper(EsBo),
            RequestNumber = requestNumber,
            Lines = lines,
            MiscLines = miscLines,
            StatusBanner = banner,
            StatusNote = StatusNoteFor(plan.Status),
            BannerIsDanger = danger
        };
    }

    /// <summary>Aclaración del banner según el estado (null si no hay banner).</summary>
    private static string? StatusNoteFor(string status) => status switch
    {
        PlanningStatus.Approved or PlanningStatus.Finalized => null,
        PlanningStatus.Requested or PlanningStatus.Observed or PlanningStatus.Planned =>
            "Este L-3 no es definitivo hasta que la práctica esté aprobada.",
        PlanningStatus.Rescheduled or PlanningStatus.Recovered or PlanningStatus.PendingRecovery =>
            "La práctica se movió de fecha: usa el L-3 de la nueva práctica.",
        _ => "Esta práctica no se realizará."
    };

    public async Task<L3FormData?> BuildForMaterialChangeAsync(int planningId)
    {
        var reviews = await _context.PlanningReviews.AsNoTracking()
            .Where(r => r.PlanningId == planningId && r.Action >= PlanningReviewAction.MaterialChangeRequested
                        && r.Action <= PlanningReviewAction.MaterialChangeWithdrawn)
            .OrderBy(r => r.CreatedDate).ThenBy(r => r.Id)
            .Select(r => new { r.Id, r.Action })
            .ToListAsync();
        var lastRequestIndex = reviews.FindLastIndex(r => r.Action == PlanningReviewAction.MaterialChangeRequested);
        if (lastRequestIndex < 0) return null;
        var request = reviews[lastRequestIndex];
        var outcome = reviews.Skip(lastRequestIndex + 1).Select(r => (PlanningReviewAction?)r.Action).FirstOrDefault();
        var outcomeText = outcome switch
        {
            PlanningReviewAction.MaterialChangeApproved => "APROBADO",
            PlanningReviewAction.MaterialChangeRejected => "RECHAZADO",
            PlanningReviewAction.MaterialChangeWithdrawn => "RETIRADO",
            _ => "PENDIENTE"
        };

        var header = await LoadHeaderAsync(planningId);
        if (header == null) return null;

        var changes = await _context.PlanningReviewLines.AsNoTracking()
            .Where(l => l.PlanningReviewId == request.Id)
            .Select(l => new { l.ArticleId, l.PreviousQuantity, l.NewQuantity })
            .ToListAsync();
        var requirements = await LoadRequirementsAsync(planningId);

        // L-3 propuesto = el vigente con las líneas del pedido aplicadas. Si ya se aprobó, el vigente ya las tiene y
        // aplicarlas otra vez no cambia nada (cada línea fija la cantidad pedida).
        var final = requirements.GroupBy(r => r.ArticleId)
            .ToDictionary(g => g.Key, g => (g.First().Name, g.First().Unit, Quantity: g.Sum(r => r.Quantity), Note: (string?)null, g.First().IsMisc));
        var missing = changes.Select(c => c.ArticleId).Where(id => !final.ContainsKey(id)).Distinct().ToList();
        if (missing.Count > 0)
        {
            var articles = await _context.Articles.AsNoTracking()
                .Where(a => missing.Contains(a.Id))
                .Select(a => new
                {
                    a.Id, a.Name,
                    Unit = a.MeasurementUnit != null ? a.MeasurementUnit.Name : a.UnitOfMeasure,
                    IsMisc = a.ArticleType == ArticleType.Consumable
                })
                .ToListAsync();
            foreach (var a in articles) final[a.Id] = ((a.Name ?? "Artículo").ToUpper(EsBo), UnitOrDefault(a.Unit), 0m, null, a.IsMisc);
        }
        foreach (var change in changes)
        {
            if (!final.TryGetValue(change.ArticleId, out var line)) continue;
            final[change.ArticleId] = change switch
            {
                { NewQuantity: null } => (line.Name, line.Unit, 0m, "quitado", line.IsMisc),
                { PreviousQuantity: null } => (line.Name, line.Unit, change.NewQuantity!.Value, "nuevo", line.IsMisc),
                _ => (line.Name, line.Unit, change.NewQuantity!.Value,
                    change.PreviousQuantity != change.NewQuantity ? $"antes {FormatQuantity(change.PreviousQuantity!.Value)}" : null, line.IsMisc)
            };
        }

        // Los consumibles (misceláneos) van a su propia hoja; el resto queda en Lines.
        var grouped = final.Values
            .Where(l => l.Quantity > 0 || l.Note == "quitado")
            .Select(l => (Line: new L3FormLine(l.Name, l.Quantity, l.Unit, null, null, l.Note), l.IsMisc))
            .ToList();
        var lines = grouped.Where(x => !x.IsMisc).Select(x => x.Line)
            .OrderBy(l => l.Product, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        var miscLines = grouped.Where(x => x.IsMisc).Select(x => x.Line)
            .OrderBy(l => l.Product, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        return header.Data with
        {
            Lines = lines,
            MiscLines = miscLines,
            StatusBanner = $"PEDIDO DE CAMBIO DE MATERIAL — {outcomeText}",
            StatusNote = outcome == PlanningReviewAction.MaterialChangeApproved
                ? "El L-3 vigente ya tiene este material."
                : "Material pedido por el docente; el L-3 vigente cambia solo si la Inge aprueba el pedido.",
            BannerIsDanger = outcome is PlanningReviewAction.MaterialChangeRejected or PlanningReviewAction.MaterialChangeWithdrawn
        };
    }

    public byte[] Render(L3FormData data) => L3FormPdf.Generate(data, LoadLogo());

    /// <summary>Texto del recuadro de estado: null para una práctica aprobada o finalizada.</summary>
    public static (string? Text, bool Danger) StatusBanner(string status) => status switch
    {
        PlanningStatus.Approved or PlanningStatus.Finalized => (null, false),
        PlanningStatus.Requested => ("SOLICITADA — PENDIENTE DE APROBACIÓN", false),
        PlanningStatus.Observed => ("OBSERVADA — EN CORRECCIÓN", false),
        PlanningStatus.Rejected => ("RECHAZADA", true),
        PlanningStatus.Cancelled => (PlanningStatus.Label(status).ToUpper(EsBo), true),
        _ => (PlanningStatus.Label(status).ToUpper(EsBo), false)
    };

    /// <summary>
    /// «P4 · Panes»: el número de práctica va delante salvo que el nombre ya lo traiga («Práctica 9 – Taller…»);
    /// un número solo con dígitos se escribe «P1».
    /// </summary>
    public static string PracticeText(string? number, string name)
    {
        var n = number?.Trim();
        if (string.IsNullOrEmpty(n)) return name;
        if (System.Text.RegularExpressions.Regex.IsMatch(name, $@"(?<![\p{{L}}\p{{N}}]){System.Text.RegularExpressions.Regex.Escape(n)}(?![\p{{L}}\p{{N}}])",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            return name;
        return $"{(n.All(char.IsDigit) ? "P" + n : n)} · {name}";
    }

    /// <summary>Cantidad impresa: entera sin decimales («2»); si no, con 2 decimales («1,50»).</summary>
    public static string FormatQuantity(decimal quantity) =>
        quantity == decimal.Truncate(quantity) ? quantity.ToString("0", EsBo) : quantity.ToString("0.00", EsBo);

    private sealed record Header(Planning Plan, L3FormData Data);

    private sealed record RequirementRow(int ArticleId, int? EquipmentUnitId, string Name, string Unit, decimal Quantity, bool IsMisc);

    private async Task<Header?> LoadHeaderAsync(int planningId)
    {
        var plan = await _context.Plannings.AsNoTracking()
            .Include(p => p.Laboratory)
            .Include(p => p.Management)
            .Include(p => p.Subject).ThenInclude(s => s!.Career)
            .FirstOrDefaultAsync(p => p.Id == planningId && !p.IsDeleted);
        if (plan == null) return null;

        var teacher = await _context.People.AsNoTracking().FirstOrDefaultAsync(p => p.Id == plan.TeacherPersonId);
        var teacherName = teacher == null
            ? null
            : (string.IsNullOrWhiteSpace(teacher.Title) ? teacher.FullName : $"{teacher.Title} {teacher.FullName}").Trim();

        var management = plan.Management is { Semester: 1 or 2 } m
            ? $"{(m.Semester == 1 ? "I" : "II")}/{m.Year}"
            : $"{(plan.ScheduledDate.Month <= 6 ? "I" : "II")}/{plan.ScheduledDate.Year}";

        var laboratory = plan.Laboratory?.Name ?? (plan.AllLaboratories ? "Todos los laboratorios" : null);
        var practice = PracticeText(plan.PracticeNumber, plan.PracticeName);

        var data = new L3FormData
        {
            Code = L3Codes.Format(plan.Id, plan.Code),
            LaboratoryTitle = $"LABORATORIO DE: {laboratory?.ToUpper(EsBo)}".Trim(),
            Career = plan.Subject?.Career?.Name?.ToUpper(EsBo),
            Subject = plan.Subject?.Name?.ToUpper(EsBo),
            ScheduleDate = plan.ScheduledDate.ToString("dd/MM/yyyy", EsBo),
            Practice = practice?.ToUpper(EsBo),
            Description = await PracticeDescriptionAsync(plan),
            Group = plan.GroupName?.ToUpper(EsBo),
            SubjectCode = plan.Subject?.Code?.ToUpper(EsBo),
            Teacher = teacherName?.ToUpper(EsBo),
            Day = EsBo.DateTimeFormat.GetDayName(plan.ScheduledDate.DayOfWeek).ToUpper(EsBo),
            Schedule = plan.StartTime is TimeSpan start && plan.EndTime is TimeSpan end
                ? $"{start:hh\\:mm}–{end:hh\\:mm}"
                : null,
            Laboratory = laboratory?.ToUpper(EsBo),
            Management = management,
            RequestNumber = L3Codes.Format(plan.Id, plan.Code)
        };
        return new Header(plan, data);
    }

    /// <summary>Descripción del catálogo: por la programación (PracticeId) o por materia + número de práctica.</summary>
    private async Task<string?> PracticeDescriptionAsync(Planning plan)
    {
        if (plan.PracticeScheduleId is int scheduleId)
        {
            var fromSchedule = await _context.PracticeSchedules.AsNoTracking()
                .Where(s => s.Id == scheduleId && s.Practice != null)
                .Select(s => s.Practice!.Description)
                .FirstOrDefaultAsync();
            if (!string.IsNullOrWhiteSpace(fromSchedule)) return fromSchedule.Trim();
        }
        if (plan.SubjectId is int subjectId && !string.IsNullOrWhiteSpace(plan.PracticeNumber))
        {
            var number = plan.PracticeNumber.Trim();
            var fromCatalog = await _context.Practices.AsNoTracking()
                .Where(p => p.SubjectId == subjectId && p.Number == number && p.Description != null && p.Description != "")
                .OrderBy(p => p.Id)
                .Select(p => p.Description)
                .FirstOrDefaultAsync();
            if (!string.IsNullOrWhiteSpace(fromCatalog)) return fromCatalog.Trim();
        }
        return null;
    }

    private async Task<List<RequirementRow>> LoadRequirementsAsync(int planningId) =>
        (await _context.PlanningRequirements.AsNoTracking()
            .Where(r => r.PlanningId == planningId)
            .Select(r => new
            {
                r.ArticleId,
                r.EquipmentUnitId,
                Name = r.Article != null ? r.Article.Name : null,
                Unit = r.Article != null ? (r.Article.MeasurementUnit != null ? r.Article.MeasurementUnit.Name : r.Article.UnitOfMeasure) : null,
                Quantity = r.RequestedQuantity ?? r.ExpectedQuantity,
                IsMisc = r.Article != null && r.Article.ArticleType == ArticleType.Consumable
            })
            .ToListAsync())
        .Select(r => new RequirementRow(r.ArticleId, r.EquipmentUnitId, (r.Name ?? "Artículo").ToUpper(EsBo), UnitOrDefault(r.Unit), r.Quantity, r.IsMisc))
        .ToList();

    /// <summary>Reparto vigente por artículo (Entrega 3): «Reparto: 2 de 07:35 a 09:25; 1 de 09:25 a 11:15».</summary>
    private async Task<Dictionary<int, string>> LoadAllocationNotesAsync(int planningId)
    {
        var rows = await _context.MaterialAllocations.AsNoTracking()
            .Where(a => a.PlanningId == planningId && !a.IsDeleted)
            .Select(a => new { a.ArticleId, a.ClassPeriod!.Order, a.ClassPeriod.StartTime, a.ClassPeriod.EndTime, a.Quantity })
            .ToListAsync();
        return rows.GroupBy(r => r.ArticleId)
            .ToDictionary(g => g.Key,
                g => "Reparto: " + MaterialAllocationWindows.RunsText([.. g.Select(r => (r.Order, r.StartTime, r.EndTime, r.Quantity))]));
    }

    private static string UnitOrDefault(string? unit) => string.IsNullOrWhiteSpace(unit) ? "UNIDAD" : unit.Trim().ToUpper(EsBo);

    private byte[]? _logo;
    private bool _logoLoaded;

    private byte[]? LoadLogo()
    {
        if (_logoLoaded) return _logo;
        _logoLoaded = true;
        var root = _env.WebRootPath;
        if (string.IsNullOrEmpty(root)) return null;
        var path = Path.Combine(root, "images", "univalle-l3.jpeg");
        _logo = File.Exists(path) ? File.ReadAllBytes(path) : null;
        return _logo;
    }
}
