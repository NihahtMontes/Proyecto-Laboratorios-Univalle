using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using System.Security.Claims;
using Proyecto_Laboratorios_Univalle.Helpers;
using Proyecto_Laboratorios_Univalle.Models;
using Proyecto_Laboratorios_Univalle.Models.Enums;
using Proyecto_Laboratorios_Univalle.Services;
using Proyecto_Laboratorios_Univalle.Services.Notifications;
using MaintenancesCreateModel = Proyecto_Laboratorios_Univalle.Pages.Maintenances.CreateModel;
using MaintenancesDeleteModel = Proyecto_Laboratorios_Univalle.Pages.Maintenances.DeleteModel;
using MaintenancesEditModel = Proyecto_Laboratorios_Univalle.Pages.Maintenances.EditModel;
using RequestsCreateModel = Proyecto_Laboratorios_Univalle.Pages.Requests.CreateModel;
using RequestsDeleteModel = Proyecto_Laboratorios_Univalle.Pages.Requests.DeleteModel;
using RequerimientosModel = Proyecto_Laboratorios_Univalle.Pages.LaboratoryOperations.RequerimientosModel;
using VerificationsCreateModel = Proyecto_Laboratorios_Univalle.Pages.Verifications.CreateModel;
using VerificationsDeleteModel = Proyecto_Laboratorios_Univalle.Pages.Verifications.DeleteModel;
using VerificationsEditModel = Proyecto_Laboratorios_Univalle.Pages.Verifications.EditModel;

namespace Laboratorios.Tests;

/// <summary>
/// Reglas de negocio de gravedad media (09/12/2026):
/// - F12: L-6, L-7 y L-8 (y sus anulaciones) no operan sobre un plan cuya gestión está cerrada,
///   con el mismo criterio y mensaje que el asistente (plan.IsReadOnly).
/// - F05: el registro de hechos ocurridos no acepta fechas futuras: la verificación L-6 nunca
///   (Create/Edit) y el L-8 real (inicio/fin) tampoco cuando se marca Completado; la fecha
///   programada sí puede ser futura.
/// - F19: guardar como kit usa la misma guarda que los demás POST de Requerimientos
///   (planificación editable y gestión no completada).
/// </summary>
public class ReglasMediasTests
{
    private const int EquipmentId = 900;
    private const int UnitId = 901;
    private const int PlanId = 902;
    private const int VerificationId = 903;
    private const int RequestId = 904;
    private const int MaintenanceId = 905;

    /// <summary>Hoy según TestDb.Clock: lunes 28/09/2026 (07:00 Bolivia).</summary>
    private static readonly DateTime Hoy = new(2026, 9, 28);
    private static readonly DateTime Manana = Hoy.AddDays(1);
    private static readonly DateTime Ayer = Hoy.AddDays(-1);

    private const string GestionCerradaMensaje = "La gestión está cerrada y no admite cambios.";

    // ═══════════════════════════ F12 · Gestión cerrada ═══════════════════════════

    [Fact]
    public async Task Verificacion_Create_GestionCerrada_RechazaSinGuardar()
    {
        using var db = new TestDb();
        SeedUnit(db);
        AddPlan(db, WizardPhase.Verification, WizardEquipmentState.PendingVerification);
        CerrarGestion(db);
        var page = Prepare(new VerificationsCreateModel(db.Context, NoOpUserManager(), new StubManagementService()));
        page.ManagementPlanId = PlanId;
        page.ManagementId = TestDb.ManagementId;
        page.Input = new VerificationsCreateModel.InputModel
        {
            FacultyId = 10,
            LaboratoryId = TestDb.LabA,
            EquipmentUnitId = UnitId,
            Date = Ayer
        };

        var result = await page.OnPostAsync(isWizard: true);

        var redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("/Index", redirect.PageName);
        Assert.Contains(GestionCerradaMensaje, Assert.IsType<string>(page.TempData["ErrorMessage"]));

        Assert.Equal(0, db.Context.Verifications.Count());
        var plan = GetPlan(db);
        Assert.Equal(WizardPhase.Verification, plan.CurrentPhase);
        Assert.Null(plan.VerificationId);
    }

    [Fact]
    public async Task Solicitud_Create_GestionCerrada_ConSoloPlanId_RechazaSinGuardar()
    {
        using var db = new TestDb();
        SeedUnit(db);
        AddPlan(db, WizardPhase.TechnicalRequest, WizardEquipmentState.AwaitingRequest);
        CerrarGestion(db);
        var page = Prepare(new RequestsCreateModel(db.Context, NoOpUserManager(), new StubManagementService(),
            NullLogger<RequestsCreateModel>.Instance));
        page.ManagementPlanId = PlanId; // hueco F12: el POST solo trae managementPlanId, sin ManagementId
        page.Input = new RequestsCreateModel.InputModel
        {
            Description = "Falla detectada en el equipo",
            Observations = Checklist(),
            TechnicalChecklistConfirmed = true
        };

        var result = await page.OnPostAsync();

        Assert.IsType<PageResult>(result);
        Assert.Contains(GestionCerradaMensaje, Assert.IsType<string>(page.TempData["ErrorMessage"]));

        Assert.Equal(0, db.Context.Requests.Count());
        var plan = GetPlan(db);
        Assert.Equal(WizardPhase.TechnicalRequest, plan.CurrentPhase);
        Assert.Null(plan.RequestId);
    }

    [Fact]
    public async Task Mantenimiento_Create_GestionCerrada_RechazaSinGuardar()
    {
        using var db = new TestDb();
        SeedUnit(db);
        AddPlan(db, WizardPhase.Maintenance, WizardEquipmentState.AwaitingMaintenance);
        CerrarGestion(db);
        var page = Prepare(MaintenanceCreatePage(db, clock: null));
        page.ManagementPlanId = PlanId;
        page.Input = InputCompletadoValido();

        var result = await page.OnPostAsync(isWizard: true);

        var redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("/Index", redirect.PageName);
        Assert.Contains(GestionCerradaMensaje, Assert.IsType<string>(page.TempData["ErrorMessage"]));

        Assert.Equal(0, db.Context.Maintenances.Count());
        Assert.Equal(0, db.Context.EquipmentStateHistories.Count());
        var plan = GetPlan(db);
        Assert.Equal(WizardPhase.Maintenance, plan.CurrentPhase);
        Assert.Null(plan.MaintenanceId);
    }

    [Fact]
    public async Task Verificacion_Delete_GestionCerrada_NoAnula()
    {
        using var db = new TestDb();
        SeedUnit(db);
        SeedVerification(db);
        AddPlan(db, WizardPhase.Verification, WizardEquipmentState.VerifiedGood, verificationId: VerificationId);
        CerrarGestion(db);
        var page = Prepare(new VerificationsDeleteModel(db.Context));

        var result = await page.OnPostAsync(VerificationId);

        var redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("./Index", redirect.PageName);
        Assert.Contains(GestionCerradaMensaje, Assert.IsType<string>(page.TempData["ErrorMessage"]));

        var verification = db.Context.Verifications.AsNoTracking().Single(v => v.Id == VerificationId);
        Assert.Equal(VerificationStatus.Completed, verification.Status);
        Assert.Equal(VerificationId, GetPlan(db).VerificationId);
    }

    [Fact]
    public async Task Solicitud_Delete_GestionCerrada_NoAnula()
    {
        using var db = new TestDb();
        SeedUnit(db);
        SeedRequest(db);
        AddPlan(db, WizardPhase.TechnicalRequest, WizardEquipmentState.AwaitingRequest, requestId: RequestId);
        CerrarGestion(db);
        var page = Prepare(new RequestsDeleteModel(db.Context));

        var result = await page.OnPostAsync(RequestId);

        Assert.IsType<RedirectToPageResult>(result);
        Assert.Contains(GestionCerradaMensaje, Assert.IsType<string>(page.TempData["ErrorMessage"]));

        Assert.Equal(RequestStatus.Pending, db.Context.Requests.AsNoTracking().Single(r => r.Id == RequestId).Status);
        Assert.Equal(RequestId, GetPlan(db).RequestId);
    }

    [Fact]
    public async Task Mantenimiento_Delete_GestionCerrada_NoAnula()
    {
        using var db = new TestDb();
        SeedUnit(db);
        SeedMaintenanceEnCurso(db);
        AddPlan(db, WizardPhase.Maintenance, WizardEquipmentState.InMaintenance, maintenanceId: MaintenanceId);
        CerrarGestion(db);
        var page = Prepare(new MaintenancesDeleteModel(db.Context, new EquipmentStateHistoryService(db.Context)));

        var result = await page.OnPostAsync(MaintenanceId);

        Assert.IsType<RedirectToPageResult>(result);
        Assert.Contains(GestionCerradaMensaje, Assert.IsType<string>(page.TempData["ErrorMessage"]));

        Assert.Equal(MaintenanceStatus.InProgress, db.Context.Maintenances.AsNoTracking().Single(m => m.Id == MaintenanceId).Status);
        Assert.Equal(MaintenanceId, GetPlan(db).MaintenanceId);
    }

    // ═══════════════════════════ F05 · Fechas de hechos ocurridos ═══════════════════════════

    [Fact]
    public async Task Verificacion_Create_FechaFutura_RechazaPorCampo()
    {
        using var db = new TestDb();
        SeedUnit(db);
        AddPlan(db, WizardPhase.Verification, WizardEquipmentState.PendingVerification);
        var page = Prepare(new VerificationsCreateModel(db.Context, NoOpUserManager(), new StubManagementService(), TestDb.Clock));
        page.ManagementId = TestDb.ManagementId;
        page.ManagementPlanId = PlanId;
        page.Input = new VerificationsCreateModel.InputModel
        {
            FacultyId = 10,
            LaboratoryId = TestDb.LabA,
            EquipmentUnitId = UnitId,
            Date = Manana
        };

        var result = await page.OnPostAsync();

        Assert.IsType<PageResult>(result);
        var entry = page.ModelState["Input.Date"];
        Assert.NotNull(entry);
        Assert.Contains(entry!.Errors, e => e.ErrorMessage.Contains("no puede ser futura"));

        Assert.Equal(0, db.Context.Verifications.Count());
        Assert.Null(GetPlan(db).VerificationId);
    }

    [Fact]
    public async Task Verificacion_Create_FechaHoy_SeRegistra()
    {
        using var db = new TestDb();
        SeedUnit(db);
        AddPlan(db, WizardPhase.Verification, WizardEquipmentState.PendingVerification);
        var page = Prepare(new VerificationsCreateModel(db.Context, NoOpUserManager(), new StubManagementService(), TestDb.Clock));
        page.ManagementId = TestDb.ManagementId;
        page.ManagementPlanId = PlanId;
        page.Input = new VerificationsCreateModel.InputModel
        {
            FacultyId = 10,
            LaboratoryId = TestDb.LabA,
            EquipmentUnitId = UnitId,
            Date = Hoy
        };

        var redirect = Assert.IsType<RedirectToPageResult>(await page.OnPostAsync(isWizard: true));
        Assert.Equal("/Index", redirect.PageName);

        db.Context.ChangeTracker.Clear();
        var verificacion = db.Context.Verifications.AsNoTracking().Single();
        Assert.Equal(Hoy, verificacion.Date);
        var plan = db.Context.ManagementPlans.AsNoTracking().Single(p => p.Id == PlanId);
        Assert.Equal(verificacion.Id, plan.VerificationId);
        Assert.Equal(WizardEquipmentState.VerifiedGood, plan.CurrentState);
    }

    [Fact]
    public async Task Verificacion_Edit_FechaFutura_RechazaSinGuardar()
    {
        using var db = new TestDb();
        SeedUnit(db);
        SeedVerification(db);
        var page = Prepare(new VerificationsEditModel(db.Context, NoOpUserManager(), TestDb.Clock));
        page.Input = new VerificationsEditModel.EditInputModel
        {
            Id = VerificationId,
            EquipmentUnitId = UnitId,
            Date = Manana,
            Observations = "Ajuste menor, sin fallas",
            PhysicalCondition = PhysicalCondition.Good,
            Status = VerificationStatus.Completed
        };

        var result = await page.OnPostAsync();

        Assert.IsType<PageResult>(result);
        var entry = page.ModelState["Input.Date"];
        Assert.NotNull(entry);
        Assert.Contains(entry!.Errors, e => e.ErrorMessage.Contains("no puede ser futura"));

        db.Context.ChangeTracker.Clear();
        Assert.Equal(Ayer, db.Context.Verifications.AsNoTracking().Single(v => v.Id == VerificationId).Date);
    }

    [Fact]
    public async Task Verificacion_Edit_FechaHoyOPasada_SeActualiza()
    {
        using var db = new TestDb();
        SeedUnit(db);
        SeedVerification(db);
        var page = Prepare(new VerificationsEditModel(db.Context, NoOpUserManager(), TestDb.Clock));
        page.Input = new VerificationsEditModel.EditInputModel
        {
            Id = VerificationId,
            EquipmentUnitId = UnitId,
            Date = Hoy,
            Observations = "Ajuste menor, sin fallas",
            PhysicalCondition = PhysicalCondition.Good,
            Status = VerificationStatus.Completed
        };

        var redirect = Assert.IsType<RedirectToPageResult>(await page.OnPostAsync());
        Assert.Equal("./Index", redirect.PageName);
        Assert.NotNull(page.TempData["SuccessMessage"]);

        db.Context.ChangeTracker.Clear();
        Assert.Equal(Hoy, db.Context.Verifications.AsNoTracking().Single(v => v.Id == VerificationId).Date);
    }

    [Fact]
    public async Task Mantenimiento_Create_CompletadoConFechasFuturas_RechazaPorCampo()
    {
        using var db = new TestDb();
        SeedUnit(db);
        AddPlan(db, WizardPhase.Maintenance, WizardEquipmentState.AwaitingMaintenance);
        var page = Prepare(MaintenanceCreatePage(db, TestDb.Clock));
        page.ManagementPlanId = PlanId;
        var input = InputCompletadoValido();
        input.StartDate = Manana.AddHours(8);
        input.EndDate = Manana.AddHours(12);
        page.Input = input;

        var result = await page.OnPostAsync(isWizard: true);

        Assert.IsType<PageResult>(result);
        var inicio = page.ModelState["Input.StartDate"];
        Assert.NotNull(inicio);
        Assert.Contains(inicio!.Errors, e => e.ErrorMessage.Contains("no puede ser futura"));
        var fin = page.ModelState["Input.EndDate"];
        Assert.NotNull(fin);
        Assert.Contains(fin!.Errors, e => e.ErrorMessage.Contains("no puede ser futura"));

        Assert.Equal(0, db.Context.Maintenances.Count());
        Assert.Null(GetPlan(db).MaintenanceId);
    }

    [Fact]
    public async Task Mantenimiento_Create_RegistrarYFinalizarConFechasFuturas_RechazaPorCampo()
    {
        using var db = new TestDb();
        SeedUnit(db);
        AddPlan(db, WizardPhase.Maintenance, WizardEquipmentState.AwaitingMaintenance);
        var page = Prepare(MaintenanceCreatePage(db, TestDb.Clock));
        page.ManagementPlanId = PlanId;
        var input = InputCompletadoValido();
        input.StartDate = Manana.AddHours(8);
        input.EndDate = Manana.AddHours(12);
        page.Input = input;

        var result = await page.OnPostFinalizeAsync(isWizard: true);

        Assert.IsType<PageResult>(result);
        Assert.False(page.ModelState.IsValid);
        Assert.Contains(page.ModelState["Input.StartDate"]!.Errors, e => e.ErrorMessage.Contains("no puede ser futura"));
        Assert.Contains(page.ModelState["Input.EndDate"]!.Errors, e => e.ErrorMessage.Contains("no puede ser futura"));

        Assert.Equal(0, db.Context.Maintenances.Count());
    }

    [Fact]
    public async Task Mantenimiento_Create_RegistrarYFinalizarConFechasValidas_AvanzaASalida()
    {
        using var db = new TestDb();
        SeedUnit(db);
        AddPlan(db, WizardPhase.Maintenance, WizardEquipmentState.AwaitingMaintenance);
        var page = Prepare(MaintenanceCreatePage(db, TestDb.Clock));
        page.ManagementPlanId = PlanId;
        page.Input = InputCompletadoValido();

        var redirect = Assert.IsType<RedirectToPageResult>(await page.OnPostFinalizeAsync(isWizard: true));
        Assert.Equal("/Index", redirect.PageName);
        Assert.Equal(4, Convert.ToInt32(redirect.RouteValues!["Step"])); // L-3 Salida

        db.Context.ChangeTracker.Clear();
        var plan = db.Context.ManagementPlans.AsNoTracking().Single(p => p.Id == PlanId);
        Assert.Equal(WizardPhase.Exit, plan.CurrentPhase);
        var maintenance = db.Context.Maintenances.AsNoTracking().Single(m => m.Id == plan.MaintenanceId);
        Assert.Equal(MaintenanceStatus.Completed, maintenance.Status);
        Assert.Equal(Ayer.AddHours(8), maintenance.StartDate);
        Assert.Equal(Ayer.AddHours(12), maintenance.EndDate);
    }

    [Fact]
    public async Task Mantenimiento_Create_ProgramadaFuturaSinCompletar_SePermite()
    {
        using var db = new TestDb();
        SeedUnit(db);
        AddPlan(db, WizardPhase.Maintenance, WizardEquipmentState.AwaitingMaintenance);
        var page = Prepare(MaintenanceCreatePage(db, TestDb.Clock));
        page.ManagementPlanId = PlanId;
        var input = InputCompletadoValido();
        input.Status = MaintenanceStatus.Pending;
        input.ScheduledDate = Manana; // la fecha programada sí puede ser futura
        input.StartDate = null;
        input.EndDate = null;
        input.Tasks = new List<MaintenanceTask>
        {
            new() { Description = "Limpieza", IsCompleted = true },
            new() { Description = "Calibración", IsCompleted = false }
        };
        page.Input = input;

        var redirect = Assert.IsType<RedirectToPageResult>(await page.OnPostAsync(isWizard: true));
        Assert.Equal(3, Convert.ToInt32(redirect.RouteValues!["Step"])); // sigue en L-8

        db.Context.ChangeTracker.Clear();
        var maintenance = db.Context.Maintenances.AsNoTracking().Single();
        Assert.Equal(MaintenanceStatus.Pending, maintenance.Status);
        Assert.Equal(Manana, maintenance.ScheduledDate);
    }

    [Fact]
    public async Task Mantenimiento_Edit_CompletadoConFechasFuturas_RechazaSinGuardar()
    {
        using var db = new TestDb();
        SeedUnit(db);
        SeedMaintenanceCompletado(db);
        var page = Prepare(new MaintenancesEditModel(db.Context, NoOpUserManager(), new StubNotificationWriter(),
            NullLogger<MaintenancesEditModel>.Instance, TestDb.Clock));
        page.Input = InputEditCompletadoValido();
        page.Input.StartDate = Manana.AddHours(8);
        page.Input.EndDate = Manana.AddHours(12);

        var result = await page.OnPostAsync();

        Assert.IsType<PageResult>(result);
        var inicio = page.ModelState["Input.StartDate"];
        Assert.NotNull(inicio);
        Assert.Contains(inicio!.Errors, e => e.ErrorMessage.Contains("no puede ser futura"));
        var fin = page.ModelState["Input.EndDate"];
        Assert.NotNull(fin);
        Assert.Contains(fin!.Errors, e => e.ErrorMessage.Contains("no puede ser futura"));

        db.Context.ChangeTracker.Clear();
        var maintenance = db.Context.Maintenances.AsNoTracking().Single(m => m.Id == MaintenanceId);
        Assert.Equal(Ayer.AddHours(8), maintenance.StartDate);
        Assert.Equal(Ayer.AddHours(12), maintenance.EndDate);
    }

    [Fact]
    public async Task Mantenimiento_Edit_CompletadoConFechasValidas_Guarda()
    {
        using var db = new TestDb();
        SeedUnit(db);
        SeedMaintenanceCompletado(db);
        var page = Prepare(new MaintenancesEditModel(db.Context, NoOpUserManager(), new StubNotificationWriter(),
            NullLogger<MaintenancesEditModel>.Instance, TestDb.Clock));
        var input = InputEditCompletadoValido();
        input.Description = "Mantenimiento preventivo realizado";
        page.Input = input;

        var redirect = Assert.IsType<RedirectToPageResult>(await page.OnPostAsync());
        Assert.Equal("./Index", redirect.PageName);
        Assert.NotNull(page.TempData["SuccessMessage"]);

        db.Context.ChangeTracker.Clear();
        var maintenance = db.Context.Maintenances.AsNoTracking().Single(m => m.Id == MaintenanceId);
        Assert.Equal("Mantenimiento preventivo realizado", maintenance.Description);
        Assert.Equal(Ayer.AddHours(8), maintenance.StartDate);
    }

    // ═══════════════════════════ F19 · Guardar como kit ═══════════════════════════

    [Fact]
    public async Task Kit_PlanificacionAprobada_RechazaSinGuardar()
    {
        using var db = new TestDb();
        db.AddArticleWithStock(200, "ART-200", "Reactivo de prueba", 10);
        db.AddPlanning(60, TestDb.Week1Monday, 1, 2, status: PlanningStatus.Approved);
        db.AddRequirement(60, 200, 3);
        var page = Prepare(KitPage(db), admin: true);
        page.PlanId = 60;

        var result = await page.OnPostSaveKitAsync();

        Assert.IsType<RedirectToPageResult>(result);
        Assert.Contains("ya fue aprobada", Assert.IsType<string>(page.TempData["ErrorMessage"]));
        Assert.Equal(0, db.Context.SubjectKitItems.Count());
    }

    [Fact]
    public async Task Kit_GestionCerrada_RechazaSinGuardar()
    {
        using var db = new TestDb();
        db.AddArticleWithStock(200, "ART-200", "Reactivo de prueba", 10);
        db.AddPlanning(60, TestDb.Week1Monday, 1, 2);
        db.AddRequirement(60, 200, 3);
        CerrarGestion(db);
        var page = Prepare(KitPage(db), admin: true);
        page.PlanId = 60;

        var result = await page.OnPostSaveKitAsync();

        Assert.IsType<RedirectToPageResult>(result);
        Assert.Contains("está completada", Assert.IsType<string>(page.TempData["ErrorMessage"]));
        Assert.Equal(0, db.Context.SubjectKitItems.Count());
    }

    [Fact]
    public async Task Kit_PlanificadaEnGestionActiva_GuardaElKit()
    {
        using var db = new TestDb();
        db.AddArticleWithStock(200, "ART-200", "Reactivo de prueba", 10);
        var planning = db.AddPlanning(60, TestDb.Week1Monday, 1, 2);
        db.AddRequirement(60, 200, 3);
        var page = Prepare(KitPage(db), admin: true);
        page.PlanId = 60;

        var result = await page.OnPostSaveKitAsync();

        Assert.IsType<RedirectToPageResult>(result);
        Assert.Contains("Kit de la materia guardado", Assert.IsType<string>(page.TempData["SuccessMessage"]));

        db.Context.ChangeTracker.Clear();
        var kit = db.Context.SubjectKitItems.AsNoTracking().ToList();
        Assert.Single(kit);
        Assert.Equal(200, kit[0].ArticleId);
        Assert.Equal(planning.SubjectId, kit[0].SubjectId);
        Assert.Equal(3m, kit[0].Quantity);
    }

    // ═══════════════════════════ Siembra y helpers ═══════════════════════════

    private static void SeedUnit(TestDb db)
    {
        db.Context.Equipments.Add(new Equipment { Id = EquipmentId, Name = "Microscopio de pruebas" });
        db.Context.EquipmentUnits.Add(new EquipmentUnit
        {
            Id = UnitId,
            EquipmentId = EquipmentId,
            InventoryNumber = "UV-900",
            LaboratoryId = TestDb.LabA,
            CurrentStatus = EquipmentStatus.Operational
        });
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();
    }

    private static void AddPlan(TestDb db, WizardPhase phase, WizardEquipmentState state,
        int? verificationId = null, int? requestId = null, int? maintenanceId = null)
    {
        db.Context.ManagementPlans.Add(new ManagementPlan
        {
            Id = PlanId,
            ManagementId = TestDb.ManagementId,
            EquipmentUnitId = UnitId,
            CurrentPhase = phase,
            CurrentState = state,
            PlanStatus = ManagementPlanStatus.InProgress,
            VerificationId = verificationId,
            RequestId = requestId,
            MaintenanceId = maintenanceId
        });
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();
    }

    private static void SeedVerification(TestDb db)
    {
        db.Context.Verifications.Add(new Verification
        {
            Id = VerificationId,
            EquipmentUnitId = UnitId,
            ManagementId = TestDb.ManagementId,
            Date = Ayer,
            PhysicalCondition = PhysicalCondition.Good,
            Status = VerificationStatus.Completed,
            CreatedDate = Ayer
        });
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();
    }

    private static void SeedRequest(TestDb db)
    {
        db.Context.Requests.Add(new Request
        {
            Id = RequestId,
            Type = RequestType.Technical,
            Status = RequestStatus.Pending,
            ManagementId = TestDb.ManagementId,
            EquipmentUnitId = UnitId,
            Description = "Solicitud de servicio técnico de prueba",
            CreatedDate = Ayer
        });
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();
    }

    private static void SeedMaintenanceEnCurso(TestDb db)
    {
        db.Context.Maintenances.Add(new Maintenance
        {
            Id = MaintenanceId,
            EquipmentUnitId = UnitId,
            ManagementId = TestDb.ManagementId,
            Status = MaintenanceStatus.InProgress,
            Description = "Mantenimiento en curso",
            CreatedDate = Ayer
        });
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();
    }

    private static void SeedMaintenanceCompletado(TestDb db)
    {
        db.Context.Maintenances.Add(new Maintenance
        {
            Id = MaintenanceId,
            EquipmentUnitId = UnitId,
            ManagementId = TestDb.ManagementId,
            Status = MaintenanceStatus.Completed,
            MaintenanceType = MaintenanceType.Preventivo,
            Description = "Mantenimiento preventivo",
            ScheduledDate = Ayer,
            StartDate = Ayer.AddHours(8),
            EndDate = Ayer.AddHours(12),
            CompletionPercentage = 100,
            SatisfactionLevel = MaintenanceSatisfaction.Satisfied,
            Recommendations = "Revisar en 6 meses",
            Observations = "Sin novedades",
            CreatedDate = Ayer,
            Tasks = new List<MaintenanceTask>
            {
                new() { Id = 1, Description = "Limpieza y desinfección", IsCompleted = true },
                new() { Id = 2, Description = "Calibración y ajustes", IsCompleted = true }
            }
        });
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();
    }

    private static void CerrarGestion(TestDb db)
    {
        var management = db.Context.Managements.AsTracking().Single(m => m.Id == TestDb.ManagementId);
        management.Status = ManagementStatus.Completed;
        db.Context.SaveChanges();
        db.Context.ChangeTracker.Clear();
    }

    private static MaintenancesCreateModel.InputModel InputCompletadoValido() => new()
    {
        FacultyId = 10,
        LaboratoryId = TestDb.LabA,
        EquipmentUnitId = UnitId,
        Status = MaintenanceStatus.Completed,
        TechnicianId = TestDb.Teacher1,
        ScheduledDate = Ayer,
        StartDate = Ayer.AddHours(8),
        EndDate = Ayer.AddHours(12),
        Description = "Mantenimiento preventivo de prueba",
        Tasks = new List<MaintenanceTask>
        {
            new() { Description = "Limpieza y desinfección", IsCompleted = true },
            new() { Description = "Calibración y ajustes", IsCompleted = true }
        }
    };

    private static MaintenancesEditModel.InputModel InputEditCompletadoValido() => new()
    {
        Id = MaintenanceId,
        EquipmentUnitId = UnitId,
        MaintenanceType = MaintenanceType.Preventivo,
        TechnicianId = TestDb.Teacher1,
        ScheduledDate = Ayer,
        StartDate = Ayer.AddHours(8),
        EndDate = Ayer.AddHours(12),
        Status = MaintenanceStatus.Completed,
        Description = "Mantenimiento preventivo",
        SatisfactionLevel = MaintenanceSatisfaction.Satisfied,
        Recommendations = "Revisar en 6 meses",
        Observations = "Sin novedades",
        Tasks = new List<MaintenanceTask>
        {
            new() { Id = 1, Description = "Limpieza y desinfección", IsCompleted = true },
            new() { Id = 2, Description = "Calibración y ajustes", IsCompleted = true }
        }
    };

    private static string Checklist(int items = 13) =>
        string.Join("\r\n", Enumerable.Range(1, items).Select(i => $"{i}. Punto de control técnico {i}."));

    private static MaintenancesCreateModel MaintenanceCreatePage(TestDb db, FixedTimeProvider? clock) => Prepare(
        new MaintenancesCreateModel(
            db.Context,
            NoOpUserManager(),
            new StubManagementService(),
            new StubNotificationWriter(),
            NullLogger<MaintenancesCreateModel>.Instance,
            new EquipmentStateHistoryService(db.Context),
            clock));

    private static RequerimientosModel KitPage(TestDb db)
    {
        var circuit = new L3CircuitService(db.Context, NullLogger<L3CircuitService>.Instance);
        var availability = new ArticleAvailabilityService(db.Context, circuit);
        return Prepare(new RequerimientosModel(
            db.Context,
            new AcademicManagementService(db.Context),
            new RequirementPickerService(db.Context, availability),
            availability,
            circuit), admin: true);
    }

    /// <summary>
    /// Inicializa PageContext (ViewData + HttpContext) y TempData; con admin: true agrega una
    /// identidad con el rol Administrator (necesario para CanEditKit de Requerimientos).
    /// </summary>
    private static TPage Prepare<TPage>(TPage page, bool admin = false) where TPage : PageModel
    {
        var httpContext = new DefaultHttpContext();
        if (admin)
        {
            httpContext.User = new ClaimsPrincipal(new ClaimsIdentity(
                new[] { new Claim(ClaimTypes.Role, AuthorizationHelper.RoleAdministrator) }, "Prueba"));
        }
        page.PageContext = new PageContext
        {
            HttpContext = httpContext,
            ViewData = new ViewDataDictionary(new EmptyModelMetadataProvider(), new ModelStateDictionary())
        };
        page.TempData = new TempDataDictionary(httpContext, new EmptyTempDataProvider());
        return page;
    }

    private static ManagementPlan GetPlan(TestDb db)
    {
        db.Context.ChangeTracker.Clear();
        return db.Context.ManagementPlans.AsNoTracking().Single(p => p.Id == PlanId);
    }

    private static UserManager<User> NoOpUserManager() =>
        new(new NoOpUserStore(), null!, null!, null!, null!, null!, null!, null!,
            NullLogger<UserManager<User>>.Instance);

    private sealed class StubManagementService : IManagementContextService
    {
        public Task<Management?> GetCurrentManagementAsync(ManagementType? type = null) => Task.FromResult<Management?>(null);
        public void InvalidateCache() { }
    }

    private sealed class StubNotificationWriter : IMaintenanceNotificationWriter
    {
        public Task NotifyAssignmentAsync(int maintenanceId, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class NoOpUserStore : IUserStore<User>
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

    private sealed class EmptyTempDataProvider : ITempDataProvider
    {
        public IDictionary<string, object?>? LoadTempData(HttpContext context) => new Dictionary<string, object?>();
        public void SaveTempData(HttpContext context, IDictionary<string, object?>? values) { }
    }
}
