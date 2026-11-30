using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Proyecto_Laboratorios_Univalle.Models;
using Proyecto_Laboratorios_Univalle.Models.Enums;
using Proyecto_Laboratorios_Univalle.Services;

namespace Laboratorios.Tests;

/// <summary>
/// Grilla semanal de conflictos de material: avisos con marca por periodo, filtro por tipo,
/// panel de detalle con acciones, reducción de cantidad pedida y (Entrega 2) bandejas de
/// resolución, grilla limpia con máximo 3 marcas por celda y navegación entre semanas con conflictos.
/// </summary>
public class ConflictGridServiceTests
{
    private const int ArticleId = 500;
    private const int OtroArticleId = 501;
    private static readonly DateTime Dia = TestDb.Week1Monday;   // lunes 05/10/2026
    private static readonly string SelDia = Dia.ToString("yyyy-MM-dd");
    private const string UrlActual = "/LaboratoryOperations/Conflictos";

    private static readonly ConflictUserRights Todo = new(true, true, true);
    private static readonly ConflictUserRights SinSuperAdmin = new(true, true, false);

    private static ConflictGridService Servicio(TestDb db) => new(
        db.Context,
        new ArticleAvailabilityService(db.Context, new L3CircuitService(db.Context, NullLogger<L3CircuitService>.Instance)),
        new AcademicManagementService(db.Context));

    private static ConflictResolutionService Resolucion(TestDb db) => new(db.Context, new AcademicManagementService(db.Context));

    /// <summary>Dos prácticas cruzadas en los periodos 1-2 (07:35–09:25) que juntas superan el stock.</summary>
    private static void SembrarCruce(TestDb db, int articuloId, decimal stock, decimal cantidad)
    {
        db.AddArticleWithStock(articuloId, "ART-500", "Matraz 250 ml", stock);
        db.AddPlanning(10, Dia, 1, 2);                                    // 07:35–09:25
        db.AddPlanning(20, Dia, 1, 2, laboratoryId: TestDb.LabB, teacherPersonId: TestDb.Teacher2);
        db.AddRequirement(10, articuloId, cantidad);
        db.AddRequirement(20, articuloId, cantidad);
    }

    [Fact]
    public async Task Overlap_EnPeriodos_MarcaItemYCellsConLaSuma()
    {
        using var db = new TestDb();
        SembrarCruce(db, ArticleId, stock: 4, cantidad: 3);               // piden 6 a la vez y hay 4

        var grilla = await Servicio(db).BuildAsync(
            new ConflictGridQuery(TestDb.ManagementId, 1, null, null, null, null), Todo, UrlActual);

        Assert.NotNull(grilla);
        var item = Assert.Single(grilla!.Items);
        Assert.Equal(ConflictKind.Overlap, item.Kind);
        Assert.Equal("C1", item.Tag);
        Assert.Equal(new[] { 1, 2 }, item.PeriodOrders);

        var lunes = grilla.Days.Single(d => d.Date == Dia);
        Assert.True(lunes.InManagement);
        Assert.False(lunes.IsSuspended);
        Assert.Equal(2, lunes.PracticeCount);
        var celda1 = Assert.Single(lunes.Cells[1].Marks);
        Assert.Equal(6m, celda1.Load);                                    // suma de ambas prácticas
        Assert.Equal(4m, celda1.Available);
        Assert.Equal("C1", celda1.Tag);
        Assert.Equal(0, lunes.Cells[1].Hidden);                           // una sola marca: nada queda fuera
        Assert.Equal(6m, Assert.Single(lunes.Cells[2].Marks).Load);
        // Día hábil con prácticas: la reposición queda habilitada para quien puede gestionar.
        Assert.True(Assert.Single(lunes.Actions, a => a.Key == "recover-day").Enabled);
    }

    [Fact]
    public async Task Shortage_PeriodosSoloDeLaPracticaExcedente()
    {
        using var db = new TestDb();
        db.AddArticleWithStock(ArticleId, "ART-500", "Matraz 250 ml", stock: 4);
        db.AddPlanning(10, Dia, 1, 2);                       // 07:35–09:25, pide 10 (sola supera el stock)
        db.AddPlanning(20, Dia, 5, 2, laboratoryId: TestDb.LabB, teacherPersonId: TestDb.Teacher2);   // 11:15–13:05, pide 2
        db.AddRequirement(10, ArticleId, 10);
        db.AddRequirement(20, ArticleId, 2);

        var grilla = await Servicio(db).BuildAsync(
            new ConflictGridQuery(TestDb.ManagementId, 1, null, null, null, null), Todo, UrlActual);

        var item = Assert.Single(grilla!.Items);
        Assert.Equal(ConflictKind.Shortage, item.Kind);
        Assert.Equal(new[] { 1, 2 }, item.PeriodOrders);   // los periodos 5-6 de PRA-00020 quedan fuera
        Assert.Equal(new[] { 10 }, item.InvolvedPracticeIds);
    }

    [Fact]
    public async Task FiltroTipo_Rotation_MantieneCountsYFiltraItems()
    {
        using var db = new TestDb();
        // Rotación: franjas consecutivas del mismo artículo (total 6 > stock 4, sin cruce).
        db.AddArticleWithStock(ArticleId, "ART-500", "Matraz 250 ml", stock: 4);
        db.AddPlanning(10, Dia, 1, 2);
        db.AddPlanning(20, Dia, 3, 2, laboratoryId: TestDb.LabB, teacherPersonId: TestDb.Teacher2);
        db.AddRequirement(10, ArticleId, 3);
        db.AddRequirement(20, ArticleId, 3);
        // Solapamiento de otro artículo en los mismos periodos (su Tag global sigue siendo "C1").
        db.AddArticleWithStock(OtroArticleId, "ART-501", "Tubo de ensayo", stock: 4);
        db.AddPlanning(30, Dia, 1, 2);
        db.AddPlanning(40, Dia, 1, 2, laboratoryId: TestDb.LabB, teacherPersonId: TestDb.Teacher2);
        db.AddRequirement(30, OtroArticleId, 3);
        db.AddRequirement(40, OtroArticleId, 3);

        var grilla = await Servicio(db).BuildAsync(
            new ConflictGridQuery(TestDb.ManagementId, 1, null, null, null, ConflictKind.Rotation), Todo, UrlActual);

        Assert.NotNull(grilla);
        Assert.Equal(1, grilla!.Counts[ConflictKind.Overlap]);            // Counts sobre todos los avisos
        Assert.Equal(1, grilla.Counts[ConflictKind.Rotation]);
        var item = Assert.Single(grilla.Items);
        Assert.Equal(ArticleId, item.ArticleId);
        Assert.Equal("C2", item.Tag);                                     // el solapamiento (C1) va primero por gravedad
        Assert.Equal(ConflictKind.Rotation,
            Assert.Single(grilla.Days.Single(d => d.Date == Dia).Cells[1].Marks).Kind);
    }

    [Fact]
    public async Task Panel_ArmaLoadsPracticasAccionesYReducible()
    {
        using var db = new TestDb();
        SembrarCruce(db, ArticleId, stock: 4, cantidad: 3);

        var grilla = await Servicio(db).BuildAsync(
            new ConflictGridQuery(TestDb.ManagementId, 1, null, SelDia, ArticleId, null), SinSuperAdmin, UrlActual);

        Assert.NotNull(grilla);
        var panel = grilla!.Selected;
        Assert.NotNull(panel);
        Assert.Equal("C1", panel!.Item.Tag);
        Assert.Equal(ConflictKind.Overlap, panel.Type.Kind);

        // Cargas: periodos 1 y 2 con la suma (6) que supera el stock (4).
        Assert.Equal(new[] { 1, 2 }, panel.Loads.Select(l => l.Order));
        Assert.All(panel.Loads, l => Assert.Equal(6m, l.Load));
        Assert.All(panel.Loads, l => Assert.True(l.Over));

        // Prácticas: ambas involucradas, en sus periodos, con cantidad reducible (una línea Planificada en gestión activa).
        Assert.Equal(new[] { 10, 20 }, panel.Practices.Select(p => p.Practice.Id));
        Assert.All(panel.Practices, p => Assert.True(p.Involved));
        Assert.All(panel.Practices, p => Assert.Equal(new[] { 1, 2 }, p.PeriodOrders));
        Assert.All(panel.Practices, p => Assert.Equal(3m, p.ReducibleQuantity));

        // Acciones por práctica, siempre en este orden; reprogramar exige SuperAdmin.
        var acciones = panel.Practices[0].Actions;
        Assert.Equal(new[] { "reschedule", "reduce", "materials", "grid" }, acciones.Select(a => a.Key));
        var reprogramar = acciones[0];
        Assert.False(reprogramar.Enabled);
        Assert.Equal("Solo SuperAdmin puede reprogramar", reprogramar.DisabledReason);
        Assert.Contains("reprogramar=10", reprogramar.Url);
        Assert.Contains($"returnUrl={Uri.EscapeDataString(UrlActual)}", reprogramar.Url);
        Assert.True(acciones[1].Enabled);                                 // reducir: Planificada con una sola línea
        Assert.Null(acciones[1].Url);                                     // acción de cliente: modal de la página
        Assert.True(acciones[2].Enabled);
        Assert.Contains($"/LaboratoryOperations/Requerimientos?planId=10&returnUrl={Uri.EscapeDataString(UrlActual)}", acciones[2].Url);
        Assert.True(acciones[3].Enabled);
        Assert.Contains("resaltar=10", acciones[3].Url);

        // Acción del conflicto: existencias de inventario → pantalla de existencias (admin) con retorno.
        var stock = Assert.Single(panel.Actions, a => a.Key == "stock");
        Assert.True(stock.Enabled);
        Assert.StartsWith("/Catalogs/Stock/Edit/1/500?returnUrl=", stock.Url);
    }

    [Fact]
    public async Task ReduceQuantityAsync_ReducePersisteYValida()
    {
        using var db = new TestDb();
        // Artículo por Metro: la prueba verifica decimales y el techo de ExpectedQuantity, así que lleva unidad de medida.
        db.AddMeasurementUnit(1, "MT", "Metro");
        db.AddArticleWithStock(ArticleId, "ART-500", "Matraz 250 ml", stock: 4, measurementUnitId: 1);
        db.AddPlanning(10, Dia, 1, 2);
        db.AddRequirement(10, ArticleId, 10);
        var servicio = Resolucion(db);

        // Rechaza una cantidad mayor o igual a la actual.
        var rechazo = await servicio.ReduceQuantityAsync(10, ArticleId, 10m);
        Assert.False(rechazo.Ok);
        Assert.Contains("menor a la actual", rechazo.Message);

        // Reduce y persiste cantidad y unidades esperadas.
        var ok = await servicio.ReduceQuantityAsync(10, ArticleId, 6.5m);
        Assert.True(ok.Ok);
        Assert.Contains("PRA-00010", ok.Message);
        Assert.Contains("reducida de 10 a 6,5", ok.Message);
        var linea = db.Context.PlanningRequirements.AsNoTracking()
            .Single(d => d.PlanningId == 10 && d.ArticleId == ArticleId);
        Assert.Equal(6.5m, linea.RequestedQuantity);
        Assert.Equal(7, linea.ExpectedQuantity);

        // Rechaza en estado Aprobada.
        var plan = db.Context.Plannings.AsTracking().Single(p => p.Id == 10);
        plan.Status = PlanningStatus.Approved;
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();
        var rechazada = await servicio.ReduceQuantityAsync(10, ArticleId, 3m);
        Assert.False(rechazada.Ok);
        Assert.Contains("aprobada", rechazada.Message);
    }

    [Fact]
    public async Task ReduceQuantityAsync_ArticuloPorPieza_ExigeCantidadesEnteras()
    {
        using var db = new TestDb();
        db.AddMeasurementUnit(1, "PZA", "Pieza");
        db.AddArticleWithStock(ArticleId, "ART-500", "Matraz 250 ml", stock: 4, measurementUnitId: 1);
        db.AddPlanning(10, Dia, 1, 2);
        db.AddRequirement(10, ArticleId, 10);
        var servicio = Resolucion(db);

        // Rechaza decimales en un artículo contado por piezas, con el mensaje de la regla.
        var decimalRechazado = await servicio.ReduceQuantityAsync(10, ArticleId, 1.5m);
        Assert.False(decimalRechazado.Ok);
        Assert.Contains("Matraz 250 ml", decimalRechazado.Message);
        Assert.Contains("entero", decimalRechazado.Message);
        Assert.Contains("pieza", decimalRechazado.Message);

        // Acepta enteros y persiste el cambio.
        var entero = await servicio.ReduceQuantityAsync(10, ArticleId, 1);
        Assert.True(entero.Ok);
        var linea = db.Context.PlanningRequirements.AsNoTracking()
            .Single(d => d.PlanningId == 10 && d.ArticleId == ArticleId);
        Assert.Equal(1m, linea.RequestedQuantity);
        Assert.Equal(1, linea.ExpectedQuantity);
    }

    [Fact]
    public async Task GetPlanningTagsAsync_Overlap_MismaTagQueBuildAsyncYRelacionadas()
    {
        using var db = new TestDb();
        SembrarCruce(db, ArticleId, stock: 4, cantidad: 3);               // prácticas 10 y 20 cruzadas

        var servicio = Servicio(db);
        var grilla = await servicio.BuildAsync(
            new ConflictGridQuery(TestDb.ManagementId, 1, null, null, null, null), Todo, UrlActual);
        var tags = await servicio.GetPlanningTagsAsync([TestDb.Week1Monday]);

        Assert.NotNull(grilla);
        var item = Assert.Single(grilla!.Items);
        Assert.Equal("C1", item.Tag);

        var tag10 = Assert.Single(tags[10]);
        var tag20 = Assert.Single(tags[20]);
        // Misma etiqueta que la grilla de conflictos de la semana.
        Assert.Equal(item.Key, tag10.Key);
        Assert.Equal(item.Tag, tag10.Tag);
        Assert.Equal(item.Tag, tag20.Tag);
        Assert.Equal(ConflictKind.Overlap, tag10.Kind);
        Assert.Equal(item.Date, tag10.Date);
        Assert.Equal(item.ArticleName, tag10.ArticleName);
        // Ambas involucradas y cada una ve a la otra como relacionada.
        Assert.True(tag10.Involved);
        Assert.True(tag20.Involved);
        Assert.Equal(new[] { 20 }, tag10.RelatedPlanningIds);
        Assert.Equal(new[] { 10 }, tag20.RelatedPlanningIds);
        // Url abre el conflicto en el módulo de Conflictos.
        Assert.Equal($"/LaboratoryOperations/Conflictos?selDate={SelDia}&articleId={ArticleId}", tag10.Url);
    }

    [Fact]
    public async Task GetPlanningTagsAsync_PracticaQueNoCruza_TieneEtiquetaInvolvedFalse()
    {
        using var db = new TestDb();
        db.AddArticleWithStock(ArticleId, "ART-500", "Matraz 250 ml", stock: 4);
        db.AddPlanning(10, Dia, 1, 2);                                    // pide 10: sola supera el stock (Shortage)
        db.AddPlanning(20, Dia, 5, 2, laboratoryId: TestDb.LabB, teacherPersonId: TestDb.Teacher2);   // 11:15–13:05, no cruza
        db.AddRequirement(10, ArticleId, 10);
        db.AddRequirement(20, ArticleId, 2);

        var tags = await Servicio(db).GetPlanningTagsAsync([TestDb.Week1Monday]);

        var tag10 = Assert.Single(tags[10]);
        Assert.Equal(ConflictKind.Shortage, tag10.Kind);
        Assert.True(tag10.Involved);
        // La que no se cruza lleva la misma etiqueta del conflicto, pero sin estar involucrada.
        var tag20 = Assert.Single(tags[20]);
        Assert.Equal(tag10.Key, tag20.Key);
        Assert.Equal(tag10.Tag, tag20.Tag);
        Assert.False(tag20.Involved);
        Assert.Equal(new[] { 10 }, tag20.RelatedPlanningIds);
    }

    [Fact]
    public async Task GetPlanningTagsAsync_FechasDeLaMismaSemana_NoDuplica()
    {
        using var db = new TestDb();
        SembrarCruce(db, ArticleId, stock: 4, cantidad: 3);               // conflicto único el lunes

        // Lunes y miércoles de la misma semana: una sola etiqueta por conflicto y planificación.
        var tags = await Servicio(db).GetPlanningTagsAsync(
            [TestDb.Week1Monday, TestDb.Week1Monday.AddDays(2)]);

        Assert.Equal(2, tags.Count);
        Assert.Single(tags[10]);
        Assert.Single(tags[20]);
    }

    // ==================== Entrega 2: bandejas y grilla limpia ====================

    [Theory]
    [InlineData(ConflictKind.NoStock, false, ConflictTray.NoStock)]
    [InlineData(ConflictKind.NoStock, true, ConflictTray.NoStock)]
    [InlineData(ConflictKind.Overlap, false, ConflictTray.Pending)]
    [InlineData(ConflictKind.Overlap, true, ConflictTray.Pending)]        // con reparto no alcanza: sigue por resolver
    [InlineData(ConflictKind.Shortage, false, ConflictTray.Pending)]
    [InlineData(ConflictKind.Shortage, true, ConflictTray.Pending)]
    [InlineData(ConflictKind.Rotation, false, ConflictTray.Rotation)]
    [InlineData(ConflictKind.Rotation, true, ConflictTray.Resolved)]
    [InlineData(ConflictKind.None, false, ConflictTray.None)]
    [InlineData(ConflictKind.None, true, ConflictTray.Resolved)]
    public void ConflictTrays_Of_ClasificaTodasLasCombinaciones(ConflictKind kind, bool isAllocated, ConflictTray expected)
        => Assert.Equal(expected, ConflictTrays.Of(kind, isAllocated));

    [Fact]
    public async Task QuerySinVistaNiBandeja_PorDefectoBandejaYPendientes()
    {
        using var db = new TestDb();
        SembrarCruce(db, ArticleId, stock: 4, cantidad: 3);

        var grilla = await Servicio(db).BuildAsync(
            new ConflictGridQuery(TestDb.ManagementId, 1, null, null, null, null), Todo, UrlActual);

        Assert.NotNull(grilla);
        Assert.Equal("bandeja", grilla!.View);
        Assert.Equal(ConflictTray.Pending, grilla.SelectedTray);
    }

    [Fact]
    public async Task Bandeja_Overlap_PendientesConPeriodosYCodigos()
    {
        using var db = new TestDb();
        SembrarCruce(db, ArticleId, stock: 4, cantidad: 3);               // prácticas 10 y 20 cruzadas

        var grilla = await Servicio(db).BuildAsync(
            new ConflictGridQuery(TestDb.ManagementId, 1, null, null, null, null), Todo, UrlActual);

        Assert.NotNull(grilla);
        var item = Assert.Single(grilla!.Items);
        Assert.Equal(ConflictTray.Pending, item.Tray);
        Assert.Equal("P1–P2 · 07:35–09:25", item.PeriodsText);
        Assert.Equal(new[] { "PRA-00010", "PRA-00020" }, item.PracticeCodes);
        Assert.Equal(1, grilla.TrayCounts[ConflictTray.Pending]);

        var dia = Assert.Single(grilla.TrayDays);
        Assert.Equal(Dia, dia.Date);
        Assert.Same(item, Assert.Single(dia.Items));
    }

    [Fact]
    public async Task Bandeja_Rotation_VaALaPestanaRotaciones()
    {
        using var db = new TestDb();
        // Rotación: franjas consecutivas del mismo artículo (total 6 > stock 4, sin cruce).
        db.AddArticleWithStock(ArticleId, "ART-500", "Matraz 250 ml", stock: 4);
        db.AddPlanning(10, Dia, 1, 2);
        db.AddPlanning(20, Dia, 3, 2, laboratoryId: TestDb.LabB, teacherPersonId: TestDb.Teacher2);
        db.AddRequirement(10, ArticleId, 3);
        db.AddRequirement(20, ArticleId, 3);

        var grilla = await Servicio(db).BuildAsync(
            new ConflictGridQuery(TestDb.ManagementId, 1, null, null, null, null, "bandeja", ConflictTray.Rotation), Todo, UrlActual);

        Assert.NotNull(grilla);
        Assert.Equal(ConflictTray.Rotation, grilla.SelectedTray);
        var item = Assert.Single(grilla!.Items);
        Assert.Equal(ConflictTray.Rotation, item.Tray);
        Assert.Equal("P1–P4 · 07:35–11:15", item.PeriodsText);            // periodos y horas reales de la rotación
        Assert.Equal(1, grilla.TrayCounts[ConflictTray.Rotation]);
        var dia = Assert.Single(grilla.TrayDays);
        Assert.Equal(Dia, dia.Date);
        Assert.Same(item, Assert.Single(dia.Items));
    }

    [Fact]
    public async Task Bandeja_NoStock_EnTablaYFueraDeLaGrilla()
    {
        using var db = new TestDb();
        db.AddArticleWithStock(ArticleId, "ART-500", "Matraz 250 ml", stock: null);   // sin existencias registradas
        db.AddPlanning(10, Dia, 1, 2);
        db.AddRequirement(10, ArticleId, 5);
        db.AddArticleWithStock(OtroArticleId, "ART-501", "Tubo de ensayo", stock: 4);
        db.AddPlanning(20, Dia, 1, 2);
        db.AddPlanning(30, Dia, 1, 2, laboratoryId: TestDb.LabB, teacherPersonId: TestDb.Teacher2);
        db.AddRequirement(20, OtroArticleId, 3);
        db.AddRequirement(30, OtroArticleId, 3);

        var grilla = await Servicio(db).BuildAsync(
            new ConflictGridQuery(TestDb.ManagementId, 1, null, null, null, null), Todo, UrlActual);

        Assert.NotNull(grilla);
        // Cuenta en su bandeja y en los avisos de la semana.
        Assert.Equal(1, grilla!.TrayCounts[ConflictTray.NoStock]);
        Assert.Equal(1, grilla.Counts[ConflictKind.NoStock]);
        // Una fila en la tabla de sin stock, con días, máximo y prácticas.
        var fila = Assert.Single(grilla.NoStockArticles);
        Assert.Equal(ArticleId, fila.ArticleId);
        Assert.Equal("ART-500", fila.ArticleCode);
        Assert.Equal(new[] { Dia }, fila.Days);
        Assert.Equal(5m, fila.MaxDayRequested);
        Assert.Equal(1, fila.PracticeCount);
        Assert.StartsWith("/Catalogs/Stock/Edit/1/500?returnUrl=", fila.StockUrl);
        // Con admin la acción está habilitada (sin motivo de bloqueo).
        Assert.Null(fila.StockDisabledReason);
        // Fuera de la bandeja principal y de las celdas: solo queda el conflicto real.
        Assert.DoesNotContain(grilla.Items, i => i.Kind == ConflictKind.NoStock);
        var pendiente = Assert.Single(Assert.Single(grilla.TrayDays).Items);
        Assert.Equal(ConflictKind.Overlap, pendiente.Kind);
        var celda = grilla.Days.Single(d => d.Date == Dia).Cells[1];
        Assert.Equal("Tubo de ensayo", Assert.Single(celda.Marks).ArticleName);
        Assert.Equal(0, celda.Hidden);
        // Con el filtro de tipo NoStock, la celda sí muestra sus marcas.
        var porTipo = await Servicio(db).BuildAsync(
            new ConflictGridQuery(TestDb.ManagementId, 1, null, null, null, ConflictKind.NoStock), Todo, UrlActual);
        var celdaNoStock = porTipo!.Days.Single(d => d.Date == Dia).Cells[1];
        Assert.Equal("Matraz 250 ml", Assert.Single(celdaNoStock.Marks).ArticleName);
    }

    [Fact]
    public async Task Bandeja_NoStock_SinAdmin_UrlNullConMotivo()
    {
        using var db = new TestDb();
        db.AddArticleWithStock(ArticleId, "ART-500", "Matraz 250 ml", stock: null);
        db.AddPlanning(10, Dia, 1, 2);
        db.AddRequirement(10, ArticleId, 5);
        var sinAdmin = new ConflictUserRights(IsAdmin: false, CanManage: true, IsSuperAdmin: false);

        var grilla = await Servicio(db).BuildAsync(
            new ConflictGridQuery(TestDb.ManagementId, 1, null, null, null, null, "bandeja", ConflictTray.NoStock), sinAdmin, UrlActual);

        var fila = Assert.Single(grilla!.NoStockArticles);
        Assert.Null(fila.StockUrl);
        Assert.Equal("Solo un administrador registra existencias", fila.StockDisabledReason);
    }

    [Fact]
    public async Task Grilla_CeldaConCincoConflictos_TresMarcasYDosOcultas()
    {
        using var db = new TestDb();
        // Dos solapamientos (por resolver) y tres rotaciones en el mismo periodo 1: primero van los por resolver.
        db.AddArticleWithStock(ArticleId, "ART-500", "Matraz 250 ml", stock: 4);
        db.AddPlanning(10, Dia, 1, 2);
        db.AddPlanning(20, Dia, 1, 2, laboratoryId: TestDb.LabB, teacherPersonId: TestDb.Teacher2);
        db.AddRequirement(10, ArticleId, 3);
        db.AddRequirement(20, ArticleId, 3);
        db.AddArticleWithStock(OtroArticleId, "ART-501", "Tubo de ensayo", stock: 4);
        db.AddPlanning(30, Dia, 1, 2);
        db.AddPlanning(40, Dia, 1, 2, laboratoryId: TestDb.LabB, teacherPersonId: TestDb.Teacher2);
        db.AddRequirement(30, OtroArticleId, 3);
        db.AddRequirement(40, OtroArticleId, 3);
        for (var i = 0; i < 3; i++)
        {
            var articulo = 502 + i;
            var manana = 50 + i * 20;                                     // prácticas 50/70/90: franja de la mañana
            var mediodia = 60 + i * 20;                                   // prácticas 60/80/100: franja del mediodía
            db.AddArticleWithStock(articulo, $"ART-{articulo}", $"Pipeta {i + 1}0 ml", stock: 3);
            db.AddPlanning(manana, Dia, 1, 2);
            db.AddPlanning(mediodia, Dia, 5, 2, laboratoryId: TestDb.LabB, teacherPersonId: TestDb.Teacher2);
            db.AddRequirement(manana, articulo, 2);
            db.AddRequirement(mediodia, articulo, 2);
        }

        var grilla = await Servicio(db).BuildAsync(
            new ConflictGridQuery(TestDb.ManagementId, 1, null, null, null, null, "grilla"), Todo, UrlActual);

        Assert.NotNull(grilla);
        // Los conteos por tipo no cambian: 2 solapamientos y 3 rotaciones.
        Assert.Equal(2, grilla!.Counts[ConflictKind.Overlap]);
        Assert.Equal(3, grilla.Counts[ConflictKind.Rotation]);
        // La celda del lunes, periodo 1: 3 marcas visibles y 2 ocultas, con prioridad por resolver.
        var celda = grilla.Days.Single(d => d.Date == Dia).Cells[1];
        Assert.Equal(3, celda.Marks.Count);
        Assert.Equal(2, celda.Hidden);
        Assert.All(celda.Marks.Take(2), m => Assert.Equal(ConflictKind.Overlap, m.Kind));
        Assert.Equal(ConflictKind.Rotation, celda.Marks[2].Kind);
        // El periodo 5 solo tiene las tres rotaciones: ninguna queda oculta.
        var celda5 = grilla.Days.Single(d => d.Date == Dia).Cells[5];
        Assert.Equal(3, celda5.Marks.Count);
        Assert.Equal(0, celda5.Hidden);
    }

    [Fact]
    public async Task SemanasConConflictos_DesdeLaSemana1_SaltaALaSemana2()
    {
        using var db = new TestDb();
        db.AddArticleWithStock(ArticleId, "ART-500", "Matraz 250 ml", stock: 4);
        db.AddPlanning(30, TestDb.Week2Monday, 1, 2, weekId: TestDb.Week2Id);
        db.AddPlanning(40, TestDb.Week2Monday, 1, 2, laboratoryId: TestDb.LabB, teacherPersonId: TestDb.Teacher2, weekId: TestDb.Week2Id);
        db.AddRequirement(30, ArticleId, 3);
        db.AddRequirement(40, ArticleId, 3);

        var grilla = await Servicio(db).BuildAsync(
            new ConflictGridQuery(TestDb.ManagementId, 1, null, null, null, null), Todo, UrlActual);

        Assert.NotNull(grilla);
        Assert.Null(grilla!.PrevConflictWeek);
        Assert.Equal(2, grilla.NextConflictWeek);
        var semana2 = Assert.Single(grilla.ConflictWeeks);
        Assert.Equal(2, semana2.Number);
        Assert.Equal(TestDb.Week2Monday, semana2.StartDate);
        Assert.Equal(1, semana2.Pending);
        // Visto desde la propia semana 2 ya no hay salto hacia adelante.
        var desde2 = await Servicio(db).BuildAsync(
            new ConflictGridQuery(TestDb.ManagementId, 2, null, null, null, null), Todo, UrlActual);
        Assert.Null(desde2!.NextConflictWeek);
    }

    [Fact]
    public async Task SemanasSinChoques_PrevYNextNull()
    {
        using var db = new TestDb();
        db.AddArticleWithStock(ArticleId, "ART-500", "Matraz 250 ml", stock: 10);
        db.AddPlanning(10, Dia, 1, 2);
        db.AddRequirement(10, ArticleId, 2);                              // demanda ok: sin aviso

        var grilla = await Servicio(db).BuildAsync(
            new ConflictGridQuery(TestDb.ManagementId, 1, null, null, null, null), Todo, UrlActual);

        Assert.NotNull(grilla);
        Assert.Empty(grilla!.Items);
        Assert.Empty(grilla.ConflictWeeks);
        Assert.Null(grilla.PrevConflictWeek);
        Assert.Null(grilla.NextConflictWeek);
        Assert.Empty(grilla.TrayDays);
    }

    // ==================== Entrega 3: reparto de material ====================

    private static void AddAllocation(TestDb db, int planningId, int articleId, int classPeriodId, decimal quantity)
    {
        db.Context.MaterialAllocations.Add(new MaterialAllocation { PlanningId = planningId, ArticleId = articleId, ClassPeriodId = classPeriodId, Quantity = quantity });
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();
    }

    [Fact]
    public async Task Rotacion_Repartida_VaALaBandejaResueltos()
    {
        using var db = new TestDb();
        db.AddArticleWithStock(ArticleId, "ART-500", "Matraz 250 ml", stock: 4);
        db.AddPlanning(10, Dia, 1, 2);                       // 07:35–09:25, pide 4
        db.AddPlanning(20, Dia, 1, 2, laboratoryId: TestDb.LabB, teacherPersonId: TestDb.Teacher2);
        db.AddRequirement(10, ArticleId, 4);
        db.AddRequirement(20, ArticleId, 4);
        // A usa 4 en P1 y 0 en P2; B usa 0 en P1 y 4 en P2: el pico baja a 4 y la rotación queda resuelta.
        AddAllocation(db, 10, ArticleId, 1, 4);
        AddAllocation(db, 10, ArticleId, 2, 0);
        AddAllocation(db, 20, ArticleId, 1, 0);
        AddAllocation(db, 20, ArticleId, 2, 4);

        var grilla = await Servicio(db).BuildAsync(
            new ConflictGridQuery(TestDb.ManagementId, 1, null, null, null, null, "bandeja", ConflictTray.Resolved), Todo, UrlActual);

        Assert.NotNull(grilla);
        var item = Assert.Single(grilla!.Items);
        Assert.Equal(ConflictKind.Rotation, item.Kind);
        Assert.Equal(ConflictTray.Resolved, item.Tray);
        Assert.Equal(1, grilla.TrayCounts[ConflictTray.Resolved]);
        var dia = Assert.Single(grilla.TrayDays);
        Assert.Equal(Dia, dia.Date);
        Assert.Same(item, Assert.Single(dia.Items));
    }

    [Fact]
    public async Task Overlap_ConRepartoQueNoAlcanza_SiguePendiente()
    {
        using var db = new TestDb();
        db.AddArticleWithStock(ArticleId, "ART-500", "Matraz 250 ml", stock: 4);
        db.AddPlanning(10, Dia, 1, 2);
        db.AddPlanning(20, Dia, 1, 2, laboratoryId: TestDb.LabB, teacherPersonId: TestDb.Teacher2);
        db.AddRequirement(10, ArticleId, 3);
        db.AddRequirement(20, ArticleId, 3);
        // El reparto deja 3 + 2 = 5 a la vez en P1: sigue superando el stock de 4.
        AddAllocation(db, 10, ArticleId, 1, 3);
        AddAllocation(db, 10, ArticleId, 2, 3);
        AddAllocation(db, 20, ArticleId, 1, 2);
        AddAllocation(db, 20, ArticleId, 2, 2);

        var grilla = await Servicio(db).BuildAsync(
            new ConflictGridQuery(TestDb.ManagementId, 1, null, null, null, null), Todo, UrlActual);

        Assert.NotNull(grilla);
        var item = Assert.Single(grilla!.Items);
        Assert.Equal(ConflictKind.Overlap, item.Kind);
        Assert.Equal(ConflictTray.Pending, item.Tray);       // el reparto no alcanza: sigue por resolver
        Assert.Equal(1, grilla.TrayCounts[ConflictTray.Pending]);
    }

    [Fact]
    public async Task ReduceQuantityAsync_CreaElAvisoAlDocente()
    {
        using var db = new TestDb();
        db.AddArticleWithStock(ArticleId, "ART-500", "Matraz 250 ml", stock: 10);
        db.AddPlanning(10, Dia, 1, 2);                       // docente Teacher1
        db.AddRequirement(10, ArticleId, 10);
        db.Context.Users.Add(new User
        {
            Id = 901, UserName = "docente", FirstName = "Luis", LastName = "Docente",
            Role = UserRole.Docente, PersonId = TestDb.Teacher1
        });
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();

        var result = await Resolucion(db).ReduceQuantityAsync(10, ArticleId, 6m);

        Assert.True(result.Ok);
        var notice = await db.Context.Notifications.AsNoTracking().SingleAsync();
        Assert.Equal("Cantidad de material reducida", notice.Title);
        Assert.Equal("Se redujo Matraz 250 ml en PRA-00010 de 10 a 6.", notice.Message);
        Assert.Equal("/Docente/Solicitud?id=10", notice.ActionUrl);
    }
}
