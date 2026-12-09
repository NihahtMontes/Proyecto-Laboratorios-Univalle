using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Proyecto_Laboratorios_Univalle.Helpers;
using Proyecto_Laboratorios_Univalle.Models;
using Proyecto_Laboratorios_Univalle.Models.Enums;
using Proyecto_Laboratorios_Univalle.Services;
using CareerDeleteModel = Proyecto_Laboratorios_Univalle.Pages.Career.DeleteModel;
using CitiesDeleteModel = Proyecto_Laboratorios_Univalle.Pages.Cities.DeleteModel;
using PersonsDeleteModel = Proyecto_Laboratorios_Univalle.Pages.Persons.DeleteModel;
using PracticesDeleteModel = Proyecto_Laboratorios_Univalle.Pages.Catalogs.Practices.DeleteModel;
using SubjectsDeleteModel = Proyecto_Laboratorios_Univalle.Pages.Catalogs.Subjects.DeleteModel;
using OtherUnitsModel = Proyecto_Laboratorios_Univalle.Pages.AssetView.OtherUnitsModel;
using UnitsModel = Proyecto_Laboratorios_Univalle.Pages.AssetView.UnitsModel;
using UtensilUnitsModel = Proyecto_Laboratorios_Univalle.Pages.AssetView.UtensilUnitsModel;

namespace Laboratorios.Tests;

/// <summary>
/// Segunda tanda de bajas que revisan dependencias antes del soft delete (F22): materia
/// (prácticas, grupos de materia, kit), carrera (materias, grupos de estudiantes, usuarios),
/// práctica (planificaciones vigentes y programaciones), ciudad (laboratorios), persona
/// (grupos como docente, planificaciones vigentes, usuario activo) y unidad de activo
/// (salidas/préstamos activos o en préstamo). Los registros dados de baja quedan ocultos por
/// los filtros globales: se verifican con IgnoreQueryFilters().
/// </summary>
public class BajasDependencias2Tests
{
    private const int MateriaId = 50;
    private const int CarreraId = 20;
    private const int PracticaId = 310;
    private const int CiudadId = 5;
    private const int PersonaId = 120;

    // ═══════════════ Baja de materia ═══════════════

    [Fact]
    public async Task BajaMateria_ConPracticaGrupoYKit_BloqueaConConteos()
    {
        using var db = new TestDb();
        db.AddSubject(MateriaId, "Química");
        db.Context.Practices.Add(new Practice { Id = 40, Code = "P1", Name = "Práctica 1", SubjectId = MateriaId });
        db.AddGroup(60, "G-60", "A", MateriaId);
        db.Context.SubjectKitItems.Add(new SubjectKitItem { SubjectId = MateriaId, ArticleId = 90, Quantity = 2 });
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();

        var page = Prepare(new SubjectsDeleteModel(db.Context, NullLogger<SubjectsDeleteModel>.Instance));
        var result = await page.OnPostAsync(MateriaId);

        var redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("./Delete", redirect.PageName);
        var error = Assert.IsType<string>(page.TempData["ErrorMessage"]);
        Assert.Contains("No se puede dar de baja la materia 'Química'", error);
        Assert.Contains("1 práctica(s) activa(s)", error);
        Assert.Contains("1 grupo(s) de materia activo(s)", error);
        Assert.Contains("1 artículo(s) en su kit de materia", error);

        var status = await db.Context.Subjects.AsNoTracking().IgnoreQueryFilters()
            .Where(s => s.Id == MateriaId).Select(s => s.Status).SingleAsync();
        Assert.Equal(GeneralStatus.Activo, status);
    }

    [Fact]
    public async Task BajaMateria_SoloConGrupoEliminado_DaDeBaja()
    {
        using var db = new TestDb();
        db.AddSubject(MateriaId, "Biología");
        db.AddGroup(61, "G-61", "B", MateriaId, status: GeneralStatus.Eliminado);

        var page = Prepare(new SubjectsDeleteModel(db.Context, NullLogger<SubjectsDeleteModel>.Instance));
        var result = await page.OnPostAsync(MateriaId);

        var redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("./Index", redirect.PageName);
        Assert.NotNull(page.TempData["SuccessMessage"]);
        var status = await db.Context.Subjects.AsNoTracking().IgnoreQueryFilters()
            .Where(s => s.Id == MateriaId).Select(s => s.Status).SingleAsync();
        Assert.Equal(GeneralStatus.Eliminado, status);
    }

    [Fact]
    public async Task BajaMateria_Limpia_DaDeBaja()
    {
        using var db = new TestDb();
        db.AddSubject(MateriaId, "Física");

        var page = Prepare(new SubjectsDeleteModel(db.Context, NullLogger<SubjectsDeleteModel>.Instance));
        var result = await page.OnPostAsync(MateriaId);

        var redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("./Index", redirect.PageName);
        var status = await db.Context.Subjects.AsNoTracking().IgnoreQueryFilters()
            .Where(s => s.Id == MateriaId).Select(s => s.Status).SingleAsync();
        Assert.Equal(GeneralStatus.Eliminado, status);
    }

    // ═══════════════ Baja de carrera ═══════════════

    [Fact]
    public async Task BajaCarrera_ConMateriaGrupoYUsuario_BloqueaConConteos()
    {
        using var db = new TestDb();
        var carrera = AddCareer(db, CarreraId, "Ingeniería de Sistemas");
        db.AddSubject(70, "Programación I", careerId: CarreraId);
        db.Context.StudentGroups.Add(new StudentGroup
        {
            Id = 80, Code = "SG-80", ManagementId = TestDb.ManagementId, CareerId = CarreraId,
            Semester = 1, Letter = "A", Name = "A1"
        });
        db.Context.Users.Add(new User
        {
            Id = 40, UserName = "est40", FirstName = "Estudiante", LastName = "Prueba",
            IdentityCard = "1111111", Role = UserRole.Estudiante, Status = GeneralStatus.Activo,
            Department = carrera.Name
        });
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();

        var page = Prepare(new CareerDeleteModel(db.Context));
        var result = await page.OnPostAsync(CarreraId);

        var redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("./Delete", redirect.PageName);
        var error = Assert.IsType<string>(page.TempData["ErrorMessage"]);
        Assert.Contains("No se puede dar de baja la carrera 'Ingeniería de Sistemas'", error);
        Assert.Contains("1 materia(s) activa(s)", error);
        Assert.Contains("1 grupo(s) de estudiantes", error);
        Assert.Contains("1 usuario(s)/estudiante(s) activo(s) asignado(s)", error);

        var status = await db.Context.Careers.AsNoTracking().IgnoreQueryFilters()
            .Where(c => c.Id == CarreraId).Select(c => c.Status).SingleAsync();
        Assert.Equal(GeneralStatus.Activo, status);
    }

    [Fact]
    public async Task BajaCarrera_ConSoloUsuarioInactivo_DaDeBaja()
    {
        using var db = new TestDb();
        var carrera = AddCareer(db, CarreraId, "Ingeniería Industrial");
        db.Context.Users.Add(new User
        {
            Id = 41, UserName = "est41", FirstName = "Estudiante", LastName = "Inactivo",
            IdentityCard = "2222222", Role = UserRole.Estudiante, Status = GeneralStatus.Inactivo,
            Department = carrera.Name
        });
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();

        var page = Prepare(new CareerDeleteModel(db.Context));
        var result = await page.OnPostAsync(CarreraId);

        var redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("./Index", redirect.PageName);
        Assert.NotNull(page.TempData["SuccessMessage"]);
        var status = await db.Context.Careers.AsNoTracking().IgnoreQueryFilters()
            .Where(c => c.Id == CarreraId).Select(c => c.Status).SingleAsync();
        Assert.Equal(GeneralStatus.Eliminado, status);
    }

    [Fact]
    public async Task BajaCarrera_Limpia_DaDeBaja()
    {
        using var db = new TestDb();
        AddCareer(db, CarreraId, "Licenciatura en Química");

        var page = Prepare(new CareerDeleteModel(db.Context));
        var result = await page.OnPostAsync(CarreraId);

        var redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("./Index", redirect.PageName);
        var status = await db.Context.Careers.AsNoTracking().IgnoreQueryFilters()
            .Where(c => c.Id == CarreraId).Select(c => c.Status).SingleAsync();
        Assert.Equal(GeneralStatus.Eliminado, status);
    }

    // ═══════════════ Baja de práctica ═══════════════

    [Fact]
    public async Task BajaPractica_ConPlanificacionVigenteYProgramacion_BloqueaConConteos()
    {
        using var db = new TestDb();
        db.Context.Practices.Add(new Practice { Id = PracticaId, Code = "PZ", Name = "Práctica Z", SubjectId = MateriaId });
        db.Context.PracticeSchedules.Add(new PracticeSchedule
        {
            Id = 330, Code = "PP-330", ManagementId = TestDb.ManagementId,
            SubjectId = MateriaId, PracticeId = PracticaId, TeacherPersonId = TestDb.Teacher1
        });
        db.Context.Plannings.Add(new Planning
        {
            Id = 330, ManagementId = TestDb.ManagementId, PracticeScheduleId = 330,
            TeacherPersonId = TestDb.Teacher1, PracticeName = "Práctica Z", GroupName = "A",
            Status = PlanningStatus.Approved, RequestDate = BoliviaTime.Today,
            ScheduledDate = BoliviaTime.Today.AddDays(4), AllLaboratories = true
        });
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();

        var page = Prepare(new PracticesDeleteModel(db.Context, NullLogger<PracticesDeleteModel>.Instance));
        var result = await page.OnPostAsync(PracticaId);

        var redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("./Delete", redirect.PageName);
        var error = Assert.IsType<string>(page.TempData["ErrorMessage"]);
        Assert.Contains("No se puede dar de baja la práctica 'Práctica Z'", error);
        Assert.Contains("1 planificación(es) vigente(s) a partir de hoy", error);
        Assert.Contains("1 programación(es) activa(s)", error);

        var status = await db.Context.Practices.AsNoTracking().IgnoreQueryFilters()
            .Where(p => p.Id == PracticaId).Select(p => p.Status).SingleAsync();
        Assert.Equal(GeneralStatus.Activo, status);
    }

    [Fact]
    public async Task BajaPractica_ConPlanificacionFinalizadaFutura_BloqueaSoloPorLaProgramacion()
    {
        using var db = new TestDb();
        db.Context.Practices.Add(new Practice { Id = PracticaId, Code = "PZ", Name = "Práctica Y", SubjectId = MateriaId });
        db.Context.PracticeSchedules.Add(new PracticeSchedule
        {
            Id = 331, Code = "PP-331", ManagementId = TestDb.ManagementId,
            SubjectId = MateriaId, PracticeId = PracticaId, TeacherPersonId = TestDb.Teacher1,
            Status = PracticeScheduleStatus.Executed
        });
        db.Context.Plannings.Add(new Planning
        {
            Id = 331, ManagementId = TestDb.ManagementId, PracticeScheduleId = 331,
            TeacherPersonId = TestDb.Teacher1, PracticeName = "Práctica Y", GroupName = "A",
            Status = PlanningStatus.Finalized, RequestDate = BoliviaTime.Today,
            ScheduledDate = BoliviaTime.Today.AddDays(2), AllLaboratories = true
        });
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();

        var page = Prepare(new PracticesDeleteModel(db.Context, NullLogger<PracticesDeleteModel>.Instance));
        var result = await page.OnPostAsync(PracticaId);

        // La planificación Finalizada (aunque sea futura) no cuenta, pero la programación sigue viva: bloquea.
        var redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("./Delete", redirect.PageName);
        var error = Assert.IsType<string>(page.TempData["ErrorMessage"]);
        Assert.Contains("1 programación(es) activa(s)", error);
        Assert.DoesNotContain("planificación(es) vigente(s)", error);

        var status = await db.Context.Practices.AsNoTracking().IgnoreQueryFilters()
            .Where(p => p.Id == PracticaId).Select(p => p.Status).SingleAsync();
        Assert.Equal(GeneralStatus.Activo, status);
    }

    [Fact]
    public async Task BajaPractica_SoloConPlanificacionFinalizadaSinProgramacion_DaDeBaja()
    {
        using var db = new TestDb();
        db.Context.Practices.Add(new Practice { Id = PracticaId, Code = "PZ", Name = "Práctica V", SubjectId = MateriaId });
        // Planificación extraordinaria (sin programación): solo referencia textual a la práctica.
        db.Context.Plannings.Add(new Planning
        {
            Id = 332, ManagementId = TestDb.ManagementId, PracticeScheduleId = null,
            TeacherPersonId = TestDb.Teacher1, PracticeName = "Práctica V", GroupName = "A",
            Status = PlanningStatus.Finalized, RequestDate = BoliviaTime.Today.AddDays(-10),
            ScheduledDate = BoliviaTime.Today.AddDays(-5), AllLaboratories = true
        });
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();

        var page = Prepare(new PracticesDeleteModel(db.Context, NullLogger<PracticesDeleteModel>.Instance));
        var result = await page.OnPostAsync(PracticaId);

        var redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("./Index", redirect.PageName);
        Assert.NotNull(page.TempData["SuccessMessage"]);
        var status = await db.Context.Practices.AsNoTracking().IgnoreQueryFilters()
            .Where(p => p.Id == PracticaId).Select(p => p.Status).SingleAsync();
        Assert.Equal(GeneralStatus.Eliminado, status);
    }

    [Fact]
    public async Task BajaPractica_Limpia_DaDeBaja()
    {
        using var db = new TestDb();
        db.Context.Practices.Add(new Practice { Id = PracticaId, Code = "PW", Name = "Práctica W", SubjectId = MateriaId });
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();

        var page = Prepare(new PracticesDeleteModel(db.Context, NullLogger<PracticesDeleteModel>.Instance));
        var result = await page.OnPostAsync(PracticaId);

        var redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("./Index", redirect.PageName);
        var status = await db.Context.Practices.AsNoTracking().IgnoreQueryFilters()
            .Where(p => p.Id == PracticaId).Select(p => p.Status).SingleAsync();
        Assert.Equal(GeneralStatus.Eliminado, status);
    }

    // ═══════════════ Baja de ciudad ═══════════════

    [Fact]
    public async Task BajaCiudad_ConLaboratorio_Bloquea()
    {
        using var db = new TestDb();
        db.Context.Cities.Add(new City { Id = CiudadId, CountryId = 1, Name = "Cochabamba" });
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();

        var lab = await db.Context.Laboratories.AsTracking().SingleAsync(l => l.Id == TestDb.LabA);
        lab.CityId = CiudadId;
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();

        var page = Prepare(new CitiesDeleteModel(db.Context, UserManager(),
            NullLogger<CitiesDeleteModel>.Instance));
        var result = await page.OnPostAsync(CiudadId);

        var redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("./Delete", redirect.PageName);
        var error = Assert.IsType<string>(page.TempData["ErrorMessage"]);
        Assert.Contains("No se puede dar de baja la ciudad 'Cochabamba'", error);
        Assert.Contains("la usan 1 laboratorio(s) activo(s)", error);

        var status = await db.Context.Cities.AsNoTracking().IgnoreQueryFilters()
            .Where(c => c.Id == CiudadId).Select(c => c.Status).SingleAsync();
        Assert.Equal(GeneralStatus.Activo, status);
    }

    [Fact]
    public async Task BajaCiudad_Limpia_DaDeBaja()
    {
        using var db = new TestDb();
        db.Context.Cities.Add(new City { Id = CiudadId, CountryId = 1, Name = "La Paz" });
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();

        var page = Prepare(new CitiesDeleteModel(db.Context, UserManager(),
            NullLogger<CitiesDeleteModel>.Instance));
        var result = await page.OnPostAsync(CiudadId);

        var redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("./Index", redirect.PageName);
        Assert.NotNull(page.TempData["SuccessMessage"]);
        var status = await db.Context.Cities.AsNoTracking().IgnoreQueryFilters()
            .Where(c => c.Id == CiudadId).Select(c => c.Status).SingleAsync();
        Assert.Equal(GeneralStatus.Eliminado, status);
    }

    // ═══════════════ Baja de persona ═══════════════

    [Fact]
    public async Task BajaPersona_ConGrupoPlanificacionYUsuario_BloqueaConConteos()
    {
        using var db = new TestDb();
        db.Context.People.Add(new Intern { Id = PersonaId, Name = "Docente Prueba" });
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();
        db.AddGroup(62, "G-62", "C", MateriaId, teacherPersonId: PersonaId);
        db.AddPlanning(332, BoliviaTime.Today.AddDays(6), 1, 2, teacherPersonId: PersonaId,
            status: PlanningStatus.Planned, weekId: null);
        db.Context.Users.Add(new User
        {
            Id = 42, UserName = "doc42", FirstName = "Docente", LastName = "Vinculado",
            IdentityCard = "3333333", Role = UserRole.Docente, Status = GeneralStatus.Activo,
            PersonId = PersonaId
        });
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();

        var page = Prepare(new PersonsDeleteModel(db.Context, UserManager(),
            NullLogger<PersonsDeleteModel>.Instance));
        var result = await page.OnPostAsync(PersonaId);

        var redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("./Delete", redirect.PageName);
        var error = Assert.IsType<string>(page.TempData["ErrorMessage"]);
        Assert.Contains("No se puede dar de baja a 'Docente Prueba'", error);
        Assert.Contains("es docente de 1 grupo(s) de materia", error);
        Assert.Contains("1 planificación(es) vigente(s) a partir de hoy como docente", error);
        Assert.Contains("1 usuario(s) activo(s) vinculado(s)", error);

        var status = await db.Context.People.AsNoTracking().IgnoreQueryFilters()
            .Where(p => p.Id == PersonaId).Select(p => p.Status).SingleAsync();
        Assert.Equal(GeneralStatus.Activo, status);
    }

    [Fact]
    public async Task BajaPersona_ConSoloUsuarioEliminado_DaDeBaja()
    {
        using var db = new TestDb();
        db.Context.People.Add(new Intern { Id = PersonaId, Name = "Docente Libre" });
        db.Context.Users.Add(new User
        {
            Id = 43, UserName = "doc43", FirstName = "Docente", LastName = "Baja",
            IdentityCard = "4444444", Role = UserRole.Docente, Status = GeneralStatus.Eliminado,
            PersonId = PersonaId
        });
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();

        var page = Prepare(new PersonsDeleteModel(db.Context, UserManager(),
            NullLogger<PersonsDeleteModel>.Instance));
        var result = await page.OnPostAsync(PersonaId);

        var redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("./Index", redirect.PageName);
        Assert.NotNull(page.TempData["SuccessMessage"]);
        var status = await db.Context.People.AsNoTracking().IgnoreQueryFilters()
            .Where(p => p.Id == PersonaId).Select(p => p.Status).SingleAsync();
        Assert.Equal(GeneralStatus.Eliminado, status);
    }

    [Fact]
    public async Task BajaPersona_Limpia_DaDeBaja()
    {
        using var db = new TestDb();
        db.Context.People.Add(new Intern { Id = PersonaId, Name = "Técnico Libre" });
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();

        var page = Prepare(new PersonsDeleteModel(db.Context, UserManager(),
            NullLogger<PersonsDeleteModel>.Instance));
        var result = await page.OnPostAsync(PersonaId);

        var redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("./Index", redirect.PageName);
        var status = await db.Context.People.AsNoTracking().IgnoreQueryFilters()
            .Where(p => p.Id == PersonaId).Select(p => p.Status).SingleAsync();
        Assert.Equal(GeneralStatus.Eliminado, status);
    }

    // ═══════════════ Baja de unidad de activo ═══════════════

    [Fact]
    public async Task BajaUnidad_ConSalidaYPrestamo_BloqueaConConteos()
    {
        using var db = new TestDb();
        db.AddEquipmentWithUnit(900, 901, "46001", 900, "EQ-9", "Equipo X");
        var unit = await db.Context.EquipmentUnits.AsTracking().SingleAsync(u => u.Id == 901);
        unit.CurrentStatus = EquipmentStatus.OnLoan;
        db.Context.Departures.Add(new Departure
        {
            ManagementId = TestDb.ManagementId, EquipmentUnitId = 901,
            Status = LoanStatus.Active, Destination = "Aula 12"
        });
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();

        var page = Prepare(new UnitsModel(db.Context, new EquipmentStateHistoryService(db.Context)));
        var result = await page.OnPostDeleteUnitAsync(901);

        var redirect = Assert.IsType<RedirectToPageResult>(result);
        var error = Assert.IsType<string>(page.TempData["ErrorMessage"]);
        Assert.Contains("No se puede dar de baja la unidad 'Equipo X (46001)'", error);
        Assert.Contains("1 salida(es)/préstamo(s) activo(s)", error);
        Assert.Contains("se encuentra en préstamo", error);

        var status = await db.Context.EquipmentUnits.AsNoTracking().IgnoreQueryFilters()
            .Where(u => u.Id == 901).Select(u => u.CurrentStatus).SingleAsync();
        Assert.Equal(EquipmentStatus.OnLoan, status);
    }

    [Fact]
    public async Task BajaOtraUnidad_ConLineaDeSalidaActiva_Bloquea()
    {
        using var db = new TestDb();
        db.AddEquipmentWithUnit(910, 911, "46002", 910, "EQ-10", "Otro Activo");
        var departure = new Departure
        {
            ManagementId = TestDb.ManagementId, EquipmentUnitId = 911,
            Status = LoanStatus.Active, Destination = "Laboratorio Central"
        };
        db.Context.Departures.Add(departure);
        db.Context.SaveChanges();
        db.Context.DepartureItems.Add(new DepartureItem
        {
            DepartureId = departure.Id, EquipmentUnitId = 911, Quantity = 1
        });
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();

        var page = Prepare(new OtherUnitsModel(db.Context, new EquipmentStateHistoryService(db.Context)));
        var result = await page.OnPostDeleteUnitAsync(911);

        var redirect = Assert.IsType<RedirectToPageResult>(result);
        var error = Assert.IsType<string>(page.TempData["ErrorMessage"]);
        Assert.Contains("No se puede dar de baja la unidad 'Otro Activo (46002)'", error);
        Assert.Contains("1 salida(es)/préstamo(s) activo(s)", error);
        Assert.Contains("está en 1 línea(s) de salida activa(s)", error);

        var status = await db.Context.EquipmentUnits.AsNoTracking().IgnoreQueryFilters()
            .Where(u => u.Id == 911).Select(u => u.CurrentStatus).SingleAsync();
        Assert.Equal(EquipmentStatus.Operational, status);
    }

    [Fact]
    public async Task BajaUtensilio_ConSalidaDevuelta_DaDeBaja()
    {
        using var db = new TestDb();
        db.AddEquipmentWithUnit(920, 921, "46003", 920, "EQ-11", "Utensilio X");
        db.Context.Departures.Add(new Departure
        {
            ManagementId = TestDb.ManagementId, EquipmentUnitId = 921,
            Status = LoanStatus.Returned, Destination = "Evento"
        });
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();

        var page = Prepare(new UtensilUnitsModel(db.Context, new EquipmentStateHistoryService(db.Context)));
        var result = await page.OnPostDeleteUnitAsync(921);

        var redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.NotNull(page.TempData["SuccessMessage"]);
        Assert.Null(redirect.PageName); // vuelve al listado con sus filtros
        var status = await db.Context.EquipmentUnits.AsNoTracking().IgnoreQueryFilters()
            .Where(u => u.Id == 921).Select(u => u.CurrentStatus).SingleAsync();
        Assert.Equal(EquipmentStatus.Deleted, status);
    }

    [Fact]
    public async Task BajaUnidad_Limpia_DaDeBaja()
    {
        using var db = new TestDb();
        db.AddEquipmentWithUnit(930, 931, "46004", 930, "EQ-12", "Equipo Libre");

        var page = Prepare(new UnitsModel(db.Context, new EquipmentStateHistoryService(db.Context)));
        var result = await page.OnPostDeleteUnitAsync(931);

        var redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.NotNull(page.TempData["SuccessMessage"]);
        var status = await db.Context.EquipmentUnits.AsNoTracking().IgnoreQueryFilters()
            .Where(u => u.Id == 931).Select(u => u.CurrentStatus).SingleAsync();
        Assert.Equal(EquipmentStatus.Deleted, status);
    }

    // ═══════════════ Soporte ═══════════════

    private static Career AddCareer(TestDb db, int id, string name)
    {
        db.Context.Careers.Add(new Career { Id = id, Name = name });
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();
        return new Career { Id = id, Name = name };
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
