using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Proyecto_Laboratorios_Univalle.Models;
using Proyecto_Laboratorios_Univalle.Models.Enums;
using Proyecto_Laboratorios_Univalle.Services;

namespace Laboratorios.Tests;

/// <summary>
/// Entrega 5 del 27/11/2026: al reprogramar o reponer, el destino hereda estudiantes y orígenes del material; los
/// consumibles entregados a un origen movido pueden volver al stock sin usar; el L-3 del destino avisa si el origen
/// dejó material afuera.
/// </summary>
public class ReposicionMaterialTests
{
    private const int OriginId = 10;
    private const int Bowl = 600;
    private const int Film = 601;
    private const int Econo = TestDb.EconomatoId;

    private static readonly DateTime OriginDate = TestDb.Week1Monday.AddDays(1);   // martes 06/10/2026
    private static readonly DateTime TargetDate = TestDb.Week1Monday.AddDays(2);   // miércoles 07/10/2026

    private static ReschedulingService Rescheduling(TestDb db) =>
        new(db.Context, db.Validation(), new NoOpPlanningLock(), NullLogger<ReschedulingService>.Instance);

    private static L3CircuitService Circuit(TestDb db) => new(db.Context, NullLogger<L3CircuitService>.Instance);

    /// <summary>Economato con 3 bowls y 10 rollos de film (consumible); Laboratorio A con 5 bowls. Docente 1 registrado.</summary>
    private static TestDb Seed(string status = PlanningStatus.Approved)
    {
        var db = new TestDb();
        db.AddEconomato();
        db.AddIntern(TestDb.Teacher1, "Ana Pérez");
        db.Context.Articles.AddRange(
            new Article { Id = Bowl, Code = "BOW", Name = "Bowl" },
            new Article { Id = Film, Code = "FIL", Name = "Papel film", ArticleType = ArticleType.Consumable });
        db.Context.ArticleStocks.AddRange(
            new ArticleStock { ArticleId = Bowl, LaboratoryId = Econo, AvailableQuantity = 3 },
            new ArticleStock { ArticleId = Bowl, LaboratoryId = TestDb.LabA, AvailableQuantity = 5 },
            new ArticleStock { ArticleId = Film, LaboratoryId = Econo, AvailableQuantity = 10 });
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();
        db.AddPlanning(OriginId, OriginDate, 1, 2, status: status);
        return db;
    }

    private static int RequirementId(TestDb db, int planningId, int articleId) =>
        db.Context.PlanningRequirements.AsNoTracking().Single(r => r.PlanningId == planningId && r.ArticleId == articleId).Id;

    private static async Task SetStatusAsync(TestDb db, int planningId, string status)
    {
        var plan = await db.Context.Plannings.AsTracking().SingleAsync(p => p.Id == planningId);
        plan.Status = status;
        await db.Context.SaveChangesAsync();
        db.Context.ChangeTracker.Clear();
    }

    private static decimal Stock(TestDb db, int laboratoryId, int articleId) =>
        db.Context.ArticleStocks.AsNoTracking().Single(s => s.LaboratoryId == laboratoryId && s.ArticleId == articleId).AvailableQuantity;

    /// <summary>Entrega 4 rollos de film (y opcionalmente 2 bowls) del Economato a la práctica de origen.</summary>
    private static async Task<int> DeliverAsync(TestDb db, bool withBowls = false)
    {
        db.AddRequirement(OriginId, Film, 4);
        if (withBowls) db.AddRequirement(OriginId, Bowl, 2);
        var lines = new List<DepartureLine> { new(RequirementId(db, OriginId, Film), 4) };
        if (withBowls) lines.Add(new DepartureLine(RequirementId(db, OriginId, Bowl), 2));
        var result = await Circuit(db).CreateDepartureAsync(OriginId, Econo, lines, null);
        Assert.True(result.Ok, result.Message);
        db.Context.ChangeTracker.Clear();
        return result.EntityId!.Value;
    }

    private static int ItemId(TestDb db, int departureId, int articleId) =>
        db.Context.DepartureItems.AsNoTracking().Single(i => i.DepartureId == departureId && i.ArticleId == articleId).Id;

    // ───────── Reprogramar copia estudiantes y orígenes ─────────

    [Fact]
    public async Task Reprogramar_CopiaEstudiantesYOrigenesAlDestino()
    {
        using var db = Seed(PlanningStatus.Planned);
        var plan = await db.Context.Plannings.AsTracking().SingleAsync(p => p.Id == OriginId);
        plan.StudentCount = 18;
        await db.Context.SaveChangesAsync();
        db.Context.ChangeTracker.Clear();
        db.AddRequirement(OriginId, Bowl, 6);
        var requirementId = RequirementId(db, OriginId, Bowl);
        db.Context.PlanningAssignments.AddRange(
            new PlanningAssignment { PlanningRequirementId = requirementId, LaboratoryId = Econo, Quantity = 2 },
            new PlanningAssignment { PlanningRequirementId = requirementId, LaboratoryId = TestDb.LabA, Quantity = 4 });
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();

        var result = await Rescheduling(db).ExecuteAsync(
            new RescheduleCommand(OriginId, TargetDate, 3, TestDb.LabB, TestDb.Teacher1, "Cambio de horario del docente", [], null));

        Assert.True(result.Ok, result.Message);
        var destinationId = result.DestinationPlanningId!.Value;
        var destination = await db.Context.Plannings.AsNoTracking().SingleAsync(p => p.Id == destinationId);
        Assert.Equal(18, destination.StudentCount);
        var copied = await db.Context.PlanningAssignments.AsNoTracking()
            .Where(a => a.PlanningRequirement!.PlanningId == destinationId)
            .OrderBy(a => a.LaboratoryId)
            .Select(a => new { a.LaboratoryId, a.Quantity })
            .ToListAsync();
        Assert.Equal([(TestDb.LabA, 4m), (Econo, 2m)], copied.Select(a => (a.LaboratoryId, a.Quantity)).OrderBy(x => x.LaboratoryId).ToList());
        // El origen conserva sus asignaciones.
        Assert.Equal(2, await db.Context.PlanningAssignments.AsNoTracking().CountAsync(a => a.PlanningRequirementId == requirementId));

        // El L-3 del destino sale de esos mismos orígenes y no entero del Economato.
        await SetStatusAsync(db, destinationId, PlanningStatus.Approved);
        var departure = await Circuit(db).CreateDepartureAsync(destinationId, Econo,
            [new DepartureLine(RequirementId(db, destinationId, Bowl), 6)], null);
        Assert.True(departure.Ok, departure.Message);
        var items = await db.Context.DepartureItems.AsNoTracking()
            .Where(i => i.DepartureId == departure.EntityId)
            .Select(i => new { i.OriginLaboratoryId, i.Quantity })
            .ToListAsync();
        Assert.Equal([(TestDb.LabA, 4m), (Econo, 2m)],
            items.Select(i => (i.OriginLaboratoryId!.Value, i.Quantity!.Value)).OrderBy(x => x.Item1).ToList());
    }

    // ───────── Devolver consumibles sin usar ─────────

    [Fact]
    public async Task OrigenReprogramado_DevuelveConsumiblesSinUsar_AlStockDelOrigen()
    {
        using var db = Seed();
        var departureId = await DeliverAsync(db);
        Assert.Equal(6m, Stock(db, Econo, Film));            // la entrega descontó 4
        await SetStatusAsync(db, OriginId, PlanningStatus.Rescheduled);
        var filmItem = ItemId(db, departureId, Film);

        var result = await Circuit(db).ReturnUnusedConsumablesAsync(departureId, TestDb.Teacher1, DateTime.Today,
            [new ReturnLine(filmItem, 3)], "Rollos sin abrir");

        Assert.True(result.Ok, result.Message);
        Assert.Contains("Volvió al stock", result.Message);
        Assert.Equal(9m, Stock(db, Econo, Film));
        var ret = await db.Context.DepartureReturns.AsNoTracking().Include(r => r.Items).SingleAsync();
        Assert.StartsWith(L3CircuitService.UnusedReturnNote, ret.Observations);
        Assert.Contains("Rollos sin abrir", ret.Observations);
        Assert.Equal(DepartureReturnStatus.Partial, ret.Status);
        Assert.Equal(3m, Assert.Single(ret.Items).ReturnedQuantity);
        Assert.Equal(3m, (await db.Context.DepartureItems.AsNoTracking().SingleAsync(i => i.Id == filmItem)).ReturnedQuantity);
        // Salida solo de consumibles: quedan saldados, así que se cierra.
        Assert.Equal(LoanStatus.Returned, (await db.Context.Departures.AsNoTracking().SingleAsync(d => d.Id == departureId)).Status);
    }

    [Fact]
    public async Task NoSeDevuelveMasDeLoEntregado()
    {
        using var db = Seed();
        var departureId = await DeliverAsync(db);
        await SetStatusAsync(db, OriginId, PlanningStatus.Recovered);
        var filmItem = ItemId(db, departureId, Film);

        var first = await Circuit(db).ReturnUnusedConsumablesAsync(departureId, TestDb.Teacher1, DateTime.Today, [new ReturnLine(filmItem, 3)], null);
        db.Context.ChangeTracker.Clear();
        var second = await Circuit(db).ReturnUnusedConsumablesAsync(departureId, TestDb.Teacher1, DateTime.Today, [new ReturnLine(filmItem, 2)], null);

        Assert.True(first.Ok, first.Message);
        Assert.False(second.Ok);
        Assert.Contains("solo quedan 1", second.Message);
        Assert.Equal(9m, Stock(db, Econo, Film));
    }

    [Fact]
    public async Task PracticaAprobada_LosConsumiblesNoSeDevuelven()
    {
        using var db = Seed();
        var departureId = await DeliverAsync(db);
        var filmItem = ItemId(db, departureId, Film);

        var result = await Circuit(db).ReturnUnusedConsumablesAsync(departureId, TestDb.Teacher1, DateTime.Today, [new ReturnLine(filmItem, 1)], null);
        var normal = await Circuit(db).RegisterReturnAsync(departureId, TestDb.Teacher1, DateTime.Today, [new ReturnLine(filmItem, 1)], null);

        Assert.False(result.Ok);
        Assert.Equal("Los consumibles no se devuelven: se gastan en la práctica.", result.Message);
        Assert.False(normal.Ok);
        Assert.Equal("Los consumibles no se devuelven: se gastan en la práctica.", normal.Message);
        Assert.Equal(6m, Stock(db, Econo, Film));
    }

    [Fact]
    public async Task SoloConsumibles_UnReutilizableNoSeDevuelveSinUsar()
    {
        using var db = Seed();
        var departureId = await DeliverAsync(db, withBowls: true);
        await SetStatusAsync(db, OriginId, PlanningStatus.Rescheduled);

        var result = await Circuit(db).ReturnUnusedConsumablesAsync(departureId, TestDb.Teacher1, DateTime.Today,
            [new ReturnLine(ItemId(db, departureId, Bowl), 1)], null);

        Assert.False(result.Ok);
        Assert.Equal("Solo se devuelven sin usar los consumibles de esta salida.", result.Message);
    }

    [Fact]
    public async Task ConReutilizablesAfuera_LaSalidaSigueAbierta()
    {
        using var db = Seed();
        var departureId = await DeliverAsync(db, withBowls: true);
        await SetStatusAsync(db, OriginId, PlanningStatus.Rescheduled);

        var result = await Circuit(db).ReturnUnusedConsumablesAsync(departureId, TestDb.Teacher1, DateTime.Today,
            [new ReturnLine(ItemId(db, departureId, Film), 4)], null);

        Assert.True(result.Ok, result.Message);
        Assert.Equal(DepartureReturnStatus.Complete, (await db.Context.DepartureReturns.AsNoTracking().SingleAsync()).Status);
        Assert.Equal(LoanStatus.Active, (await db.Context.Departures.AsNoTracking().SingleAsync(d => d.Id == departureId)).Status);
    }

    // ───────── Aviso en el L-3 del destino ─────────

    [Fact]
    public async Task Destino_DetectaLaSalidaAbiertaDelOrigen()
    {
        using var db = Seed();
        var departureId = await DeliverAsync(db, withBowls: true);
        await SetStatusAsync(db, OriginId, PlanningStatus.Rescheduled);
        db.AddPlanning(11, TargetDate, 3, 2, status: PlanningStatus.Approved);
        db.Context.Reschedulings.Add(new Rescheduling
        {
            OriginPlanningId = OriginId, DestinationPlanningId = 11, OriginDate = OriginDate, OriginTeacherPersonId = TestDb.Teacher1,
            OriginStatus = PlanningStatus.Approved, DestinationDate = TargetDate, DestinationStartPeriodId = 3, DestinationPeriodCount = 2,
            DestinationLaboratoryId = TestDb.LabA, DestinationTeacherPersonId = TestDb.Teacher1, Reason = "Feriado"
        });
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();

        var pending = Assert.Single(await Circuit(db).GetOriginPendingDeparturesAsync(11));

        Assert.Equal(OriginId, pending.OriginPlanningId);
        Assert.Equal("PRA-00010", pending.OriginCode);
        Assert.Equal(departureId, pending.DepartureId);
        Assert.True(pending.OpenReusables);
        Assert.Equal(4m, pending.UnusedConsumables);
        Assert.Empty(await Circuit(db).GetOriginPendingDeparturesAsync(OriginId));   // el origen no es destino de nada

        // Devueltos los bowls y los consumibles sin usar, la salida se cierra y el aviso desaparece.
        var bowls = await Circuit(db).RegisterReturnAsync(departureId, TestDb.Teacher1, DateTime.Today,
            [new ReturnLine(ItemId(db, departureId, Bowl), 2)], null);
        Assert.True(bowls.Ok, bowls.Message);
        db.Context.ChangeTracker.Clear();
        Assert.Empty(await Circuit(db).GetOriginPendingDeparturesAsync(11));
    }
}
