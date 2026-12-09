using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Proyecto_Laboratorios_Univalle.Models;
using Proyecto_Laboratorios_Univalle.Models.Enums;
using Proyecto_Laboratorios_Univalle.Services;
using MassCreateModel = Proyecto_Laboratorios_Univalle.Pages.Departures.MassCreateModel;

namespace Laboratorios.Tests;

/// <summary>
/// D2-3: la salida masiva L-3 no puede prestar dos veces la misma unidad. Si la unidad ya tiene
/// una salida Active/Overdue o está OnLoan, la fila se omite informando su motivo real; el
/// resumen de omitidos ya no dice siempre «por no tener técnico asignado».
/// </summary>
public class DeparturesMassCreateGuardTests
{
    private const int EquipmentId = 810;
    private const int UnitId = 811;
    private const int MaintenanceId = 812;
    private const int PlanId = 813;
    private const int SalidaActivaId = 814;

    private static readonly DateTime Salida = new(2026, 10, 12);
    private static readonly DateTime Retorno = new(2026, 10, 27);

    private static void SeedPlanPendiente(TestDb db, bool conSalidaActiva = false, EquipmentStatus estadoUnidad = EquipmentStatus.Operational)
    {
        db.Context.Equipments.Add(new Equipment { Id = EquipmentId, Name = "Microscopio masivo" });
        db.Context.EquipmentUnits.Add(new EquipmentUnit
        {
            Id = UnitId,
            EquipmentId = EquipmentId,
            InventoryNumber = "UV-800",
            LaboratoryId = TestDb.LabA,
            CurrentStatus = estadoUnidad
        });
        db.Context.Maintenances.Add(new Maintenance
        {
            Id = MaintenanceId,
            EquipmentUnitId = UnitId,
            ManagementId = TestDb.ManagementId,
            TechnicianId = TestDb.Teacher1,
            Status = MaintenanceStatus.Pending
        });
        db.Context.ManagementPlans.Add(new ManagementPlan
        {
            Id = PlanId,
            ManagementId = TestDb.ManagementId,
            EquipmentUnitId = UnitId,
            MaintenanceId = MaintenanceId,
            CurrentPhase = WizardPhase.Exit,
            CurrentState = WizardEquipmentState.AwaitingDeparture,
            PlanStatus = ManagementPlanStatus.InProgress
        });
        if (conSalidaActiva)
        {
            db.Context.Departures.Add(new Departure
            {
                Id = SalidaActivaId,
                ManagementId = TestDb.ManagementId,
                EquipmentUnitId = UnitId,
                DepartureDate = Salida,
                EstimatedReturnDate = Retorno,
                Status = LoanStatus.Active
            });
        }
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();
    }

    private static MassCreateModel Prepare(TestDb db)
    {
        var page = new MassCreateModel(
            db.Context,
            new UserManager<User>(new StubUserStore(), null!, null!, null!, null!, null!, null!, null!,
                NullLogger<UserManager<User>>.Instance),
            new StubManagementService(),
            NullLogger<MassCreateModel>.Instance,
            new EquipmentStateHistoryService(db.Context));
        page.PageContext = new PageContext
        {
            HttpContext = new DefaultHttpContext(),
            ViewData = new ViewDataDictionary(new EmptyModelMetadataProvider(), new ModelStateDictionary())
        };
        page.TempData = new TempDataDictionary(page.HttpContext, new StubTempDataProvider());
        return page;
    }

    private static void PrepararFila(MassCreateModel page)
    {
        page.IsWizard = true;
        page.ManagementId = TestDb.ManagementId;
        page.LabId = TestDb.LabA;
        page.DepartureDate = Salida;
        page.EstimatedReturnDate = Retorno;
        page.Rows = new List<MassCreateModel.RowInput>
        {
            new() { PlanId = PlanId, EquipmentUnitId = UnitId, Include = true }
        };
    }

    [Fact]
    public async Task Post_UnidadConSalidaActiva_OmiteLaFilaConSuMotivo()
    {
        using var db = new TestDb();
        SeedPlanPendiente(db, conSalidaActiva: true);
        var page = Prepare(db);
        PrepararFila(page);

        var result = await page.OnPostAsync();

        Assert.IsType<PageResult>(result);
        var error = Assert.IsType<string>(page.TempData["ErrorMessage"]);
        Assert.Contains("No se registró ninguna salida", error);
        Assert.Contains("UV-800", error);
        Assert.Contains("ya tiene una salida activa", error);

        db.Context.ChangeTracker.Clear();
        Assert.Equal(1, db.Context.Departures.Count()); // solo la salida activa previa
        var plan = db.Context.ManagementPlans.AsNoTracking().Single(p => p.Id == PlanId);
        Assert.Equal(WizardPhase.Exit, plan.CurrentPhase); // el plan no avanza
        var unidad = db.Context.EquipmentUnits.AsNoTracking().Single(u => u.Id == UnitId);
        Assert.Equal(EquipmentStatus.Operational, unidad.CurrentStatus);
    }

    [Fact]
    public async Task Post_UnidadOnLoanSinSalidaActiva_OmiteLaFilaInformandoPrestamo()
    {
        using var db = new TestDb();
        SeedPlanPendiente(db, conSalidaActiva: false, estadoUnidad: EquipmentStatus.OnLoan);
        var page = Prepare(db);
        PrepararFila(page);

        var result = await page.OnPostAsync();

        Assert.IsType<PageResult>(result);
        var error = Assert.IsType<string>(page.TempData["ErrorMessage"]);
        Assert.Contains("ya está en préstamo", error);
        Assert.Equal(0, db.Context.Departures.Count());
    }

    [Fact]
    public async Task Post_UnidadDisponible_RegistraLaSalidaYPrestaLaUnidad()
    {
        using var db = new TestDb();
        SeedPlanPendiente(db);
        var page = Prepare(db);
        PrepararFila(page);

        var result = await page.OnPostAsync();

        var redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("/Index", redirect.PageName);
        Assert.Equal(5, Convert.ToInt32(redirect.RouteValues!["Step"]));
        Assert.NotNull(page.TempData["SuccessMessage"]);

        db.Context.ChangeTracker.Clear();
        var salida = db.Context.Departures.AsNoTracking().Single();
        Assert.Equal(LoanStatus.Active, salida.Status);
        Assert.Equal(UnitId, salida.EquipmentUnitId);
        var unidad = db.Context.EquipmentUnits.AsNoTracking().Single(u => u.Id == UnitId);
        Assert.Equal(EquipmentStatus.OnLoan, unidad.CurrentStatus);
        var plan = db.Context.ManagementPlans.AsNoTracking().Single(p => p.Id == PlanId);
        Assert.Equal(WizardPhase.Kardex, plan.CurrentPhase);
        Assert.Equal(salida.Id, plan.DepartureId);
    }

    private sealed class StubTempDataProvider : ITempDataProvider
    {
        public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
        public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
    }

    private sealed class StubManagementService : IManagementContextService
    {
        public Task<Management?> GetCurrentManagementAsync(ManagementType? type = null) => Task.FromResult<Management?>(null);
        public void InvalidateCache() { }
    }

    private sealed class StubUserStore : IUserStore<User>
    {
        public void Dispose() { }
        public Task<string> GetUserIdAsync(User user, CancellationToken cancellationToken) => Task.FromResult(user.Id.ToString());
        public Task<string?> GetUserNameAsync(User user, CancellationToken cancellationToken) => Task.FromResult<string?>(user.UserName);
        public Task SetUserNameAsync(User user, string? userName, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<string?> GetNormalizedUserNameAsync(User user, CancellationToken cancellationToken) => Task.FromResult<string?>(user.NormalizedUserName);
        public Task SetNormalizedUserNameAsync(User user, string? normalizedName, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<IdentityResult> CreateAsync(User user, CancellationToken cancellationToken) => Task.FromResult(IdentityResult.Success);
        public Task<IdentityResult> UpdateAsync(User user, CancellationToken cancellationToken) => Task.FromResult(IdentityResult.Success);
        public Task<IdentityResult> DeleteAsync(User user, CancellationToken cancellationToken) => Task.FromResult(IdentityResult.Success);
        public Task<User?> FindByIdAsync(string userId, CancellationToken cancellationToken) => Task.FromResult<User?>(null);
        public Task<User?> FindByNameAsync(string normalizedUserName, CancellationToken cancellationToken) => Task.FromResult<User?>(null);
    }
}
