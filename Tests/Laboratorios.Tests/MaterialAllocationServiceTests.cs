using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Proyecto_Laboratorios_Univalle.Models;
using Proyecto_Laboratorios_Univalle.Models.Enums;
using Proyecto_Laboratorios_Univalle.Services;

namespace Laboratorios.Tests;

/// <summary>
/// Reparto de material por práctica y periodo (Entrega 3): guardar, validar, reemplazar y quitar el reparto,
/// los avisos a los docentes reducidos y el editor con la matriz práctica × periodo.
/// </summary>
public class MaterialAllocationServiceTests
{
    private const int ArticleId = 500;
    private const int UserDocente1 = 901;
    private const int UserDocente2 = 902;
    private static readonly DateTime Dia = TestDb.Week1Monday;   // lunes 05/10/2026

    private static MaterialAllocationService Servicio(TestDb db) => new(
        db.Context,
        new ArticleAvailabilityService(db.Context, new L3CircuitService(db.Context, NullLogger<L3CircuitService>.Instance)),
        new AcademicManagementService(db.Context));

    /// <summary>Dos prácticas cruzadas en P1–P2 (07:35–09:25) que piden 3 cada una, con stock y usuarios para los avisos.</summary>
    private static void Sembrar(TestDb db, decimal? stock = 4)
    {
        db.AddArticleWithStock(ArticleId, "ART-500", "Matraz 250 ml", stock);
        db.AddPlanning(10, Dia, 1, 2);
        db.AddPlanning(20, Dia, 1, 2, laboratoryId: TestDb.LabB, teacherPersonId: TestDb.Teacher2);
        db.AddRequirement(10, ArticleId, 3);
        db.AddRequirement(20, ArticleId, 3);
        db.Context.Users.AddRange(
            new User { Id = UserDocente1, UserName = "docente1", FirstName = "Ana", LastName = "Docente", Role = UserRole.Docente, PersonId = TestDb.Teacher1 },
            new User { Id = UserDocente2, UserName = "docente2", FirstName = "Luis", LastName = "Docente", Role = UserRole.Docente, PersonId = TestDb.Teacher2 });
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();
    }

    /// <summary>Celdas del reparto para las dos prácticas (P1 y P2), en el orden del editor.</summary>
    private static List<AllocationCellInput> Reparto(decimal p1a, decimal p2a, decimal p1b, decimal p2b) =>
    [
        new(10, 1, p1a), new(10, 2, p2a),
        new(20, 1, p1b), new(20, 2, p2b)
    ];

    [Fact]
    public async Task Guardar_valido_crea_filas_y_avisos_solo_a_reducidos()
    {
        using var db = new TestDb();
        Sembrar(db);
        var servicio = Servicio(db);

        // PRA-00010 queda con lo pedido (3 y 3); PRA-00020 reducida a 1 en ambos periodos.
        var result = await servicio.SaveAsync(Dia, ArticleId, Reparto(3, 3, 1, 1));

        Assert.True(result.Ok);
        // 4 filas activas: dos por práctica (P1 y P2), cada una con su cantidad.
        var rows = db.Context.MaterialAllocations.AsNoTracking().Where(a => a.ArticleId == ArticleId).ToList();
        Assert.Equal(4, rows.Count);
        Assert.All(rows, r => Assert.False(r.IsDeleted));
        Assert.Contains(rows, r => r.PlanningId == 10 && r.ClassPeriodId == 1 && r.Quantity == 3);
        Assert.Contains(rows, r => r.PlanningId == 20 && r.ClassPeriodId == 2 && r.Quantity == 1);
        // Lo pedido por el docente no cambia.
        Assert.Equal(3m, db.Context.PlanningRequirements.AsNoTracking().Single(r => r.PlanningId == 20).RequestedQuantity);

        // Aviso solo a la práctica reducida: periodos contiguos con la misma cantidad se unen.
        var notice = await db.Context.Notifications.AsNoTracking().SingleAsync();
        Assert.Equal(UserDocente2, notice.UserId);
        Assert.Equal("Reparto de material", notice.Title);
        Assert.Equal("Reparto de Matraz 250 ml en PRA-00020: 1 de 07:35 a 09:25 (pediste 3)", notice.Message);
        Assert.Equal($"/Docente/Solicitud?id=20", notice.ActionUrl);
    }

    [Fact]
    public async Task Rechaza_un_periodo_que_se_pasa_del_stock()
    {
        using var db = new TestDb();
        Sembrar(db);

        // P1 sumaría 3 + 2 = 5 con stock 4.
        var result = await Servicio(db).SaveAsync(Dia, ArticleId, Reparto(3, 3, 2, 2));

        Assert.False(result.Ok);
        Assert.Equal("En P1 (07:35–08:25) asignaste 5 y hay 4.", result.Message);
        Assert.Empty(db.Context.MaterialAllocations.AsNoTracking().Where(a => a.ArticleId == ArticleId));
    }

    [Fact]
    public async Task Rechaza_decimales_en_articulo_por_pieza()
    {
        using var db = new TestDb();
        db.AddMeasurementUnit(1, "PZA", "Pieza");
        Sembrar(db);

        var result = await Servicio(db).SaveAsync(Dia, ArticleId, Reparto(1.5m, 3, 1, 3));

        Assert.False(result.Ok);
        Assert.Contains("entero", result.Message);
        Assert.Contains("Matraz 250 ml", result.Message);
    }

    [Fact]
    public async Task Rechaza_un_periodo_fuera_del_horario()
    {
        using var db = new TestDb();
        Sembrar(db);
        // PRA-00010 va de 07:35 a 09:25: el periodo 5 (11:15–12:05) no la cruza.
        var cells = Reparto(3, 3, 1, 1);
        cells.Add(new AllocationCellInput(10, 5, 1));

        var result = await Servicio(db).SaveAsync(Dia, ArticleId, cells);

        Assert.False(result.Ok);
        Assert.Contains("P5", result.Message);
        Assert.Contains("no cruza el horario de PRA-00010", result.Message);
    }

    [Fact]
    public async Task Rechaza_practica_faltante_o_sobrante()
    {
        using var db = new TestDb();
        Sembrar(db);
        var servicio = Servicio(db);

        // Falta PRA-00020.
        var faltante = await servicio.SaveAsync(Dia, ArticleId, Reparto(3, 3, 1, 1).Where(c => c.PlanningId == 10).ToList());
        Assert.False(faltante.Ok);
        Assert.Equal("La lista de prácticas cambió; vuelve a abrir el reparto.", faltante.Message);

        // Sobra una práctica que no pide el artículo ese día.
        var sobrante = await servicio.SaveAsync(Dia, ArticleId, [.. Reparto(3, 3, 1, 1), new AllocationCellInput(999, 1, 1)]);
        Assert.False(sobrante.Ok);
        Assert.Equal("La lista de prácticas cambió; vuelve a abrir el reparto.", sobrante.Message);
    }

    [Fact]
    public async Task Rechaza_gestion_de_solo_lectura()
    {
        using var db = new TestDb();
        Sembrar(db);
        var management = db.Context.Managements.AsTracking().Single(m => m.Id == TestDb.ManagementId);
        management.Status = ManagementStatus.Completed;
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();

        var result = await Servicio(db).SaveAsync(Dia, ArticleId, Reparto(3, 3, 1, 1));

        Assert.False(result.Ok);
        Assert.Contains("solo se puede consultar", result.Message);
        Assert.Empty(db.Context.MaterialAllocations.AsNoTracking().Where(a => a.ArticleId == ArticleId));
    }

    [Fact]
    public async Task Rechaza_articulo_sin_stock()
    {
        using var db = new TestDb();
        Sembrar(db, stock: null);

        var result = await Servicio(db).SaveAsync(Dia, ArticleId, Reparto(3, 3, 1, 1));

        Assert.False(result.Ok);
        Assert.Contains("no tiene stock registrado", result.Message);
    }

    [Fact]
    public async Task Reemplazar_deja_las_filas_anteriores_borradas_logicamente()
    {
        using var db = new TestDb();
        Sembrar(db);
        var servicio = Servicio(db);
        await servicio.SaveAsync(Dia, ArticleId, Reparto(3, 3, 1, 1));

        var result = await servicio.SaveAsync(Dia, ArticleId, Reparto(2, 2, 2, 2));

        Assert.True(result.Ok);
        var rows = db.Context.MaterialAllocations.AsNoTracking().Where(a => a.ArticleId == ArticleId).ToList();
        // Las 4 filas anteriores quedan borradas lógicamente (con fecha) y entran las 4 nuevas.
        Assert.Equal(8, rows.Count);
        Assert.Equal(4, rows.Count(r => r.IsDeleted));
        Assert.All(rows.Where(r => r.IsDeleted), r => Assert.NotNull(r.DeletedDate));
        Assert.Equal(4, rows.Count(r => !r.IsDeleted && r.Quantity == 2));
    }

    [Fact]
    public async Task ClearAsync_borra_logicamente_y_avisa_a_quienes_tenian_reduccion()
    {
        using var db = new TestDb();
        Sembrar(db);
        var servicio = Servicio(db);
        await servicio.SaveAsync(Dia, ArticleId, Reparto(3, 3, 1, 1));

        var result = await servicio.ClearAsync(Dia, ArticleId);

        Assert.True(result.Ok);
        var rows = db.Context.MaterialAllocations.AsNoTracking().Where(a => a.ArticleId == ArticleId).ToList();
        Assert.Equal(4, rows.Count);
        Assert.All(rows, r =>
        {
            Assert.True(r.IsDeleted);
            Assert.NotNull(r.DeletedDate);
        });
        // Aviso de "vuelve a lo pedido" solo a la práctica que tenía reducción.
        var quitado = await db.Context.Notifications.AsNoTracking()
            .SingleAsync(n => n.Message.StartsWith("Se quitó"));
        Assert.Equal(UserDocente2, quitado.UserId);
        Assert.Equal("Se quitó el reparto de Matraz 250 ml en PRA-00020: vuelve a lo pedido (3).", quitado.Message);
        // Quitar de nuevo no falla: no queda reparto vigente.
        Assert.True((await servicio.ClearAsync(Dia, ArticleId)).Ok);
    }

    [Fact]
    public async Task GetEditorAsync_trae_periodos_de_la_union_permitidos_y_valores_vigentes()
    {
        using var db = new TestDb();
        Sembrar(db);
        // Una tercera práctica en P5–P6 (11:15–13:05) que también pide el artículo.
        db.AddPlanning(30, Dia, 5, 2, laboratoryId: TestDb.LabB, teacherPersonId: TestDb.Teacher2);
        db.AddRequirement(30, ArticleId, 2);
        var servicio = Servicio(db);

        // Sin reparto: valores vigentes = lo pedido en cada periodo permitido.
        var editor = await servicio.GetEditorAsync(Dia, ArticleId);
        Assert.NotNull(editor);
        Assert.Equal(new[] { 1, 2, 5, 6 }, editor!.Periods.Select(p => p.Order).ToArray());
        Assert.Equal("07:35–08:25", editor.Periods[0].Label);
        Assert.True(editor.CanEdit);
        Assert.Null(editor.ReadOnlyReason);
        Assert.False(editor.HasAllocation);
        Assert.Equal(4m, editor.Stock.Available);
        Assert.Equal("1", editor.Step);                              // sin unidad de medida: se cuenta por enteros
        Assert.Equal(new[] { 10, 20, 30 }, editor.Practices.Select(p => p.PlanningId).ToArray());
        var p10 = editor.Practices.Single(p => p.PlanningId == 10);
        Assert.Equal("PRA-00010", p10.Code);
        Assert.Equal(3m, p10.Requested);
        Assert.False(p10.HasRows);
        Assert.Equal(new[] { 1, 2 }, p10.AllowedOrders.ToArray());   // periodos que cruzan su horario
        Assert.All(p10.Values, v => Assert.Equal(3m, v.Quantity));
        var p30 = editor.Practices.Single(p => p.PlanningId == 30);
        Assert.Equal(new[] { 5, 6 }, p30.AllowedOrders.ToArray());
        Assert.All(p30.Values, v => Assert.Equal(2m, v.Quantity));

        // Con reparto: los valores vigentes son los de las filas (incluida una celda en 0).
        var ok = await servicio.SaveAsync(Dia, ArticleId,
        [
            new AllocationCellInput(10, 1, 3), new AllocationCellInput(10, 2, 3),
            new AllocationCellInput(20, 1, 1), new AllocationCellInput(20, 2, 1),
            new AllocationCellInput(30, 5, 2), new AllocationCellInput(30, 6, 0)
        ]);
        Assert.True(ok.Ok);

        var conReparto = await servicio.GetEditorAsync(Dia, ArticleId);
        Assert.True(conReparto!.HasAllocation);
        var p20 = conReparto.Practices.Single(p => p.PlanningId == 20);
        Assert.True(p20.HasRows);
        Assert.Equal([1m, 1m], p20.Values.OrderBy(v => v.Order).Select(v => v.Quantity).ToArray());
        var p30Repartido = conReparto.Practices.Single(p => p.PlanningId == 30);
        Assert.Equal([2m, 0m], p30Repartido.Values.OrderBy(v => v.Order).Select(v => v.Quantity).ToArray());

        // Un día sin demanda del artículo no abre editor.
        Assert.Null(await servicio.GetEditorAsync(Dia.AddDays(3), ArticleId));
    }

    [Fact]
    public void RunsText_UneLosPeriodosSeguidosConLaMismaCantidad()
    {
        var p3 = (3, new TimeSpan(9, 25, 0), new TimeSpan(10, 15, 0), 1m);
        var p4 = (4, new TimeSpan(10, 25, 0), new TimeSpan(11, 15, 0), 1m);
        var p5 = (5, new TimeSpan(11, 15, 0), new TimeSpan(12, 5, 0), 1m);
        var p6 = (6, new TimeSpan(12, 15, 0), new TimeSpan(13, 5, 0), 0m);

        // P3–P5 tienen 1 y son seguidos: un solo tramo; P6 cambia de cantidad y abre otro.
        Assert.Equal("1 de 09:25 a 12:05; 0 de 12:15 a 13:05",
            MaterialAllocationWindows.RunsText([p5, p3, p6, p4]));
    }
}
