using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using Proyecto_Laboratorios_Univalle.Models;
using Proyecto_Laboratorios_Univalle.Models.Enums;
using Proyecto_Laboratorios_Univalle.Services.Reporting;
using QuestPDF.Infrastructure;

namespace Laboratorios.Tests;

/// <summary>L-3 oficial (FORM L3.3) en PDF desde la planificación: armado de datos y generación (Entrega 4 del 27/11/2026).</summary>
public class L3FormTests
{
    static L3FormTests() => QuestPDF.Settings.License = LicenseType.Community;

    private const int Articulo = 500;
    private const int ArticuloMetro = 501;
    private const int ArticuloNuevo = 502;
    private const int ArticuloConsumible = 503;
    private const int ArticuloConsumibleNuevo = 504;

    /// <summary>Consumible (misceláneo) de catálogo: papel film en piezas para las pruebas.</summary>
    private static void SembrarConsumible(TestDb db, int articleId, string code, string name, int? measurementUnitId = null)
    {
        db.Context.Articles.Add(new Article
        {
            Id = articleId, Code = code, Name = name, ArticleType = ArticleType.Consumable, MeasurementUnitId = measurementUnitId
        });
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();
    }

    private sealed class WebRootVacio : IWebHostEnvironment
    {
        public string ApplicationName { get; set; } = "Laboratorios.Tests";
        public string EnvironmentName { get; set; } = "Development";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public string WebRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
    }

    private static L3FormBuilder Builder(TestDb db) => new(db.Context, new WebRootVacio());

    /// <summary>Práctica del lunes 05/10/2026, periodos 1–2, con Mixer (pieza) ×2 y Cinta (metro) ×1,5.</summary>
    private static TestDb Sembrar(string status = PlanningStatus.Approved)
    {
        var db = new TestDb();
        db.AddMeasurementUnit(1, "PZA", "Pieza");
        db.AddMeasurementUnit(2, "M", "Metro");
        db.AddArticleWithStock(Articulo, "ART-500", "Mixer", 4, measurementUnitId: 1);
        db.AddArticleWithStock(ArticuloMetro, "ART-501", "Cinta", 10, measurementUnitId: 2);
        db.AddArticleWithStock(ArticuloNuevo, "ART-502", "Batidor", 5);
        db.AddIntern(TestDb.Teacher1, "Ana Pérez");
        db.AddPlanning(10, TestDb.Week1Monday, 1, 2, status: status, subject: "Panadería");
        db.AddRequirement(10, Articulo, 2);
        db.AddRequirement(10, ArticuloMetro, 1.5m);
        return db;
    }

    [Fact]
    public async Task Cabecera_GestionDiaHorarioYDocente()
    {
        using var db = Sembrar();
        var plan = await db.Context.Plannings.AsNoTracking().SingleAsync(p => p.Id == 10);

        var data = await Builder(db).BuildForPlanningAsync(10);

        Assert.NotNull(data);
        Assert.Equal("II/2026", data!.Management);
        Assert.Equal("LUNES", data.Day);
        Assert.Equal($"{plan.StartTime!.Value:hh\\:mm}–{plan.EndTime!.Value:hh\\:mm}", data.Schedule);
        Assert.Equal("05/10/2026", data.ScheduleDate);
        Assert.Equal("LABORATORIO A", data.Laboratory);
        Assert.Equal("LABORATORIO DE: LABORATORIO A", data.LaboratoryTitle);
        Assert.Equal("PANADERÍA", data.Subject);
        Assert.Equal("ANA PÉREZ", data.Teacher);
        Assert.Equal("PRA-00010", data.RequestNumber);
        Assert.Equal("PRA-00010", data.Code);
        Assert.Null(data.StatusBanner);
    }

    [Fact]
    public async Task Cabecera_PrimerSemestre_EsI()
    {
        using var db = Sembrar();
        db.AddManagement(2, "2027-1", year: 2027, semester: 1);
        var plan = await db.Context.Plannings.AsTracking().SingleAsync(p => p.Id == 10);
        plan.ManagementId = 2;
        await db.Context.SaveChangesAsync();
        db.Context.ChangeTracker.Clear();

        var data = await Builder(db).BuildForPlanningAsync(10);

        Assert.Equal("I/2027", data!.Management);
    }

    [Fact]
    public async Task Lineas_ConUnidadYCantidadSinDecimalesSiEsEntera()
    {
        using var db = Sembrar();

        var data = await Builder(db).BuildForPlanningAsync(10);

        Assert.Collection(data!.Lines,
            cinta =>
            {
                Assert.Equal("CINTA", cinta.Product);
                Assert.Equal(1.5m, cinta.Quantity);
                Assert.Equal("METRO", cinta.Unit);
            },
            mixer =>
            {
                Assert.Equal("MIXER", mixer.Product);
                Assert.Equal(2m, mixer.Quantity);
                Assert.Equal("PIEZA", mixer.Unit);
            });
        Assert.Equal("2", L3FormBuilder.FormatQuantity(2m));
        Assert.Equal("1,50", L3FormBuilder.FormatQuantity(1.5m));
    }

    [Fact]
    public async Task Descripcion_SaleDelCatalogoPorMateriaYNumero()
    {
        using var db = Sembrar();
        var plan = await db.Context.Plannings.AsTracking().SingleAsync(p => p.Id == 10);
        plan.PracticeNumber = "P4";
        db.Context.Practices.Add(new Practice
        {
            Id = 40, Code = "P4", Name = "Panes", Number = "P4", SubjectId = plan.SubjectId!.Value, Description = "Masa madre y fermentación"
        });
        await db.Context.SaveChangesAsync();
        db.Context.ChangeTracker.Clear();

        var data = await Builder(db).BuildForPlanningAsync(10);

        Assert.Equal("Masa madre y fermentación", data!.Description);
        Assert.Equal("P4 · PRÁCTICA 10", data.Practice);
    }

    [Theory]
    [InlineData("P4", "Panes", "P4 · Panes")]
    [InlineData("1", "Parmigiana", "P1 · Parmigiana")]
    [InlineData("9", "Práctica 9 – Taller", "Práctica 9 – Taller")]
    [InlineData(null, "Panes", "Panes")]
    [InlineData("E3P", "E3P Postres", "E3P Postres")]
    public void Practica_NoRepiteElNumero(string? number, string name, string expected) =>
        Assert.Equal(expected, L3FormBuilder.PracticeText(number, name));

    [Fact]
    public async Task SinSalida_DevolucionYSaldoEnBlanco()
    {
        using var db = Sembrar();

        var data = await Builder(db).BuildForPlanningAsync(10);

        Assert.All(data!.Lines, l =>
        {
            Assert.Null(l.Returned);
            Assert.Null(l.Balance);
        });
        Assert.Null(data.DeliveredBy);
        Assert.Null(data.ReceivedBy);
    }

    [Fact]
    public async Task ConSalida_CompletaEntregadoRecibidoDevolucionYSaldo()
    {
        using var db = Sembrar();
        db.Context.Users.Add(new User { Id = 900, UserName = "economato", FirstName = "Vania", LastName = "Antezana", Role = UserRole.Administrador });
        db.Context.Departures.Add(new Departure
        {
            Id = 70, ManagementId = TestDb.ManagementId, PlanningId = 10, Status = LoanStatus.Active, Code = "SAL-00070",
            CreatedById = 900, BorrowerId = TestDb.Teacher1,
            Items =
            {
                new DepartureItem { ArticleId = Articulo, ProductName = "Mixer", Quantity = 2, ReturnedQuantity = 1 },
                new DepartureItem { ArticleId = ArticuloMetro, ProductName = "Cinta", Quantity = 1.5m, ReturnedQuantity = 0 }
            }
        });
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();

        var data = await Builder(db).BuildForPlanningAsync(10);

        var mixer = data!.Lines.Single(l => l.Product == "MIXER");
        Assert.Equal(1m, mixer.Returned);
        Assert.Equal(1m, mixer.Balance);
        var cinta = data.Lines.Single(l => l.Product == "CINTA");
        Assert.Equal(0m, cinta.Returned);
        Assert.Equal(1.5m, cinta.Balance);
        Assert.Equal("VANIA ANTEZANA", data.DeliveredBy);
        Assert.Equal("ANA PÉREZ", data.ReceivedBy);
        Assert.Equal("PRA-00010 · SAL-00070", data.RequestNumber);
    }

    [Theory]
    [InlineData(PlanningStatus.Approved, null, false)]
    [InlineData(PlanningStatus.Finalized, null, false)]
    [InlineData(PlanningStatus.Requested, "SOLICITADA — PENDIENTE DE APROBACIÓN", false)]
    [InlineData(PlanningStatus.Observed, "OBSERVADA — EN CORRECCIÓN", false)]
    [InlineData(PlanningStatus.Rejected, "RECHAZADA", true)]
    [InlineData(PlanningStatus.PendingRecovery, "PENDIENTE DE REPOSICIÓN", false)]
    public async Task Banner_SegunElEstado(string status, string? banner, bool danger)
    {
        using var db = Sembrar(status);

        var data = await Builder(db).BuildForPlanningAsync(10);

        Assert.Equal(banner, data!.StatusBanner);
        Assert.Equal(danger, data.BannerIsDanger);
    }

    [Fact]
    public async Task Reparto_VaComoNotaBajoElProducto()
    {
        using var db = Sembrar();
        db.Context.MaterialAllocations.AddRange(
            new MaterialAllocation { PlanningId = 10, ArticleId = Articulo, ClassPeriodId = 1, Quantity = 2 },
            new MaterialAllocation { PlanningId = 10, ArticleId = Articulo, ClassPeriodId = 2, Quantity = 1 },
            new MaterialAllocation { PlanningId = 10, ArticleId = Articulo, ClassPeriodId = 2, Quantity = 2, IsDeleted = true });
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();

        var data = await Builder(db).BuildForPlanningAsync(10);

        var mixer = data!.Lines.Single(l => l.Product == "MIXER");
        Assert.NotNull(mixer.Note);
        Assert.StartsWith("Reparto: 2 de ", mixer.Note);
        Assert.Contains("1 de ", mixer.Note);
        Assert.Null(data.Lines.Single(l => l.Product == "CINTA").Note);
    }

    [Fact]
    public async Task CambioDeMaterial_MarcaAntesNuevoYQuitado()
    {
        using var db = Sembrar();
        db.Context.PlanningReviews.Add(new PlanningReview
        {
            Id = 1, PlanningId = 10, Action = PlanningReviewAction.MaterialChangeRequested, FromStatus = PlanningStatus.Approved,
            ToStatus = PlanningStatus.Approved, UserId = 1, CreatedDate = new DateTime(2026, 10, 1, 12, 0, 0),
            Lines =
            {
                new PlanningReviewLine { ArticleId = Articulo, PreviousQuantity = 2, NewQuantity = 3 },
                new PlanningReviewLine { ArticleId = ArticuloMetro, PreviousQuantity = 1.5m, NewQuantity = null },
                new PlanningReviewLine { ArticleId = ArticuloNuevo, PreviousQuantity = null, NewQuantity = 4 }
            }
        });
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();

        var data = await Builder(db).BuildForMaterialChangeAsync(10);

        Assert.NotNull(data);
        Assert.Equal("PEDIDO DE CAMBIO DE MATERIAL — PENDIENTE", data!.StatusBanner);
        var mixer = data.Lines.Single(l => l.Product == "MIXER");
        Assert.Equal(3m, mixer.Quantity);
        Assert.Equal("antes 2", mixer.Note);
        var cinta = data.Lines.Single(l => l.Product == "CINTA");
        Assert.Equal(0m, cinta.Quantity);
        Assert.Equal("quitado", cinta.Note);
        var batidor = data.Lines.Single(l => l.Product == "BATIDOR");
        Assert.Equal(4m, batidor.Quantity);
        Assert.Equal("nuevo", batidor.Note);
        Assert.Equal("UNIDAD", batidor.Unit);
    }

    [Fact]
    public async Task CambioDeMaterial_ConDecisionPosterior_MuestraElResultado()
    {
        using var db = Sembrar();
        db.Context.PlanningReviews.AddRange(
            new PlanningReview
            {
                Id = 1, PlanningId = 10, Action = PlanningReviewAction.MaterialChangeRequested, FromStatus = PlanningStatus.Approved,
                ToStatus = PlanningStatus.Approved, UserId = 1, CreatedDate = new DateTime(2026, 10, 1, 12, 0, 0),
                Lines = { new PlanningReviewLine { ArticleId = Articulo, PreviousQuantity = 2, NewQuantity = 3 } }
            },
            new PlanningReview
            {
                Id = 2, PlanningId = 10, Action = PlanningReviewAction.MaterialChangeRejected, FromStatus = PlanningStatus.Approved,
                ToStatus = PlanningStatus.Approved, UserId = 1, CreatedDate = new DateTime(2026, 10, 2, 12, 0, 0)
            });
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();

        var data = await Builder(db).BuildForMaterialChangeAsync(10);

        Assert.Equal("PEDIDO DE CAMBIO DE MATERIAL — RECHAZADO", data!.StatusBanner);
        Assert.True(data.BannerIsDanger);
    }

    [Fact]
    public async Task CambioDeMaterial_SinPedido_DevuelveNull()
    {
        using var db = Sembrar();

        Assert.Null(await Builder(db).BuildForMaterialChangeAsync(10));
        Assert.Null(await Builder(db).BuildForPlanningAsync(999));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    [InlineData(20)]
    public void Pdf_GeneraUnDocumentoValido(int lineas)
    {
        var data = new L3FormData
        {
            Code = "SOL3-0565",
            LaboratoryTitle = "LABORATORIO DE: COCINA 1",
            ScheduleDate = "05/10/2026",
            Day = "LUNES",
            Management = "II/2026",
            RequestNumber = "SOL3-0565",
            Practice = "P4 · PANES",
            Description = "Masa madre",
            StatusBanner = lineas == 5 ? "SOLICITADA — PENDIENTE DE APROBACIÓN" : null,
            Lines = Enumerable.Range(1, lineas)
                .Select(i => new L3FormLine($"PRODUCTO {i}", i, "PIEZA", i % 2 == 0 ? 0 : null, i % 2 == 0 ? i : null,
                    i == 1 ? "Reparto: 1 de 07:35 a 09:25" : null))
                .ToList()
        };

        var pdf = L3FormPdf.Generate(data, logo: null);

        Assert.True(pdf.Length > 1000);
        Assert.Equal("%PDF", Encoding.ASCII.GetString(pdf, 0, 4));
    }

    [Fact]
    public async Task Lineas_SeparanUtensiliosYMiscelaneos()
    {
        using var db = Sembrar();
        SembrarConsumible(db, ArticuloConsumible, "ART-503", "Film", measurementUnitId: 1);
        db.AddRequirement(10, ArticuloConsumible, 3);

        var data = await Builder(db).BuildForPlanningAsync(10);

        Assert.NotNull(data);
        Assert.Equal(new[] { "CINTA", "MIXER" }, data!.Lines.Select(l => l.Product).ToArray());
        var film = Assert.Single(data.MiscLines);
        Assert.Equal("FILM", film.Product);
        Assert.Equal(3m, film.Quantity);
        Assert.Equal("PIEZA", film.Unit);
        Assert.Null(film.Returned);
        Assert.Null(film.Balance);
    }

    [Fact]
    public async Task SinMiscelaneos_MiscLinesQuedaVacia()
    {
        using var db = Sembrar();

        var data = await Builder(db).BuildForPlanningAsync(10);

        Assert.NotEmpty(data!.Lines);
        Assert.Empty(data.MiscLines);
    }

    [Fact]
    public async Task CambioDeMaterial_SeparaMiscelaneos()
    {
        using var db = Sembrar();
        SembrarConsumible(db, ArticuloConsumible, "ART-503", "Film");
        SembrarConsumible(db, ArticuloConsumibleNuevo, "ART-504", "Bolsas");
        db.AddRequirement(10, ArticuloConsumible, 2);
        db.Context.PlanningReviews.Add(new PlanningReview
        {
            Id = 1, PlanningId = 10, Action = PlanningReviewAction.MaterialChangeRequested, FromStatus = PlanningStatus.Approved,
            ToStatus = PlanningStatus.Approved, UserId = 1, CreatedDate = new DateTime(2026, 10, 1, 12, 0, 0),
            Lines =
            {
                new PlanningReviewLine { ArticleId = ArticuloConsumible, PreviousQuantity = 2, NewQuantity = 4 },
                new PlanningReviewLine { ArticleId = ArticuloConsumibleNuevo, PreviousQuantity = null, NewQuantity = 10 }
            }
        });
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();

        var data = await Builder(db).BuildForMaterialChangeAsync(10);

        Assert.NotNull(data);
        Assert.DoesNotContain(data!.Lines, l => l.Product is "FILM" or "BOLSAS");
        Assert.Collection(data.MiscLines,
            bolsas =>
            {
                Assert.Equal("BOLSAS", bolsas.Product);
                Assert.Equal(10m, bolsas.Quantity);
                Assert.Equal("nuevo", bolsas.Note);
            },
            film =>
            {
                Assert.Equal("FILM", film.Product);
                Assert.Equal(4m, film.Quantity);
                Assert.Equal("antes 2", film.Note);
            });
    }

    [Fact]
    public void Pdf_ConMiscelaneos_AgregaLaSegundaHoja()
    {
        var baseData = new L3FormData
        {
            Code = "SOL3-0565",
            LaboratoryTitle = "LABORATORIO DE: COCINA 1",
            ScheduleDate = "05/10/2026",
            Day = "LUNES",
            Management = "II/2026",
            RequestNumber = "SOL3-0565",
            Practice = "P4 · PANES",
            Description = "Masa madre",
            Lines = [new L3FormLine("MIXER", 2, "PIEZA", null, null, null)]
        };

        var sinMisc = L3FormPdf.Generate(baseData, logo: null);
        var conMisc = L3FormPdf.Generate(baseData with
        {
            MiscLines = [new L3FormLine("FILM", 3, "PIEZA", null, null, null), new L3FormLine("BOLSAS", 10, "UNIDAD", null, null, null)]
        }, logo: null);

        Assert.True(sinMisc.Length > 1000);
        Assert.True(conMisc.Length > sinMisc.Length, $"Con misceláneos ({conMisc.Length} bytes) debe pesar más que sin ellos ({sinMisc.Length} bytes).");
        Assert.Equal("%PDF", Encoding.ASCII.GetString(conMisc, 0, 4));
    }
}
