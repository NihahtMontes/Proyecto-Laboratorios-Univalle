using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Proyecto_Laboratorios_Univalle.Models;
using Proyecto_Laboratorios_Univalle.Models.Enums;
using Proyecto_Laboratorios_Univalle.Services;
using KardexCreateModel = Proyecto_Laboratorios_Univalle.Pages.Kardex.CreateModel;

namespace Laboratorios.Tests;

/// <summary>
/// D2-2: quitar una línea de costo al cerrar el Kardex debe anularla (IsVoided) conservando su
/// padre (MaintenanceId); desvincularla viola CK_CostDetails_ExactlyOneParent en SQL Server.
/// </summary>
public class KardexCloseCostDetailsTests
{
    private const int EquipmentId = 700;
    private const int UnitId = 710;
    private const int MaintenanceId = 730;
    private const int DepartureId = 740;
    private const int KardexHistoryId = 750;
    private const int PlanId = 760;
    private const int LineaAceiteId = 771;
    private const int LineaFiltroId = 772;

    private static readonly DateTime Inicio = new(2026, 10, 6, 8, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Fin = new(2026, 10, 6, 12, 0, 0, DateTimeKind.Utc);

    private static void SeedPlanEnKardex(TestDb db)
    {
        db.Context.Equipments.Add(new Equipment { Id = EquipmentId, Name = "Microscopio de pruebas" });
        db.Context.EquipmentUnits.Add(new EquipmentUnit
        {
            Id = UnitId,
            EquipmentId = EquipmentId,
            InventoryNumber = "UV-700",
            LaboratoryId = TestDb.LabA,
            CurrentStatus = EquipmentStatus.OnLoan
        });
        db.Context.Maintenances.Add(new Maintenance
        {
            Id = MaintenanceId,
            EquipmentUnitId = UnitId,
            ManagementId = TestDb.ManagementId,
            Status = MaintenanceStatus.Completed,
            CompletionPercentage = 100,
            StartDate = Inicio,
            EndDate = Fin
        });
        db.Context.CostDetails.AddRange(
            new CostDetail
            {
                Id = LineaAceiteId,
                MaintenanceId = MaintenanceId,
                Concept = "Aceite especial",
                Quantity = 1,
                UnitPrice = 10m,
                UnitOfMeasure = "Unidad",
                Category = CostCategory.Consumables
            },
            new CostDetail
            {
                Id = LineaFiltroId,
                MaintenanceId = MaintenanceId,
                Concept = "Filtro HEPA",
                Quantity = 1,
                UnitPrice = 5m,
                UnitOfMeasure = "Unidad",
                Category = CostCategory.SparePart
            });
        db.Context.Departures.Add(new Departure
        {
            Id = DepartureId,
            ManagementId = TestDb.ManagementId,
            EquipmentUnitId = UnitId,
            DepartureDate = Inicio,
            EstimatedReturnDate = new DateTime(2026, 10, 10),
            Status = LoanStatus.Returned,
            ActualReturnDate = Fin
        });
        db.Context.EquipmentStateHistories.Add(new EquipmentStateHistory
        {
            Id = KardexHistoryId,
            EquipmentUnitId = UnitId,
            Status = EquipmentStatus.Operational,
            StartDate = Fin,
            EndDate = null
        });
        db.Context.ManagementPlans.Add(new ManagementPlan
        {
            Id = PlanId,
            ManagementId = TestDb.ManagementId,
            EquipmentUnitId = UnitId,
            MaintenanceId = MaintenanceId,
            DepartureId = DepartureId,
            KardexHistoryId = KardexHistoryId,
            CurrentPhase = WizardPhase.Kardex,
            CurrentState = WizardEquipmentState.AwaitingKardex,
            PlanStatus = ManagementPlanStatus.InProgress
        });
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();
    }

    private static KardexCreateModel Prepare(TestDb db)
    {
        var page = new KardexCreateModel(
            db.Context,
            NullLogger<KardexCreateModel>.Instance,
            new EquipmentStateHistoryService(db.Context));
        page.PageContext = new PageContext
        {
            HttpContext = new DefaultHttpContext(),
            ViewData = new ViewDataDictionary(new EmptyModelMetadataProvider(), new ModelStateDictionary())
        };
        page.TempData = new TempDataDictionary(page.HttpContext, new StubTempDataProvider());
        return page;
    }

    private static KardexCreateModel.InputModel InputCierre() => new()
    {
        MaintenanceId = MaintenanceId,
        EquipmentUnitId = UnitId,
        MaintenanceType = MaintenanceType.Preventivo,
        TechnicianId = TestDb.Teacher1,
        ScheduledDate = Inicio.Date,
        StartDate = Inicio,
        EndDate = Fin,
        ActualReturnDate = Fin,
        Description = "Cambio de aceite y filtro HEPA",
        SuggestedNextMaintenanceDate = Fin.AddDays(180),
        SatisfactionLevel = MaintenanceSatisfaction.Satisfied,
        Recommendations = "Revisar en seis meses",
        Observations = "Sin observaciones",
        CompletionPercentage = 100,
        Tasks = new List<MaintenanceTask> { new() { Description = "Limpieza y desinfección", IsCompleted = true } },
        // El formulario trae SOLO la línea de aceite: la de filtro se quita en la edición.
        CostDetails = new List<CostDetail>
        {
            new() { Id = LineaAceiteId, Concept = "Aceite especial", Quantity = 1, UnitPrice = 10m, UnitOfMeasure = "Unidad" }
        }
    };

    [Fact]
    public async Task Close_QuitarUnaLinea_AnotaLaLineaConservandoSuPadre()
    {
        using var db = new TestDb();
        SeedPlanEnKardex(db);
        var page = Prepare(db);
        page.ManagementPlanId = PlanId;
        page.Input = InputCierre();

        var result = await page.OnPostCloseAsync(isWizard: true);

        var redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("/Index", redirect.PageName);
        Assert.Equal(6, Convert.ToInt32(redirect.RouteValues!["Step"]));
        Assert.NotNull(page.TempData["SuccessMessage"]);

        db.Context.ChangeTracker.Clear();

        // La línea quitada quedó ANULADA y conservó su mantenimiento como padre.
        var filtro = db.Context.CostDetails.IgnoreQueryFilters().AsNoTracking().Single(d => d.Id == LineaFiltroId);
        Assert.True(filtro.IsVoided);
        Assert.NotNull(filtro.VoidedDate);
        Assert.Equal(MaintenanceId, filtro.MaintenanceId); // CK_CostDetails_ExactlyOneParent intacto

        // La línea conservada sigue vigente y el costo real se recalculó sin la quitada.
        var aceite = db.Context.CostDetails.AsNoTracking().Single(d => d.Id == LineaAceiteId);
        Assert.False(aceite.IsVoided);
        var mantenimiento = db.Context.Maintenances.AsNoTracking().Single(m => m.Id == MaintenanceId);
        Assert.Equal(10m, mantenimiento.ActualCost);
    }

    [Fact]
    public async Task Draft_QuitarUnaLinea_TambienLaAnotaSinDesvincular()
    {
        using var db = new TestDb();
        SeedPlanEnKardex(db);
        var page = Prepare(db);
        page.ManagementPlanId = PlanId;
        page.Input = InputCierre();
        page.Input.ActualReturnDate = null; // el borrador no exige devolución registrada
        page.Input.EndDate = null;
        page.Input.SuggestedNextMaintenanceDate = null;
        page.Input.Tasks = new List<MaintenanceTask>
        {
            new() { Description = "Limpieza", IsCompleted = true },
            new() { Description = "Calibración", IsCompleted = false }
        };

        var result = await page.OnPostDraftAsync(isWizard: true);

        var redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("/Index", redirect.PageName);
        Assert.NotNull(page.TempData["SuccessMessage"]);

        db.Context.ChangeTracker.Clear();
        var filtro = db.Context.CostDetails.IgnoreQueryFilters().AsNoTracking().Single(d => d.Id == LineaFiltroId);
        Assert.True(filtro.IsVoided);
        Assert.Equal(MaintenanceId, filtro.MaintenanceId);
    }

    private sealed class StubTempDataProvider : ITempDataProvider
    {
        public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
        public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
    }
}
