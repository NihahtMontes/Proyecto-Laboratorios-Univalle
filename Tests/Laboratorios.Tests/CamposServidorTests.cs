using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Text.RegularExpressions;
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
using Proyecto_Laboratorios_Univalle.Services;
using Proyecto_Laboratorios_Univalle.Services.Occupancy;
using Proyecto_Laboratorios_Univalle.Services.StudentPractice;
using ArticlesEditModel = Proyecto_Laboratorios_Univalle.Pages.Catalogs.Articles.EditModel;
using CareerEditModel = Proyecto_Laboratorios_Univalle.Pages.Career.EditModel;
using EquipmentCreateModel = Proyecto_Laboratorios_Univalle.Pages.Equipment.CreateModel;
using EquipmentEditModel = Proyecto_Laboratorios_Univalle.Pages.Equipment.EditModel;
using FacultiesCreateModel = Proyecto_Laboratorios_Univalle.Pages.Faculties.CreateModel;
using FacultiesEditModel = Proyecto_Laboratorios_Univalle.Pages.Faculties.EditModel;
using L6MassCreateModel = Proyecto_Laboratorios_Univalle.Pages.Verifications.MassCreateModel;
using PersonsCreateModel = Proyecto_Laboratorios_Univalle.Pages.Persons.CreateModel;
using PersonsEditModel = Proyecto_Laboratorios_Univalle.Pages.Persons.EditModel;
using PlanificacionModel = Proyecto_Laboratorios_Univalle.Pages.LaboratoryOperations.PlanificacionModel;
using ReservarModel = Proyecto_Laboratorios_Univalle.Pages.Estudiante.ReservarModel;

namespace Laboratorios.Tests;

/// <summary>
/// Encargo E — validación de campos en el servidor (hallazgos F26, F27, F24 y F17 del catálogo de
/// casos de uso): textos con tope (Purpose de práctica libre, observaciones del L-6 masivo y de la
/// planificación, correo y dirección de persona), navegador y servidor pidiendo lo mismo (vida útil
/// 1–50, costo mínimo 0,01 en L-8, facultad a 200, estudiantes desde 1), edición que rechaza el
/// estado Eliminado (persona y carrera; el artículo dado de baja no se edita ni reactiva) y grupo
/// inexistente en la planificación.
/// </summary>
public class CamposServidorTests
{
    private const int SubjectId = 500;
    private const int PracticeId = 700;
    private const int GroupId = 600;

    private static readonly DateTime Wednesday = TestDb.Week1Monday.AddDays(2);   // miércoles 07/10/2026

    private static List<ValidationResult> Validate(object input)
    {
        var results = new List<ValidationResult>();
        Validator.TryValidateObject(input, new ValidationContext(input), results, validateAllProperties: true);
        return results;
    }

    private static string NewString(int length) => new('A', length);

    // ═══════════════ F26 · «¿Qué vas a practicar?» con tope de 500 ═══════════════

    [Fact]
    public void Reservar_PurposeDeQuinientosUnoCaracteres_SeRechazaPorAnotacion()
    {
        var page = new ReservarModel(null!, null!);
        var context = new ValidationContext(page) { MemberName = nameof(ReservarModel.Purpose) };

        var ex = Assert.Throws<ValidationException>(() => Validator.ValidateProperty(NewString(501), context));
        Assert.Equal("Describe qué vas a practicar en máximo 500 caracteres.", ex.Message);
        // El tope exacto sí pasa.
        Validator.ValidateProperty(NewString(500), context);
    }

    [Fact]
    public async Task Reserve_ConPurposeDeQuinientosUnoCaracteres_ServicioRechazaYNoGuarda()
    {
        using var db = new TestDb();
        db.Context.Users.Add(new User
        {
            Id = 900, UserName = "e900@est.univalle.edu", Email = "e900@est.univalle.edu", PhoneNumber = "71234567",
            FirstName = "Est", LastName = "N900", IdentityCard = "E900", Role = UserRole.Estudiante, Status = GeneralStatus.Activo
        });
        db.Context.StudentProfiles.Add(new StudentProfile { UserId = 900, Career = "LGS", Semester = 5, AccountStatus = StudentAccountStatus.Approved });
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();

        var service = new StudentPracticeService(db.Context,
            new OccupancyService([new PlanningOccupancySource(db.Context), new FreePracticeSlotOccupancySource(db.Context)]),
            () => TestDb.Week1Monday.AddDays(-3).AddHours(10));

        var result = await service.ReserveAsync(900, slotId: 1, purpose: NewString(501), []);

        Assert.False(result.Ok);
        Assert.Contains("500 caracteres", result.Message);
        Assert.Empty(db.Context.SlotReservations.ToList());
    }

    // ═══════════════ F26 · Observaciones del L-6 masivo con tope de 1000 ═══════════════

    private const int L6EquipmentId = 810;
    private const int L6UnitId = 811;
    private const int L6PlanId = 813;

    private static void SeedPlanL6(TestDb db)
    {
        db.Context.Equipments.Add(new Equipment { Id = L6EquipmentId, Name = "Microscopio L-6" });
        db.Context.EquipmentUnits.Add(new EquipmentUnit
        {
            Id = L6UnitId,
            EquipmentId = L6EquipmentId,
            InventoryNumber = "UV-810",
            LaboratoryId = TestDb.LabA
        });
        db.Context.ManagementPlans.Add(new ManagementPlan
        {
            Id = L6PlanId,
            ManagementId = TestDb.ManagementId,
            EquipmentUnitId = L6UnitId,
            CurrentPhase = WizardPhase.Verification,
            CurrentState = WizardEquipmentState.PendingVerification,
            PlanStatus = ManagementPlanStatus.InProgress
        });
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();
    }

    private static L6MassCreateModel PrepareL6(TestDb db)
    {
        var page = new L6MassCreateModel(
            db.Context,
            new UserManager<User>(new StubUserStore(), null!, null!, null!, null!, null!, null!, null!,
                NullLogger<UserManager<User>>.Instance),
            new StubManagementService(),
            NullLogger<L6MassCreateModel>.Instance);
        page.PageContext = new PageContext
        {
            HttpContext = new DefaultHttpContext(),
            ViewData = new ViewDataDictionary(new EmptyModelMetadataProvider(), new ModelStateDictionary())
        };
        page.TempData = new TempDataDictionary(page.HttpContext, new StubTempDataProvider());
        page.ManagementId = TestDb.ManagementId;
        page.LabId = TestDb.LabA;
        page.Rows = new List<L6MassCreateModel.RowInput>
        {
            new() { PlanId = L6PlanId, EquipmentUnitId = L6UnitId, Condition = PhysicalCondition.Bad, Observations = "" }
        };
        return page;
    }

    [Fact]
    public async Task L6Masivo_ObservacionesDeMilUnoCaracteres_RechazaYNoGuarda()
    {
        using var db = new TestDb();
        SeedPlanL6(db);
        var page = PrepareL6(db);
        page.Rows[0].Observations = NewString(1001);

        var result = await page.OnPostAsync();

        Assert.IsType<RedirectToPageResult>(result);
        var error = Assert.IsType<string>(page.TempData["ErrorMessage"]);
        Assert.Contains("1000 caracteres", error);
        Assert.Empty(db.Context.Verifications.ToList());
    }

    [Fact]
    public async Task L6Masivo_ObservacionesDeMilCaracteres_LimiteExactoSeAcepta()
    {
        using var db = new TestDb();
        SeedPlanL6(db);
        var page = PrepareL6(db);
        page.Rows[0].Observations = NewString(1000);

        var result = await page.OnPostAsync();

        var redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("./Index", redirect.PageName);
        Assert.NotNull(page.TempData["SuccessMessage"]);
        var verification = db.Context.Verifications.AsNoTracking().Single();
        Assert.Equal(1000, verification.Observations!.Length);
    }

    // ═══════════════ F26/F27 · Observaciones y estudiantes del paso 1 (Planificación) ═══════════════

    [Fact]
    public void Planificacion_ObservacionesDeMilUnoCaracteres_SeRechazan()
    {
        var errors = Validate(new PlanificacionModel.InputModel { Observations = NewString(1001) });

        Assert.Contains(errors, e => e.ErrorMessage == "Las observaciones no pueden superar los 1000 caracteres");
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(500, true)]
    [InlineData(501, false)]
    public void Planificacion_Estudiantes_FueraDeUnoAQuinientos_SeRechazan(int students, bool valido)
    {
        var errors = Validate(new PlanificacionModel.InputModel { StudentCount = students });

        var studentErrors = errors.Where(e => e.ErrorMessage == "Los estudiantes deben estar entre 1 y 500").ToList();
        if (valido)
            Assert.Empty(studentErrors);
        else
            Assert.Single(studentErrors);
    }

    [Fact]
    public void Planificacion_EstudiantesVacio_SiguePermitido()
    {
        var errors = Validate(new PlanificacionModel.InputModel());

        Assert.DoesNotContain(errors, e => e.ErrorMessage == "Los estudiantes deben estar entre 1 y 500");
    }

    // ═══════════════ F17 · Grupo inexistente en la planificación ═══════════════

    private static void SeedPlanificacion(TestDb db, bool conGrupo)
    {
        db.AddSubject(SubjectId, "Química General", TestDb.CareerId, 3);
        db.Context.Interns.Add(new Intern
        {
            Id = TestDb.Teacher1,
            Name = "Ana Pérez",
            Category = PersonCategory.Docente,
            Status = GeneralStatus.Activo,
            InternStatus = GeneralStatus.Activo
        });
        db.Context.Practices.Add(new Practice
        {
            Id = PracticeId,
            Code = "PRC-00001",
            Name = "Prueba de llama",
            SubjectId = SubjectId,
            Status = GeneralStatus.Activo
        });
        db.Context.SaveChanges();
        if (conGrupo) db.AddGroup(GroupId, "QG-1-A", "A", SubjectId);
        db.Context.ChangeTracker.Clear();
    }

    private static PlanificacionModel BuildPlanificacion(TestDb db)
    {
        var model = new PlanificacionModel(
            db.Context,
            new AcademicManagementService(db.Context),
            NullLogger<PlanificacionModel>.Instance,
            db.Occupancy(),
            new NoOpPlanningLock(),
            db.GroupSchedule(),
            new ReportService(db.Context, null!, NullLogger<ReportService>.Instance),
            TestDb.Clock);
        model.TempData = new TempDataDictionary(new DefaultHttpContext(), new StubTempDataProvider());
        return model;
    }

    private static PlanificacionModel.InputModel InputPlanificacion(string groupName) => new()
    {
        LaboratoryId = TestDb.LabA,
        TeacherPersonId = TestDb.Teacher1,
        SubjectId = SubjectId,
        PracticeId = PracticeId,
        GroupName = groupName,
        Date = Wednesday.ToString("yyyy-MM-dd"),
        StartPeriodId = 7,          // catálogo sembrado: Id = Order
        PeriodCount = 2
    };

    [Fact]
    public async Task Planificacion_GrupoQueNoExisteEnLaMateria_SeRechaza()
    {
        using var db = new TestDb();
        SeedPlanificacion(db, conGrupo: true);   // la materia tiene el grupo "A"

        var model = BuildPlanificacion(db);
        model.ManagementId = TestDb.ManagementId;
        model.Input = InputPlanificacion("ZZZ");

        var result = await model.OnPostAsync();

        Assert.IsType<PageResult>(result);
        Assert.False(model.ModelState.IsValid);
        var error = Assert.Single(model.ModelState["Input.GroupName"]!.Errors);
        Assert.Contains("El grupo ZZZ no existe", error.ErrorMessage);
        Assert.Contains("en la gestión 2026-2", error.ErrorMessage);
        Assert.Empty(db.Context.Plannings.ToList());
    }

    [Fact]
    public async Task Planificacion_GrupoDefinidoEnLaMateria_SeGuarda()
    {
        using var db = new TestDb();
        SeedPlanificacion(db, conGrupo: true);

        var model = BuildPlanificacion(db);
        model.ManagementId = TestDb.ManagementId;
        model.Input = InputPlanificacion("A");

        var result = await model.OnPostAsync();

        var redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("./Requerimientos", redirect.PageName);
        var saved = db.Context.Plannings.AsNoTracking().Single();
        Assert.Equal("A", saved.GroupName);
    }

    [Fact]
    public async Task Planificacion_MateriaSinGruposDefinidos_MantieneLaToleranciaActual()
    {
        using var db = new TestDb();
        SeedPlanificacion(db, conGrupo: false);   // sin grupos definidos no hay contra qué contrastar

        var model = BuildPlanificacion(db);
        model.ManagementId = TestDb.ManagementId;
        model.Input = InputPlanificacion("ZZZ");

        var result = await model.OnPostAsync();

        var redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("./Requerimientos", redirect.PageName);
    }

    // ═══════════════ F27 · Vida útil del equipo 1–50 en el servidor ═══════════════

    public static TheoryData<int, bool> VidaUtilCases => new()
    {
        { 0, false }, { 1, true }, { 50, true }, { 51, false }
    };

    [Theory]
    [MemberData(nameof(VidaUtilCases))]
    public void EquipoCreate_VidaUtil_FueraDeUnoACincuenta_SeRechaza(int vidaUtil, bool valido)
    {
        var errors = Validate(new EquipmentCreateModel.InputModel
        {
            CatalogCode = "CAT-0001",
            Name = "Equipo",
            EvidenceReference = "EXP-1",
            UsefulLifeYears = vidaUtil
        });

        AssertarVidaUtil(errors, valido);
    }

    [Theory]
    [MemberData(nameof(VidaUtilCases))]
    public void EquipoEdit_VidaUtil_FueraDeUnoACincuenta_SeRechaza(int vidaUtil, bool valido)
    {
        var errors = Validate(new EquipmentEditModel.EquipmentInputModel
        {
            Name = "Equipo",
            UsefulLifeYears = vidaUtil
        });

        AssertarVidaUtil(errors, valido);
    }

    [Fact]
    public void Equipo_VidaUtilVacia_SiguePermitida()
    {
        var createErrors = Validate(new EquipmentCreateModel.InputModel { CatalogCode = "CAT-0001", Name = "Equipo", EvidenceReference = "EXP-1" });
        var editErrors = Validate(new EquipmentEditModel.EquipmentInputModel { Name = "Equipo" });

        AssertarVidaUtil(createErrors, valido: true);
        AssertarVidaUtil(editErrors, valido: true);
    }

    private static void AssertarVidaUtil(List<ValidationResult> errors, bool valido)
    {
        var vidaUtilErrors = errors.Where(e => e.ErrorMessage == "La vida útil debe estar entre 1 y 50 años").ToList();
        if (valido)
            Assert.Empty(vidaUtilErrors);
        else
            Assert.Single(vidaUtilErrors);
    }

    // ═══════════════ F27 · Costo del L-8 con mínimo 0,01 en la vista ═══════════════

    [Fact]
    public void L8_VistasPidemMinimo001EnLaCantidadDeCosto()
    {
        var create = File.ReadAllText(Vista("Pages", "Maintenances", "Create.cshtml"));
        var edit = File.ReadAllText(Vista("Pages", "Maintenances", "Edit.cshtml"));

        foreach (var texto in new[] { create, edit })
        {
            // Tanto la fila del modelo como la plantilla «INDEX» que clona JavaScript.
            Assert.True(Regex.IsMatch(texto, @"CostDetails\[@i\]\.Quantity""[^>]*min=""0\.01"""),
                "La fila de costo debe pedir mínimo 0,01 (igual que el servidor).");
            Assert.True(Regex.IsMatch(texto, @"CostDetails\[INDEX\]\.Quantity""[^>]*min=""0\.01"""),
                "La plantilla de nueva fila de costo debe pedir mínimo 0,01.");
            // El servidor exige 0,01: la cantidad ya no puede aceptar 0 en el navegador.
            Assert.DoesNotMatch(@"CostDetails\[@i\]\.Quantity""[^>]*min=""0""", texto);
        }
    }

    // ═══════════════ F27 · Nombre de facultad a 200 (el largo de la columna) ═══════════════

    [Fact]
    public void FacultadCreate_NombreDeDoscientosCaracteres_Pasa_YDeDoscientosUno_SeRechaza()
    {
        var ok = Validate(new FacultiesCreateModel.InputModel { Name = NewString(200) });
        Assert.DoesNotContain(ok, e => e.ErrorMessage == "El nombre no puede superar los 200 caracteres");

        var errors = Validate(new FacultiesCreateModel.InputModel { Name = NewString(201) });
        Assert.Contains(errors, e => e.ErrorMessage == "El nombre no puede superar los 200 caracteres");
    }

    [Fact]
    public async Task FacultadEdit_NombreDeCientoSesentaCaracteres_AhoraSeAcepta()
    {
        using var db = new TestDb();
        db.Context.Faculties.Add(new Faculty { Id = 5, Name = "Facultad Original", Status = GeneralStatus.Activo });
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();

        var page = Prepare(new FacultiesEditModel(db.Context, UserManager()));
        page.Faculty = new Faculty { Id = 5, Name = NewString(160), Status = GeneralStatus.Activo };

        var result = await page.OnPostAsync();

        var redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("/Laboratories/Index", redirect.PageName);
        var guardada = await db.Context.Faculties.AsNoTracking().SingleAsync(f => f.Id == 5);
        Assert.Equal(160, guardada.Name.Length);
    }

    [Fact]
    public async Task FacultadEdit_NombreDeDoscientosUnoCaracteres_SeRechaza()
    {
        using var db = new TestDb();
        db.Context.Faculties.Add(new Faculty { Id = 5, Name = "Facultad Original", Status = GeneralStatus.Activo });
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();

        var page = Prepare(new FacultiesEditModel(db.Context, UserManager()));
        page.Faculty = new Faculty { Id = 5, Name = NewString(201), Status = GeneralStatus.Activo };

        var result = await page.OnPostAsync();

        Assert.IsType<PageResult>(result);
        Assert.False(page.ModelState.IsValid);
        var error = Assert.Single(page.ModelState["Faculty.Name"]!.Errors);
        Assert.Equal("El nombre no puede superar los 200 caracteres", error.ErrorMessage);
        var guardada = await db.Context.Faculties.AsNoTracking().SingleAsync(f => f.Id == 5);
        Assert.Equal("Facultad Original", guardada.Name);
    }

    // ═══════════════ F26 · Correo (100) y dirección (500) de persona ═══════════════

    [Fact]
    public void PersonaCreate_CorreoDeCientoUnCaracteres_YDireccionDeQuinientosUno_SeRechazan()
    {
        var errors = Validate(new PersonsCreateModel.InputModel
        {
            Name = "Comercial Andina",
            Email = NewString(101),
            Address = NewString(501)
        });

        Assert.Contains(errors, e => e.ErrorMessage == "El correo no puede superar los 100 caracteres");
        Assert.Contains(errors, e => e.ErrorMessage == "La dirección no puede superar los 500 caracteres");
    }

    [Fact]
    public void PersonaCreate_CorreoYDireccionEnElLimite_Pasan()
    {
        var errors = Validate(new PersonsCreateModel.InputModel
        {
            Name = "Comercial Andina",
            Email = NewString(100),
            Address = NewString(500)
        });

        Assert.DoesNotContain(errors, e => e.ErrorMessage!.Contains("correo no puede superar"));
        Assert.DoesNotContain(errors, e => e.ErrorMessage!.Contains("dirección no puede superar"));
    }

    [Fact]
    public void PersonaEdit_CorreoDeCientoUnCaracteres_YDireccionDeQuinientosUno_SeRechazan()
    {
        var errors = Validate(new PersonsEditModel.EditInputModel
        {
            Name = "Comercial Andina",
            Email = NewString(101),
            Address = NewString(501)
        });

        Assert.Contains(errors, e => e.ErrorMessage == "El correo no puede superar los 100 caracteres");
        Assert.Contains(errors, e => e.ErrorMessage == "La dirección no puede superar los 500 caracteres");
    }

    // ═══════════════ F24 · Editar no acepta «Eliminado» ═══════════════

    [Fact]
    public async Task PersonaEdit_EstadoEliminadoPorPost_SeRechaza()
    {
        using var db = new TestDb();
        db.Context.Interns.Add(new Intern
        {
            Id = 55, Name = "María Quispe", Category = PersonCategory.Docente,
            Status = GeneralStatus.Activo, InternStatus = GeneralStatus.Activo
        });
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();

        var page = Prepare(new PersonsEditModel(db.Context, UserManager(), NullLogger<PersonsEditModel>.Instance));
        page.Input = new PersonsEditModel.EditInputModel
        {
            Id = 55, Name = "María Quispe", IsInternal = true, Status = GeneralStatus.Eliminado
        };

        var result = await page.OnPostAsync();

        Assert.IsType<PageResult>(result);
        Assert.False(page.ModelState.IsValid);
        var error = Assert.Single(page.ModelState["Input.Status"]!.Errors);
        Assert.Contains("Dar de Baja", error.ErrorMessage);
        var estado = await db.Context.Interns.AsNoTracking().Where(p => p.Id == 55).Select(p => p.Status).SingleAsync();
        Assert.Equal(GeneralStatus.Activo, estado);
    }

    [Fact]
    public async Task CarreraEdit_EstadoEliminadoPorPost_SeRechaza()
    {
        using var db = new TestDb();
        db.Context.Careers.Add(new Career { Id = 20, Name = "Contaduría Pública", Status = GeneralStatus.Activo });
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();

        var page = Prepare(new CareerEditModel(db.Context));
        page.Input = new CareerEditModel.InputModel
        {
            Id = 20, Name = "Contaduría Pública", Status = GeneralStatus.Eliminado
        };

        var result = await page.OnPostAsync();

        Assert.IsType<PageResult>(result);
        Assert.False(page.ModelState.IsValid);
        var error = Assert.Single(page.ModelState["Input.Status"]!.Errors);
        Assert.Contains("Dar de Baja", error.ErrorMessage);
        var career = await db.Context.Careers.AsNoTracking().SingleAsync(c => c.Id == 20);
        Assert.Equal(GeneralStatus.Activo, career.Status);
    }

    [Fact]
    public async Task ArticuloDadoDeBaja_NoSeEditaNiSeReactivaPorPost()
    {
        using var db = new TestDb();
        db.Context.Articles.Add(new Article { Id = 300, Code = "ELI", Name = "Artículo de baja", Status = GeneralStatus.Eliminado });
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();

        var page = Prepare(new ArticlesEditModel(db.Context, UserManager(), NullLogger<ArticlesEditModel>.Instance));

        Assert.IsType<NotFoundResult>(await page.OnGetAsync(300));

        page.Input = new ArticlesEditModel.InputModel
        {
            Id = 300, Name = "Reactivado", Status = GeneralStatus.Activo, ReviewStatus = DataReviewStatus.Confirmed
        };

        Assert.IsType<NotFoundResult>(await page.OnPostAsync());

        var estado = await db.Context.Articles.AsNoTracking().IgnoreQueryFilters()
            .Where(a => a.Id == 300).Select(a => a.Status).SingleAsync();
        Assert.Equal(GeneralStatus.Eliminado, estado);
    }

    [Fact]
    public async Task ArticuloActivo_EstadoEliminadoPorPost_SeRechaza()
    {
        using var db = new TestDb();
        db.Context.Articles.Add(new Article { Id = 301, Code = "ACT", Name = "Artículo activo", Status = GeneralStatus.Activo });
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();

        var page = Prepare(new ArticlesEditModel(db.Context, UserManager(), NullLogger<ArticlesEditModel>.Instance));
        page.Input = new ArticlesEditModel.InputModel
        {
            Id = 301, Name = "Artículo activo", Status = GeneralStatus.Eliminado, ReviewStatus = DataReviewStatus.Confirmed
        };

        var result = await page.OnPostAsync();

        Assert.IsType<PageResult>(result);
        Assert.False(page.ModelState.IsValid);
        var error = Assert.Single(page.ModelState["Input.Status"]!.Errors);
        Assert.Contains("Dar de Baja", error.ErrorMessage);
        var estado = await db.Context.Articles.AsNoTracking().Where(a => a.Id == 301).Select(a => a.Status).SingleAsync();
        Assert.Equal(GeneralStatus.Activo, estado);
    }

    // ═══════════════ Soporte ═══════════════

    /// <summary>Ruta de una vista del proyecto subiendo desde la salida de pruebas.</summary>
    private static string Vista(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Pages", "Maintenances", "Create.cshtml")))
            dir = dir.Parent!;
        if (dir == null) throw new InvalidOperationException("No se encontró la carpeta Pages del proyecto.");
        return Path.Combine([dir.FullName, .. parts]);
    }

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

    private static UserManager<User> UserManager() =>
        new(new StubUserStore(), null!, null!, null!, null!, null!, null!, null!,
            NullLogger<UserManager<User>>.Instance);

    private sealed class StubTempDataProvider : ITempDataProvider
    {
        public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
        public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
    }

    private sealed class StubManagementService : IManagementContextService
    {
        public Task<Management?> GetCurrentManagementAsync(ManagementType? type = null) => Task.FromResult<Management?>(null);
        public void InvalidateCache() { }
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
}
