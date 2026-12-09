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
using VerificationsCreateModel = Proyecto_Laboratorios_Univalle.Pages.Verifications.CreateModel;

namespace Laboratorios.Tests;

/// <summary>
/// D2-5: la verificación L-6 individual con plan no puede registrar otra unidad distinta a la
/// del plan (igual criterio que el L-6 masivo): se rechaza sin guardar nada.
/// </summary>
public class VerificationCreateUnitGuardTests
{
    private const int EquipmentId = 820;
    private const int UnitPlanId = 821;
    private const int UnitOtraId = 822;
    private const int PlanId = 823;

    private static void SeedPlanEnVerificacion(TestDb db)
    {
        db.Context.Equipments.Add(new Equipment { Id = EquipmentId, Name = "Espectrofotómetro" });
        db.Context.EquipmentUnits.AddRange(
            new EquipmentUnit
            {
                Id = UnitPlanId,
                EquipmentId = EquipmentId,
                InventoryNumber = "UV-821",
                LaboratoryId = TestDb.LabA,
                CurrentStatus = EquipmentStatus.Operational
            },
            new EquipmentUnit
            {
                Id = UnitOtraId,
                EquipmentId = EquipmentId,
                InventoryNumber = "UV-822",
                LaboratoryId = TestDb.LabA,
                CurrentStatus = EquipmentStatus.Operational
            });
        db.Context.ManagementPlans.Add(new ManagementPlan
        {
            Id = PlanId,
            ManagementId = TestDb.ManagementId,
            EquipmentUnitId = UnitPlanId,
            CurrentPhase = WizardPhase.Verification,
            CurrentState = WizardEquipmentState.PendingVerification,
            PlanStatus = ManagementPlanStatus.InProgress
        });
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();
    }

    private static VerificationsCreateModel Prepare(TestDb db)
    {
        var page = new VerificationsCreateModel(db.Context, NoOpUserManager(), new StubManagementService());
        page.PageContext = new PageContext
        {
            HttpContext = new DefaultHttpContext(),
            ViewData = new ViewDataDictionary(new EmptyModelMetadataProvider(), new ModelStateDictionary())
        };
        page.TempData = new TempDataDictionary(page.HttpContext, new StubTempDataProvider());
        return page;
    }

    private static VerificationsCreateModel.InputModel Input(int unitId) => new()
    {
        FacultyId = 10,
        LaboratoryId = TestDb.LabA,
        EquipmentUnitId = unitId,
        Date = new DateTime(2026, 10, 10)
    };

    [Fact]
    public async Task Post_UnidadDistintaAlPlan_RechazaSinGuardar()
    {
        using var db = new TestDb();
        SeedPlanEnVerificacion(db);
        var page = Prepare(db);
        page.ManagementPlanId = PlanId;
        page.ManagementId = TestDb.ManagementId;
        page.Input = Input(UnitOtraId); // el formulario miente: otra unidad del mismo lab

        var result = await page.OnPostAsync(isWizard: true);

        var redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("/Index", redirect.PageName);
        Assert.Equal((int)WizardPhase.Verification, Convert.ToInt32(redirect.RouteValues!["Step"]));
        var error = Assert.IsType<string>(page.TempData["ErrorMessage"]);
        Assert.Contains("no corresponde al plan", error);

        Assert.Equal(0, db.Context.Verifications.Count());
        var plan = db.Context.ManagementPlans.AsNoTracking().Single(p => p.Id == PlanId);
        Assert.Null(plan.VerificationId);
        Assert.Equal(WizardPhase.Verification, plan.CurrentPhase);
    }

    [Fact]
    public async Task Post_UnidadDelPlan_RegistraLaVerificacion()
    {
        using var db = new TestDb();
        SeedPlanEnVerificacion(db);
        var page = Prepare(db);
        page.ManagementPlanId = PlanId;
        page.ManagementId = TestDb.ManagementId;
        page.Input = Input(UnitPlanId);

        var result = await page.OnPostAsync(isWizard: true);

        // El flujo wizard exitoso redirige sin TempData.Success (comportamiento actual del wizard).
        var redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("/Index", redirect.PageName);

        db.Context.ChangeTracker.Clear();
        var verificacion = db.Context.Verifications.AsNoTracking().Single();
        Assert.Equal(UnitPlanId, verificacion.EquipmentUnitId);
        var plan = db.Context.ManagementPlans.AsNoTracking().Single(p => p.Id == PlanId);
        Assert.Equal(verificacion.Id, plan.VerificationId);
        Assert.Equal(WizardEquipmentState.VerifiedGood, plan.CurrentState);
    }

    private static UserManager<User> NoOpUserManager() =>
        new(new NoOpUserStore(), null!, null!, null!, null!, null!, null!, null!,
            NullLogger<UserManager<User>>.Instance);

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

    private sealed class NoOpUserStore : IUserStore<User>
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
