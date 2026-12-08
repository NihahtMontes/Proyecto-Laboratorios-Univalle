using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using Proyecto_Laboratorios_Univalle.Data;
using Proyecto_Laboratorios_Univalle.Helpers;
using Proyecto_Laboratorios_Univalle.Models;
using Proyecto_Laboratorios_Univalle.Models.Enums;
using Proyecto_Laboratorios_Univalle.Services;

namespace Proyecto_Laboratorios_Univalle.Pages.LaboratoryOperations;

/// <summary>
/// Paso 4: salida L-3 por artículo (descuenta el stock del origen) y devoluciones parciales o totales (lo reponen).
/// Lo que no vuelve es faltante y solo permite finalizar si está cubierto por incidentes L-5.
/// </summary>
[Authorize(Roles = AuthorizationHelper.ClosureRoles)]
public class L3Model : PageModel
{
    private readonly ApplicationDbContext _context;
    private readonly IAcademicManagementService _managements;
    private readonly IL3CircuitService _circuit;
    private readonly ILogger<L3Model> _logger;

    private readonly IPlanningLock _lock;
    private readonly Services.Reporting.IL3FormBuilder _l3Form;

    public L3Model(ApplicationDbContext context, IAcademicManagementService managements, IL3CircuitService circuit, ILogger<L3Model> logger,
        IPlanningLock planningLock, Services.Reporting.IL3FormBuilder l3Form)
    {
        _lock = planningLock;
        _l3Form = l3Form;
        _context = context;
        _managements = managements;
        _circuit = circuit;
        _logger = logger;
    }

    /// <summary>Id de Plannings (se conserva el nombre de ruta de RamaDani).</summary>
    [BindProperty(SupportsGet = true)]
    public int Id { get; set; }

    [BindProperty]
    public DepartureInput Departure { get; set; } = new();

    [BindProperty]
    public ReturnInput Return { get; set; } = new();

    /// <summary>«Devolver sin usar»: consumibles de un origen reprogramado o repuesto que vuelven al stock.</summary>
    [BindProperty]
    public ReturnInput Unused { get; set; } = new();

    /// <summary>Salidas de los orígenes de esta práctica (si es destino de una reprogramación) con material afuera.</summary>
    public IReadOnlyList<OriginPendingDeparture> OriginPending { get; private set; } = [];

    public Planning? Plan { get; private set; }
    public string Code => L3Codes.Format(Id, Plan?.Code);
    public DepartureView? CurrentDeparture { get; private set; }
    public List<DeliveryRow> DeliveryRows { get; private set; } = [];
    public List<ReturnRow> Items { get; private set; } = [];
    public List<ReturnView> Returns { get; private set; } = [];
    public List<IncidentRow> Incidents { get; private set; } = [];
    public SelectList OriginList { get; private set; } = new(Enumerable.Empty<SelectListItem>());
    public SelectList ResponsibleList { get; private set; } = new(Enumerable.Empty<SelectListItem>());
    /// <summary>Devoluciones e incidentes: planificación aprobada, o un origen reprogramado/en reposición con material sin devolver.</summary>
    public bool IsEditable => Plan != null && PlanningStatus.AllowsL3Return(Plan.Status,
        CurrentDeparture?.Status is LoanStatus.Active or LoanStatus.Overdue);
    /// <summary>Solo una planificación aprobada se finaliza; un origen movido solo cierra su material.</summary>
    public bool CanFinalize => Plan?.Status == PlanningStatus.Approved;
    public bool IsFinalized => Plan?.Status == PlanningStatus.Finalized;
    public bool HasDeparture => CurrentDeparture != null;
    /// <summary>Se devuelve solo lo pendiente sin cubrir por L-5: lo cubierto no debe volver ni reponer stock.</summary>
    public bool CanReturn => IsEditable && HasDeparture && Items.Any(i => i.Uncovered > 0);
    public bool BlockFinalization => !HasDeparture || Items.Any(i => i.Uncovered > 0);
    /// <summary>Hay material reutilizable sin devolver ni cubrir por L-5: habilita «Finalizar sin novedades».</summary>
    public bool HasReusablePending => HasDeparture && Items.Any(i => !i.IsConsumable && i.Uncovered > 0);
    /// <summary>La práctica se movió (reprogramada, repuesta o por reponer): no se hizo ese día.</summary>
    public bool IsMovedOrigin => Plan != null && PlanningStatus.Moved.Contains(Plan.Status);
    /// <summary>Consumibles entregados a esta práctica movida que todavía pueden volver al stock sin usar.</summary>
    public IReadOnlyList<ReturnRow> UnusedConsumables =>
        IsMovedOrigin && CurrentDeparture is { Status: not LoanStatus.Cancelled }
            ? Items.Where(i => i.IsConsumable && i.Delivered - i.Returned > 0).ToList()
            : [];

    public sealed record DeliveryRow(int DetailId, string ArticleCode, string ArticleName, bool ArticlePending, string? Unit,
        decimal Requested, decimal? Available, string? InventoryNumber);
    public sealed record DepartureView(int Id, string Code, string OriginName, DateTime DepartureDate, LoanStatus Status);
    public sealed record ReturnRow(int DepartureItemId, int ArticleId, string ArticleCode, string ArticleName, string? Unit,
        decimal Delivered, decimal Returned, int CoveredByIncidents, bool IsConsumable = false, string? OriginCode = null)
    {
        /// <summary>Los consumibles se gastan en la práctica: quedan saldados al entregarse y nunca están pendientes.</summary>
        public decimal Pending => IsConsumable ? 0 : Math.Max(0, Delivered - Returned);
        public decimal Uncovered => Math.Max(0, Pending - CoveredByIncidents);
    }
    public sealed record ReturnView(string Code, DateTime? ReturnDate, string ResponsibleName, DepartureReturnStatus Status, string Lines);
    public sealed record IncidentRow(int Id, string Target, string IncidentType, int AffectedQuantity, string ResponsibleName,
        string RepositionStatus, DateTime RecordDate, int? ArticleId = null, bool IsUnit = false,
        IReadOnlyList<LabOption>? Labs = null, int? DefaultLabId = null)
    {
        public bool IsPending => L5RepositionStatus.IsPending(RepositionStatus);
    }
    /// <summary>Laboratorio donde un artículo tiene fila de stock (para elegir dónde vuelve el material repuesto).</summary>
    public sealed record LabOption(int Id, string Name);

    /// <summary>Franja superior del wizard: gestión de la planificación y paso actual.</summary>
    public PlanningContextViewModel? Context { get; private set; }

    /// <summary>El rol de cierre solo opera planificaciones del día o con devoluciones pendientes (GET y POST).</summary>
    public override async Task OnPageHandlerExecutionAsync(PageHandlerExecutingContext context, PageHandlerExecutionDelegate next)
    {
        var denied = await PracticeClosureAccess.DenyReasonAsync(_context, User, Id);
        if (denied != null)
        {
            TempData.Error(denied);
            context.Result = RedirectToPage(PracticeClosureAccess.HomePage);
            return;
        }
        await next();
    }

    /// <summary>Pantalla a la que se vuelve al terminar: el cierre del día o el panel de planificación.</summary>
    private IActionResult RedirectToHome() =>
        PracticeClosureAccess.IsClosureOnly(User) ? RedirectToPage(PracticeClosureAccess.HomePage) : RedirectToPage("./Index");

    public async Task<IActionResult> OnGetAsync()
    {
        Context = await PlanningContextLoader.ForPlanningAsync(_context, _managements, Id, 4);
        var redirect = await LoadAsync();
        return redirect ?? Page();
    }

    /// <summary>
    /// L-3 oficial (FORM L3.3) en PDF desde la planificación, con o sin salida; con <paramref name="cambio"/> = true, el
    /// L-3 propuesto por el último pedido de cambio de material. Lo usan esta pantalla, la bandeja de solicitudes y la
    /// revisión (roles de cierre y de revisión); el rol de cierre sigue limitado por <see cref="OnPageHandlerExecutionAsync"/>.
    /// </summary>
    public async Task<IActionResult> OnGetPdfAsync(bool cambio = false)
    {
        var data = cambio ? await _l3Form.BuildForMaterialChangeAsync(Id) : await _l3Form.BuildForPlanningAsync(Id);
        if (data == null)
        {
            TempData.Warning(cambio ? "Esta práctica no tiene pedidos de cambio de material." : "La planificación no existe.");
            return cambio ? RedirectToPage(new { id = Id }) : RedirectToHome();
        }
        var name = cambio ? $"L3_cambio_{data.Code}.pdf" : $"L3_{data.Code}.pdf";
        return File(_l3Form.Render(data), "application/pdf", name);
    }

    public async Task<IActionResult> OnPostDepartureAsync()
    {
        if (!await PlanningContextLoader.IsWritableAsync(_managements, Id))
        {
            TempData.Error(PlanningContextLoader.ReadOnlyMessage);
            return RedirectToPage(new { id = Id });
        }

        var lines = Departure.Lines.Select(l => new DepartureLine(l.DetailId, l.Quantity ?? 0)).ToList();
        var result = await _circuit.CreateDepartureAsync(Id, Departure.OriginLaboratoryId, lines, Departure.Observations);
        Report(result);
        return RedirectToPage(new { id = Id });
    }

    public async Task<IActionResult> OnPostReturnAsync()
    {
        if (!await PlanningContextLoader.IsWritableAsync(_managements, Id))
        {
            TempData.Error(PlanningContextLoader.ReadOnlyMessage);
            return RedirectToPage(new { id = Id });
        }

        var departureId = await _context.Departures.AsNoTracking()
            .Where(d => d.PlanningId == Id).Select(d => (int?)d.Id).FirstOrDefaultAsync();
        if (departureId == null)
        {
            TempData.Error("Primero registra la salida de los artículos.");
            return RedirectToPage(new { id = Id });
        }

        var lines = Return.Lines.Select(l => new ReturnLine(l.DepartureItemId, l.Quantity ?? 0)).ToList();
        var result = await _circuit.RegisterReturnAsync(departureId.Value, Return.ResponsiblePersonId,
            Return.ReturnDate ?? BoliviaTime.Today, lines, Return.Observations);
        Report(result);
        return RedirectToPage(new { id = Id });
    }

    /// <summary>Consumibles sin usar de una práctica reprogramada o repuesta: vuelven a la existencia del origen.</summary>
    public async Task<IActionResult> OnPostReturnUnusedAsync()
    {
        if (!await PlanningContextLoader.IsWritableAsync(_managements, Id))
        {
            TempData.Error(PlanningContextLoader.ReadOnlyMessage);
            return RedirectToPage(new { id = Id });
        }
        var departureId = await _context.Departures.AsNoTracking()
            .Where(d => d.PlanningId == Id && d.Status != LoanStatus.Cancelled)
            .OrderByDescending(d => d.Id).Select(d => (int?)d.Id).FirstOrDefaultAsync();
        if (departureId == null)
        {
            TempData.Error("Esta práctica no tiene una salida de material.");
            return RedirectToPage(new { id = Id });
        }
        var lines = Unused.Lines.Select(l => new ReturnLine(l.DepartureItemId, l.Quantity ?? 0)).ToList();
        var result = await _circuit.ReturnUnusedConsumablesAsync(departureId.Value, Unused.ResponsiblePersonId,
            Unused.ReturnDate ?? BoliviaTime.Today, lines, Unused.Observations);
        Report(result);
        return RedirectToPage(new { id = Id });
    }

    /// <summary>
    /// Registra la reposición de un incidente de material (en especie, pagada o condonada). No depende de que la práctica
    /// siga abierta: se puede hacer después de finalizarla, mientras la gestión admita escritura.
    /// </summary>
    public async Task<IActionResult> OnPostResolveIncidentAsync(int incidentId, string resolution, int? laboratoryId)
    {
        if (!await PlanningContextLoader.IsWritableAsync(_managements, Id))
        {
            TempData.Error(PlanningContextLoader.ReadOnlyMessage);
            return RedirectToPage(new { id = Id });
        }
        var belongs = await _context.L5Incidents.AsNoTracking().AnyAsync(i => i.Id == incidentId && i.PlanningId == Id);
        if (!belongs)
        {
            TempData.Error("El incidente no pertenece a esta práctica.");
            return RedirectToPage(new { id = Id });
        }
        var result = await _circuit.ResolveIncidentAsync(incidentId, resolution, laboratoryId);
        if (result.Ok) TempData.Success(result.Message);
        else TempData.Error(result.Message);
        if (!string.IsNullOrEmpty(result.FollowUpUrl))
            TempData.Info("Registre la unidad nueva en Unidades de equipo.");
        return RedirectToPage(new { id = Id });
    }

    public async Task<IActionResult> OnPostFinalizeAsync()
    {
        if (!await PlanningContextLoader.IsWritableAsync(_managements, Id))
        {
            TempData.Error(PlanningContextLoader.ReadOnlyMessage);
            return RedirectToPage(new { id = Id });
        }
        return await FinalizeCoreAsync(null);
    }

    /// <summary>
    /// «Finalizar sin novedades» (V13: lo que no tiene incidente se da por devuelto): registra la devolución de todo el
    /// material reutilizable pendiente y sin cubrir por L-5, con el responsable elegido, y finaliza la práctica.
    /// La devolución reutiliza las validaciones de RegisterReturnAsync; si la finalización fallara, la devolución queda
    /// registrada y la práctica se puede finalizar después con el botón habitual.
    /// </summary>
    public async Task<IActionResult> OnPostFinalizeCleanAsync(int responsiblePersonId)
    {
        if (!await PlanningContextLoader.IsWritableAsync(_managements, Id))
        {
            TempData.Error(PlanningContextLoader.ReadOnlyMessage);
            return RedirectToPage(new { id = Id });
        }
        var departureId = await _context.Departures.AsNoTracking()
            .Where(d => d.PlanningId == Id).Select(d => (int?)d.Id).FirstOrDefaultAsync();
        if (departureId == null)
        {
            TempData.Error("No se puede finalizar sin registrar la salida de los artículos.");
            return RedirectToPage(new { id = Id });
        }

        var pending = (await BuildReturnRowsAsync(departureId.Value))
            .Where(r => !r.IsConsumable && r.Uncovered > 0)
            .Select(r => new ReturnLine(r.DepartureItemId, r.Uncovered))
            .ToList();
        string? returnCode = null;
        if (pending.Count > 0)
        {
            var result = await _circuit.RegisterReturnAsync(departureId.Value, responsiblePersonId, BoliviaTime.Today, pending,
                "Finalizada sin novedades: se dio por devuelto lo pendiente.");
            if (!result.Ok)
            {
                TempData.Error(result.Message);
                return RedirectToPage(new { id = Id });
            }
            returnCode = result.Message;
        }
        return await FinalizeCoreAsync(returnCode);
    }

    private async Task<IActionResult> FinalizeCoreAsync(string? previousStep)
    {
        await using var transaction = await _context.Database.BeginTransactionAsync();
        try
        {
            // Mismo bloqueo que la reprogramación: finalizar no puede pisar un origen que se está reubicando.
            if (!await _lock.TryAcquireAsync([PlanningLockResources.Planning(Id)]))
            {
                TempData.Error(PlanningLockResources.BusyMessage + ".");
                return RedirectToPage(new { id = Id });
            }
            var plan = await _context.Plannings.AsTracking().FirstOrDefaultAsync(r => r.Id == Id);
            if (plan == null || plan.Status != PlanningStatus.Approved)
            {
                TempData.Error("La solicitud no está en condiciones de finalizarse.");
                return RedirectToPage(new { id = Id });
            }
            // El mensaje de éxito muestra el código persistido (p. ej. "SOL3-0565" del Excel institucional).
            Plan = plan;

            var departure = await _context.Departures.AsTracking().FirstOrDefaultAsync(d => d.PlanningId == Id);
            if (departure == null)
            {
                TempData.Error("No se puede finalizar sin registrar la salida de los artículos.");
                return RedirectToPage(new { id = Id });
            }

            var rows = await BuildReturnRowsAsync(departure.Id);
            if (rows.Any(r => r.Uncovered > 0))
            {
                TempData.Error("Hay faltantes sin incidente de material registrado. Regístralos antes de finalizar.");
                return RedirectToPage(new { id = Id });
            }

            // Lo que no volvió quedó cubierto por L-5: la salida se cierra.
            if (departure.Status == LoanStatus.Active || departure.Status == LoanStatus.Overdue)
            {
                departure.Status = LoanStatus.Returned;
                departure.ActualReturnDate ??= DateTime.UtcNow;
            }
            plan.Status = PlanningStatus.Finalized;
            if (plan.PracticeScheduleId.HasValue)
            {
                var schedule = await _context.PracticeSchedules.AsTracking().FirstOrDefaultAsync(s => s.Id == plan.PracticeScheduleId);
                if (schedule != null) schedule.Status = PracticeScheduleStatus.Executed;
            }
            await _context.SaveChangesAsync();
            await transaction.CommitAsync();
        }
        catch (Exception ex)
        {
            await transaction.RollbackAsync();
            _logger.LogError(ex, "No se pudo finalizar la solicitud L-3 {PlanId}", Id);
            TempData.Error("No se pudo finalizar la práctica. Intente nuevamente.");
            return RedirectToPage(new { id = Id });
        }

        TempData.Success(previousStep == null ? $"Planificación {Code} finalizada." : $"Planificación {Code} finalizada sin novedades. {previousStep}");
        return RedirectToHome();
    }

    private void Report(L3CircuitResult result)
    {
        if (result.Ok) TempData.Success(result.Message);
        else TempData.Error(result.Message);
        if (result.Warnings is { Count: > 0 })
            TempData.Warning(string.Join(" ", result.Warnings.Take(5)));
    }

    private async Task<IActionResult?> LoadAsync()
    {
        Plan = await _context.Plannings.AsNoTracking()
            .Include(r => r.Laboratory)
            .Include(r => r.Subject)
            .Include(r => r.TeacherPerson)
            .FirstOrDefaultAsync(r => r.Id == Id);
        if (Plan == null)
        {
            TempData.Error("La planificación no existe.");
            return RedirectToHome();
        }
        if (Plan.Status == PlanningStatus.Planned)
        {
            TempData.Warning("Primero aprueba la solicitud en Disponibilidad.");
            return RedirectToPage("./Disponibilidad", new { planId = Id });
        }

        var departure = await _context.Departures.AsNoTracking()
            .Include(d => d.OriginLaboratory)
            .FirstOrDefaultAsync(d => d.PlanningId == Id);

        if (departure == null)
        {
            var originId = await _circuit.GetDefaultOriginLaboratoryIdAsync();
            Departure.OriginLaboratoryId = originId ?? 0;
            var labs = await _context.Laboratories.AsNoTracking()
                .Where(l => l.Status == GeneralStatus.Activo).OrderBy(l => l.Code)
                .Select(l => new { l.Id, Name = l.Code + " · " + l.Name }).ToListAsync();
            OriginList = new SelectList(labs, "Id", "Name", originId);

            var details = await _context.PlanningRequirements.AsNoTracking()
                .Where(d => d.PlanningId == Id)
                .OrderBy(d => d.Article!.Name)
                .Select(d => new
                {
                    d.Id, d.ArticleId, d.Article!.Code, d.Article.Name,
                    Pending = d.Article.ReviewStatus == DataReviewStatus.PorConfirmar,
                    Unit = d.Article.MeasurementUnit != null ? d.Article.MeasurementUnit.Name : d.Article.UnitOfMeasure,
                    Quantity = d.RequestedQuantity ?? 0,
                    Inventory = d.EquipmentUnit != null ? d.EquipmentUnit.InventoryNumber : null
                })
                .ToListAsync();
            var articleIds = details.Select(d => d.ArticleId).ToList();
            var stock = originId.HasValue
                ? await _context.ArticleStocks.AsNoTracking()
                    .Where(s => s.LaboratoryId == originId && articleIds.Contains(s.ArticleId))
                    .ToDictionaryAsync(s => s.ArticleId, s => s.AvailableQuantity)
                : new Dictionary<int, decimal>();
            DeliveryRows = details
                .Select(d => new DeliveryRow(d.Id, d.Code, d.Name, d.Pending, d.Unit, d.Quantity,
                    stock.TryGetValue(d.ArticleId, out var available) ? available : null, d.Inventory))
                .ToList();
            Departure.Lines = DeliveryRows.Select(r => new DepartureInput.Line { DetailId = r.DetailId, Quantity = r.Requested }).ToList();
        }
        else
        {
            CurrentDeparture = new DepartureView(departure.Id, departure.Code ?? $"SAL-{departure.Id:00000}",
                departure.OriginLaboratory != null ? $"{departure.OriginLaboratory.Code} · {departure.OriginLaboratory.Name}" : "Sin origen",
                departure.DepartureDate, departure.Status);
            Items = await BuildReturnRowsAsync(departure.Id);
            // El formulario precarga lo pendiente SIN cubrir por L-5: devolver lo cubierto repondría stock perdido.
            Return.Lines = Items.Where(i => i.Uncovered > 0)
                .Select(i => new ReturnInput.Line { DepartureItemId = i.DepartureItemId, Quantity = i.Uncovered }).ToList();
            Return.ResponsiblePersonId = Plan.TeacherPersonId;
            Return.ReturnDate = BoliviaTime.Today;
            Unused.ResponsiblePersonId = Plan.TeacherPersonId;
            Unused.ReturnDate = BoliviaTime.Today;
            var people = await _context.Interns.AsNoTracking()
                .Where(i => i.Status == GeneralStatus.Activo && i.InternStatus == GeneralStatus.Activo)
                .OrderBy(i => i.Name).Select(i => new { i.Id, i.Name }).ToListAsync();
            ResponsibleList = new SelectList(people, "Id", "Name", Plan.TeacherPersonId);

            var returns = await _context.DepartureReturns.AsNoTracking()
                .Where(r => r.DepartureId == departure.Id)
                .OrderBy(r => r.Id)
                .Select(r => new
                {
                    r.Code, r.ReturnDate, r.Status, r.ResponsiblePersonId,
                    Lines = r.Items.Select(i => new { i.DepartureItem!.ProductName, i.ReturnedQuantity }).ToList()
                })
                .ToListAsync();
            var personIds = returns.Select(r => r.ResponsiblePersonId).Distinct().ToList();
            var names = await _context.Interns.AsNoTracking().Where(i => personIds.Contains(i.Id))
                .Select(i => new { i.Id, i.Name }).ToDictionaryAsync(i => i.Id, i => i.Name);
            foreach (var ext in await _context.Externs.AsNoTracking().Where(e => personIds.Contains(e.Id)).Select(e => new { e.Id, e.Name }).ToListAsync())
                names.TryAdd(ext.Id, ext.Name);
            Returns = returns.Select(r => new ReturnView(r.Code, r.ReturnDate, names.GetValueOrDefault(r.ResponsiblePersonId, ""), r.Status,
                string.Join(", ", r.Lines.Select(l => $"{l.ProductName} × {l.ReturnedQuantity:0.##}")))).ToList();
        }

        Incidents = await _context.L5Incidents.AsNoTracking()
            .Where(i => i.PlanningId == Id)
            .OrderByDescending(i => i.RecordDate)
            .Select(i => new IncidentRow(i.Id,
                i.Article != null ? i.Article.Code + " · " + i.Article.Name
                    : i.EquipmentUnit != null ? i.EquipmentUnit.InventoryNumber + " · " + (i.EquipmentUnit.Equipment != null ? i.EquipmentUnit.Equipment.Name : "") : "",
                i.IncidentType, i.AffectedQuantity, i.ResponsibleName, i.RepositionStatus, i.RecordDate,
                i.EquipmentUnitId == null ? i.ArticleId : null, i.EquipmentUnitId != null, null, null))
            .ToListAsync();
        await LoadIncidentLabsAsync();
        // Destino de una reprogramación o reposición: avisa si el L-3 del origen dejó material afuera.
        OriginPending = await _circuit.GetOriginPendingDeparturesAsync(Id);
        return null;
    }

    /// <summary>Para cada incidente pendiente de un artículo: laboratorios con stock del artículo y el origen principal por defecto.</summary>
    private async Task LoadIncidentLabsAsync()
    {
        var pendingArticles = Incidents.Where(i => i.IsPending && i.ArticleId != null).ToList();
        if (pendingArticles.Count == 0) return;
        var articleIds = pendingArticles.Select(i => i.ArticleId!.Value).Distinct().ToList();
        var stocks = (await _context.ArticleStocks.AsNoTracking()
            .Where(s => articleIds.Contains(s.ArticleId))
            .Select(s => new { s.ArticleId, s.LaboratoryId, s.Laboratory!.Code, s.Laboratory.Name })
            .ToListAsync())
            .GroupBy(s => s.ArticleId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<LabOption>)g.OrderBy(s => s.Code)
                .Select(s => new LabOption(s.LaboratoryId, $"{s.Code} · {s.Name}")).ToList());
        for (var n = 0; n < Incidents.Count; n++)
        {
            var inc = Incidents[n];
            if (!inc.IsPending || inc.ArticleId is not int articleId) continue;
            var shares = await L5StockShares.ComputeAsync(_context, articleId, Id, inc.AffectedQuantity);
            Incidents[n] = inc with { Labs = stocks.GetValueOrDefault(articleId) ?? [], DefaultLabId = shares.Count > 0 ? shares[0].LabId : null };
        }
    }

    private async Task<List<ReturnRow>> BuildReturnRowsAsync(int departureId)
    {
        // Los ítems de unidad física llevan EquipmentUnitId y no ArticleId (CK_DepartureItems_ExactlyOneReference):
        // se muestran con su inventario y se atribuyen al artículo vinculado a su equipo (mismo criterio que L-5).
        var raw = await _context.DepartureItems.AsNoTracking()
            .Where(i => i.DepartureId == departureId && (i.ArticleId != null || i.EquipmentUnitId != null))
            .Select(i => new
            {
                i.Id, i.ArticleId, ArticleCode = i.Article != null ? i.Article.Code : null,
                ArticleName = i.Article != null ? i.Article.Name : null,
                Unit = i.Article == null ? null : i.Article.MeasurementUnit != null ? i.Article.MeasurementUnit.Name : i.Article.UnitOfMeasure,
                i.ProductName,
                InventoryNumber = i.EquipmentUnit != null ? i.EquipmentUnit.InventoryNumber : null,
                EquipmentId = i.EquipmentUnit != null ? (int?)i.EquipmentUnit.EquipmentId : null,
                Delivered = i.Quantity ?? 0,
                IsConsumable = i.Article != null && i.Article.ArticleType == ArticleType.Consumable,
                OriginCode = i.OriginLaboratory != null ? i.OriginLaboratory.Code
                    : i.Departure!.OriginLaboratory != null ? i.Departure.OriginLaboratory.Code : null
            })
            .ToListAsync();
        var equipmentIds = raw.Where(i => i.ArticleId == null && i.EquipmentId != null).Select(i => i.EquipmentId!.Value).Distinct().ToList();
        var linkedArticles = (await _context.Articles.AsNoTracking()
                .Where(a => a.EquipmentId != null && equipmentIds.Contains(a.EquipmentId.Value) && a.Status == GeneralStatus.Activo)
                .OrderBy(a => a.Id)
                .Select(a => new { a.Id, EquipmentId = a.EquipmentId!.Value, a.Code })
                .ToListAsync())
            .GroupBy(a => a.EquipmentId)
            .ToDictionary(g => g.Key, g => g.First());
        var items = raw.Select(i =>
        {
            if (i.ArticleId is int articleId)
                return new { i.Id, ArticleId = articleId, Code = i.ArticleCode ?? "", Name = i.ArticleName ?? i.ProductName ?? "", i.Unit, i.Delivered, i.IsConsumable, i.OriginCode };
            var linked = i.EquipmentId is int equipmentId ? linkedArticles.GetValueOrDefault(equipmentId) : null;
            return new
            {
                i.Id, ArticleId = linked?.Id ?? 0, Code = linked?.Code ?? "",
                Name = $"{i.ProductName ?? "Equipo"} · Unidad {i.InventoryNumber}", Unit = (string?)"Unidad", i.Delivered, IsConsumable = false, i.OriginCode
            };
        }).ToList();
        var itemIds = items.Select(i => i.Id).ToList();
        var returned = await _context.DepartureReturnItems.AsNoTracking()
            .Where(r => itemIds.Contains(r.DepartureItemId))
            .GroupBy(r => r.DepartureItemId)
            .Select(g => new { g.Key, Total = g.Sum(r => r.ReturnedQuantity) })
            .ToDictionaryAsync(x => x.Key, x => x.Total);
        // Faltantes cubiertos por incidentes L-5 del artículo en esta planificación.
        var covered = await _context.L5Incidents.AsNoTracking()
            .Where(i => i.PlanningId == Id && i.ArticleId != null)
            .GroupBy(i => i.ArticleId!.Value)
            .Select(g => new { g.Key, Quantity = g.Sum(i => i.AffectedQuantity) })
            .ToDictionaryAsync(x => x.Key, x => x.Quantity);

        // Si un artículo aparece en varias líneas, su cobertura L-5 se reparte en orden.
        var remaining = new Dictionary<int, int>(covered);
        var rows = new List<ReturnRow>();
        foreach (var i in items.OrderBy(i => i.Name))
        {
            var back = returned.GetValueOrDefault(i.Id);
            var pending = i.IsConsumable ? 0 : Math.Max(0, i.Delivered - back);
            var available = remaining.GetValueOrDefault(i.ArticleId);
            var use = (int)Math.Min(available, Math.Ceiling(pending));
            remaining[i.ArticleId] = available - use;
            rows.Add(new ReturnRow(i.Id, i.ArticleId, i.Code, i.Name, i.Unit, i.Delivered, back, use, i.IsConsumable, i.OriginCode));
        }
        return rows;
    }

    public sealed class DepartureInput
    {
        [Range(1, int.MaxValue, ErrorMessage = "Selecciona el laboratorio de origen")]
        public int OriginLaboratoryId { get; set; }

        [StringLength(500)]
        public string? Observations { get; set; }

        public List<Line> Lines { get; set; } = [];

        public sealed class Line
        {
            public int DetailId { get; set; }

            [Range(0, 999999)]
            public decimal? Quantity { get; set; }
        }
    }

    public sealed class ReturnInput
    {
        [Range(1, int.MaxValue, ErrorMessage = "Selecciona el responsable de la devolución")]
        public int ResponsiblePersonId { get; set; }

        [DataType(DataType.Date)]
        public DateTime? ReturnDate { get; set; }

        [StringLength(1000)]
        public string? Observations { get; set; }

        public List<Line> Lines { get; set; } = [];

        public sealed class Line
        {
            public int DepartureItemId { get; set; }

            [Range(0, 999999)]
            public decimal? Quantity { get; set; }
        }
    }
}
