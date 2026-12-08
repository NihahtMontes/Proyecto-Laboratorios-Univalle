using Microsoft.Extensions.Logging.Abstractions;
using Proyecto_Laboratorios_Univalle.Models;
using Proyecto_Laboratorios_Univalle.Models.Enums;
using Proyecto_Laboratorios_Univalle.Services;

namespace Laboratorios.Tests;

/// <summary>
/// Material reutilizable entregado en prácticas que ya terminaron y sigue sin devolverse (P3):
/// <see cref="ArticleAvailabilityService.GetRangeAsync"/> lo descuenta del disponible solo en los
/// días de hoy en adelante (la historia pasada no se reescribe), descontando lo cubierto por
/// incidentes L-5 y sin tocar a los consumibles.
/// </summary>
public class ArticleAvailabilityNotReturnedTests
{
    private const int ArticleId = 500;
    private const int ConsumibleId = 600;

    /// <summary>Martes 06/10/2026 de la semana 1: la práctica del lunes (05/10) ya terminó.</summary>
    private static readonly DateTime Hoy = TestDb.Week1Monday.AddDays(1);
    private static readonly DateTime Ayer = TestDb.Week1Monday;
    private static readonly DateTime Manana = Hoy.AddDays(1);

    private static ArticleAvailabilityService Availability(TestDb db) =>
        new(db.Context, new L3CircuitService(db.Context, NullLogger<L3CircuitService>.Instance));

    /// <summary>Artículo de inventario (reutilizable o consumible) con existencias en LAB-A.</summary>
    private static void SembrarArticulo(TestDb db, int articleId, string code, string name, decimal stock, bool consumible = false)
    {
        db.Context.Articles.Add(new Article
        {
            Id = articleId,
            Code = code,
            Name = name,
            ArticleType = consumible ? ArticleType.Consumable : null
        });
        db.Context.ArticleStocks.Add(new ArticleStock { ArticleId = articleId, LaboratoryId = TestDb.LabA, AvailableQuantity = stock });
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();
    }

    /// <summary>Salida L-3 de una práctica con material atribuido al artículo (sin líneas de unidad).</summary>
    private static void SembrarSalida(TestDb db, int planningId, int articleId, decimal quantity, decimal returned, LoanStatus status)
    {
        db.Context.Departures.Add(new Departure
        {
            ManagementId = TestDb.ManagementId,
            PlanningId = planningId,
            OriginLaboratoryId = TestDb.LabA,
            Status = status,
            Items = [new DepartureItem { ArticleId = articleId, Quantity = quantity, ReturnedQuantity = returned }]
        });
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();
    }

    /// <summary>Práctica terminada ayer que se llevó material y prácticas de hoy/mañana que lo piden.</summary>
    private static void SembrarEscenario(TestDb db, int articleId, decimal stock, LoanStatus estadoSalida)
    {
        SembrarArticulo(db, articleId, articleId == ConsumibleId ? "CON-600" : "ART-500",
            articleId == ConsumibleId ? "Reactivo" : "Matraz 250 ml", stock, consumible: articleId == ConsumibleId);
        db.AddPlanning(1, Ayer, 1, 2, status: PlanningStatus.Finalized);   // la práctica que se llevó el material
        SembrarSalida(db, planningId: 1, articleId, quantity: 2, returned: 0, estadoSalida);
        db.AddPlanning(2, Hoy, 3, 2);
        db.AddPlanning(3, Manana, 1, 2);
    }

    [Fact]
    public async Task HoyYManana_DescuentanLoSinDevolverYRecalculanElAviso()
    {
        using var db = new TestDb();
        SembrarEscenario(db, ArticleId, stock: 5, estadoSalida: LoanStatus.Active);
        db.AddRequirement(2, ArticleId, 4);    // sola supera el disponible ajustado (3): aviso por falta
        db.AddRequirement(3, ArticleId, 1);

        var range = await Availability(db).GetRangeAsync(Hoy, Manana, today: Hoy);

        var hoy = range.Demands.Single(d => d.Date == Hoy);
        Assert.Equal(3m, hoy.Stock.Available);         // 5 − 2 sin devolver
        Assert.Equal(2m, hoy.Stock.NotReturned);
        Assert.Equal(ConflictKind.Shortage, hoy.Kind); // el tipo de aviso se recalcula con el disponible ajustado

        var manana = range.Demands.Single(d => d.Date == Manana);
        Assert.Equal(3m, manana.Stock.Available);
        Assert.Equal(2m, manana.Stock.NotReturned);
    }

    [Fact]
    public async Task DevolucionCompleta_ElDisponibleVuelveAlStock()
    {
        using var db = new TestDb();
        // Estado equivalente a una devolución completa registrada: la salida ya no está abierta.
        SembrarEscenario(db, ArticleId, stock: 5, estadoSalida: LoanStatus.Returned);
        db.AddRequirement(2, ArticleId, 1);

        var range = await Availability(db).GetRangeAsync(Hoy, Hoy, today: Hoy);

        var hoy = Assert.Single(range.Demands);
        Assert.Equal(5m, hoy.Stock.Available);
        Assert.Equal(0m, hoy.Stock.NotReturned);
        Assert.Equal(ConflictKind.None, hoy.Kind);
    }

    [Fact]
    public async Task LoCubiertoPorIncidenteL5_NoSeRestaDosVeces()
    {
        using var db = new TestDb();
        SembrarEscenario(db, ArticleId, stock: 5, estadoSalida: LoanStatus.Active);
        // Incidente L-5 de la misma planificación: 1 de los 2 ya salió de la existencia.
        db.Context.L5Incidents.Add(new L5Incident
        {
            PlanningId = 1,
            ArticleId = ArticleId,
            IncidentType = "Pérdida",
            DamageDescription = "No volvió del laboratorio",
            AffectedQuantity = 1
        });
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();
        db.AddRequirement(2, ArticleId, 1);

        var range = await Availability(db).GetRangeAsync(Hoy, Hoy, today: Hoy);

        var hoy = Assert.Single(range.Demands);
        Assert.Equal(1m, hoy.Stock.NotReturned);       // solo lo pendiente sin cubrir
        Assert.Equal(4m, hoy.Stock.Available);         // 5 − (2 − 1 cubierto por L-5)
    }

    [Fact]
    public async Task LosDiasAnterioresAHoy_NoSeAjustan()
    {
        using var db = new TestDb();
        SembrarEscenario(db, ArticleId, stock: 5, estadoSalida: LoanStatus.Active);
        db.AddRequirement(1, ArticleId, 2);            // el día pasado también demanda el artículo
        db.AddRequirement(2, ArticleId, 1);

        var range = await Availability(db).GetRangeAsync(Ayer, Hoy, today: Hoy);

        var ayer = range.Demands.Single(d => d.Date == Ayer);
        Assert.Equal(5m, ayer.Stock.Available);        // la historia no se reescribe
        Assert.Equal(0m, ayer.Stock.NotReturned);

        var hoy = range.Demands.Single(d => d.Date == Hoy);
        Assert.Equal(3m, hoy.Stock.Available);
        Assert.Equal(2m, hoy.Stock.NotReturned);
    }

    [Fact]
    public async Task LosConsumibles_NoSeRestan()
    {
        using var db = new TestDb();
        SembrarEscenario(db, ConsumibleId, stock: 5, estadoSalida: LoanStatus.Active);
        db.AddRequirement(2, ConsumibleId, 1);

        var range = await Availability(db).GetRangeAsync(Hoy, Hoy, today: Hoy);

        var hoy = Assert.Single(range.Demands);
        Assert.Equal(5m, hoy.Stock.Available);         // el consumible se gastó al entregarse: no queda "fuera"
        Assert.Equal(0m, hoy.Stock.NotReturned);
    }
}
