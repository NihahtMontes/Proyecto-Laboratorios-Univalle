using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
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
/// L-9 en pantalla: reprogramaciones y reposiciones de una gestión con origen y destino completos, docente anterior →
/// nuevo, motivo (del día y del bloque) y estado actual, con filtros y descarga en Excel con los mismos filtros.
/// </summary>
[Authorize(Roles = AuthorizationHelper.ManagementRoles)]
public class L9Model : PageModel
{
    private readonly ApplicationDbContext _context;
    private readonly IAcademicManagementService _managements;
    private readonly IReportService _reports;

    public L9Model(ApplicationDbContext context, IAcademicManagementService managements, IReportService reports)
    {
        _context = context;
        _managements = managements;
        _reports = reports;
    }

    [BindProperty(SupportsGet = true)] public int? ManagementId { get; set; }
    [BindProperty(SupportsGet = true)] public DateTime? From { get; set; }
    [BindProperty(SupportsGet = true)] public DateTime? To { get; set; }
    /// <summary>«reprogramacion», «reposicion» o vacío (ambos).</summary>
    [BindProperty(SupportsGet = true)] public string? Type { get; set; }
    [BindProperty(SupportsGet = true)] public int? LaboratoryId { get; set; }
    [BindProperty(SupportsGet = true)] public int? TeacherPersonId { get; set; }
    [BindProperty(SupportsGet = true)] public string? Code { get; set; }

    public IReadOnlyList<AcademicManagementSummary> Managements { get; private set; } = [];
    public AcademicManagementSummary? Management { get; private set; }
    public IReadOnlyList<L9ReportRow> Rows { get; private set; } = [];
    public SelectList Laboratories { get; private set; } = new(Enumerable.Empty<SelectListItem>());
    public SelectList Teachers { get; private set; } = new(Enumerable.Empty<SelectListItem>());
    public string? RangeError { get; private set; }

    public int TotalCount => Rows.Count;
    public int RescheduleCount => Rows.Count(r => !r.EsReposicion);
    public int RecoveryCount => Rows.Count(r => r.EsReposicion);
    public bool HasFilters => From.HasValue || To.HasValue || !string.IsNullOrEmpty(Type) || LaboratoryId.HasValue
        || TeacherPersonId.HasValue || !string.IsNullOrWhiteSpace(Code);

    /// <summary>Descarga del Excel con los mismos filtros de la pantalla.</summary>
    public string DownloadUrl
    {
        get
        {
            var query = new Dictionary<string, string?>
            {
                ["managementId"] = ManagementId?.ToString(),
                ["from"] = From?.ToString("yyyy-MM-dd"),
                ["to"] = To?.ToString("yyyy-MM-dd"),
                ["type"] = Type,
                ["laboratoryId"] = LaboratoryId?.ToString(),
                ["teacherPersonId"] = TeacherPersonId?.ToString(),
                ["code"] = string.IsNullOrWhiteSpace(Code) ? null : Code.Trim()
            };
            return Microsoft.AspNetCore.WebUtilities.QueryHelpers.AddQueryString("/api/reports/download/l9",
                query.Where(kv => !string.IsNullOrEmpty(kv.Value)).ToDictionary(kv => kv.Key, kv => kv.Value));
        }
    }

    public async Task<IActionResult> OnGetAsync()
    {
        Managements = await _managements.ListAsync();
        Management = await _managements.ResolveAsync(ManagementId);
        ManagementId = Management?.Id;
        if (Type is not (L9Filter.Reprogramacion or L9Filter.Reposicion)) Type = null;
        if (LaboratoryId <= 0) LaboratoryId = null;
        if (TeacherPersonId <= 0) TeacherPersonId = null;

        var labs = await _context.Laboratories.AsNoTracking()
            .Where(l => l.Status == GeneralStatus.Activo).OrderBy(l => l.Code)
            .Select(l => new { l.Id, Name = l.Code + " · " + l.Name }).ToListAsync();
        Laboratories = new SelectList(labs, "Id", "Name", LaboratoryId);
        if (Management == null) return Page();

        // Docentes que aparecen en algún movimiento de la gestión (como original o como nuevo).
        var managementId = Management.Id;
        var teacherIds = await _context.Reschedulings.AsNoTracking()
            .Where(r => r.OriginPlanning.ManagementId == managementId)
            .Select(r => r.OriginTeacherPersonId)
            .Union(_context.Reschedulings.AsNoTracking()
                .Where(r => r.OriginPlanning.ManagementId == managementId)
                .Select(r => r.DestinationTeacherPersonId))
            .ToListAsync();
        var teachers = await _context.Interns.AsNoTracking()
            .Where(i => teacherIds.Contains(i.Id)).OrderBy(i => i.Name)
            .Select(i => new { i.Id, i.Name }).ToListAsync();
        Teachers = new SelectList(teachers, "Id", "Name", TeacherPersonId);

        if (From.HasValue && To.HasValue && From.Value.Date > To.Value.Date)
        {
            RangeError = "La fecha inicial supera la final: se muestra toda la gestión.";
            From = To = null;
        }
        Rows = await _reports.GetL9ReportRowsAsync(new L9Filter(managementId, From, To, Type, LaboratoryId, TeacherPersonId,
            string.IsNullOrWhiteSpace(Code) ? null : Code.Trim()));
        return Page();
    }
}
