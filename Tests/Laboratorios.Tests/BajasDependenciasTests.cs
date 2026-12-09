using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using OfficeOpenXml;
using Proyecto_Laboratorios_Univalle.Helpers;
using Proyecto_Laboratorios_Univalle.Models;
using Proyecto_Laboratorios_Univalle.Models.Enums;
using Proyecto_Laboratorios_Univalle.Pages.Catalogs.Stock;
using ArticlesDeleteModel = Proyecto_Laboratorios_Univalle.Pages.Catalogs.Articles.DeleteModel;
using LabsDeleteModel = Proyecto_Laboratorios_Univalle.Pages.Laboratories.DeleteModel;

namespace Laboratorios.Tests;

/// <summary>
/// Bajas que revisan dependencias antes del soft delete: el artículo se bloquea con existencia en
/// laboratorios, receta de práctica, kit de materia o requerimientos de planificaciones vigentes
/// (a partir de hoy); el laboratorio se bloquea con planificaciones vigentes, existencias o unidades
/// de equipo activas. También la carga masiva de existencias con la regla de cantidades de QuantityRules
/// (enteros en Pieza/Juego…, hasta 2 decimales en unidades de medida), en vista previa y al aplicar.
/// </summary>
public class BajasDependenciasTests
{
    static BajasDependenciasTests() => ExcelPackage.LicenseContext = LicenseContext.NonCommercial;

    private const int ArtId = 300;

    // ═══════════════ Baja de artículo ═══════════════

    [Fact]
    public async Task BajaArticulo_ConTodasLasDependencias_BloqueaConMotivosYNoCambiaEstado()
    {
        using var db = new TestDb();
        db.AddArticleWithStock(ArtId, "VAS", "Vaso de precipitados", stock: 4);
        db.Context.ArticleStocks.Add(new ArticleStock { ArticleId = ArtId, LaboratoryId = TestDb.LabB, AvailableQuantity = 1.5m });
        db.Context.Practices.Add(new Practice { Id = 40, Code = "P1", Name = "Práctica 1" });
        db.Context.PracticeRequirements.Add(new PracticeRequirement { PracticeId = 40, ArticleId = ArtId, Quantity = 3 });
        var subject = db.AddSubject(50, "Química");
        db.Context.SubjectKitItems.Add(new SubjectKitItem { SubjectId = subject.Id, ArticleId = ArtId, Quantity = 2 });
        var vigente = db.AddPlanning(60, BoliviaTime.Today.AddDays(7), 1, 2, status: PlanningStatus.Approved, weekId: null);
        db.AddRequirement(vigente.Id, ArtId, 5);
        // Una planificación Finalizada (aunque sea futura) no debe contar para el bloqueo.
        var cerrada = db.AddPlanning(61, BoliviaTime.Today.AddDays(14), 1, 2, status: PlanningStatus.Finalized, weekId: null);
        db.AddRequirement(cerrada.Id, ArtId, 9);

        var page = Prepare(new ArticlesDeleteModel(db.Context, NullLogger<ArticlesDeleteModel>.Instance));
        var result = await page.OnPostAsync(ArtId);

        var redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("./Delete", redirect.PageName);
        var error = Assert.IsType<string>(page.TempData["ErrorMessage"]);
        Assert.Contains("No se puede dar de baja el artículo 'Vaso de precipitados'", error);
        Assert.Contains("de existencia en 2 laboratorio(s)", error);
        Assert.Contains("1 receta(s) de práctica", error);
        Assert.Contains("1 kit(s) de materia", error);
        Assert.Contains("1 requerimiento(s) en planificaciones vigentes a partir de hoy", error);

        var status = await db.Context.Articles.AsNoTracking().IgnoreQueryFilters()
            .Where(a => a.Id == ArtId).Select(a => a.Status).SingleAsync();
        Assert.Equal(GeneralStatus.Activo, status);
    }

    [Fact]
    public async Task BajaArticulo_SoloConPlanificacionFinalizada_DaDeBaja()
    {
        using var db = new TestDb();
        db.AddArticleWithStock(ArtId, "PRO", "Probeta", stock: null);
        var cerrada = db.AddPlanning(62, BoliviaTime.Today.AddDays(7), 1, 2, status: PlanningStatus.Finalized, weekId: null);
        db.AddRequirement(cerrada.Id, ArtId, 5);

        var page = Prepare(new ArticlesDeleteModel(db.Context, NullLogger<ArticlesDeleteModel>.Instance));
        var result = await page.OnPostAsync(ArtId);

        var redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("./Index", redirect.PageName);
        Assert.NotNull(page.TempData["SuccessMessage"]);
        var status = await db.Context.Articles.AsNoTracking().IgnoreQueryFilters()
            .Where(a => a.Id == ArtId).Select(a => a.Status).SingleAsync();
        Assert.Equal(GeneralStatus.Eliminado, status);
    }

    [Fact]
    public async Task BajaArticulo_SinDependencias_DaDeBaja()
    {
        using var db = new TestDb();
        db.AddArticleWithStock(ArtId, "FLA", "Fiola", stock: 0); // existencia en cero no bloquea

        var page = Prepare(new ArticlesDeleteModel(db.Context, NullLogger<ArticlesDeleteModel>.Instance));
        var result = await page.OnPostAsync(ArtId);

        var redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("./Index", redirect.PageName);
        var status = await db.Context.Articles.AsNoTracking().IgnoreQueryFilters()
            .Where(a => a.Id == ArtId).Select(a => a.Status).SingleAsync();
        Assert.Equal(GeneralStatus.Eliminado, status);
    }

    // ═══════════════ Baja de laboratorio ═══════════════

    [Fact]
    public async Task BajaLaboratorio_ConPlanificacionStockYUnidad_BloqueaConConteos()
    {
        using var db = new TestDb();
        db.AddPlanning(70, BoliviaTime.Today.AddDays(3), 1, 2, laboratoryId: TestDb.LabA,
            status: PlanningStatus.Approved, weekId: null);
        db.AddArticleWithStock(310, "REB", "Reactivo", stock: 6); // existencia en LabA
        db.AddEquipmentWithUnit(800, 801, "46001", 800, "EQ-1", "Equipo prueba");
        var unit = await db.Context.EquipmentUnits.AsTracking().SingleAsync(u => u.Id == 801);
        unit.LaboratoryId = TestDb.LabA;
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();

        var page = Prepare(new LabsDeleteModel(db.Context, UserManager(),
            NullLogger<LabsDeleteModel>.Instance));
        var result = await page.OnPostAsync(TestDb.LabA);

        var redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("./Delete", redirect.PageName);
        var error = Assert.IsType<string>(page.TempData["ErrorMessage"]);
        Assert.Contains("No se puede dar de baja el laboratorio 'Laboratorio A'", error);
        Assert.Contains("1 planificación(es) vigente(s) a partir de hoy", error);
        Assert.Contains("existencia", error);
        Assert.Contains("1 unidad(es) de equipo activa(s) asignada(s)", error);

        var status = await db.Context.Laboratories.AsNoTracking().IgnoreQueryFilters()
            .Where(l => l.Id == TestDb.LabA).Select(l => l.Status).SingleAsync();
        Assert.Equal(GeneralStatus.Activo, status);
    }

    [Fact]
    public async Task BajaLaboratorio_Limpio_DaDeBaja()
    {
        using var db = new TestDb(); // LabB sin planificaciones, existencias ni unidades

        var page = Prepare(new LabsDeleteModel(db.Context, UserManager(),
            NullLogger<LabsDeleteModel>.Instance));
        var result = await page.OnPostAsync(TestDb.LabB);

        var redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("./Index", redirect.PageName);
        Assert.NotNull(page.TempData["SuccessMessage"]);
        var status = await db.Context.Laboratories.AsNoTracking().IgnoreQueryFilters()
            .Where(l => l.Id == TestDb.LabB).Select(l => l.Status).SingleAsync();
        Assert.Equal(GeneralStatus.Eliminado, status);
    }

    // ═══════════════ Importación de existencias ═══════════════

    [Fact]
    public async Task ImportPreview_CantidadDecimalEnArticuloPorPiezas_MarcaLaFilaComoError()
    {
        using var db = new TestDb();
        db.AddMeasurementUnit(50, "PZA", "Pieza");
        db.AddArticleWithStock(ArtId, "VAS", "Vaso", stock: null, measurementUnitId: 50);

        var page = PrepareImport(db);
        page.Upload = Upload(BuildExcel(("LAB-A", "VAS", "2,5")));
        var result = await page.OnPostPreviewAsync();

        Assert.IsType<PageResult>(result);
        var row = Assert.Single(page.Rows);
        Assert.Equal(ImportModel.RowAction.Error, row.Action);
        Assert.Contains("entero", row.Error);
        Assert.False(page.CanApply);
    }

    [Fact]
    public async Task ImportPreview_CantidadDecimalEnUnidadDeMedida_EsValida()
    {
        using var db = new TestDb();
        db.AddMeasurementUnit(51, "MT", "Metro");
        db.AddArticleWithStock(ArtId, "CBL", "Cable", stock: null, measurementUnitId: 51);

        var page = PrepareImport(db);
        page.Upload = Upload(BuildExcel(("LAB-A", "CBL", "2,5")));
        var result = await page.OnPostPreviewAsync();

        Assert.IsType<PageResult>(result);
        var row = Assert.Single(page.Rows);
        Assert.Equal(ImportModel.RowAction.Create, row.Action);
        Assert.Equal(2.5m, row.Quantity);
    }

    [Fact]
    public async Task ImportApply_RevalidaLaRegla_BloqueaSiLaUnidadDelArticuloCambio()
    {
        using var db = new TestDb();
        db.AddMeasurementUnit(52, "MT", "Metro");
        db.AddArticleWithStock(ArtId, "CBL", "Cable", stock: null, measurementUnitId: 52);

        var page = PrepareImport(db);
        page.Upload = Upload(BuildExcel(("LAB-A", "CBL", "2,5")));
        var preview = await page.OnPostPreviewAsync();
        Assert.IsType<PageResult>(preview);
        Assert.Equal(ImportModel.RowAction.Create, Assert.Single(page.Rows).Action);
        Assert.NotNull(page.Token);

        // El artículo pasa de Metro (decimales) a Pieza (enteros) después de la vista previa.
        db.Context.MeasurementUnits.Add(new MeasurementUnit { Id = 53, Code = "PZA", Name = "Pieza" });
        var tracked = await db.Context.Articles.AsTracking().SingleAsync(a => a.Id == ArtId);
        tracked.MeasurementUnitId = 53;
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();

        var apply = await page.OnPostApplyAsync();

        var redirect = Assert.IsType<RedirectToPageResult>(apply);
        Assert.Null(redirect.PageName); // vuelve a la página de importación
        var error = Assert.IsType<string>(page.TempData["ErrorMessage"]);
        Assert.Contains("No se aplicó la carga", error);
        Assert.Contains("entero", error);
        Assert.False(await db.Context.ArticleStocks.AsNoTracking().AnyAsync(s => s.ArticleId == ArtId));
    }

    [Fact]
    public async Task ImportApply_ConCantidadValida_CreaLaExistencia()
    {
        using var db = new TestDb();
        db.AddMeasurementUnit(54, "PZA", "Pieza");
        db.AddArticleWithStock(ArtId, "VAS", "Vaso", stock: null, measurementUnitId: 54);

        var page = PrepareImport(db);
        page.Upload = Upload(BuildExcel(("LAB-A", "VAS", "2")));
        Assert.IsType<PageResult>(await page.OnPostPreviewAsync());
        var apply = await page.OnPostApplyAsync();

        Assert.IsType<RedirectToPageResult>(apply);
        Assert.NotNull(page.TempData["SuccessMessage"]);
        var stock = await db.Context.ArticleStocks.AsNoTracking()
            .SingleAsync(s => s.ArticleId == ArtId && s.LaboratoryId == TestDb.LabA);
        Assert.Equal(2m, stock.AvailableQuantity);
    }

    // ═══════════════ Soporte ═══════════════

    /// <summary>Inicializa PageContext con ViewData/ModelState, HttpContext mínimo y TempData en memoria.</summary>
    private static TPage Prepare<TPage>(TPage page) where TPage : PageModel
    {
        page.PageContext = new PageContext
        {
            HttpContext = new DefaultHttpContext(),
            ViewData = new ViewDataDictionary(new EmptyModelMetadataProvider(), new ModelStateDictionary())
        };
        page.TempData = new TempDataDictionary(page.HttpContext, new StubTempDataProvider());
        return page;
    }

    /// <summary>ImportModel con sesión en memoria (la vista previa se guarda en Session).</summary>
    private static ImportModel PrepareImport(TestDb db)
    {
        var page = Prepare(new ImportModel(db.Context, NullLogger<ImportModel>.Instance));
        page.HttpContext.Session = new MemorySession();
        return page;
    }

    private static UserManager<User> UserManager() =>
        new(new StubUserStore(), null!, null!, null!, null!, null!, null!, null!,
            NullLogger<UserManager<User>>.Instance);

    /// <summary>Libro con el formato de carga: LaboratorioCodigo · ArticuloCodigo · CantidadDisponible.</summary>
    private static byte[] BuildExcel(params (string Lab, string Art, string Qty)[] rows)
    {
        using var package = new ExcelPackage();
        var sheet = package.Workbook.Worksheets.Add("ExistenciasArticulos");
        sheet.Cells[1, 1].Value = "LaboratorioCodigo";
        sheet.Cells[1, 2].Value = "ArticuloCodigo";
        sheet.Cells[1, 3].Value = "CantidadDisponible";
        for (var i = 0; i < rows.Length; i++)
        {
            sheet.Cells[i + 2, 1].Value = rows[i].Lab;
            sheet.Cells[i + 2, 2].Value = rows[i].Art;
            sheet.Cells[i + 2, 3].Value = rows[i].Qty;
        }
        return package.GetAsByteArray();
    }

    private static FormFile Upload(byte[] bytes) =>
        new(new MemoryStream(bytes), 0, bytes.Length, "Upload", "existencias.xlsx");

    private sealed class StubTempDataProvider : ITempDataProvider
    {
        public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
        public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
    }

    /// <summary>UserStore mínimo: solo se necesita GetUserAsync, que devuelve null sin claims.</summary>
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

    /// <summary>Sesión mínima para guardar la vista previa de la importación.</summary>
    private sealed class MemorySession : ISession
    {
        private readonly Dictionary<string, byte[]> _store = new(StringComparer.Ordinal);

        public bool IsAvailable => true;
        public string Id { get; } = Guid.NewGuid().ToString("N");
        public IEnumerable<string> Keys => _store.Keys;

        public void Clear() => _store.Clear();
        public Task CommitAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task LoadAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void Remove(string key) => _store.Remove(key);
        public void Set(string key, byte[] value) => _store[key] = value;
        public bool TryGetValue(string key, out byte[] value)
        {
            if (_store.TryGetValue(key, out var bytes)) { value = bytes; return true; }
            value = Array.Empty<byte>();
            return false;
        }
    }
}
