using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Proyecto_Laboratorios_Univalle.Data;
using Proyecto_Laboratorios_Univalle.Helpers;
using Proyecto_Laboratorios_Univalle.Models;
using Proyecto_Laboratorios_Univalle.Models.Enums;
using Proyecto_Laboratorios_Univalle.Services;

namespace Proyecto_Laboratorios_Univalle.Pages.Catalogs.CourseGroups;

/// <summary>Asignar varios grupos de materia a un docente de una vez.</summary>
[Authorize(Roles = AuthorizationHelper.AdminRoles)]
public class DocenteModel : PageModel
{
    private readonly ApplicationDbContext _context;
    private readonly IAcademicManagementService _managements;
    private readonly IStudentGroupService _groups;
    private readonly IGroupScheduleService _schedule;

    public DocenteModel(ApplicationDbContext context, IAcademicManagementService managements,
        IStudentGroupService groups, IGroupScheduleService schedule)
    {
        _context = context;
        _managements = managements;
        _groups = groups;
        _schedule = schedule;
    }

    [BindProperty(SupportsGet = true)]
    public int? TeacherId { get; set; }

    [BindProperty(SupportsGet = true)]
    public int? ManagementId { get; set; }

    [BindProperty]
    public List<int> SelectedIds { get; set; } = [];

    public sealed record TeacherOption(int Id, string Name);

    public sealed record GroupRow(int CourseGroupId, string SubjectName, string GroupName, string CurrentTeacher,
        bool IsOwn, string Schedule, bool Busy);

    public sealed record StudentGroupBlock(string Title, string CareerName, IReadOnlyList<GroupRow> Rows);

    public AcademicManagementSummary? Management { get; private set; }
    public List<AcademicManagementSummary> Managements { get; private set; } = [];
    public List<TeacherOption> Teachers { get; private set; } = [];
    public string? TeacherName { get; private set; }
    public List<StudentGroupBlock> Blocks { get; private set; } = [];
    public bool IsEditable => Management is { IsEditable: true };

    public async Task<IActionResult> OnGetAsync()
    {
        await LoadAsync();
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!TeacherId.HasValue || !ManagementId.HasValue)
        {
            TempData.Error("Elija el docente y la gestión.");
            return RedirectToPage(new { teacherId = TeacherId, managementId = ManagementId });
        }

        var result = await _groups.AssignTeacherAsync(ManagementId.Value, TeacherId.Value, SelectedIds);
        if (!result.Ok) TempData.Error(result.Message);
        else if (result.Changed == 0) TempData.Info(result.Message);
        else TempData.Success(result.Message);
        return RedirectToPage(new { teacherId = TeacherId, managementId = ManagementId });
    }

    private async Task LoadAsync()
    {
        Managements = await _managements.ListAsync();
        Management = await _managements.ResolveAsync(ManagementId);
        ManagementId = Management?.Id;

        Teachers = await _context.Interns.AsNoTracking()
            .Where(i => i.Category == PersonCategory.Docente && i.Status == GeneralStatus.Activo && i.InternStatus == GeneralStatus.Activo)
            .OrderBy(i => i.Name)
            .Select(i => new TeacherOption(i.Id, i.Name))
            .ToListAsync();
        TeacherName = Teachers.FirstOrDefault(t => t.Id == TeacherId)?.Name;
        if (TeacherName == null) TeacherId = null;
        if (Management == null || TeacherId == null) return;

        var all = await _groups.ListAsync(Management.Id);
        var groupIds = all.SelectMany(g => g.Subjects.Select(s => s.CourseGroupId)).ToList();

        var slots = await _context.CourseGroupScheduleSlots.AsNoTracking()
            .Where(s => groupIds.Contains(s.CourseGroupId))
            .Select(s => new { s.CourseGroupId, s.Weekday, Order = s.ClassPeriod!.Order })
            .ToListAsync();
        var cellsByGroup = slots.GroupBy(s => s.CourseGroupId)
            .ToDictionary(g => g.Key, g => g.Select(x => new WeekSlot(x.Weekday, x.Order)).ToList());

        // Clases que el docente ya dicta en la gestión (una sola consulta; no depende de la materia).
        var firstSubject = all.SelectMany(g => g.Subjects).Select(s => s.SubjectId).FirstOrDefault();
        var busy = firstSubject == 0
            ? new HashSet<WeekSlot>()
            : (await _schedule.GetGroupFormContextAsync(Management.Id, firstSubject, null, TeacherId, null)).TeacherBusy
                .Select(b => new WeekSlot(b.Weekday, b.PeriodOrder)).ToHashSet();

        Blocks = all.Where(g => g.Subjects.Count > 0).Select(g => new StudentGroupBlock(
            $"{g.Label} · {g.Semester}.º semestre", g.CareerName,
            g.Subjects.OrderBy(s => s.SubjectName).Select(s =>
            {
                var cells = cellsByGroup.GetValueOrDefault(s.CourseGroupId) ?? [];
                var own = s.TeacherPersonId == TeacherId;
                return new GroupRow(s.CourseGroupId, s.SubjectName, g.Name, s.TeacherName, own,
                    cells.Count == 0 ? "Sin horario" : _schedule.Summarize(cells),
                    !own && cells.Any(busy.Contains));
            }).ToList())).ToList();
    }
}
