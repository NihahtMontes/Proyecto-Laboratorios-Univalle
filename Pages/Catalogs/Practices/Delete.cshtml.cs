using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Proyecto_Laboratorios_Univalle.Data;
using Proyecto_Laboratorios_Univalle.Helpers;
using Proyecto_Laboratorios_Univalle.Models;
using Proyecto_Laboratorios_Univalle.Models.Enums;

namespace Proyecto_Laboratorios_Univalle.Pages.Catalogs.Practices
{
    [Authorize(Roles = AuthorizationHelper.AdminRoles)]
    public class DeleteModel : PageModel
    {
        private readonly ApplicationDbContext _context;
        private readonly ILogger<DeleteModel> _logger;

        public DeleteModel(ApplicationDbContext context, ILogger<DeleteModel> logger)
        {
            _context = context;
            _logger = logger;
        }

        [BindProperty]
        public Proyecto_Laboratorios_Univalle.Models.Practice Practice { get; set; } = default!;

        public async Task<IActionResult> OnGetAsync(int? id)
        {
            if (id == null) return NotFound();

            var practice = await _context.Practices
                .AsNoTracking()
                .Include(p => p.Subject)
                .ThenInclude(s => s!.Career)
                .FirstOrDefaultAsync(p => p.Id == id);

            if (practice == null) return NotFound();

            Practice = practice;
            return Page();
        }

        public async Task<IActionResult> OnPostAsync(int? id)
        {
            if (id == null) return NotFound();

            var practice = await _context.Practices.FindAsync(id);
            if (practice == null) return NotFound();

            // La baja revisa dependencias antes del soft delete: planificaciones vigentes (no Cancelada,
            // Rechazada ni Finalizada) con fecha de hoy en adelante y programaciones activas. Con
            // cualquiera, la baja se bloquea.
            var motivos = await GetBlockingReasonsAsync(id.Value);
            if (motivos.Count > 0)
            {
                TempData.Error($"No se puede dar de baja la práctica '{practice.Name}': {string.Join("; ", motivos)}. Resuelva esas referencias o intente nuevamente.");
                return RedirectToPage("./Delete", new { id });
            }

            // Soft delete: marcado como baja lógica preservando integridad histórica.
            practice.Status = GeneralStatus.Eliminado;

            try
            {
                // NoTracking global: FindAsync devuelve la entidad sin seguimiento; sin Attach la baja no persistía.
                _context.Attach(practice).State = EntityState.Modified;
                await _context.SaveChangesAsync();
                TempData.Success($"La Práctica '{practice.Code}' ha sido dada de baja del catálogo institucional.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "No se pudo dar de baja la práctica {PracticeId}", id);
                TempData.Error("No se pudo dar de baja la práctica. Intente nuevamente.");
                return RedirectToPage("./Delete", new { id });
            }

            return RedirectToPage("./Index");
        }

        /// <summary>Motivos por los que la práctica aún no puede darse de baja (vacío si está libre de dependencias).</summary>
        private async Task<List<string>> GetBlockingReasonsAsync(int practiceId)
        {
            // Planning y PracticeSchedule filtran IsDeleted por query filter global; las planificaciones se
            // vinculan a la práctica a través de su programación (PracticeSchedule.PracticeId).
            var today = BoliviaTime.Today;
            var motivos = new List<string>();

            var closing = new[] { PlanningStatus.Cancelled, PlanningStatus.Rejected, PlanningStatus.Finalized };
            var plannings = await _context.Plannings.AsNoTracking()
                .CountAsync(p => p.PracticeSchedule!.PracticeId == practiceId && !closing.Contains(p.Status)
                                 && p.ScheduledDate >= today);
            if (plannings > 0)
                motivos.Add($"tiene {plannings} planificación(es) vigente(s) a partir de hoy");

            var schedules = await _context.PracticeSchedules.AsNoTracking()
                .CountAsync(s => s.PracticeId == practiceId);
            if (schedules > 0)
                motivos.Add($"tiene {schedules} programación(es) activa(s)");

            return motivos;
        }
    }
}