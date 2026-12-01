using Microsoft.EntityFrameworkCore;
using Proyecto_Laboratorios_Univalle.Models;
using Proyecto_Laboratorios_Univalle.Models.Enums;
using Proyecto_Laboratorios_Univalle.Pages.LaboratoryOperations;
using Proyecto_Laboratorios_Univalle.Services;

namespace Laboratorios.Tests;

/// <summary>
/// Pruebas de la ficha de la práctica (PlanningSummary) que carga PlanningContextLoader.ForPlanningAsync
/// para la franja común del wizard (_PlanningContext): materia, grupo, docente, fecha, horario,
/// laboratorio y la aprobación más reciente (quién aprobó y cuándo, QA externa).
/// </summary>
public class PlanningContextLoaderTests
{
    private static Task<PlanningContextViewModel> Load(TestDb db, int planningId, int step = 2) =>
        PlanningContextLoader.ForPlanningAsync(db.Context, new AcademicManagementService(db.Context), planningId, step);

    private static void AddUser(TestDb db, int id, string firstName, string lastName)
    {
        db.Context.Users.Add(new User { Id = id, UserName = $"usuario{id}", FirstName = firstName, LastName = lastName, Role = UserRole.Administrador });
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();
    }

    private static void AddApproval(TestDb db, int id, int planningId, int userId, DateTime created,
        PlanningReviewAction action = PlanningReviewAction.Approved)
    {
        db.Context.PlanningReviews.Add(new PlanningReview
        {
            Id = id,
            PlanningId = planningId,
            Action = action,
            FromStatus = PlanningStatus.Planned,
            ToStatus = PlanningStatus.Approved,
            UserId = userId,
            CreatedDate = created
        });
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();
    }

    // (1) Planificación aprobada con docente interno, laboratorio, materia y una aprobación: la ficha trae todo,
    //     incluida la fila de aprobación (quién aprobó y cuándo).
    [Fact]
    public async Task PlanificacionAprobada_FichaCompletaConAprobacion()
    {
        using var db = new TestDb();
        db.AddIntern(TestDb.Teacher1, "Carlos Docente");
        db.AddPlanning(10, TestDb.Week1Monday, 1, 2, teacherPersonId: TestDb.Teacher1, status: PlanningStatus.Approved);
        AddUser(db, 500, "Ana", "Revisora");
        AddApproval(db, 1, 10, 500, new DateTime(2026, 10, 6, 15, 30, 0));

        var context = await Load(db, 10);

        var s = context.Summary;
        Assert.NotNull(s);
        Assert.Equal("Química", s!.SubjectName);
        Assert.Equal("A", s.GroupName);
        Assert.Equal("Carlos Docente", s.TeacherName);
        Assert.Equal(TestDb.Week1Monday.Date, s.Date.Date);
        Assert.NotNull(s.StartTime);
        Assert.NotNull(s.EndTime);
        Assert.Equal("LAB-A · Laboratorio A", s.LaboratoryText);
        Assert.Equal("Ana Revisora", s.ApprovedBy);
        Assert.Equal(new DateTime(2026, 10, 6, 15, 30, 0), s.ApprovedAt);
    }

    // (2) Dos aprobaciones: gana la más reciente (CreatedDate descendente y, a igual fecha, Id descendente).
    [Fact]
    public async Task VariasAprobaciones_GanaLaMasReciente()
    {
        using var db = new TestDb();
        db.AddIntern(TestDb.Teacher1, "Carlos Docente");
        db.AddPlanning(10, TestDb.Week1Monday, 1, 2, teacherPersonId: TestDb.Teacher1, status: PlanningStatus.Approved);
        AddUser(db, 500, "Ana", "Revisora");
        AddUser(db, 501, "Bruno", "Super");
        AddUser(db, 502, "Clara", "Admin");
        AddApproval(db, 1, 10, 500, new DateTime(2026, 10, 6, 8, 0, 0));                       // la más vieja
        AddApproval(db, 3, 10, 501, new DateTime(2026, 10, 7, 9, 0, 0));                       // empate de fecha, Id mayor
        AddApproval(db, 2, 10, 502, new DateTime(2026, 10, 7, 9, 0, 0), PlanningReviewAction.ApprovedWithChanges);

        var s = (await Load(db, 10)).Summary;

        Assert.NotNull(s);
        Assert.Equal("Bruno Super", s!.ApprovedBy);
        Assert.Equal(new DateTime(2026, 10, 7, 9, 0, 0), s.ApprovedAt);
    }

    // (3) Reabierta (Planned con una aprobación vieja): no se muestra quién aprobó.
    [Fact]
    public async Task PlanificacionReabierta_SinAprobacionVisible()
    {
        using var db = new TestDb();
        db.AddIntern(TestDb.Teacher1, "Carlos Docente");
        db.AddPlanning(10, TestDb.Week1Monday, 1, 2, teacherPersonId: TestDb.Teacher1, status: PlanningStatus.Planned);
        AddUser(db, 500, "Ana", "Revisora");
        AddApproval(db, 1, 10, 500, new DateTime(2026, 10, 6, 15, 30, 0));

        var s = (await Load(db, 10)).Summary;

        Assert.NotNull(s);
        Assert.Null(s!.ApprovedBy);
        Assert.Null(s.ApprovedAt);
        // La ficha base sigue presente aunque no haya aprobación visible.
        Assert.Equal("Química", s.SubjectName);
        Assert.Equal("Carlos Docente", s.TeacherName);
    }

    // (4) Docente externo: el nombre sale de Externs.
    [Fact]
    public async Task DocenteExterno_NombreDesdeExterns()
    {
        using var db = new TestDb();
        db.Context.Externs.Add(new Extern { Id = TestDb.Teacher1, Name = "Dra. Externa", Address = "Calle 1" });
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();
        db.AddPlanning(10, TestDb.Week1Monday, 1, 2, teacherPersonId: TestDb.Teacher1, status: PlanningStatus.Approved);
        AddUser(db, 500, "Ana", "Revisora");
        AddApproval(db, 1, 10, 500, new DateTime(2026, 10, 6, 15, 30, 0));

        var s = (await Load(db, 10)).Summary;

        Assert.NotNull(s);
        Assert.Equal("Dra. Externa", s!.TeacherName);
        Assert.Equal("Ana Revisora", s.ApprovedBy);
    }

    // (5) Sin laboratorio y AllLaboratories: el texto es «Todos los laboratorios».
    [Fact]
    public async Task PlanificacionSinLaboratorio_MuestraTodosLosLaboratorios()
    {
        using var db = new TestDb();
        db.AddIntern(TestDb.Teacher1, "Carlos Docente");
        db.AddPlanning(10, TestDb.Week1Monday, 1, 2, teacherPersonId: TestDb.Teacher1, status: PlanningStatus.Approved);
        var plan = db.Context.Plannings.AsTracking().Single(p => p.Id == 10);
        plan.LaboratoryId = null;
        plan.AllLaboratories = true;
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();

        var s = (await Load(db, 10)).Summary;

        Assert.NotNull(s);
        Assert.Equal("Todos los laboratorios", s!.LaboratoryText);
    }

    // (6) La ficha llega en los pasos 2 a 5 (Requerimientos, Disponibilidad, L-3 y L-5).
    [Fact]
    public async Task FichaPresenteEnTodosLosPasosDelCierre()
    {
        using var db = new TestDb();
        db.AddIntern(TestDb.Teacher1, "Carlos Docente");
        db.AddPlanning(10, TestDb.Week1Monday, 1, 2, teacherPersonId: TestDb.Teacher1, status: PlanningStatus.Approved);
        AddUser(db, 500, "Ana", "Revisora");
        AddApproval(db, 1, 10, 500, new DateTime(2026, 10, 6, 15, 30, 0));

        foreach (var step in new[] { 2, 3, 4, 5 })
        {
            var context = await Load(db, 10, step);
            Assert.NotNull(context.Summary);
            Assert.Equal("Ana Revisora", context.Summary!.ApprovedBy);
        }
    }
}
