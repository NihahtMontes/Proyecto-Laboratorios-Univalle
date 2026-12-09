using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Proyecto_Laboratorios_Univalle.Helpers;
using Proyecto_Laboratorios_Univalle.Models;
using Proyecto_Laboratorios_Univalle.Models.Enums;

namespace Proyecto_Laboratorios_Univalle.Pages.Persons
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
        public Person Person { get; set; } = default!;

        public async Task<IActionResult> OnGetAsync(int? id)
        {
            if (id == null)
            {
                return NotFound();
            }

            // Retrieve the person including audit details
            var person = await _context.People
                .Include(p => p.CreatedBy)
                .Include(p => p.ModifiedBy)
                .FirstOrDefaultAsync(m => m.Id == id);

            if (person == null)
            {
                return NotFound();
            }

            Person = person;
            return Page();
        }

        public async Task<IActionResult> OnPostAsync(int? id)
        {
            if (id == null)
            {
                return NotFound();
            }

            // Find the person in the database
            var person = await _context.People.FindAsync(id);
            if (person == null)
            {
                return NotFound();
            }

            // Check if already deleted
            if (person.Status == GeneralStatus.Eliminado)
            {
                TempData.Warning($"La identidad de '{person.FullName}' ya se encuentra dada de baja.");
                return RedirectToPage("./Index");
            }

            // La baja revisa dependencias antes del soft delete: grupos de materia donde es docente,
            // planificaciones vigentes (no Cancelada, Rechazada ni Finalizada) como docente a partir de
            // hoy y usuario activo vinculado. Con cualquiera, la baja se bloquea.
            var motivos = await GetBlockingReasonsAsync(person.Id);
            if (motivos.Count > 0)
            {
                TempData.Error($"No se puede dar de baja a '{person.FullName}': {string.Join("; ", motivos)}. Resuelva esas referencias o intente nuevamente.");
                return RedirectToPage("./Delete", new { id });
            }

            // Perform Soft Delete (Logic Delete for Audit)
            person.Status = GeneralStatus.Eliminado;
            person.LastModifiedDate = DateTime.UtcNow;

            // Get current user for audit tracking
            var currentUser = await _userManager.GetUserAsync(User);
            if (currentUser != null)
            {
                person.ModifiedById = currentUser.Id;
            }

            try
            {
                _context.People.Update(person);
                await _context.SaveChangesAsync();
                TempData.Success($"La identidad de '{person.FullName}' ha sido dada de baja correctamente.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "No se pudo dar de baja a la persona {PersonId}.", id);
                TempData.Error("No se pudo procesar la baja. Intente nuevamente.");
                return RedirectToPage("./Delete", new { id });
            }

            return RedirectToPage("./Index");
        }

        /// <summary>Motivos por los que la persona aún no puede darse de baja (vacío si está libre de dependencias).</summary>
        private async Task<List<string>> GetBlockingReasonsAsync(int personId)
        {
            // CourseGroup y Planning filtran sus bajas por query filter global (Eliminado / IsDeleted).
            var today = BoliviaTime.Today;
            var motivos = new List<string>();

            var groups = await _context.CourseGroups.AsNoTracking()
                .CountAsync(g => g.TeacherPersonId == personId);
            if (groups > 0)
                motivos.Add($"es docente de {groups} grupo(s) de materia");

            var closing = new[] { PlanningStatus.Cancelled, PlanningStatus.Rejected, PlanningStatus.Finalized };
            var plannings = await _context.Plannings.AsNoTracking()
                .CountAsync(p => p.TeacherPersonId == personId && !closing.Contains(p.Status)
                                 && p.ScheduledDate >= today);
            if (plannings > 0)
                motivos.Add($"tiene {plannings} planificación(es) vigente(s) a partir de hoy como docente");

            var users = await _context.Users.AsNoTracking()
                .CountAsync(u => u.PersonId == personId && u.Status == GeneralStatus.Activo);
            if (users > 0)
                motivos.Add($"tiene {users} usuario(s) activo(s) vinculado(s)");

            return motivos;
        }
    }
}
