using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Proyecto_Laboratorios_Univalle.Data;
using Proyecto_Laboratorios_Univalle.Helpers;
using Proyecto_Laboratorios_Univalle.Models.Enums;

namespace Proyecto_Laboratorios_Univalle.Pages.Career
{
    [Authorize(Roles = AuthorizationHelper.AdminRoles)]
    public class DeleteModel : PageModel
    {
        private readonly ApplicationDbContext _context;

        public DeleteModel(ApplicationDbContext context)
        {
            _context = context;
        }

        [BindProperty]
        public Proyecto_Laboratorios_Univalle.Models.Career Career { get; set; } = default!;

        public async Task<IActionResult> OnGetAsync(int? id)
        {
            if (id == null) return NotFound();

            var career = await _context.Careers
                .Include(c => c.Facultad)
                .FirstOrDefaultAsync(m => m.Id == id);

            if (career == null) return NotFound();
            
            Career = career;
            return Page();
        }

        public async Task<IActionResult> OnPostAsync(int? id)
        {
            if (id == null) return NotFound();

            var career = await _context.Careers.FindAsync(id);
            if (career != null)
            {
                // La baja revisa dependencias antes del soft delete: materias activas, grupos de
                // estudiantes y usuarios/estudiantes activos que apuntan a la carrera. Con cualquiera,
                // la baja se bloquea.
                var motivos = await GetBlockingReasonsAsync(career.Id, career.Name);
                if (motivos.Count > 0)
                {
                    TempData.Error($"No se puede dar de baja la carrera '{career.Name}': {string.Join("; ", motivos)}. Resuelva esas referencias o intente nuevamente.");
                    return RedirectToPage("./Delete", new { id });
                }

                // Soft delete
                career.Status = GeneralStatus.Eliminado;
                // NoTracking global: FindAsync devuelve la entidad sin seguimiento; sin Attach la baja no persistía.
                _context.Attach(career).State = EntityState.Modified;
                await _context.SaveChangesAsync();
                TempData.Success("Carrera eliminada correctamente.");
            }

            return RedirectToPage("./Index");
        }

        /// <summary>Motivos por los que la carrera aún no puede darse de baja (vacío si está libre de dependencias).</summary>
        private async Task<List<string>> GetBlockingReasonsAsync(int careerId, string careerName)
        {
            // Subject y StudentGroup no tienen query filter global: se filtra Eliminado a mano.
            var motivos = new List<string>();

            var subjects = await _context.Subjects.AsNoTracking()
                .CountAsync(s => s.CareerId == careerId && s.Status != GeneralStatus.Eliminado);
            if (subjects > 0)
                motivos.Add($"tiene {subjects} materia(s) activa(s)");

            var groups = await _context.StudentGroups.AsNoTracking()
                .CountAsync(g => g.CareerId == careerId && g.Status != GeneralStatus.Eliminado);
            if (groups > 0)
                motivos.Add($"tiene {groups} grupo(s) de estudiantes");

            // Los usuarios apuntan a la carrera por el texto de su departamento (el registro lo guarda así).
            var name = careerName.Trim();
            var users = await _context.Users.AsNoTracking()
                .CountAsync(u => u.Status == GeneralStatus.Activo && u.Department != null && u.Department.Trim() == name);
            if (users > 0)
                motivos.Add($"tiene {users} usuario(s)/estudiante(s) activo(s) asignado(s)");

            return motivos;
        }
    }
}
