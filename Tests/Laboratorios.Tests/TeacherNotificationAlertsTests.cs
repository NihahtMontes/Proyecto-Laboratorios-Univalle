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
/// Entrega P2-A: avisos calculados para el docente (claim person_id → Planning.TeacherPersonId): práctica
/// hoy/mañana, solicitud observada (sin duplicar el aviso guardado del mismo enlace), práctica por reponer y
/// material sin devolver de una práctica ya terminada. La gestión no recibe estos avisos. Fecha fija:
/// viernes 09/10/2026 (semana 1 de TestDb).
/// </summary>
public class TeacherNotificationAlertsTests
{
    private static readonly DateTime Today = new(2026, 10, 9);

    private static NotificationAlertService Service(TestDb db) =>
        new(db.Context,
            new ArticleAvailabilityService(db.Context, new L3CircuitService(db.Context, NullLogger<L3CircuitService>.Instance)),
            new MemoryCache(new MemoryCacheOptions()),
            NullLogger<NotificationAlertService>.Instance);

    /// <summary>Docente del catálogo (claim person_id): el rol Teacher activa sus avisos calculados.</summary>
    private static ClaimsPrincipal Teacher(int personId) =>
        new(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.Role, AuthorizationHelper.RoleTeacher),
            new Claim(TeacherAccess.PersonIdClaim, personId.ToString())
        ], "test"));

    private static ClaimsPrincipal Admin() =>
        new(new ClaimsIdentity([new Claim(ClaimTypes.Role, AuthorizationHelper.RoleAdministrator)], "test"));

    private static NotificationQuery Query(ClaimsPrincipal user, string? scope = null, string? filter = null) =>
        new(UserId: 1, Today: Today, Scope: scope, ManagementId: null, ManagementType: null,
            Audience: NotificationAudience.FromPrincipal(user), Filter: filter, Take: 50, User: user);

    // ───────── Audiencia ─────────

    [Fact]
    public void FromPrincipal_DocenteConClaimDePersona_LlenaTeacherPersonId()
    {
        Assert.Equal(100, NotificationAudience.FromPrincipal(Teacher(100)).TeacherPersonId);
        // Sin claim (usuario docente sin persona vinculada) o rol de gestión: null.
        Assert.Null(NotificationAudience.FromPrincipal(As(AuthorizationHelper.RoleTeacher)).TeacherPersonId);
        Assert.Null(NotificationAudience.FromPrincipal(Admin()).TeacherPersonId);
    }

    private static ClaimsPrincipal As(params string[] roles) =>
        new(new ClaimsIdentity(roles.Select(r => new Claim(ClaimTypes.Role, r)), "test"));

    // ───────── Práctica hoy o mañana ─────────

    [Fact]
    public async Task PracticaAprobadaDeHoyYManana_ApareceSoloParaSuDocente()
    {
        using var db = new TestDb();
        db.AddPlanning(20, Today, 1, 2, status: PlanningStatus.Approved);                       // Teacher1, hoy
        db.AddPlanning(21, Today.AddDays(1), 2, 2, status: PlanningStatus.Approved);            // Teacher1, mañana
        db.AddPlanning(22, Today.AddDays(1), 4, 2, teacherPersonId: TestDb.Teacher2, status: PlanningStatus.Approved);

        var feed = await Service(db).GetFeedAsync(Query(Teacher(TestDb.Teacher1)));

        var hoy = Assert.Single(feed.Items, i => i.SyntheticKey == "doc-today-20");
        Assert.Equal("Práctica hoy", hoy.Title);
        Assert.Equal("/Docente/Solicitud?id=20", hoy.Url);
        Assert.Equal(NotificationGroups.Today, hoy.Group);
        Assert.Equal(NotificationUrgency.Warning, hoy.Urgency);
        Assert.Equal("Hoy", hoy.Time);

        var manana = Assert.Single(feed.Items, i => i.SyntheticKey == "doc-today-21");
        Assert.Equal("Práctica mañana", manana.Title);
        Assert.Equal("/Docente/Solicitud?id=21", manana.Url);
        Assert.Equal(NotificationGroups.Upcoming, manana.Group);
        Assert.Equal(NotificationUrgency.Info, manana.Urgency);
        Assert.Equal("Mañana", manana.Time);
        Assert.Contains("Química", manana.Message);   // materia del catálogo (TestDb siembra "Química")

        // La práctica del otro docente no aparece y solo hay estos dos avisos.
        Assert.DoesNotContain(feed.Items, i => i.SyntheticKey == "doc-today-22");
        Assert.Equal(2, feed.Count);
    }

    [Fact]
    public async Task LosAvisosDelDocente_SoloEnAlcancesDashboardAllOPlanning()
    {
        using var db = new TestDb();
        db.AddPlanning(21, Today.AddDays(1), 2, 2, status: PlanningStatus.Approved);

        Assert.Contains((await Service(db).GetFeedAsync(Query(Teacher(TestDb.Teacher1)))).Items, i => i.SyntheticKey == "doc-today-21");
        Assert.Contains((await Service(db).GetFeedAsync(Query(Teacher(TestDb.Teacher1), scope: NotificationScopes.All))).Items,
            i => i.SyntheticKey == "doc-today-21");
        Assert.Contains((await Service(db).GetFeedAsync(Query(Teacher(TestDb.Teacher1), scope: NotificationScopes.Planning))).Items,
            i => i.SyntheticKey == "doc-today-21");
        Assert.DoesNotContain((await Service(db).GetFeedAsync(Query(Teacher(TestDb.Teacher1), scope: NotificationScopes.Maintenance))).Items,
            i => i.SyntheticKey == "doc-today-21");
    }

    [Fact]
    public async Task ElFiltroDeTexto_RespetaLosAvisosDelDocente()
    {
        using var db = new TestDb();
        db.AddPlanning(21, Today.AddDays(1), 2, 2, subject: "Química", status: PlanningStatus.Approved);
        db.AddPlanning(22, Today.AddDays(1), 4, 2, subject: "Física", status: PlanningStatus.Approved);

        var feed = await Service(db).GetFeedAsync(Query(Teacher(TestDb.Teacher1), filter: "química"));

        var item = Assert.Single(feed.Items);
        Assert.Equal("doc-today-21", item.SyntheticKey);
        Assert.Equal(1, feed.Count);
    }

    // ───────── Solicitud observada ─────────

    [Fact]
    public async Task SolicitudObservada_ApareceYNoDuplicaElAvisoGuardadoDelMismoEnlace()
    {
        using var db = new TestDb();
        db.AddPlanning(30, Today.AddDays(3), 2, 2, status: PlanningStatus.Observed);   // lunes 12/10

        // Sin aviso guardado: el calculado aparece con su texto y enlace.
        var feed = await Service(db).GetFeedAsync(Query(Teacher(TestDb.Teacher1)));
        var item = Assert.Single(feed.Items, i => i.SyntheticKey == "doc-observed-30");
        Assert.Equal("Solicitud observada", item.Title);
        Assert.Contains("corrija y vuelva a enviar", item.Message);
        Assert.Equal("/Docente/Solicitud?id=30", item.Url);
        Assert.Equal(NotificationGroups.Planning, item.Group);
        Assert.Equal(NotificationUrgency.Warning, item.Urgency);
        Assert.Equal(1, feed.Count);

        // Con el aviso guardado sin leer del mismo enlace (el que crea TeacherRequestService al observar):
        // el calculado del mismo tipo no se duplica; queda el guardado.
        db.Context.Notifications.Add(new Notification
        {
            UserId = 1,
            Title = "Solicitud observada",
            Message = "PRA-00030: revisa las observaciones y reenvíala.",
            ActionUrl = "/Docente/Solicitud?id=30",
            IconClass = "fas fa-comment-dots text-warning",
            Scope = NotificationScopes.Planning,
            ManagementId = TestDb.ManagementId
        });
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();

        feed = await Service(db).GetFeedAsync(Query(Teacher(TestDb.Teacher1)));
        Assert.Single(feed.Items, i => i.Url == "/Docente/Solicitud?id=30");
        Assert.DoesNotContain(feed.Items, i => i.SyntheticKey == "doc-observed-30");
        Assert.Equal(1, feed.Count);
    }

    // ───────── Pendiente de reposición ─────────

    [Fact]
    public async Task PracticaPendienteDeReposicion_ApareceParaSuDocente()
    {
        using var db = new TestDb();
        db.AddPlanning(50, Today.AddDays(-2), 2, 2, status: PlanningStatus.PendingRecovery);

        var feed = await Service(db).GetFeedAsync(Query(Teacher(TestDb.Teacher1)));

        var item = Assert.Single(feed.Items, i => i.SyntheticKey == "doc-recovery-50");
        Assert.Equal("Práctica por reponer", item.Title);
        Assert.Contains("reprogramar o reponer", item.Message);
        Assert.Equal("/Docente/Solicitud?id=50", item.Url);
        Assert.Equal(NotificationGroups.Planning, item.Group);
        Assert.Equal(NotificationUrgency.Info, item.Urgency);
        Assert.Equal(1, feed.Count);
    }

    // ───────── Material sin devolver ─────────

    [Fact]
    public async Task SalidaAbiertaDePracticaTerminada_ApareceComoMaterialSinDevolver()
    {
        using var db = new TestDb();
        db.AddPlanning(40, Today.AddDays(-1), 2, 2, status: PlanningStatus.Approved);   // ayer, Teacher1
        // Una salida con devolución estimada vencida y otra sin fecha estimada (cuenta la fecha de la práctica).
        db.Context.Departures.AddRange(
            new Departure { Id = 5, ManagementId = TestDb.ManagementId, PlanningId = 40, Status = LoanStatus.Active, EstimatedReturnDate = Today.AddDays(-1) },
            new Departure { Id = 6, ManagementId = TestDb.ManagementId, PlanningId = 40, Status = LoanStatus.Overdue });
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();

        var feed = await Service(db).GetFeedAsync(Query(Teacher(TestDb.Teacher1)));

        Assert.Equal(2, feed.Items.Count(i => i.Title == "Material sin devolver"));    // una por salida
        var item = Assert.Single(feed.Items, i => i.SyntheticKey == "doc-unreturned-5");
        Assert.Equal("Material sin devolver", item.Title);
        Assert.Contains($"del {Today.AddDays(-1):dd/MM}", item.Message);
        Assert.Equal("/Docente/Solicitud?id=40", item.Url);
        Assert.Equal(NotificationGroups.Planning, item.Group);
        Assert.Equal(NotificationUrgency.Danger, item.Urgency);
        Assert.Equal(2, feed.Count);
        Assert.Equal(2, feed.CriticalCount);
    }

    // ───────── La gestión no recibe los avisos del docente ─────────

    [Fact]
    public async Task ElAdminNoRecibeLosAvisosCalculadosDelDocente()
    {
        using var db = new TestDb();
        db.AddPlanning(20, Today, 1, 2, status: PlanningStatus.Approved);
        db.AddPlanning(21, Today.AddDays(1), 2, 2, status: PlanningStatus.Approved);
        db.AddPlanning(30, Today.AddDays(3), 2, 2, status: PlanningStatus.Observed);
        db.AddPlanning(40, Today.AddDays(-1), 2, 2, status: PlanningStatus.Approved);
        db.Context.Departures.Add(new Departure
        {
            Id = 5, ManagementId = TestDb.ManagementId, PlanningId = 40, Status = LoanStatus.Active, EstimatedReturnDate = Today.AddDays(-1)
        });
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();

        var feed = await Service(db).GetFeedAsync(Query(Admin()));

        // El admin ve sus avisos de gestión (cierre), pero ninguno de los calculados del docente.
        Assert.DoesNotContain(feed.Items, i =>
            i.Url != null && i.Url.StartsWith("/Docente/Solicitud", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(feed.Items, i => i.SyntheticKey != null && i.SyntheticKey.StartsWith("doc-"));
    }
}
