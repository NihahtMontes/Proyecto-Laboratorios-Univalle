using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Proyecto_Laboratorios_Univalle.Helpers;
using Proyecto_Laboratorios_Univalle.Models;
using Proyecto_Laboratorios_Univalle.Models.Enums;

namespace Proyecto_Laboratorios_Univalle.Pages.Catalogs.Subjects
{
    [Authorize(Roles = AuthorizationHelper.AdminRoles)]
    public class DeleteModel : PageModel
    {
        private readonly Proyecto_Laboratorios_Univalle.Data.ApplicationDbContext _context;
        private readonly ILogger<DeleteModel> _logger;

        public DeleteModel(
            Proyecto_Laboratorios_Univalle.Data.ApplicationDbContext context,
            ILogger<DeleteModel> logger)
        {
            _context = context;
            _logger = logger;
        }

        [BindProperty]
        public Subject Subject { get; set; } = default!;

        public async Task<IActionResult> OnGetAsync(int? id)
        {
            if (id == null) return NotFound();

            // Subject no tiene query filter global: cargar incluyendo cualquier estado para mostrar
            var subject = await _context.Subjects
                .AsNoTracking()
                .Include(s => s.Career)
                .FirstOrDefaultAsync(s => s.Id == id);

            if (subject == null) return NotFound();

            Subject = subject;
            return Page();
        }

        public async Task<IActionResult> OnPostAsync(int? id)
        {
            if (id == null) return NotFound();

            // Subject no tiene query filter global: cargar con AsTracking para modificar
            var subject = await _context.Subjects
                .AsTracking()
                .FirstOrDefaultAsync(s => s.Id == id);

            if (subject == null) return NotFound();

            // La baja revisa dependencias antes del soft delete: prácticas activas, grupos de materia
            // activos y kit de materia. Con cualquiera, la baja se bloquea (QA 2026-10-18 y F22).
            var motivos = await GetBlockingReasonsAsync(subject.Id);
            if (motivos.Count > 0)
            {
                TempData.Error($"No se puede dar de baja la materia '{subject.Name}': {string.Join("; ", motivos)}. Resuelva esas referencias o intente nuevamente.");
                return RedirectToPage("./Delete", new { id });
            }

            // Soft Delete: baja lógica para auditoría
            subject.Status = GeneralStatus.Eliminado;

            try
            {
                await _context.SaveChangesAsync();
                TempData.Success($"La materia '{subject.Name}' ha sido dada de baja del catálogo académico.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "No se pudo dar de baja la materia {SubjectId}.", id);
                TempData.Error("No se pudo dar de baja la materia. Intente nuevamente.");
                return RedirectToPage("./Delete", new { id });
            }

            return RedirectToPage("./Index");
        }

        /// <summary>Motivos por los que la materia aún no puede darse de baja (vacío si está libre de dependencias).</summary>
        private async Task<List<string>> GetBlockingReasonsAsync(int subjectId)
        {
            // Practice y CourseGroup filtran Eliminado y SubjectKitItem filtra IsRemoved por query filter global.
            var motivos = new List<string>();

            var practices = await _context.Practices.AsNoTracking()
                .CountAsync(p => p.SubjectId == subjectId);
            if (practices > 0)
                motivos.Add($"tiene {practices} práctica(s) activa(s)");

            var groups = await _context.CourseGroups.AsNoTracking()
                .CountAsync(g => g.SubjectId == subjectId);
            if (groups > 0)
                motivos.Add($"tiene {groups} grupo(s) de materia activo(s)");

            var kitItems = await _context.SubjectKitItems.AsNoTracking()
                .CountAsync(k => k.SubjectId == subjectId);
            if (kitItems > 0)
                motivos.Add($"tiene {kitItems} artículo(s) en su kit de materia");

            return motivos;
        }
    }
}