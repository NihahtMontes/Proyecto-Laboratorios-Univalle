using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Proyecto_Laboratorios_Univalle.Helpers;
using Proyecto_Laboratorios_Univalle.Models;
using Proyecto_Laboratorios_Univalle.Models.Enums;

namespace Proyecto_Laboratorios_Univalle.Pages.AssetView
{
    [Authorize(Roles = AuthorizationHelper.ManagementRoles)]
    public class UnitsModel : PageModel
    {
        private const int PageSize = 20;
        private readonly Proyecto_Laboratorios_Univalle.Data.ApplicationDbContext _context;

        private readonly Proyecto_Laboratorios_Univalle.Services.IEquipmentStateHistoryService _stateHistory;

        public UnitsModel(Proyecto_Laboratorios_Univalle.Data.ApplicationDbContext context, Proyecto_Laboratorios_Univalle.Services.IEquipmentStateHistoryService stateHistory)
        {
            _context = context;
            _stateHistory = stateHistory;
        }

        [BindProperty(SupportsGet = true)]
        public EquipmentTypeClassification Classification { get; set; } = EquipmentTypeClassification.Otro;

        [BindProperty(SupportsGet = true)]
        public string? SearchTerm { get; set; }

        [BindProperty(SupportsGet = true)]
        public int? PageIndex { get; set; }

        public string ClassificationName => EnumHelper.GetDisplayName(Classification);

        public PaginatedList<EquipmentUnit> Units { get; set; } = new(new List<EquipmentUnit>(), 0, 1, PageSize);

        public async Task<IActionResult> OnGetAsync()
        {
            if (!EquipmentClassificationRules.IsValidEquipmentSubclassification(Classification))
                return RedirectToPage("./OtherUnits");

            await LoadUnitsAsync(PageIndex ?? 1);
            return Page();
        }

        public async Task<IActionResult> OnPostDeleteUnitAsync(int id)
        {
            var unit = await _context.EquipmentUnits
                .Include(u => u.Equipment)
                .AsTracking()
                .FirstOrDefaultAsync(u => u.Id == id);

            if (unit == null)
            {
                TempData.Warning("La unidad fisica ya no esta disponible.");
                return RedirectToPage(new { classification = Classification, searchTerm = SearchTerm, pageIndex = PageIndex });
            }

            // La baja revisa dependencias antes del soft delete: salidas/préstamos activos (Activo o
            // Vencido) de la unidad o de sus líneas de salida, o que la unidad esté en préstamo. Con
            // cualquiera, la baja se bloquea.
            var motivos = await GetBlockingReasonsAsync(unit);
            if (motivos.Count > 0)
            {
                TempData.Error($"No se puede dar de baja la unidad '{unit.Equipment?.Name ?? "Equipo"} ({unit.InventoryNumber})': {string.Join("; ", motivos)}. Resuelva esas referencias o intente nuevamente.");
                return RedirectToPage(new { classification = Classification, searchTerm = SearchTerm, pageIndex = PageIndex });
            }

            await _stateHistory.ChangeStatusAsync(unit, EquipmentStatus.Deleted, "Dado de baja.");
            unit.LastModifiedDate = DateTime.UtcNow;
            await _context.SaveChangesAsync();

            TempData.Success($"Unidad {unit.Equipment?.Name ?? "Equipo"} ({unit.InventoryNumber}) dada de baja correctamente.");
            return RedirectToPage(new { classification = Classification, searchTerm = SearchTerm, pageIndex = PageIndex });
        }

        /// <summary>Motivos por los que la unidad aún no puede darse de baja (vacío si está libre de dependencias).</summary>
        private async Task<List<string>> GetBlockingReasonsAsync(EquipmentUnit unit)
        {
            // Departures y DepartureItems filtran sus bajas por query filter global (Cancelado / IsRemoved).
            var motivos = new List<string>();

            var departures = await _context.Departures.AsNoTracking()
                .CountAsync(d => d.EquipmentUnitId == unit.Id
                                 && (d.Status == LoanStatus.Active || d.Status == LoanStatus.Overdue));
            if (departures > 0)
                motivos.Add($"tiene {departures} salida(es)/préstamo(s) activo(s)");

            var items = await _context.DepartureItems.AsNoTracking()
                .CountAsync(i => i.EquipmentUnitId == unit.Id
                                 && (i.Departure!.Status == LoanStatus.Active || i.Departure!.Status == LoanStatus.Overdue));
            if (items > 0)
                motivos.Add($"está en {items} línea(s) de salida activa(s)");

            if (unit.CurrentStatus == EquipmentStatus.OnLoan)
                motivos.Add("se encuentra en préstamo");

            return motivos;
        }

        private async Task LoadUnitsAsync(int pageIndex)
        {
            var query = _context.EquipmentUnits
                .Include(u => u.Equipment)
                .Include(u => u.Laboratory)
                .Where(u => u.Equipment != null &&
                            u.Equipment.ClassificationReviewStatus == EquipmentClassificationReviewStatus.Confirmed &&
                            u.Equipment.Category == EquipmentCategory.Equipment &&
                            u.Equipment.TypeClassification == Classification);

            if (!string.IsNullOrWhiteSpace(SearchTerm))
            {
                var term = SearchTerm.Trim().ToLower();
                query = query.Where(u =>
                    u.Equipment!.Name.ToLower().Contains(term) ||
                    u.InventoryNumber.ToLower().Contains(term) ||
                    (u.SerialNumber != null && u.SerialNumber.ToLower().Contains(term)));
            }

            Units = await PaginatedList<EquipmentUnit>.CreateAsync(
                query.OrderBy(u => u.Equipment!.Name).ThenBy(u => u.InventoryNumber),
                pageIndex,
                PageSize);
        }
    }
}
