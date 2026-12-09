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
using AcquisitionEditModel = Proyecto_Laboratorios_Univalle.Pages.Acquisitions.EditModel;

namespace Laboratorios.Tests;

/// <summary>
/// D2-1: editar la compra L-12 no puede borrar su detalle de costos. La vista Edit no publica
/// ítems: si el formulario no trae líneas, las CostDetails vigentes se conservan intactas;
/// si trae ítems, las líneas anteriores se anulan (IsVoided, sin tocar su padre) y las nuevas
/// heredan Category/Provider/InvoiceNumber de la línea original del mismo concepto.
/// </summary>
public class AcquisitionEditItemsTests
{
    private const int RequestId = 900;
    private const int UnitId = 901;

    private static void SeedRequestWithLines(TestDb db)
    {
        db.Context.Equipments.Add(new Equipment { Id = 910, Name = "Balanza de precisión" });
        db.Context.EquipmentUnits.Add(new EquipmentUnit
        {
            Id = UnitId,
            EquipmentId = 910,
            InventoryNumber = "UV-900",
            LaboratoryId = TestDb.LabA,
            CurrentStatus = EquipmentStatus.Operational
        });
        db.Context.Requests.Add(new Request
        {
            Id = RequestId,
            Type = RequestType.Purchasing,
            Status = RequestStatus.Pending,
            ManagementId = TestDb.ManagementId,
            EquipmentUnitId = UnitId,
            Description = "Repuestos del mantenimiento preventivo",
            InvestmentCode = "INV-900",
            CostCenter = "LAB-A"
        });
        db.Context.CostDetails.AddRange(
            new CostDetail
            {
                RequestId = RequestId,
                Concept = "Rodillo de goma",
                Quantity = 2,
                UnitPrice = 120m,
                UnitOfMeasure = "Unidad",
                Category = CostCategory.SparePart,
                Provider = "Importadora Andina",
                InvoiceNumber = "FA-001"
            },
            new CostDetail
            {
                RequestId = RequestId,
                Concept = "Servicio de calibración",
                Quantity = 1,
                UnitPrice = 350m,
                UnitOfMeasure = "Servicio",
                Category = CostCategory.Calibration,
                Provider = "Calibraciones Bol",
                InvoiceNumber = "FA-002"
            });
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();
    }

    private static AcquisitionEditModel Prepare(TestDb db) => PreparePage(new AcquisitionEditModel(
        db.Context,
        new UserManager<User>(new StubUserStore(), null!, null!, null!, null!, null!, null!, null!,
            NullLogger<UserManager<User>>.Instance)));

    private static TPage PreparePage<TPage>(TPage page) where TPage : PageModel
    {
        page.PageContext = new PageContext
        {
            HttpContext = new DefaultHttpContext(),
            ViewData = new ViewDataDictionary(new EmptyModelMetadataProvider(), new ModelStateDictionary())
        };
        page.TempData = new TempDataDictionary(page.HttpContext, new StubTempDataProvider());
        return page;
    }

    private static AcquisitionEditModel.InputModel Input(params AcquisitionEditModel.CostItemInput[] items) => new()
    {
        Id = RequestId,
        Description = "Descripción actualizada de la compra",
        Priority = RequestPriority.High,
        InvestmentCode = "INV-900",
        CostCenter = "LAB-A",
        Observations = "Ajuste de la solicitud",
        Items = items.ToList()
    };

    [Fact]
    public async Task Edit_SinItemsEnElFormulario_ConservaElDetalleDeCostos()
    {
        using var db = new TestDb();
        SeedRequestWithLines(db);
        var page = Prepare(db);
        page.Input = Input(); // la vista Edit no publica ítems: llegan vacíos

        var result = await page.OnPostAsync();

        var redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("./Index", redirect.PageName);
        Assert.NotNull(page.TempData["SuccessMessage"]);

        var lineas = db.Context.CostDetails.IgnoreQueryFilters().Where(d => d.RequestId == RequestId).ToList();
        Assert.Equal(2, lineas.Count);
        Assert.All(lineas, d => Assert.False(d.IsVoided));
        Assert.All(lineas, d => Assert.Null(d.VoidedDate));
        Assert.Equal("Rodillo de goma", lineas.Single(d => d.UnitPrice == 120m).Concept);
    }

    [Fact]
    public async Task Edit_ConItems_AnotaLasAnterioresYHeredaCategoryProviderYFactura()
    {
        using var db = new TestDb();
        SeedRequestWithLines(db);
        var page = Prepare(db);
        page.Input = Input(new AcquisitionEditModel.CostItemInput
        {
            Concept = "Rodillo de goma",
            Quantity = 3,
            UnitPrice = 125m,
            UnitOfMeasure = "Unidad"
        });

        var result = await page.OnPostAsync();

        Assert.IsType<RedirectToPageResult>(result);

        var lineas = db.Context.CostDetails.IgnoreQueryFilters().Where(d => d.RequestId == RequestId).ToList();

        // La línea de calibración solo queda anulada (el formulario ya no la trae).
        var calibracion = lineas.Where(d => d.Concept == "Servicio de calibración").ToList();
        Assert.Equal(1, calibracion.Count);
        Assert.True(calibracion.Single().IsVoided);
        Assert.NotNull(calibracion.Single().VoidedDate);

        // El rodillo se reemplazó: original anulada (padre intacto) + línea nueva vigente.
        var rodillos = lineas.Where(d => d.Concept == "Rodillo de goma").ToList();
        Assert.Equal(2, rodillos.Count);
        var originalRodillo = rodillos.Single(d => d.IsVoided);
        Assert.Equal(RequestId, originalRodillo.RequestId); // el padre no se toca

        var nueva = rodillos.Single(d => !d.IsVoided);
        Assert.Equal(3, nueva.Quantity);
        Assert.Equal(125m, nueva.UnitPrice);
        Assert.Equal(CostCategory.SparePart, nueva.Category);
        Assert.Equal("Importadora Andina", nueva.Provider);
        Assert.Equal("FA-001", nueva.InvoiceNumber);
    }

    [Fact]
    public async Task Edit_ConItemNuevoSinConceptoOriginal_CreaLaLineaSinPerderLasRestantes()
    {
        using var db = new TestDb();
        SeedRequestWithLines(db);
        var page = Prepare(db);
        page.Input = Input(new AcquisitionEditModel.CostItemInput
        {
            Concept = "Guantes de nitrilo",
            Quantity = 10,
            UnitPrice = 8m,
            UnitOfMeasure = "Caja"
        });

        Assert.IsType<RedirectToPageResult>(await page.OnPostAsync());

        var lineas = db.Context.CostDetails.IgnoreQueryFilters().Where(d => d.RequestId == RequestId).ToList();
        Assert.Equal(3, lineas.Count); // 2 anteriores anuladas + 1 nueva
        Assert.Equal(2, lineas.Count(d => d.IsVoided));
        var nueva = lineas.Single(d => !d.IsVoided);
        Assert.Equal("Guantes de nitrilo", nueva.Concept);
        Assert.Equal(CostCategory.SparePart, nueva.Category); // valor por defecto del modelo
        Assert.Null(nueva.Provider);
    }

    private sealed class StubTempDataProvider : ITempDataProvider
    {
        public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
        public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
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
