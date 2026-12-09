using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Proyecto_Laboratorios_Univalle.Helpers;
using Proyecto_Laboratorios_Univalle.Models;
using Proyecto_Laboratorios_Univalle.Models.Enums;

namespace Proyecto_Laboratorios_Univalle.Pages.Laboratories
{
    [Authorize(Roles = AuthorizationHelper.AdminRoles)]
    public class DeleteModel : PageModel
    {
        private readonly Proyecto_Laboratorios_Univalle.Data.ApplicationDbContext _context;
        private readonly UserManager<User> _userManager;
        private readonly ILogger<DeleteModel> _logger;

        public DeleteModel(
            Proyecto_Laboratorios_Univalle.Data.ApplicationDbContext context,
            UserManager<User> userManager,
            ILogger<DeleteModel> logger)
        {
            _context = context;
            _userManager = userManager;
            _logger = logger;
        }

        [BindProperty]
        public Laboratory Laboratory { get; set; } = default!;

        public async Task<IActionResult> OnGetAsync(int? id)
        {
            if (id == null) return NotFound();

            var laboratory = await _context.Laboratories
                .Include(l => l.Faculty)
                .Include(l => l.CreatedBy)
                .Include(l => l.ModifiedBy)
                .FirstOrDefaultAsync(m => m.Id == id);

            if (laboratory == null) return NotFound();
            
            Laboratory = laboratory;
            return Page();
        }

        public async Task<IActionResult> OnPostAsync(int? id)
        {
            if (id == null) return NotFound();

            var laboratory = await _context.Laboratories.FindAsync(id);
            if (laboratory == null) return NotFound();

            // La baja revisa dependencias antes del soft delete: planificaciones vigentes (no Cancelada,
            // Rechazada ni Finalizada) con fecha de hoy en adelante, existencias mayores a cero y unidades
            // de equipo activas asignadas al laboratorio. Con cualquiera, la baja se bloquea.
            var motivos = await GetBlockingReasonsAsync(id.Value);
            if (motivos.Count > 0)
            {
                TempData.Error($"No se puede dar de baja el laboratorio '{laboratory.Name}': {string.Join("; ", motivos)}. Resuelva esas referencias o intente nuevamente.");
                return RedirectToPage("./Delete", new { id });
            }

            // Perform Soft Delete (Logic Delete for Audit)
            laboratory.Status = GeneralStatus.Eliminado;
            laboratory.LastModifiedDate = DateTime.UtcNow;

            var currentUser = await _userManager.GetUserAsync(User);
            if (currentUser != null)
            {
                laboratory.ModifiedById = currentUser.Id;
            }

            try
            {
                _context.Attach(laboratory).State = EntityState.Modified;
                await _context.SaveChangesAsync();
                TempData.Success($"El laboratorio '{laboratory.Name}' ha sido dado de baja del sistema institucional.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "No se pudo dar de baja el laboratorio {LaboratoryId}.", id);
                TempData.Error("No se pudo dar de baja el laboratorio. Intente nuevamente.");
                return RedirectToPage("./Delete", new { id });
            }

            return RedirectToPage("./Index");
        }

        /// <summary>Motivos por los que el laboratorio aún no puede darse de baja (vacío si está libre de dependencias).</summary>
        private async Task<List<string>> GetBlockingReasonsAsync(int laboratoryId)
        {
            var today = BoliviaTime.Today;
            var motivos = new List<string>();

            var closing = new[] { PlanningStatus.Cancelled, PlanningStatus.Rejected, PlanningStatus.Finalized };
            var plannings = await _context.Plannings.AsNoTracking()
                .CountAsync(p => p.LaboratoryId == laboratoryId && !closing.Contains(p.Status)
                                 && p.ScheduledDate >= today);
            if (plannings > 0)
                motivos.Add($"tiene {plannings} planificación(es) vigente(s) a partir de hoy");

            var stockRows = await _context.ArticleStocks.AsNoTracking()
                .Where(s => s.LaboratoryId == laboratoryId && s.AvailableQuantity > 0)
                .Select(s => s.AvailableQuantity)
                .ToListAsync();
            if (stockRows.Count > 0)
                motivos.Add($"tiene {stockRows.Count} artículo(s) con existencia (total {stockRows.Sum():0.##})");

            var retired = new[] { EquipmentStatus.Decommissioned, EquipmentStatus.Dismantled, EquipmentStatus.Deleted };
            var units = await _context.EquipmentUnits.AsNoTracking()
                .CountAsync(u => u.LaboratoryId == laboratoryId && !retired.Contains(u.CurrentStatus));
            if (units > 0)
                motivos.Add($"tiene {units} unidad(es) de equipo activa(s) asignada(s)");

            return motivos;
        }
    }
}
