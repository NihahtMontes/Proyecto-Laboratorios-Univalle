using Microsoft.EntityFrameworkCore;
using Proyecto_Laboratorios_Univalle.Data;
using Proyecto_Laboratorios_Univalle.Services;

namespace Proyecto_Laboratorios_Univalle.Pages.LaboratoryOperations;

/// <summary>
/// Franja de contexto que encabeza todos los pasos del wizard de la planificación
/// (partial _PlanningContext): gestión académica, código PRA y paso actual.
/// </summary>
public sealed record PlanningContextViewModel(
    AcademicManagementSummary? Management,
    int? PlanningId,
    string Title,
    int Step,
    string? Status = null,
    PlanningSummary? Summary = null)
{
    /// <summary>Se puede reprogramar (SuperAdmin): planificada, aprobada o finalizada. Sin estado conocido no se ofrece.</summary>
    public bool CanReschedule => PlanningId.HasValue && !IsReadOnly
        && Status is Models.PlanningStatus.Planned or Models.PlanningStatus.Approved or Models.PlanningStatus.Finalized;

    /// <summary>Las escrituras solo se permiten en gestiones activas o inactivas; las completadas solo se consultan.</summary>
    public bool IsReadOnly => Management is { IsEditable: false };

    /// <summary>Pasos del wizard de planificación. L-3 y L-5 son el cierre de la sesión (proceso aparte, Step 4/5).</summary>
    public static readonly string[] StepNames = ["", "Planificación", "Requerimientos", "Disponibilidad"];

    public const int StepCount = 3;

    /// <summary>True en L-3/L-5: no forman parte del wizard de planificación.</summary>
    public bool IsClosingStep => Step > StepCount;
}

/// <summary>
/// Ficha de la práctica para la franja común (_PlanningContext): materia, grupo, docente, fecha,
/// horario, laboratorio y la aprobación más reciente (quién aprobó y cuándo). Datos de solo lectura;
/// <see cref="ApprovedAt"/> va en UTC y la vista lo muestra con <c>.ToBolivia()</c>.
/// </summary>
public sealed record PlanningSummary(
    string? SubjectName, string? GroupName, string? TeacherName, DateTime Date,
    TimeSpan? StartTime, TimeSpan? EndTime, string? LaboratoryText,
    string? ApprovedBy, DateTime? ApprovedAt);

public static class PlanningContextLoader
{
    /// <summary>Contexto de una planificación existente (pasos 1 a 5): carga la gestión a la que pertenece.</summary>
    public static async Task<PlanningContextViewModel> ForPlanningAsync(
        ApplicationDbContext context, IAcademicManagementService managements, int planningId, int step)
    {
        var row = await context.Plannings.AsNoTracking()
            .Where(p => p.Id == planningId)
            .Select(p => new { p.ManagementId, p.Status, p.Code })
            .FirstOrDefaultAsync();
        var summary = row != null ? await managements.GetSummaryAsync(row.ManagementId) : null;
        var ficha = row != null ? await LoadSummaryAsync(context, planningId, row.Status) : null;
        return new PlanningContextViewModel(summary, planningId, $"Planificación {L3Codes.Format(planningId, row?.Code)}", step, row?.Status, ficha);
    }

    /// <summary>
    /// Ficha de la práctica en consultas proyectadas (sin entidades rastreadas): datos de la sesión,
    /// nombre del docente (Interns o, si no está, Externs, por Id) y la aprobación más reciente
    /// (Action = Approved o ApprovedWithChanges) solo si el estado vigente sigue aprobado o finalizado.
    /// </summary>
    private static async Task<PlanningSummary?> LoadSummaryAsync(ApplicationDbContext context, int planningId, string status)
    {
        var row = await context.Plannings.AsNoTracking()
            .Where(p => p.Id == planningId)
            .Select(p => new
            {
                p.ScheduledDate,
                p.StartTime,
                p.EndTime,
                p.GroupName,
                SubjectName = p.Subject != null ? p.Subject.Name : null,
                p.AllLaboratories,
                LaboratoryText = p.Laboratory != null ? p.Laboratory.Code + " · " + p.Laboratory.Name : null,
                p.TeacherPersonId
            })
            .FirstOrDefaultAsync();
        if (row == null) return null;

        var teacherName = await context.Interns.AsNoTracking()
            .Where(i => i.Id == row.TeacherPersonId)
            .Select(i => (string?)i.Name)
            .FirstOrDefaultAsync()
            ?? await context.Externs.AsNoTracking()
                .Where(e => e.Id == row.TeacherPersonId)
                .Select(e => (string?)e.Name)
                .FirstOrDefaultAsync();

        string? approvedBy = null;
        DateTime? approvedAt = null;
        if (status is Models.PlanningStatus.Approved or Models.PlanningStatus.Finalized)
        {
            var approval = await context.PlanningReviews.AsNoTracking()
                .Where(r => r.PlanningId == planningId
                    && (r.Action == Models.PlanningReviewAction.Approved || r.Action == Models.PlanningReviewAction.ApprovedWithChanges))
                .OrderByDescending(r => r.CreatedDate).ThenByDescending(r => r.Id)
                .Select(r => new { Name = r.User!.FirstName + " " + r.User.LastName, r.CreatedDate })
                .FirstOrDefaultAsync();
            if (approval != null)
            {
                approvedBy = approval.Name.Trim();
                approvedAt = approval.CreatedDate;
            }
        }

        return new PlanningSummary(
            row.SubjectName, row.GroupName, teacherName, row.ScheduledDate,
            row.StartTime, row.EndTime,
            row.LaboratoryText ?? (row.AllLaboratories ? "Todos los laboratorios" : null),
            approvedBy, approvedAt);
    }

    /// <summary>True si la planificación existe y su gestión admite cambios.</summary>
    public static Task<bool> IsWritableAsync(IAcademicManagementService managements, int planningId) =>
        managements.IsPlanningWritableAsync(planningId);

    public const string ReadOnlyMessage = AcademicManagementService.ReadOnlyMessage;
}
