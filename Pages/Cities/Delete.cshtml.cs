using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Proyecto_Laboratorios_Univalle.Helpers;
using Proyecto_Laboratorios_Univalle.Models;
using Proyecto_Laboratorios_Univalle.Models.Enums;

namespace Proyecto_Laboratorios_Univalle.Pages.Cities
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
        public City City { get; set; } = default!;

        public async Task<IActionResult> OnGetAsync(int? id)
        {
            if (id == null) return NotFound();

            var city = await _context.Cities
                .Include(c => c.Country)
                .Include(m => m.CreatedBy)
                .Include(m => m.ModifiedBy)
                .FirstOrDefaultAsync(m => m.Id == id);

            if (city == null) return NotFound();
            
            City = city;
            return Page();
        }

        public async Task<IActionResult> OnPostAsync(int? id)
        {
            if (id == null) return NotFound();

            var city = await _context.Cities.FindAsync(id);
            if (city == null) return NotFound();

            // La baja revisa dependencias antes del soft delete: laboratorios activos que la usan.
            // Con cualquiera, la baja se bloquea.
            var motivos = await GetBlockingReasonsAsync(id.Value);
            if (motivos.Count > 0)
            {
                TempData.Error($"No se puede dar de baja la ciudad '{city.Name}': {string.Join("; ", motivos)}. Resuelva esas referencias o intente nuevamente.");
                return RedirectToPage("./Delete", new { id });
            }

            // Perform Soft Delete (Logic Delete)
            city.Status = GeneralStatus.Eliminado;
            city.LastModifiedDate = DateTime.UtcNow;

            var currentUser = await _userManager.GetUserAsync(User);
            if (currentUser != null)
            {
                city.ModifiedById = currentUser.Id;
            }

            try
            {
                _context.Attach(city).State = EntityState.Modified;
                await _context.SaveChangesAsync();
                TempData.Success($"La localidad '{city.Name}' ha sido dada de baja del sistema.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "No se pudo dar de baja la ciudad {CityId}.", id);
                TempData.Error("No se pudo dar de baja la ciudad. Intente nuevamente.");
                return RedirectToPage("./Delete", new { id });
            }

            return RedirectToPage("./Index");
        }

        /// <summary>Motivos por los que la ciudad aún no puede darse de baja (vacío si está libre de dependencias).</summary>
        private async Task<List<string>> GetBlockingReasonsAsync(int cityId)
        {
            // Laboratory filtra Eliminado por query filter global: solo cuentan los laboratorios activos.
            var motivos = new List<string>();

            var laboratories = await _context.Laboratories.AsNoTracking()
                .CountAsync(l => l.CityId == cityId);
            if (laboratories > 0)
                motivos.Add($"la usan {laboratories} laboratorio(s) activo(s)");

            return motivos;
        }
    }
}
