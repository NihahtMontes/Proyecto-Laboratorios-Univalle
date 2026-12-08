using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Proyecto_Laboratorios_Univalle.Models;
using Proyecto_Laboratorios_Univalle.Models.Enums;
using Proyecto_Laboratorios_Univalle.Services;

namespace Laboratorios.Tests;

/// <summary>Reposición de incidentes L-5: en especie (vuelve al stock), pagado, condonado y reparto por origen.</summary>
public class L5RepositionTests
{
    private const int Bowl = 700;
    private const int Econo = TestDb.EconomatoId;

    private static L3CircuitService Circuit(TestDb db) => new(db.Context, NullLogger<L3CircuitService>.Instance);

    private static void Seed(TestDb db)
    {
        db.AddEconomato();
        db.Context.Articles.Add(new Article { Id = Bowl, Code = "BOW", Name = "Bowl" });
        db.Context.ArticleStocks.AddRange(
            new ArticleStock { ArticleId = Bowl, LaboratoryId = Econo, AvailableQuantity = 10 },
            new ArticleStock { ArticleId = Bowl, LaboratoryId = TestDb.LabA, AvailableQuantity = 10 });
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();
    }

    private static async Task<int> AddArticleIncident(TestDb db, int quantity, int? planningId = null)
    {
        var incident = new L5Incident
        {
            PlanningId = planningId, ArticleId = Bowl, IncidentType = "Rotura", DamageDescription = "Se cayó",
            AffectedQuantity = quantity, ResponsibleName = "Grupo A", ResponsibleType = "Estudiante"
        };
        db.Context.L5Incidents.Add(incident);
        await db.Context.SaveChangesAsync();
        db.Context.ChangeTracker.Clear();
        return incident.Id;
    }

    private static decimal StockAt(TestDb db, int lab) =>
        db.Context.ArticleStocks.AsNoTracking().Single(s => s.ArticleId == Bowl && s.LaboratoryId == lab).AvailableQuantity;

    private static string StatusOf(TestDb db, int id) =>
        db.Context.L5Incidents.AsNoTracking().Single(i => i.Id == id).RepositionStatus;

    [Fact]
    public async Task Repuesto_en_especie_devuelve_el_stock_al_laboratorio_elegido()
    {
        using var db = new TestDb();
        Seed(db);
        var id = await AddArticleIncident(db, 2);
        Assert.Equal(8m, StockAt(db, Econo));

        var result = await Circuit(db).ResolveIncidentAsync(id, L5RepositionStatus.Replaced, Econo);

        Assert.True(result.Ok, result.Message);
        Assert.Null(result.FollowUpUrl);
        Assert.Equal(10m, StockAt(db, Econo));
        Assert.Equal(L5RepositionStatus.Replaced, StatusOf(db, id));
    }

    [Fact]
    public async Task Repuesto_en_especie_en_otro_laboratorio_suma_ahi()
    {
        using var db = new TestDb();
        Seed(db);
        var id = await AddArticleIncident(db, 2);

        var result = await Circuit(db).ResolveIncidentAsync(id, L5RepositionStatus.Replaced, TestDb.LabA);

        Assert.True(result.Ok, result.Message);
        Assert.Equal(12m, StockAt(db, TestDb.LabA));
        Assert.Equal(8m, StockAt(db, Econo));
    }

    [Fact]
    public async Task Repuesto_sin_laboratorio_vuelve_al_origen_principal()
    {
        using var db = new TestDb();
        Seed(db);
        // Sin salida registrada el origen principal es el Economato.
        var id = await AddArticleIncident(db, 3);
        Assert.Equal(7m, StockAt(db, Econo));

        var result = await Circuit(db).ResolveIncidentAsync(id, L5RepositionStatus.Replaced, null);

        Assert.True(result.Ok, result.Message);
        Assert.Equal(10m, StockAt(db, Econo));
        Assert.Equal(10m, StockAt(db, TestDb.LabA));
    }

    [Fact]
    public async Task Laboratorio_sin_fila_de_stock_cierra_el_incidente_y_lo_avisa()
    {
        using var db = new TestDb();
        Seed(db);
        var id = await AddArticleIncident(db, 1);

        var result = await Circuit(db).ResolveIncidentAsync(id, L5RepositionStatus.Replaced, TestDb.LabB);

        Assert.True(result.Ok);
        Assert.Contains("no se sumó", result.Message);
        Assert.Equal(L5RepositionStatus.Replaced, StatusOf(db, id));
        Assert.Equal(9m, StockAt(db, Econo));
    }

    [Theory]
    [InlineData(L5RepositionStatus.Paid)]
    [InlineData(L5RepositionStatus.Waived)]
    public async Task Pagado_o_condonado_no_tocan_el_stock(string resolution)
    {
        using var db = new TestDb();
        Seed(db);
        var id = await AddArticleIncident(db, 2);

        var result = await Circuit(db).ResolveIncidentAsync(id, resolution, Econo);

        Assert.True(result.Ok, result.Message);
        Assert.Equal(8m, StockAt(db, Econo));
        Assert.Equal(10m, StockAt(db, TestDb.LabA));
        Assert.Equal(resolution, StatusOf(db, id));
    }

    [Fact]
    public async Task Resolver_dos_veces_falla()
    {
        using var db = new TestDb();
        Seed(db);
        var id = await AddArticleIncident(db, 2);
        Assert.True((await Circuit(db).ResolveIncidentAsync(id, L5RepositionStatus.Replaced, Econo)).Ok);
        db.Context.ChangeTracker.Clear();

        var second = await Circuit(db).ResolveIncidentAsync(id, L5RepositionStatus.Replaced, Econo);

        Assert.False(second.Ok);
        Assert.Contains("ya tiene", second.Message);
        Assert.Equal(10m, StockAt(db, Econo));
    }

    [Fact]
    public async Task Una_resolucion_invalida_falla()
    {
        using var db = new TestDb();
        Seed(db);
        var id = await AddArticleIncident(db, 2);

        Assert.False((await Circuit(db).ResolveIncidentAsync(id, "Cualquier cosa", Econo)).Ok);
        Assert.False((await Circuit(db).ResolveIncidentAsync(id, L5RepositionStatus.Pending, Econo)).Ok);
        Assert.False((await Circuit(db).ResolveIncidentAsync(9999, L5RepositionStatus.Paid, null)).Ok);
        Assert.Equal(L5RepositionStatus.Pending, StatusOf(db, id));
        Assert.Equal(8m, StockAt(db, Econo));
    }

    [Fact]
    public async Task Incidente_de_unidad_repuesto_devuelve_el_enlace_y_no_toca_el_stock()
    {
        using var db = new TestDb();
        Seed(db);
        db.AddEquipmentWithUnit(55, 5500, "INV-55", 701, "MIC", "Microscopio");
        db.Context.ArticleStocks.Add(new ArticleStock { ArticleId = 701, LaboratoryId = Econo, AvailableQuantity = 4 });
        db.Context.L5Incidents.Add(new L5Incident
        {
            ArticleId = 701, EquipmentUnitId = 5500, IncidentType = "Rotura", DamageDescription = "Lente roto",
            AffectedQuantity = 1, ResponsibleName = "Grupo A", ResponsibleType = "Estudiante"
        });
        await db.Context.SaveChangesAsync();
        db.Context.ChangeTracker.Clear();
        var id = db.Context.L5Incidents.AsNoTracking().Single().Id;
        var stockBefore = db.Context.ArticleStocks.AsNoTracking().Single(s => s.ArticleId == 701).AvailableQuantity;

        var result = await Circuit(db).ResolveIncidentAsync(id, L5RepositionStatus.Replaced, Econo);

        Assert.True(result.Ok, result.Message);
        Assert.Equal("/EquipmentUnits/Create?equipmentId=55", result.FollowUpUrl);
        Assert.Equal(stockBefore, db.Context.ArticleStocks.AsNoTracking().Single(s => s.ArticleId == 701).AvailableQuantity);
        Assert.Equal(L5RepositionStatus.Replaced, StatusOf(db, id));
    }

    [Fact]
    public async Task El_reparto_por_origen_empieza_por_el_que_mas_entrego()
    {
        using var db = new TestDb();
        Seed(db);
        db.AddSubject(70, "Cocina");
        db.AddGroup(80, "G-80", "A", 70, teacherPersonId: TestDb.Teacher1);
        db.AddPlanning(1, TestDb.Week1Monday, 2, 2, status: PlanningStatus.Approved);
        db.AddRequirement(1, Bowl, 6);
        var requirementId = db.Context.PlanningRequirements.AsNoTracking().Single(r => r.PlanningId == 1 && r.ArticleId == Bowl).Id;
        db.Context.PlanningAssignments.AddRange(
            new PlanningAssignment { PlanningRequirementId = requirementId, LaboratoryId = Econo, Quantity = 2 },
            new PlanningAssignment { PlanningRequirementId = requirementId, LaboratoryId = TestDb.LabA, Quantity = 4 });
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();
        Assert.True((await Circuit(db).CreateDepartureAsync(1, Econo, [new DepartureLine(requirementId, 6)], null)).Ok);
        db.Context.ChangeTracker.Clear();

        var shares = await L5StockShares.ComputeAsync(db.Context, Bowl, 1, 5);

        Assert.Equal([(TestDb.LabA, 4m), (Econo, 1m)], shares);
        // El excedente sobre lo entregado va al origen principal.
        var excess = await L5StockShares.ComputeAsync(db.Context, Bowl, 1, 8);
        Assert.Equal([(TestDb.LabA, 4m), (Econo, 2m), (TestDb.LabA, 2m)], excess);
        // Sin salida se usa el Economato.
        Assert.Equal([(Econo, 3m)], await L5StockShares.ComputeAsync(db.Context, Bowl, null, 3));
    }
}
