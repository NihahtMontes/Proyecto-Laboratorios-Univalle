using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Proyecto_Laboratorios_Univalle.Models;
using Proyecto_Laboratorios_Univalle.Models.Enums;
using KardexEditModel = Proyecto_Laboratorios_Univalle.Pages.Kardex.EditModel;

namespace Laboratorios.Tests;

/// <summary>
/// D2-4: editar un tramo del historial (Kardex) con fecha de fin anterior a la de inicio debe
/// mostrar un error de validación en español y NO guardar nada (antes terminaba en error de
/// base o en un guardado incoherente del tramo).
/// </summary>
public class KardexEditDatesTests
{
    private const int UnitId = 830;
    private const int HistoryId = 831;

    private static void SeedHistory(TestDb db)
    {
        db.Context.Equipments.Add(new Equipment { Id = 840, Name = "Centrífuga de pruebas" });
        db.Context.EquipmentUnits.Add(new EquipmentUnit
        {
            Id = UnitId,
            EquipmentId = 840,
            InventoryNumber = "UV-830",
            LaboratoryId = TestDb.LabA,
            CurrentStatus = EquipmentStatus.Operational
        });
        db.Context.EquipmentStateHistories.Add(new EquipmentStateHistory
        {
            Id = HistoryId,
            EquipmentUnitId = UnitId,
            Status = EquipmentStatus.Operational,
            StartDate = new DateTime(2026, 10, 10),
            EndDate = null,
            Reason = "Tramo vigente"
        });
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();
    }

    private static KardexEditModel Prepare(TestDb db)
    {
        var page = new KardexEditModel(db.Context, NullLogger<KardexEditModel>.Instance);
        page.PageContext = new PageContext
        {
            HttpContext = new DefaultHttpContext(),
            ViewData = new ViewDataDictionary(new EmptyModelMetadataProvider(), new ModelStateDictionary())
        };
        page.TempData = new TempDataDictionary(page.HttpContext, new StubTempDataProvider());
        return page;
    }

    [Fact]
    public async Task Edit_FinAntesDelInicio_RechazaConMensajeYNoGuarda()
    {
        using var db = new TestDb();
        SeedHistory(db);
        var page = Prepare(db);
        page.Input = new KardexEditModel.InputModel
        {
            Id = HistoryId,
            EquipmentUnitId = UnitId,
            Status = EquipmentStatus.InRepair,
            StartDate = new DateTime(2026, 10, 10),
            EndDate = new DateTime(2026, 10, 5), // fin antes del inicio
            Reason = "Reparación de motor"
        };

        var result = await page.OnPostAsync();

        Assert.IsType<PageResult>(result);
        Assert.False(page.ModelState.IsValid);
        var entry = page.ModelState["Input.EndDate"];
        Assert.NotNull(entry);
        Assert.Contains(entry!.Errors, e => e.ErrorMessage.Contains("La fecha de fin no puede ser anterior a la de inicio."));

        db.Context.ChangeTracker.Clear();
        var history = db.Context.EquipmentStateHistories.AsNoTracking().Single(h => h.Id == HistoryId);
        Assert.Equal(EquipmentStatus.Operational, history.Status); // no se guardó nada
        Assert.Null(history.EndDate);
        Assert.Equal(new DateTime(2026, 10, 10), history.StartDate);
    }

    [Fact]
    public async Task Edit_FinIgualOPosteriorAlInicio_PermiteGuardar()
    {
        using var db = new TestDb();
        SeedHistory(db);
        var page = Prepare(db);
        page.Input = new KardexEditModel.InputModel
        {
            Id = HistoryId,
            EquipmentUnitId = UnitId,
            Status = EquipmentStatus.InRepair,
            StartDate = new DateTime(2026, 10, 10),
            EndDate = new DateTime(2026, 10, 11),
            Reason = "Reparación de motor"
        };

        var result = await page.OnPostAsync();

        var redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("/EquipmentUnits/Kardex", redirect.PageName);
        Assert.NotNull(page.TempData["SuccessMessage"]);

        db.Context.ChangeTracker.Clear();
        var history = db.Context.EquipmentStateHistories.AsNoTracking().Single(h => h.Id == HistoryId);
        Assert.Equal(EquipmentStatus.InRepair, history.Status);
        Assert.Equal(new DateTime(2026, 10, 11), history.EndDate);
    }

    private sealed class StubTempDataProvider : ITempDataProvider
    {
        public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
        public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
    }
}
