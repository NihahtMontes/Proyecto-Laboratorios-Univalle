using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Proyecto_Laboratorios_Univalle.Models;
using Proyecto_Laboratorios_Univalle.Models.Enums;
using Proyecto_Laboratorios_Univalle.Services;
using Proyecto_Laboratorios_Univalle.Services.TeacherRequests;

namespace Laboratorios.Tests;

/// <summary>
/// Entrega P2-B: los avisos de solicitudes nuevas y de pedidos de cambio de material van solo a los roles
/// configurados (TeacherRequests:NotifyRoles, por defecto Supervisor y Administrador; los SuperAdmin son los
/// desarrolladores y ya no reciben copias). Sin ningún revisor activo de esos roles, el SuperAdmin los recibe
/// como respaldo para que ninguna solicitud quede sin aviso. Quién PUEDE revisar no cambia.
/// </summary>
public class TeacherReviewerNotifyTests
{
    private const int Bowl = 500;
    private const int SupervisorUserId = 910;
    private const int AdminUserId = 911;
    private const int SuperAdminUserId = 912;
    private const int TeacherUserId = 901;

    private static TeacherRequestService Service(TestDb db, TeacherRequestOptions? options = null)
    {
        var circuit = new L3CircuitService(db.Context, NullLogger<L3CircuitService>.Instance);
        return new TeacherRequestService(db.Context, new AcademicManagementService(db.Context), db.Occupancy(), db.GroupSchedule(),
            new ArticleAvailabilityService(db.Context, circuit), new AlwaysFreeLock(),
            Options.Create(options ?? new TeacherRequestOptions()), NullLogger<TeacherRequestService>.Instance);
    }

    // Los domingos no hay actividades (PlanningSlot): si la fecha cae domingo, pasa al lunes (mismo patrón
    // que MaterialChangeRequestTests, para que la práctica aprobada siga siendo futura cualquier día que corra).
    private static DateTime Futura(int dias = 14)
    {
        var fecha = DateTime.Today.AddDays(dias);
        return fecha.DayOfWeek == DayOfWeek.Sunday ? fecha.AddDays(1) : fecha;
    }

    /// <summary>Práctica aprobada futura con L-3 vigente (Bowl 12) y los revisores indicados.</summary>
    private static TestDb Base(params User[] reviewers)
    {
        var db = new TestDb();
        db.Context.Users.AddRange(reviewers);
        db.Context.Users.Add(new User
        {
            Id = TeacherUserId, UserName = "docente", FirstName = "Luis", LastName = "Docente",
            Role = UserRole.Docente, PersonId = TestDb.Teacher1
        });
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();
        db.AddArticleWithStock(Bowl, "BOW", "Bowl", 30);
        db.AddPlanning(1, Futura(), 2, 2, laboratoryId: TestDb.LabB, status: PlanningStatus.Approved);
        db.AddRequirement(1, Bowl, 12);
        return db;
    }

    /// <summary>Pide un cambio de material: avisa a los revisores con la URL de la bandeja de cambios.</summary>
    private static async Task<TeacherOpResult> PedirCambioAsync(TeacherRequestService service) =>
        await service.RequestMaterialChangeAsync(new TeacherProfile(TeacherUserId, TestDb.Teacher1, "Luis Docente"),
            1, [new RequestLineInput(Bowl, 10)], "Motivo del cambio del docente");

    [Fact]
    public async Task ConSupervisorYAdministradorActivos_ElSuperAdminNoRecibeCopias()
    {
        using var db = Base(
            new User { Id = SupervisorUserId, UserName = "supervisor", FirstName = "Sofía", LastName = "Sup", Role = UserRole.Supervisor },
            new User { Id = AdminUserId, UserName = "admin", FirstName = "Ana", LastName = "Adm", Role = UserRole.Administrador },
            new User { Id = SuperAdminUserId, UserName = "super", FirstName = "Sam", LastName = "Super", Role = UserRole.SuperAdmin });

        Assert.True((await PedirCambioAsync(Service(db))).Ok);

        var notified = await db.Context.Notifications.AsNoTracking().Select(n => n.UserId).ToListAsync();
        Assert.Equal([SupervisorUserId, AdminUserId], notified.Order().ToList());
        Assert.DoesNotContain(SuperAdminUserId, notified);
    }

    [Fact]
    public async Task SinSupervisorNiAdministradorActivos_ElSuperAdminLoRecibeDeRespaldo()
    {
        // El supervisor existe pero está inactivo: no cuenta como revisor activo.
        using var db = Base(
            new User { Id = SupervisorUserId, UserName = "supervisor", FirstName = "Sofía", LastName = "Sup", Role = UserRole.Supervisor, Status = GeneralStatus.Inactivo },
            new User { Id = SuperAdminUserId, UserName = "super", FirstName = "Sam", LastName = "Super", Role = UserRole.SuperAdmin });

        Assert.True((await PedirCambioAsync(Service(db))).Ok);

        var notified = await db.Context.Notifications.AsNoTracking().Select(n => n.UserId).ToListAsync();
        Assert.Equal([SuperAdminUserId], notified);
    }

    [Fact]
    public async Task RolesConfiguradosSoloUnRol_AvisaSoloALosUsuariosActivosDeEseRol()
    {
        using var db = Base(
            new User { Id = SupervisorUserId, UserName = "supervisor", FirstName = "Sofía", LastName = "Sup", Role = UserRole.Supervisor },
            new User { Id = AdminUserId, UserName = "admin", FirstName = "Ana", LastName = "Adm", Role = UserRole.Administrador });

        // Configuración ajustada: solo el Supervisor revisa y recibe avisos.
        var result = await PedirCambioAsync(Service(db, new TeacherRequestOptions { NotifyRoles = "Supervisor" }));

        Assert.True(result.Ok);
        var notified = await db.Context.Notifications.AsNoTracking().Select(n => n.UserId).ToListAsync();
        Assert.Equal([SupervisorUserId], notified);
    }

    [Fact]
    public async Task RolesConfiguradosDesconocidos_SinNadieActivo_AvisaComoAntes()
    {
        // Nombres que no existen en el enum UserRole: no queda ningún rol válido, así que avisa a los
        // tres roles de revisión (respaldo) para que la solicitud no quede sin aviso.
        using var db = Base(
            new User { Id = AdminUserId, UserName = "admin", FirstName = "Ana", LastName = "Adm", Role = UserRole.Administrador },
            new User { Id = SuperAdminUserId, UserName = "super", FirstName = "Sam", LastName = "Super", Role = UserRole.SuperAdmin });

        var result = await PedirCambioAsync(Service(db, new TeacherRequestOptions { NotifyRoles = "RolInventado, OtroRol" }));

        Assert.True(result.Ok);
        var notified = await db.Context.Notifications.AsNoTracking().Select(n => n.UserId).ToListAsync();
        Assert.Equal([AdminUserId, SuperAdminUserId], notified.Order().ToList());
    }
}
