using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Proyecto_Laboratorios_Univalle.Helpers;
using Proyecto_Laboratorios_Univalle.Models;
using Proyecto_Laboratorios_Univalle.Models.Enums;

namespace Proyecto_Laboratorios_Univalle.Pages.Catalogs.Articles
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
        public Article Article { get; set; } = default!;

        public async Task<IActionResult> OnGetAsync(int? id)
        {
            if (id == null) return NotFound();

            // Article tiene query filter global: el Eliminado se filtra automáticamente.
            var article = await _context.Articles
                .AsNoTracking()
                .Include(a => a.ArticleCategory)
                .Include(a => a.MeasurementUnit)
                .FirstOrDefaultAsync(a => a.Id == id);

            if (article == null) return NotFound();

            Article = article;
            return Page();
        }

        public async Task<IActionResult> OnPostAsync(int? id)
        {
            if (id == null) return NotFound();

            var article = await _context.Articles
                .AsTracking()
                .FirstOrDefaultAsync(a => a.Id == id);

            if (article == null) return NotFound();

            // La baja revisa dependencias antes del soft delete: existencia en laboratorios, recetas de
            // práctica, kits de materia y requerimientos de planificaciones vigentes (no Cancelada,
            // Rechazada ni Finalizada) con fecha de hoy en adelante. Con cualquiera, la baja se bloquea.
            var motivos = await GetBlockingReasonsAsync(id.Value);
            if (motivos.Count > 0)
            {
                TempData.Error($"No se puede dar de baja el artículo '{article.Name}': {string.Join("; ", motivos)}. Resuelva esas referencias o intente nuevamente.");
                return RedirectToPage("./Delete", new { id });
            }

            // Soft delete: baja lógica preservando auditoría.
            article.Status = GeneralStatus.Eliminado;
            article.LastModifiedDate = DateTime.UtcNow;

            try
            {
                await _context.SaveChangesAsync();
                TempData.Success($"El artículo '{article.Name}' ha sido dado de baja del catálogo.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "No se pudo dar de baja el artículo {ArticleId}.", id);
                TempData.Error("No se pudo dar de baja el artículo. Intente nuevamente.");
                return RedirectToPage("./Delete", new { id });
            }

            return RedirectToPage("./Index");
        }

        /// <summary>Motivos por los que el artículo aún no puede darse de baja (vacío si está libre de dependencias).</summary>
        private async Task<List<string>> GetBlockingReasonsAsync(int articleId)
        {
            var today = BoliviaTime.Today;
            var motivos = new List<string>();

            var stockRows = await _context.ArticleStocks.AsNoTracking()
                .Where(s => s.ArticleId == articleId && s.AvailableQuantity > 0)
                .Select(s => s.AvailableQuantity)
                .ToListAsync();
            if (stockRows.Count > 0)
                motivos.Add($"tiene {stockRows.Sum():0.##} de existencia en {stockRows.Count} laboratorio(s)");

            var recipes = await _context.PracticeRequirements.AsNoTracking()
                .CountAsync(r => r.ArticleId == articleId && !r.IsRemoved);
            if (recipes > 0)
                motivos.Add($"está en {recipes} receta(s) de práctica");

            var kitItems = await _context.SubjectKitItems.AsNoTracking()
                .CountAsync(k => k.ArticleId == articleId && !k.IsRemoved);
            if (kitItems > 0)
                motivos.Add($"está en {kitItems} kit(s) de materia");

            var closing = new[] { PlanningStatus.Cancelled, PlanningStatus.Rejected, PlanningStatus.Finalized };
            var requirements = await _context.PlanningRequirements.AsNoTracking()
                .Where(r => r.ArticleId == articleId && !closing.Contains(r.Planning.Status)
                            && r.Planning.ScheduledDate >= today)
                .CountAsync();
            if (requirements > 0)
                motivos.Add($"tiene {requirements} requerimiento(s) en planificaciones vigentes a partir de hoy");

            return motivos;
        }
    }
}