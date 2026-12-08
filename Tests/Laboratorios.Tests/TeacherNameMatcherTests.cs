using Microsoft.Extensions.Logging.Abstractions;
using Proyecto_Laboratorios_Univalle.Models;
using Proyecto_Laboratorios_Univalle.Models.Enums;
using Proyecto_Laboratorios_Univalle.Services;
using Proyecto_Laboratorios_Univalle.Services.PlanningImport;

namespace Laboratorios.Tests;

/// <summary>
/// Cómo se reconoce al docente escrito en el Excel entre los docentes activos: coincidencia exacta, todas las
/// palabras (dos o más) dentro de un único docente y, desde P7, una sola palabra de 3 letras o más (el apellido)
/// que exactamente un docente activo lleve entre las suyas, con aviso pero sin error.
/// </summary>
public class TeacherNameMatcherTests
{
    private static readonly Dictionary<int, string> NoDecisions = [];

    private static (int Id, string Name, string Key) T(int id, string name) => (id, name, PlanningImportService.NormPerson(name));

    private static readonly (int Id, string Name, string Key)[] Docentes =
    [
        T(1, "Ana Pérez"),
        T(2, "Bruno Díaz")
    ];

    // ───────────────────────────── helper directo

    [Fact]
    public void UnSoloDocenteConElApellido_CoincideConAviso()
    {
        var match = TeacherNameMatcher.Resolve(Docentes, "Ing. Pérez");

        Assert.Equal(TeacherNameMatchKind.SingleWord, match.Kind);
        Assert.Equal(1, match.Id);
        Assert.Equal("Ana Pérez", match.Name);
        Assert.Equal("perez", match.MatchedWord);
        Assert.Equal("Se tomó a Ana Pérez por el apellido «perez»", TeacherNameMatcher.NoticeText(match));
    }

    [Fact]
    public void DosDocentesConElMismoApellido_EsAmbiguoYNombraACandidatos()
    {
        var teachers = new[] { T(1, "Ana Pérez"), T(2, "Bea Pérez") };

        var match = TeacherNameMatcher.Resolve(teachers, "Pérez");

        Assert.Equal(TeacherNameMatchKind.Ambiguous, match.Kind);
        Assert.Null(match.Id);
        Assert.Equal(["Ana Pérez", "Bea Pérez"], match.Candidates);
    }

    [Fact]
    public void NombreExacto_CoincideSinAviso()
    {
        var match = TeacherNameMatcher.Resolve(Docentes, "Ana Pérez");

        Assert.Equal(TeacherNameMatchKind.Exact, match.Kind);
        Assert.Equal(1, match.Id);
        Assert.Null(match.MatchedWord);
    }

    [Fact]
    public void PalabraDeDosLetras_NoSeUsaParaBuscar()
    {
        var match = TeacherNameMatcher.Resolve(Docentes, "An");

        Assert.Equal(TeacherNameMatchKind.NotFound, match.Kind);
        Assert.Null(match.Id);
    }

    [Fact]
    public void DosOPalabrasMas_SigueIgual_UnicoDocenteQueLasContiene()
    {
        var teachers = new[] { T(1, "Ana Pérez Mamani"), T(2, "Luis Rojas") };

        var contained = TeacherNameMatcher.Resolve(teachers, "Ana Pérez");
        Assert.Equal(TeacherNameMatchKind.Contained, contained.Kind);
        Assert.Equal(1, contained.Id);

        var vacio = TeacherNameMatcher.Resolve(teachers, "Ing.");
        Assert.Equal(TeacherNameMatchKind.Empty, vacio.Kind);
    }

    // ───────────────────────────── revisión de la planificación (docentes activos reales)

    private static TestDb Seed(params (int Id, string Nombre, bool Activo)[] docentes)
    {
        var db = new TestDb();
        var c = db.Context;
        c.Subjects.Add(new Subject { Id = 500, Code = "GAS-101", Name = "Panadería" });
        c.Practices.Add(new Practice { Id = 600, SubjectId = 500, Code = "PAN-P1", Name = "Masas básicas", Number = "P1" });
        foreach (var (id, nombre, activo) in docentes)
            c.Interns.Add(new Intern
            {
                Id = id,
                Name = nombre,
                Category = PersonCategory.Docente,
                Status = activo ? GeneralStatus.Activo : GeneralStatus.Inactivo,
                InternStatus = activo ? GeneralStatus.Activo : GeneralStatus.Inactivo
            });
        c.CourseGroups.Add(new CourseGroup
        {
            Id = 700,
            Code = "G-A",
            ManagementId = TestDb.ManagementId,
            SubjectId = 500,
            Name = "A1",
            TeacherPersonId = docentes[0].Id,
            StudentCount = 12,
            ScalingFactor = 4
        });
        c.SaveChanges();
        c.ChangeTracker.Clear();
        return db;
    }

    private static ImportRawRow Fila(int number, string teacher) => new()
    {
        RowNumber = number,
        Subject = "GAS-101 · Panadería",
        Group = "A1",
        Practice = "PAN-P1",
        Date = TestDb.Week1Monday.AddDays(1).ToString("yyyy-MM-dd"),
        StartPeriod = "3",
        PeriodCount = "2",
        Laboratory = "LAB-A",
        Teacher = teacher
    };

    private static PlanningImportService Service(TestDb db) =>
        new(db.Context, db.Occupancy(), db.GroupSchedule(), NullLogger<PlanningImportService>.Instance);

    [Fact]
    public async Task Revision_ApellidoDeUnSoloDocenteActivo_TomaAlDocenteConAviso()
    {
        using var db = Seed((TestDb.Teacher1, "Ana Pérez", true), (TestDb.Teacher2, "Luis Rojas", true));

        var analysis = await Service(db).AnalyzeAsync(TestDb.ManagementId,
            new ImportFile { FileName = "p.xlsx", Sha256 = "X", Rows = [Fila(2, "Ing. Pérez")] }, NoDecisions);

        var row = Assert.Single(analysis.Rows);
        Assert.Equal(TestDb.Teacher1, row.TeacherId);
        Assert.Equal("Ana Pérez", row.TeacherName);
        var aviso = Assert.Single(row.Issues, i => i.Column == "Docente");
        Assert.Equal(ImportIssueLevel.Warning, aviso.Level);
        Assert.Contains("Se tomó a Ana Pérez por el apellido «perez»", aviso.Message);
        Assert.Equal(ImportRowAction.Create, row.Action);
    }

    [Fact]
    public async Task Revision_DosDocentesActivosConElMismoApellido_ErrorAmbiguo()
    {
        using var db = Seed((TestDb.Teacher1, "Ana Pérez", true), (TestDb.Teacher2, "Bea Pérez", true));

        var analysis = await Service(db).AnalyzeAsync(TestDb.ManagementId,
            new ImportFile { FileName = "p.xlsx", Sha256 = "X", Rows = [Fila(2, "Ing. Pérez")] }, NoDecisions);

        var row = Assert.Single(analysis.Rows);
        Assert.Null(row.TeacherId);
        var error = Assert.Single(row.Issues, i => i.Column == "Docente");
        Assert.Equal(ImportIssueLevel.Error, error.Level);
        Assert.Contains("coincide con 2 docentes (Ana Pérez, Bea Pérez)", error.Message);
        Assert.Equal(ImportRowAction.Blocked, row.Action);
    }

    [Fact]
    public async Task Revision_DocentesInactivos_NoCuentanParaElApellido()
    {
        using var db = Seed((TestDb.Teacher1, "Ana Pérez", true), (TestDb.Teacher2, "Bea Pérez", false));

        var analysis = await Service(db).AnalyzeAsync(TestDb.ManagementId,
            new ImportFile { FileName = "p.xlsx", Sha256 = "X", Rows = [Fila(2, "Ing. Pérez")] }, NoDecisions);

        var row = Assert.Single(analysis.Rows);
        Assert.Equal(TestDb.Teacher1, row.TeacherId);
        Assert.Contains(row.Issues, i => i.Level == ImportIssueLevel.Warning && i.Message.Contains("Se tomó a Ana Pérez"));
    }

    [Fact]
    public async Task Revision_PalabraDeDosLetras_NoTomaAlDocente()
    {
        using var db = Seed((TestDb.Teacher1, "Ana Pérez", true), (TestDb.Teacher2, "Luis Rojas", true));

        var analysis = await Service(db).AnalyzeAsync(TestDb.ManagementId,
            new ImportFile { FileName = "p.xlsx", Sha256 = "X", Rows = [Fila(2, "An")] }, NoDecisions);

        var row = Assert.Single(analysis.Rows);
        Assert.Null(row.TeacherId);
        Assert.Contains(row.Issues, i => i.Level == ImportIssueLevel.Error && i.Message.Contains("No hay un docente activo llamado «An»"));
    }

    [Fact]
    public async Task Revision_NombreExacto_SigueSinAviso()
    {
        using var db = Seed((TestDb.Teacher1, "Ana Pérez", true), (TestDb.Teacher2, "Luis Rojas", true));

        var analysis = await Service(db).AnalyzeAsync(TestDb.ManagementId,
            new ImportFile { FileName = "p.xlsx", Sha256 = "X", Rows = [Fila(2, "Ana Pérez")] }, NoDecisions);

        var row = Assert.Single(analysis.Rows);
        Assert.Equal(TestDb.Teacher1, row.TeacherId);
        Assert.DoesNotContain(row.Issues, i => i.Column == "Docente");
    }

    // ───────────────────────────── preparación del generador

    [Fact]
    public void Generador_ApellidoDeUnSoloDocente_AsignaConAviso()
    {
        var teachers = new[] { T(1, "Ana Pérez"), T(2, "Luis Rojas") };

        var (id, problema, aviso) = GeneratorSetupService.MatchTeacher(teachers, "ING PEREZ");

        Assert.Equal(1, id);
        Assert.Null(problema);
        Assert.Equal("Se tomó a Ana Pérez por el apellido «perez»", aviso);
    }

    [Fact]
    public void Generador_ApellidoAmbiguo_ReportaProblema()
    {
        var teachers = new[] { T(1, "Ana Pérez"), T(2, "Bea Pérez") };

        var (id, problema, _) = GeneratorSetupService.MatchTeacher(teachers, "ING PEREZ");

        Assert.Null(id);
        Assert.Contains("coincide con 2 docentes (Ana Pérez, Bea Pérez)", problema);
    }

    [Fact]
    public async Task Generador_SetupConApellidoDeUnSoloDocente_DejaElAvisoEnLasNotas()
    {
        using var db = Seed((TestDb.Teacher1, "Ana Pérez", true), (TestDb.Teacher2, "Luis Rojas", true));
        db.AddManagement(2, "1-2027", 2027, 1);
        var generator = new GeneratorWorkbook
        {
            ManagementCode = "1-2027",
            Weeks =
            [
                new GeneratorWeek(1, new DateTime(2027, 3, 8), new DateTime(2027, 3, 13), "SEMANA DEL 08/03/2027 AL 13/03/2027")
            ],
            Groups =
            [
                new GeneratorGroup(2, "GAS-101", "Panadería", "LGS", 5, "ING PEREZ", "A1", 12, 4, 2, "LAB-A", false)
            ],
            Rows = []
        };

        var plan = await new GeneratorSetupService(db.Context,
            new AcademicCalendarService(db.Context, NullLogger<AcademicCalendarService>.Instance, new NoOpPlanningLock()),
            NullLogger<GeneratorSetupService>.Instance).PlanAsync(generator);

        Assert.Null(plan.Error);
        Assert.Contains(plan.Notices, n => n.Contains("Se tomó a Ana Pérez por el apellido «perez»"));
    }
}
