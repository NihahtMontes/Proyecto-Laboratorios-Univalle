using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using Proyecto_Laboratorios_Univalle.Data;
using Proyecto_Laboratorios_Univalle.Helpers;
using Proyecto_Laboratorios_Univalle.Models;
using Proyecto_Laboratorios_Univalle.Models.Enums;
using Proyecto_Laboratorios_Univalle.Services;
using System.ComponentModel.DataAnnotations;

namespace Proyecto_Laboratorios_Univalle.Pages.Departures
{
    [Authorize(Roles = AuthorizationHelper.AdminRoles)]
    public class MassCreateModel : PageModel
    {
        private readonly ApplicationDbContext _context;
        private readonly UserManager<User> _userManager;
        private readonly IManagementContextService _managementContext;
        private readonly ILogger<MassCreateModel> _logger;
        private readonly IEquipmentStateHistoryService _stateHistory;

        public MassCreateModel(
            ApplicationDbContext context,
            UserManager<User> userManager,
            IManagementContextService managementContext,
            ILogger<MassCreateModel> logger,
            IEquipmentStateHistoryService stateHistory)
        {
            _context = context;
            _userManager = userManager;
            _managementContext = managementContext;
            _logger = logger;
            _stateHistory = stateHistory;
        }

        [BindProperty(SupportsGet = true)]
        public bool IsWizard { get; set; }

        [BindProperty(SupportsGet = true)]
        public int? LabId { get; set; }

        [BindProperty(SupportsGet = true)]
        public int? ManagementId { get; set; }

        // Fechas globales para toda la sesión masiva
        [BindProperty]
        [Required(ErrorMessage = "La fecha de salida es obligatoria")]
        [DataType(DataType.Date)]
        public DateTime DepartureDate { get; set; } = BoliviaTime.Today;

        [BindProperty]
        [Required(ErrorMessage = "La fecha de retorno es obligatoria")]
        [DataType(DataType.Date)]
        public DateTime EstimatedReturnDate { get; set; } = BoliviaTime.Today.AddDays(15);

        [BindProperty]
        public List<RowInput> Rows { get; set; } = new();

        public SelectList LabList { get; set; } = default!;
        public string? LabName { get; set; }

        public class RowInput
        {
            public int PlanId { get; set; }
            public int EquipmentUnitId { get; set; }
            // Nombre visible del equipo; en wizard el servidor deriva el valor definitivo.
            public string ProductName { get; set; } = string.Empty;
            // true = este equipo se incluye en la salida masiva
            public bool Include { get; set; } = true;
        }

        public async Task OnGetAsync()
        {
            var labs = await _context.Laboratories
                .Where(l => l.Status == GeneralStatus.Activo)
                .OrderBy(l => l.Name)
                .ToListAsync();
            LabList = new SelectList(labs, "Id", "Name", LabId);

            if (LabId.HasValue)
            {
                var lab = await _context.Laboratories.FindAsync(LabId.Value);
                LabName = lab?.Name;
            }

            ViewData["IsWizard"] = IsWizard;
        }

        public async Task<JsonResult> OnGetEquipmentByLab(int labId, int? managementId = null)
        {
            Management? activeMgmt = null;

            if (managementId.HasValue)
                activeMgmt = await _context.Managements.AsNoTracking()
                    .FirstOrDefaultAsync(m => m.Id == managementId.Value && m.Status == ManagementStatus.Active);

            // Solo sin gestión indicada se usa la preventiva activa; una gestión pedida que no está activa no devuelve planes
            // (antes caía a la gestión activa y mostraba planes de otra gestión).
            if (activeMgmt == null && !IsWizard && !managementId.HasValue)
            {
                activeMgmt = await _managementContext.GetCurrentManagementAsync(ManagementType.Preventive);
            }

            if (activeMgmt == null)
                return new JsonResult(Array.Empty<object>());

            var plans = await _context.ManagementPlans
                .Include(p => p.EquipmentUnit).ThenInclude(eu => eu!.Equipment)
                .Include(p => p.Maintenance)
                .Include(p => p.Departure)
                .Where(p => p.ManagementId == activeMgmt.Id
                         && p.CurrentPhase == WizardPhase.Exit
                         && p.CurrentState == WizardEquipmentState.AwaitingDeparture
                         && (p.EquipmentUnit!.LaboratoryId == labId || p.EquipmentUnit!.LaboratoryId == null))
                .AsNoTracking()
                .OrderBy(p => p.EquipmentUnit!.InventoryNumber)
                .ToListAsync();

            // Los borradores L-3 usan Cancelled para no figurar como préstamos activos.
            // Su filtro global los oculta: recuperarlos solo para los planes en borrador de esta gestión.
            var draftDepartureIds = plans
                .Where(p => p.IsDraft && p.DraftPhase == WizardPhase.Exit && p.DepartureId.HasValue)
                .Select(p => p.DepartureId!.Value)
                .ToList();
            var draftDepartures = await _context.Departures.IgnoreQueryFilters().AsNoTracking()
                .Where(d => draftDepartureIds.Contains(d.Id) && d.ManagementId == activeMgmt.Id && d.Status == LoanStatus.Cancelled)
                .ToDictionaryAsync(d => d.Id);

            var result = plans.Select(p => new
            {
                // Un borrador cancelado se muestra para permitir retomarlo, sin exponer otras salidas canceladas.
                planId = p.Id,
                equipmentUnitId = p.EquipmentUnitId,
                maintenanceId = p.MaintenanceId,
                technicianId = p.Maintenance?.TechnicianId,
                name = p.EquipmentUnit?.Equipment?.Name ?? "Sin nombre",
                inventoryNumber = p.EquipmentUnit?.InventoryNumber ?? "N/A",
                brand = p.EquipmentUnit?.Equipment?.Brand ?? "",
                hasTechnician = p.Maintenance?.TechnicianId != null,
                hasLaboratory = p.EquipmentUnit?.LaboratoryId != null,
                departureDate = (p.Departure ?? (p.DepartureId.HasValue && draftDepartures.TryGetValue(p.DepartureId.Value, out var draft) ? draft : null))?.DepartureDate.ToString("yyyy-MM-dd"),
                estimatedReturnDate = (p.Departure ?? (p.DepartureId.HasValue && draftDepartures.TryGetValue(p.DepartureId.Value, out var draftReturn) ? draftReturn : null))?.EstimatedReturnDate?.ToString("yyyy-MM-dd"),
                isDraft = p.IsDraft && p.DraftPhase == WizardPhase.Exit
            });

            return new JsonResult(result);
        }

        public async Task<IActionResult> OnPostAsync()
        {
            return await SaveDeparturesAsync(saveDraft: false);
        }

        public async Task<IActionResult> OnPostDraftAsync()
        {
            return await SaveDeparturesAsync(saveDraft: true);
        }

        private async Task<IActionResult> SaveDeparturesAsync(bool saveDraft)
        {
            // Validar fechas
            if (DepartureDate == default || EstimatedReturnDate == default)
            {
                TempData.Error("Las fechas de salida y retorno son obligatorias.");
                await LoadLabList();
                return Page();
            }

            if (EstimatedReturnDate < DepartureDate)
            {
                TempData.Error("La fecha de retorno debe ser igual o posterior a la fecha de salida.");
                await LoadLabList();
                return Page();
            }

            var includedRows = Rows?.Where(r => r.Include).ToList();
            if (includedRows == null || includedRows.Count == 0)
            {
                var receivedRows = Rows == null || Rows.Count == 0
                    ? "sin filas recibidas"
                    : string.Join("; ", Rows.Select((r, i) => $"#{i}: Include={r.Include}, PlanId={r.PlanId}, EquipmentUnitId={r.EquipmentUnitId}"));

                TempData.Error($"Debe incluir al menos un equipo para registrar la salida. Datos recibidos: {receivedRows}");
                await LoadLabList();
                return Page();
            }

            // Resolver gestión
            Management? activeMgmt = null;
            if (ManagementId.HasValue)
                activeMgmt = await _context.Managements.AsNoTracking()
                    .FirstOrDefaultAsync(m => m.Id == ManagementId.Value);
            if (activeMgmt == null && !IsWizard)
            {
                activeMgmt = await _managementContext.GetCurrentManagementAsync(ManagementType.Preventive);
            }

            if (activeMgmt == null)
            {
                TempData.Error("No hay una gestión activa para registrar la salida de equipos.");
                await LoadLabList();
                return Page();
            }

            var user = await _userManager.GetUserAsync(User);
            int created = 0;
            int skipped = 0;
            // D2: cada fila omitida registra su motivo real; el resumen ya no dice
            // siempre «por no tener técnico asignado».
            var skipReasons = new List<string>();

            await using var tx = await _context.Database.BeginTransactionAsync();
            try
            {
                foreach (var row in includedRows)
                {
                    var plan = await _context.ManagementPlans
                        .AsTracking()
                        .Include(p => p.Maintenance)
                        .Include(p => p.Departure).ThenInclude(d => d!.Items)
                        .Include(p => p.EquipmentUnit).ThenInclude(eu => eu!.Equipment)
                        .FirstOrDefaultAsync(p => p.Id == row.PlanId);

                    if (plan == null || plan.ManagementId != activeMgmt.Id
                        || plan.EquipmentUnitId != row.EquipmentUnitId
                        || plan.EquipmentUnit?.LaboratoryId != LabId
                        || plan.CurrentPhase != WizardPhase.Exit
                        || plan.CurrentState != WizardEquipmentState.AwaitingDeparture)
                    {
                        skipped++;
                        skipReasons.Add($"El plan #{row.PlanId} (equipo #{row.EquipmentUnitId}) ya no está pendiente de salida en esta gestión o laboratorio.");
                        continue;
                    }

                    // Técnico SIEMPRE debe venir de L-8; laboratorio debe estar asignado
                    if (plan.Maintenance?.TechnicianId == null || !plan.EquipmentUnitId.HasValue || plan.EquipmentUnit?.LaboratoryId == null)
                    {
                        skipped++;
                        skipReasons.Add($"El equipo #{row.EquipmentUnitId} no tiene técnico asignado en el registro de mantenimiento.");
                        continue;
                    }

                    var technicianId = plan.Maintenance.TechnicianId.Value;
                    var equipmentUnitId = plan.EquipmentUnitId.Value;
                    var productName = $"{plan.EquipmentUnit?.Equipment?.Name ?? "Equipo"} ({plan.EquipmentUnit?.InventoryNumber ?? "S/N"})";
                    var borrower = await _context.People.FindAsync(technicianId);
                    var inferredType = (borrower is Extern || borrower?.Category == PersonCategory.Externo)
                        ? DepartureType.ExternalMaintenance
                        : DepartureType.InternalMaintenance;

                    var draftDeparture = plan.Departure == null && plan.IsDraft && plan.DraftPhase == WizardPhase.Exit && plan.DepartureId.HasValue
                        ? await _context.Departures.IgnoreQueryFilters().AsTracking()
                            .Include(d => d.Items)
                            .FirstOrDefaultAsync(d => d.Id == plan.DepartureId.Value && d.ManagementId == plan.ManagementId && d.Status == LoanStatus.Cancelled)
                        : null;
                    if (plan.DepartureId.HasValue && plan.Departure == null && draftDeparture == null)
                    {
                        skipped++;
                        skipReasons.Add($"El equipo #{row.EquipmentUnitId} tenía una salida en borrador que ya no existe. Recargue el formulario.");
                        continue;
                    }

                    // D2: no prestar dos veces la misma unidad (mismo control que la salida
                    // individual). Solo en guardados definitivos; los borradores no prestan.
                    if (!saveDraft)
                    {
                        var codigoUnidad = plan.EquipmentUnit?.InventoryNumber ?? $"#{equipmentUnitId}";
                        var salidaPropiaId = plan.Departure?.Id ?? draftDeparture?.Id ?? 0;

                        var yaTieneSalidaActiva = await _context.Departures
                            .AnyAsync(d => d.EquipmentUnitId == equipmentUnitId
                                && d.Id != salidaPropiaId
                                && (d.Status == LoanStatus.Active || d.Status == LoanStatus.Overdue));

                        if (yaTieneSalidaActiva)
                        {
                            skipped++;
                            skipReasons.Add($"La unidad {codigoUnidad} ya tiene una salida activa.");
                            continue;
                        }

                        if (plan.EquipmentUnit?.CurrentStatus == EquipmentStatus.OnLoan)
                        {
                            skipped++;
                            skipReasons.Add($"La unidad {codigoUnidad} ya está en préstamo. Regularice su estado antes de registrar otra salida.");
                            continue;
                        }
                    }

                    var departure = plan.Departure ?? draftDeparture ?? new Departure
                    {
                        CreatedDate = DateTime.UtcNow,
                        CreatedById = user?.Id
                    };

                    departure.EquipmentUnitId = equipmentUnitId;
                    departure.BorrowerId = technicianId;
                    departure.Type = inferredType;
                    departure.DepartureDate = DepartureDate;
                    departure.EstimatedReturnDate = EstimatedReturnDate;
                    departure.DepartureObservations = null;
                    departure.Status = saveDraft ? LoanStatus.Cancelled : LoanStatus.Active;
                    departure.ManagementId = plan.ManagementId;
                    departure.LastModifiedDate = departure.Id == 0 ? null : DateTime.UtcNow;
                    if (departure.Id > 0) departure.ModifiedById = user?.Id;

                    if (departure.Id == 0)
                    {
                        _context.Departures.Add(departure);
                    }

                    // Ítem de salida derivado desde el equipo real, no desde el HTML.
                    // El borrador se carga con IgnoreQueryFilters: no reutilizar ítems retirados.
                    var item = departure.Items.FirstOrDefault(i => !i.IsRemoved) ?? new DepartureItem { Departure = departure };
                    item.EquipmentUnitId = equipmentUnitId;
                    item.ProductName = productName;
                    item.Quantity = 1m;
                    item.UnitOfMeasure = "UNIDAD";
                    item.Observations = null;
                    if (item.Id == 0)
                    {
                        _context.DepartureItems.Add(item);
                    }

                    // Actualizar estado del equipo
                    var unit = await _context.EquipmentUnits.FindAsync(equipmentUnitId);
                    if (!saveDraft && unit != null)
                        await _stateHistory.ChangeStatusAsync(unit, EquipmentStatus.OnLoan,
                            "Préstamo por salida de equipos (registro masivo).", userId: user?.Id);

                    // Vincular salida; solo el guardado final avanza a Kardex.
                    plan.Departure = departure;
                    if (saveDraft)
                    {
                        MarkDepartureDraft(plan);
                    }
                    else
                    {
                        plan.CurrentPhase = WizardPhase.Kardex;
                        plan.CurrentState = WizardEquipmentState.AwaitingKardex;
                        ClearDraft(plan);
                    }

                    await _context.SaveChangesAsync();
                    created++;
                }

                await tx.CommitAsync();
            }
            catch (Exception ex)
            {
                await tx.RollbackAsync();
                _logger.LogError(
                    ex,
                    "Error al registrar salidas masivas para gestion {ManagementId} y laboratorio {LaboratoryId}.",
                    ManagementId,
                    LabId);
                TempData.Error("No se pudieron registrar las salidas. Intente nuevamente.");
                await LoadLabList();
                return Page();
            }

            if (created == 0)
            {
                var attemptedRows = string.Join("; ", includedRows.Select((r, i) => $"#{i}: PlanId={r.PlanId}, EquipmentUnitId={r.EquipmentUnitId}"));
                _logger.LogWarning(
                    "No se registraron salidas masivas. Omitidos: {Skipped}. Motivos: {Motivos}. Filas: {AttemptedRows}.",
                    skipped,
                    string.Join(" | ", skipReasons),
                    attemptedRows);
                TempData.Error("No se registró ninguna salida. " + (skipReasons.Count > 0
                    ? $"Motivos: {ResumirMotivos(skipReasons)}"
                    : "Verifique el estado de los equipos seleccionados."));
                await LoadLabList();
                return Page();
            }

            if (saveDraft)
            {
                TempData.Success($"Borrador de la salida de equipos guardado para {created} equipo(s).");
                if (IsWizard)
                    return RedirectToPage("/Index", new { ShowWizard = true, Step = 4, SelectedLabId = LabId, ManagementId = activeMgmt.Id });
                return RedirectToPage("./Index");
            }

            var msg = $"{created} salida(s) registrada(s) correctamente.";
            if (skipped > 0) msg += $" {skipped} equipo(s) omitido(s): {ResumirMotivos(skipReasons)}";
            TempData.Success(msg);

            if (IsWizard)
                return RedirectToPage("/Index", new { ShowWizard = true, Step = 5, SelectedLabId = LabId, ManagementId = activeMgmt.Id });

            return RedirectToPage("./Index");
        }

        /// <summary>Junta los motivos de las filas omitidas sin desbordar TempData (cookie ~4 KB).</summary>
        private static string ResumirMotivos(List<string> motivos)
        {
            var visibles = motivos.Take(5).ToList();
            var resumen = string.Join(" ", visibles);
            if (motivos.Count > visibles.Count)
                resumen += $" (y {motivos.Count - visibles.Count} motivo(s) más).";
            return resumen;
        }

        private async Task LoadLabList()
        {
            var labs = await _context.Laboratories
                .Where(l => l.Status == GeneralStatus.Activo)
                .OrderBy(l => l.Name)
                .ToListAsync();
            LabList = new SelectList(labs, "Id", "Name", LabId);
            ViewData["IsWizard"] = IsWizard;
        }

        private static void MarkDepartureDraft(ManagementPlan plan)
        {
            plan.IsDraft = true;
            plan.DraftPhase = WizardPhase.Exit;
            plan.DraftSavedAt = DateTime.UtcNow;
            plan.DraftSummary = "Borrador de la salida de equipos guardado (datos parciales).";
            plan.CurrentPhase = WizardPhase.Exit;
            plan.CurrentState = WizardEquipmentState.AwaitingDeparture;
            plan.PlanStatus = ManagementPlanStatus.InProgress;
            plan.LastModifiedDate = DateTime.UtcNow;
        }

        private static void ClearDraft(ManagementPlan plan)
        {
            plan.IsDraft = false;
            plan.DraftPhase = null;
            plan.DraftSavedAt = null;
            plan.DraftSummary = null;
            plan.LastModifiedDate = DateTime.UtcNow;
        }
    }
}
