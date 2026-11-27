using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Proyecto_Laboratorios_Univalle.Helpers;
using Proyecto_Laboratorios_Univalle.Models;
using Proyecto_Laboratorios_Univalle.Models.Enums;
using Proyecto_Laboratorios_Univalle.Services;
using Proyecto_Laboratorios_Univalle.Services.Notifications;

namespace Laboratorios.Tests;

/// <summary>
/// Entrega 7 del 27/11/2026: avisos según el rol. Audiencia por rol, avisos del cierre de práctica, avisos guardados con
/// enlaces que el rol no puede abrir y avisos de mantenimiento solo para administradores activos.
/// Fecha fija: viernes 09/10/2026 (semana 1 de TestDb).
/// </summary>
public class NotificationLinkAccessTests
{
    private static readonly DateTime Today = new(2026, 10, 9);

    private static ClaimsPrincipal As(params string[] roles) =>
        new(new ClaimsIdentity(roles.Select(r => new Claim(ClaimTypes.Role, r)), "test"));

    private static NotificationAlertService Service(TestDb db) =>
        new(db.Context,
            new ArticleAvailabilityService(db.Context, new L3CircuitService(db.Context, NullLogger<L3CircuitService>.Instance)),
            new MemoryCache(new MemoryCacheOptions()),
            NullLogger<NotificationAlertService>.Instance);

    private static NotificationQuery Query(ClaimsPrincipal user, int userId = 1) =>
        new(UserId: userId, Today: Today, Scope: null, ManagementId: null, ManagementType: null,
            Audience: NotificationAudience.FromPrincipal(user), Take: 50, User: user);

    // ───────── Audiencia por rol ─────────

    [Theory]
    [InlineData(AuthorizationHelper.RoleSuperAdmin, true, true, true, true, true, true)]
    [InlineData(AuthorizationHelper.RoleAdministrator, true, true, true, true, true, true)]
    [InlineData(AuthorizationHelper.RoleSupervisor, false, false, true, true, true, false)]
    [InlineData(AuthorizationHelper.RolePracticeClosure, false, false, false, false, true, false)]
    [InlineData(AuthorizationHelper.RoleTeacher, false, false, false, false, false, false)]
    [InlineData(AuthorizationHelper.RoleStudent, false, false, false, false, false, false)]
    public void Audiencia_SegunElRol(string role, bool maintenance, bool departures, bool acquisitions, bool planning,
        bool closure, bool manageAcquisitions)
    {
        var audience = NotificationAudience.FromPrincipal(As(role));

        Assert.Equal(maintenance, audience.CanSeeMaintenance);
        Assert.Equal(departures, audience.CanSeeDepartures);
        Assert.Equal(acquisitions, audience.CanSeeAcquisitions);
        Assert.Equal(planning, audience.CanSeePlanning);
        Assert.Equal(closure, audience.CanSeeClosure);
        Assert.Equal(manageAcquisitions, audience.CanManageAcquisitions);
    }

    // ───────── Enlaces permitidos ─────────

    [Theory]
    [InlineData(AuthorizationHelper.RoleTeacher, "/Maintenances/Details/1", false)]
    [InlineData(AuthorizationHelper.RoleTeacher, "/Docente/Solicitud?id=1", true)]
    [InlineData(AuthorizationHelper.RoleTeacher, "/LaboratoryOperations/Solicitudes/Revisar?id=1", false)]
    [InlineData(AuthorizationHelper.RoleTeacher, "/Notifications", true)]
    [InlineData(AuthorizationHelper.RolePracticeClosure, "/Cierre/Index", true)]
    [InlineData(AuthorizationHelper.RolePracticeClosure, "/LaboratoryOperations/L3?id=4", true)]
    [InlineData(AuthorizationHelper.RolePracticeClosure, "/LaboratoryOperations/Index", false)]
    [InlineData(AuthorizationHelper.RoleStudent, "/Estudiante/Index", true)]
    [InlineData(AuthorizationHelper.RoleStudent, "/Docente/Solicitud?id=1", false)]
    [InlineData(AuthorizationHelper.RoleSupervisor, "/Maintenances/Details/1?ManagementId=2", false)]
    [InlineData(AuthorizationHelper.RoleSupervisor, "/Requests/Details/7", true)]
    [InlineData(AuthorizationHelper.RoleSupervisor, "/Acquisitions/Create?requestId=7", false)]
    [InlineData(AuthorizationHelper.RoleSupervisor, "/Cierre/Index", true)]
    [InlineData(AuthorizationHelper.RoleAdministrator, "/Maintenances/Details/1", true)]
    [InlineData(AuthorizationHelper.RoleAdministrator, "/Docente/Solicitud?id=1", false)]
    [InlineData(AuthorizationHelper.RoleAdministrator, "/LaboratoryOperations/Importar", false)]
    [InlineData(AuthorizationHelper.RoleSuperAdmin, "/LaboratoryOperations/Importar", true)]
    [InlineData(AuthorizationHelper.RoleAdministrator, "/PaginaDesconocida/X", true)]
    [InlineData(AuthorizationHelper.RoleTeacher, null, true)]
    [InlineData(AuthorizationHelper.RoleAdministrator, "https://lab.example/Maintenances/Details/3#x", true)]
    public void CanOpen_SegunElRolYLaRuta(string role, string? url, bool expected) =>
        Assert.Equal(expected, NotificationLinkAccess.CanOpen(url, As(role)));

    [Fact]
    public async Task AvisosGuardados_ConEnlaceProhibido_NoSeMuestranNiCuentan()
    {
        using var db = new TestDb();
        // Mantenimiento vigente: si no existiera, la auto-resolución lo daría por cerrado y marcaría el aviso como leído.
        db.Context.Equipments.Add(new Equipment { Id = 1, Name = "Balanza" });
        db.Context.EquipmentUnits.Add(new EquipmentUnit { Id = 1, EquipmentId = 1, InventoryNumber = "INV-1" });
        db.Context.Maintenances.Add(new Maintenance
        {
            Id = 5, EquipmentUnitId = 1, ManagementId = TestDb.ManagementId, ScheduledDate = Today.AddDays(10),
            Status = MaintenanceStatus.Pending, MaintenanceType = MaintenanceType.Preventivo, Description = "Prueba"
        });
        db.Context.Notifications.AddRange(
            new Notification { Id = 1, UserId = 1, Title = "Mantenimiento asignado", Message = "Unidad X", ActionUrl = "/Maintenances/Details/5",
                Scope = NotificationScopes.Maintenance, CreatedAt = DateTime.UtcNow },
            new Notification { Id = 2, UserId = 1, Title = "Solicitud aprobada", Message = "PRA-00010", ActionUrl = "/Docente/Solicitud?id=10",
                Scope = NotificationScopes.Planning, CreatedAt = DateTime.UtcNow });
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();

        var docente = await Service(db).GetFeedAsync(Query(As(AuthorizationHelper.RoleTeacher)));
        var admin = await Service(db).GetFeedAsync(Query(As(AuthorizationHelper.RoleAdministrator)));

        var visible = Assert.Single(docente.Items);
        Assert.Equal("Solicitud aprobada", visible.Title);
        Assert.Equal(1, docente.Count);
        Assert.Contains(admin.Items, i => i.Title == "Mantenimiento asignado");
        // Ocultar no lo marca como leído: si el rol cambia, el aviso sigue ahí.
        Assert.False((await db.Context.Notifications.AsNoTracking().SingleAsync(n => n.Id == 1)).IsRead);
    }

    // ───────── Avisos del cierre de práctica ─────────

    /// <summary>
    /// Hoy: 1 práctica aprobada sin salida (por entregar) y 1 con salida abierta que ya terminó (sin devolver);
    /// ayer: 1 con salida abierta (vencida). Además un mantenimiento vencido.
    /// </summary>
    private static TestDb SeedClosure()
    {
        var db = new TestDb();
        db.AddPlanning(10, Today, 1, 2, status: PlanningStatus.Approved);
        db.AddPlanning(11, Today, 3, 2, status: PlanningStatus.Approved);
        db.AddPlanning(12, Today.AddDays(-1), 1, 2, status: PlanningStatus.Approved);
        db.Context.Departures.AddRange(
            new Departure { Id = 1, ManagementId = TestDb.ManagementId, PlanningId = 11, Status = LoanStatus.Active, EstimatedReturnDate = Today },
            new Departure { Id = 2, ManagementId = TestDb.ManagementId, PlanningId = 12, Status = LoanStatus.Active, EstimatedReturnDate = Today.AddDays(-1) });
        db.Context.Equipments.Add(new Equipment { Id = 1, Name = "Balanza" });
        db.Context.EquipmentUnits.Add(new EquipmentUnit { Id = 1, EquipmentId = 1, InventoryNumber = "INV-1" });
        db.Context.Maintenances.Add(new Maintenance
        {
            Id = 1, EquipmentUnitId = 1, ManagementId = TestDb.ManagementId, ScheduledDate = Today.AddDays(-3),
            Status = MaintenanceStatus.Pending, MaintenanceType = MaintenanceType.Preventivo, Description = "Prueba"
        });
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();
        return db;
    }

    [Fact]
    public async Task RolDeCierre_RecibeSusTresAvisos_YNadaDeMantenimientoNiAdquisiciones()
    {
        using var db = SeedClosure();

        var feed = await Service(db).GetFeedAsync(Query(As(AuthorizationHelper.RolePracticeClosure)));

        var titles = feed.Items.Select(i => i.Title).ToList();
        Assert.Contains("Material por entregar hoy", titles);
        Assert.Contains("Material sin devolver", titles);
        Assert.Contains("Devoluciones de práctica vencidas", titles);
        Assert.All(feed.Items, i => Assert.Equal("/Cierre/Index", i.Url));
        Assert.DoesNotContain(feed.Items, i => i.Domain is NotificationDomains.Maintenance or NotificationDomains.Acquisition);
        Assert.Equal(3, feed.Count);
    }

    [Fact]
    public async Task Administrador_RecibeCadaDevolucionUnaSolaVez()
    {
        using var db = SeedClosure();

        var feed = await Service(db).GetFeedAsync(Query(As(AuthorizationHelper.RoleAdministrator)));

        var unreturned = Assert.Single(feed.Items, i => i.Title == "Material sin devolver");
        Assert.StartsWith("1 salida", unreturned.Message);           // solo la de hoy
        var overdue = Assert.Single(feed.Items, i => i.Title == "Devoluciones de práctica vencidas");
        Assert.StartsWith("1 práctica", overdue.Message);            // solo la de ayer
        Assert.Single(feed.Items, i => i.Title == "Material por entregar hoy");
        Assert.Contains(feed.Items, i => i.Domain == NotificationDomains.Maintenance);
    }

    [Fact]
    public async Task Supervisor_AbreLaAdquisicionSinAsistente()
    {
        using var db = new TestDb();
        db.Context.Requests.Add(new Request
        {
            Id = 7, Type = RequestType.Purchasing, Status = RequestStatus.Pending, ManagementId = TestDb.ManagementId,
            RequestDate = Today.AddDays(-20), CreatedDate = Today.AddDays(-20)
        });
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();

        var supervisor = await Service(db).GetFeedAsync(Query(As(AuthorizationHelper.RoleSupervisor)));
        var admin = await Service(db).GetFeedAsync(Query(As(AuthorizationHelper.RoleAdministrator)));

        Assert.Equal("/Requests/Details/7", Assert.Single(supervisor.Items, i => i.Domain == NotificationDomains.Acquisition).Url);
        Assert.Contains("IsWizard=true", Assert.Single(admin.Items, i => i.Domain == NotificationDomains.Acquisition).Url);
    }

    // ───────── Mantenimiento asignado ─────────

    private static TestDb SeedMaintenance(UserRole role, GeneralStatus status)
    {
        var db = new TestDb();
        db.Context.Interns.Add(new Intern { Id = 300, Name = "Técnico", Email = "tecnico@univalle.edu" });
        db.Context.Users.Add(new User { Id = 50, UserName = "tecnico", FirstName = "Téc", LastName = "Nico", Email = "TECNICO@univalle.edu", Role = role, Status = status });
        db.Context.Equipments.Add(new Equipment { Id = 1, Name = "Balanza" });
        db.Context.EquipmentUnits.Add(new EquipmentUnit { Id = 1, EquipmentId = 1, InventoryNumber = "INV-1" });
        db.Context.Maintenances.Add(new Maintenance
        {
            Id = 9, EquipmentUnitId = 1, ManagementId = TestDb.ManagementId, ScheduledDate = Today.AddDays(5), TechnicianId = 300,
            Status = MaintenanceStatus.Pending, MaintenanceType = MaintenanceType.Preventivo, Description = "Prueba"
        });
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();
        return db;
    }

    [Theory]
    [InlineData(UserRole.Administrador, GeneralStatus.Activo, true)]
    [InlineData(UserRole.SuperAdmin, GeneralStatus.Activo, true)]
    [InlineData(UserRole.Docente, GeneralStatus.Activo, false)]
    [InlineData(UserRole.Supervisor, GeneralStatus.Activo, false)]
    [InlineData(UserRole.Administrador, GeneralStatus.Inactivo, false)]
    public async Task MantenimientoAsignado_SoloAAdministradoresActivos(UserRole role, GeneralStatus status, bool notified)
    {
        using var db = SeedMaintenance(role, status);

        await new MaintenanceNotificationWriter(db.Context, NullLogger<MaintenanceNotificationWriter>.Instance).NotifyAssignmentAsync(9);

        Assert.Equal(notified, await db.Context.Notifications.AsNoTracking().AnyAsync(n => n.UserId == 50));
    }
}
