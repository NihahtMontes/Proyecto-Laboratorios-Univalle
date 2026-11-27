using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Proyecto_Laboratorios_Univalle.Data;
using Proyecto_Laboratorios_Univalle.Models;
using Proyecto_Laboratorios_Univalle.Helpers;
using Proyecto_Laboratorios_Univalle.Services;
using Proyecto_Laboratorios_Univalle.Services.Reporting;
using QuestPDF.Infrastructure;
using OfficeOpenXml;

QuestPDF.Settings.License = LicenseType.Community;

var builder = WebApplication.CreateBuilder(args);

builder.Logging.ClearProviders();
builder.Logging.AddConsole();
builder.Logging.AddDebug();

var dataProtectionKeysPath = Path.Combine(builder.Environment.ContentRootPath, "DataProtectionKeys");
Directory.CreateDirectory(dataProtectionKeysPath);

builder.Services.AddDataProtection()
    .PersistKeysToFileSystem(new DirectoryInfo(dataProtectionKeysPath))
    .SetApplicationName("ProyectoLaboratoriosUnivalle");

// Add services to the container.
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");
if (string.IsNullOrWhiteSpace(connectionString))
{
    throw new InvalidOperationException(
        "No se configuró ConnectionStrings:DefaultConnection. Use User Secrets en desarrollo o variables de entorno en despliegue.");
}

builder.Services.AddDbContext<ApplicationDbContext>(options =>
    options.UseSqlServer(connectionString, sqlServerOptions =>
    {
        sqlServerOptions.UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery);
        sqlServerOptions.CommandTimeout(120);
    })
    .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking));

builder.Services.AddIdentity<User, IdentityRole<int>>(options => {
    options.SignIn.RequireConfirmedAccount = false;
    options.User.RequireUniqueEmail = true;
    options.Password.RequireDigit = true;
    options.Password.RequireLowercase = true;
    options.Password.RequireNonAlphanumeric = true;
    options.Password.RequireUppercase = true;
    options.Password.RequiredLength = 12;
    options.Password.RequiredUniqueChars = 4;
    options.Lockout.AllowedForNewUsers = true;
    options.Lockout.MaxFailedAccessAttempts = 5;
    options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
})
.AddEntityFrameworkStores<ApplicationDbContext>()
.AddErrorDescriber<SpanishIdentityErrorDescriber>()
.AddDefaultTokenProviders();

var cookieSecurePolicy = builder.Environment.IsDevelopment()
    ? CookieSecurePolicy.SameAsRequest
    : CookieSecurePolicy.Always;

builder.Services.Configure<CookiePolicyOptions>(options =>
{
    options.CheckConsentNeeded = context => false;
    options.MinimumSameSitePolicy = SameSiteMode.Lax;
    options.Secure = cookieSecurePolicy;
});

builder.Services.ConfigureApplicationCookie(options =>
{
    options.Cookie.Name = ".ProyectoUnivalle.Auth.vUniversal";
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.Cookie.SecurePolicy = cookieSecurePolicy;
    options.LoginPath = "/Login";
    options.AccessDeniedPath = "/AccesoDenegado";
    options.SlidingExpiration = true;
    options.ExpireTimeSpan = TimeSpan.FromHours(8);
});

builder.Services.Configure<SecurityStampValidatorOptions>(options =>
{
    options.ValidationInterval = TimeSpan.FromMinutes(5);
});

builder.Services.AddAntiforgery(options =>
{
    options.Cookie.Name = ".ProyectoUnivalle.Antiforgery.vUniversal";
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.Cookie.SecurePolicy = cookieSecurePolicy;
    options.HeaderName = "RequestVerificationToken";
});

// AÑADIDO: Configuración de Sesiones para el Wizard (Módulo TX-1)
builder.Services.AddDistributedMemoryCache();
builder.Services.AddMemoryCache();
builder.Services.AddSession(options =>
{
    options.IdleTimeout = TimeSpan.FromHours(4);
    options.Cookie.HttpOnly = true;
    options.Cookie.IsEssential = true;
    options.Cookie.Name = ".ProyectoUnivalle.WizardSession";
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.Cookie.SecurePolicy = cookieSecurePolicy;
});

builder.Services.AddScoped<IUserClaimsPrincipalFactory<User>, UserClaimsPrincipalFactory>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentUserService, CurrentUserService>();
builder.Services.AddScoped<IVerificationReportService, VerificationReportService>();
builder.Services.AddScoped<IReportService, ReportService>();
builder.Services.AddScoped<IL3FormBuilder, L3FormBuilder>();
builder.Services.AddScoped<IDashboardReadService, DashboardReadService>();
builder.Services.AddScoped<IManagementContextService, ManagementContextService>();
builder.Services.AddScoped<IManagementActivationService, ManagementActivationService>();
builder.Services.AddScoped<IAcademicManagementService, AcademicManagementService>();
builder.Services.AddScoped<IAcademicCalendarService, AcademicCalendarService>();
builder.Services.AddScoped<ILaboratoryGridService, LaboratoryGridService>();
builder.Services.AddScoped<Proyecto_Laboratorios_Univalle.Services.Occupancy.IOccupancySource, Proyecto_Laboratorios_Univalle.Services.Occupancy.PlanningOccupancySource>();
builder.Services.AddScoped<Proyecto_Laboratorios_Univalle.Services.Occupancy.IOccupancySource, Proyecto_Laboratorios_Univalle.Services.Occupancy.FreePracticeSlotOccupancySource>();
builder.Services.AddScoped<Proyecto_Laboratorios_Univalle.Services.StudentPractice.StudentPracticeService>();
builder.Services.AddScoped<Proyecto_Laboratorios_Univalle.Services.Occupancy.IOccupancyService, Proyecto_Laboratorios_Univalle.Services.Occupancy.OccupancyService>();
builder.Services.AddScoped<Proyecto_Laboratorios_Univalle.Services.Occupancy.ILabWeekOccupancyService, Proyecto_Laboratorios_Univalle.Services.Occupancy.LabWeekOccupancyService>();
builder.Services.AddScoped<IGroupScheduleService, GroupScheduleService>();
builder.Services.AddScoped<ICourseGroupPurgeService, CourseGroupPurgeService>();
builder.Services.AddScoped<IStudentGroupService, StudentGroupService>();
builder.Services.AddScoped<ISlotValidationService, SlotValidationService>();
builder.Services.AddScoped<IPlanningLock, SqlServerPlanningLock>();
builder.Services.AddScoped<IReschedulingService, ReschedulingService>();
builder.Services.AddScoped<Proyecto_Laboratorios_Univalle.Services.PlanningImport.IPlanningImportService, Proyecto_Laboratorios_Univalle.Services.PlanningImport.PlanningImportService>();
builder.Services.AddScoped<Proyecto_Laboratorios_Univalle.Services.PlanningImport.IGeneratorSetupService, Proyecto_Laboratorios_Univalle.Services.PlanningImport.GeneratorSetupService>();
builder.Services.AddScoped<Proyecto_Laboratorios_Univalle.Services.ManagementPlans.IManagementPlanBackfillService, Proyecto_Laboratorios_Univalle.Services.ManagementPlans.ManagementPlanBackfillService>();
builder.Services.AddScoped<IDayRecoveryService, DayRecoveryService>();
builder.Services.AddScoped<RequirementPickerService>();
builder.Services.AddScoped<IL3CircuitService, L3CircuitService>();
builder.Services.Configure<Proyecto_Laboratorios_Univalle.Services.TeacherRequests.TeacherRequestOptions>(
    builder.Configuration.GetSection(Proyecto_Laboratorios_Univalle.Services.TeacherRequests.TeacherRequestOptions.Section));
builder.Services.AddScoped<Proyecto_Laboratorios_Univalle.Services.TeacherRequests.ITeacherRequestService, Proyecto_Laboratorios_Univalle.Services.TeacherRequests.TeacherRequestService>();
builder.Services.AddScoped<SidebarCountsService>();
builder.Services.AddScoped<IArticleAvailabilityService, ArticleAvailabilityService>();
builder.Services.AddScoped<IConflictGridService, ConflictGridService>();
builder.Services.AddScoped<IConflictResolutionService, ConflictResolutionService>();
builder.Services.AddScoped<IMaterialAllocationService, MaterialAllocationService>();
builder.Services.AddScoped<Proyecto_Laboratorios_Univalle.Services.Notifications.INotificationAlertService, Proyecto_Laboratorios_Univalle.Services.Notifications.NotificationAlertService>();
builder.Services.AddScoped<Proyecto_Laboratorios_Univalle.Services.Inicio.IInicioPanelService, Proyecto_Laboratorios_Univalle.Services.Inicio.InicioPanelService>();
builder.Services.AddScoped<Proyecto_Laboratorios_Univalle.Services.Notifications.IMaintenanceNotificationWriter, Proyecto_Laboratorios_Univalle.Services.Notifications.MaintenanceNotificationWriter>();
builder.Services.AddScoped<IEquipmentStateHistoryService, EquipmentStateHistoryService>();
builder.Services.AddScoped<IManagementPlanExclusionService, ManagementPlanExclusionService>();
builder.Services.AddScoped<IEquipmentClassificationDecisionService, EquipmentClassificationDecisionService>();
builder.Services.AddScoped<ICatalogClassificationBatchService, CatalogClassificationBatchService>();
builder.Services.AddScoped<DatabaseErrorHandler>();

builder.Services.AddAuthorization(options =>
{
    options.FallbackPolicy = new AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .Build();
});

ExcelPackage.LicenseContext = LicenseContext.NonCommercial;
builder.WebHost.UseSetting("BrowserLink:Enabled", "false");

builder.Services.AddControllers();
// Decimales con punto o coma (los input number envían punto; la cultura del servidor usa coma).
builder.Services.Configure<Microsoft.AspNetCore.Mvc.MvcOptions>(options =>
    options.ModelBinderProviders.Insert(0, new FlexibleDecimalModelBinderProvider()));
// Mensajes de enlace de modelo en español (antes: "The value '' is invalid." / "The value 'abc' is not valid for X.").
builder.Services.Configure<Microsoft.AspNetCore.Mvc.MvcOptions>(options =>
{
    var messages = options.ModelBindingMessageProvider;
    messages.SetValueIsInvalidAccessor(value => string.IsNullOrEmpty(value) ? "Seleccione un valor válido." : $"El valor '{value}' no es válido.");
    messages.SetAttemptedValueIsInvalidAccessor((value, field) => string.IsNullOrEmpty(value) ? $"Seleccione un valor válido para {field}." : $"El valor '{value}' no es válido para {field}.");
    messages.SetMissingBindRequiredValueAccessor(field => $"Falta un valor para {field}.");
    messages.SetMissingKeyOrValueAccessor(() => "Se requiere un valor.");
    messages.SetMissingRequestBodyRequiredValueAccessor(() => "Se requiere el cuerpo de la solicitud.");
    messages.SetValueMustNotBeNullAccessor(value => "Este campo es obligatorio.");
    messages.SetUnknownValueIsInvalidAccessor(field => $"El valor proporcionado no es válido para {field}.");
    messages.SetNonPropertyUnknownValueIsInvalidAccessor(() => "El valor proporcionado no es válido.");
    messages.SetNonPropertyAttemptedValueIsInvalidAccessor(value => $"El valor '{value}' no es válido.");
    messages.SetValueMustBeANumberAccessor(field => $"El valor de {field} debe ser un número.");
    messages.SetNonPropertyValueMustBeANumberAccessor(() => "El valor debe ser un número.");
    // Mensajes de DataAnnotations en español cuando el atributo no declara ErrorMessage (antes: "The field X must be...").
    options.ModelMetadataDetailsProviders.Add(new SpanishValidationMetadataProvider());
});
builder.Services.AddRazorPages(options =>
{
    options.Conventions.AuthorizeFolder("/");
    options.Conventions.AllowAnonymousToPage("/Login");
    // Inicio de la gestión (Admin, SuperAdmin, Supervisor): la página de inventario hace de portada.
    options.Conventions.AddPageRoute("/AssetView/Index", "Inicio");
    options.Conventions.AddPageRoute("/Requests/Details", "Requests/Details/{id:int}");
    options.Conventions.AddPageRoute("/Requests/Details", "Requests/Details/{id:int}/{*extra}");
    options.Conventions.AddPageRoute("/Maintenances/Details", "Maintenances/Details/{id:int}");
    options.Conventions.AddPageRoute("/Maintenances/Details", "Maintenances/Details/{id:int}/{*extra}");
});

// ==============================================================
var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
}

app.UseExceptionHandler("/Error");
app.UseHttpsRedirection();

app.Use(async (context, next) =>
{
    context.Response.OnStarting(() =>
    {
        context.Response.Headers["X-Content-Type-Options"] = "nosniff";
        context.Response.Headers["X-Frame-Options"] = "DENY";
        context.Response.Headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
        context.Response.Headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
        return Task.CompletedTask;
    });

    await next();
});

app.UseStaticFiles();
app.UseSession();
app.UseRouting();

// SE ELIMINÓ LA DUPLICACIÓN DE CÓDIGO (Tenías StaticFiles, Session y Routing declarados dos veces)

app.UseCookiePolicy();
app.UseAuthentication();
// El rol de cierre de prácticas solo ve su módulo (Cierre, L-3, L-5); antes de la autorización para redirigir siempre a /Cierre.
app.UsePracticeClosureScope();
app.UseTeacherScope();
app.UseStudentScope();
app.UseAuthorization();

app.MapRazorPages();
app.MapControllers();

// INICIALIZACIÓN Y SEMILLA DE BASE DE DATOS
using (var scope = app.Services.CreateScope())
{
    var services = scope.ServiceProvider;
    try
    {
        var db = services.GetRequiredService<ApplicationDbContext>();
        var config = services.GetRequiredService<IConfiguration>();
        bool autoMigrate = config.GetValue<bool>("Database:AutoMigrate", false);
        bool runSeed = config.GetValue<bool>("Database:RunSeed", false);

        if (autoMigrate)
        {
            if (!app.Environment.IsDevelopment())
            {
                throw new InvalidOperationException(
                    "La aplicacion automatica de migraciones solo puede habilitarse en Development.");
            }

            Console.WriteLine(">>> APLICANDO MIGRACIONES DE EF <<<");
            await db.Database.MigrateAsync();
        }
        else
        {
            Console.WriteLine(">>> AUTO-MIGRATE DESACTIVADO: Saltando migraciones de EF <<<");
        }

        if (runSeed)
        {
            if (!app.Environment.IsDevelopment())
            {
                throw new InvalidOperationException("La semilla de demostración solo puede ejecutarse en Development.");
            }

            Console.WriteLine(">>> INICIANDO SEMILLA DE BASE DE DATOS <<<");
            await DbInitializer.SeedAsync(services);
            Console.WriteLine(">>> SEMILLA DE BASE DE DATOS COMPLETADA CON ÉXITO <<<");
        }
        else
        {
            Console.WriteLine(">>> RUN-SEED DESACTIVADO: Saltando semilla de base de datos <<<");
        }
    }
    catch (Exception ex)
    {
        var logger = services.GetRequiredService<ILogger<Program>>();
        logger.LogError(ex, "Ocurrió un error al aplicar migraciones o sembrar la base de datos.");
        throw;
    }
}

app.Run();
