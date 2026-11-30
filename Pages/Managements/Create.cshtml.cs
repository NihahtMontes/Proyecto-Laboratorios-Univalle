using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using Proyecto_Laboratorios_Univalle.Data;
using Proyecto_Laboratorios_Univalle.Helpers;
using Proyecto_Laboratorios_Univalle.Models;
using Proyecto_Laboratorios_Univalle.Models.Enums;
using Proyecto_Laboratorios_Univalle.Services;
using System.ComponentModel.DataAnnotations;
using System.Data;

namespace Proyecto_Laboratorios_Univalle.Pages.Managements
{
    [Authorize(Roles = AuthorizationHelper.AdminRoles)]
    public class CreateModel : PageModel
    {
        private readonly ApplicationDbContext _context;
        private readonly UserManager<User> _userManager;
        private readonly IManagementContextService _managementContext;
        private readonly IManagementActivationService _managementActivation;
        private readonly ILogger<CreateModel> _logger;

        public CreateModel(
            ApplicationDbContext context,
            UserManager<User> userManager,
            IManagementContextService managementContext,
            IManagementActivationService managementActivation,
            ILogger<CreateModel> logger)
        {
            _context = context;
            _userManager = userManager;
            _managementContext = managementContext;
            _managementActivation = managementActivation;
            _logger = logger;
        }

        [BindProperty]
        public ManagementInputModel Input { get; set; } = new();

        public SelectList FacultyList { get; set; } = default!;

        public IActionResult OnGet(string? type = null)
        {
            Input.Year = BoliviaTime.Now.Year;

            if (!string.IsNullOrEmpty(type) &&
                Enum.TryParse<ManagementType>(type, ignoreCase: true, out var typeEnum) &&
                Enum.IsDefined(typeof(ManagementType), typeEnum))
            {
                // Gestiones históricas (Type == PorConfirmar) son de solo consulta: defensa del servidor
                // aunque el select (FormSelectList) lo excluye. Redirigir al índice con error.
                if (typeEnum == ManagementType.PorConfirmar)
                {
                    TempData.Error("Las gestiones históricas importadas son de solo consulta; no se permite crear con tipo 'Por confirmar'.");
                    return RedirectToPage("./Index", new { Type = ManagementType.Preventive.ToString() });
                }

                Input.Type = typeEnum;
            }

            // Preventiva y correctiva son semestrales: ambas usan el semestre en curso (1 o 2).
            Input.Semester = BoliviaTime.Now.Month <= 6 ? 1 : 2;

            LoadFaculties();
            return Page();
        }

        /// <summary>Gestión Activa del mismo tipo que se cerrará si esta se crea Activa (confirmación SweetAlert, H-003).</summary>
        public string? ActiveSameTypeCode { get; set; }

        private void LoadFaculties()
        {
            FacultyList = new SelectList(
                _context.Faculties.Where(f => f.Status == GeneralStatus.Activo).OrderBy(f => f.Name),
                "Id", "Name", Input.FacultyId);
            ActiveSameTypeCode = _context.Managements.AsNoTracking()
                .Where(m => m.Status == ManagementStatus.Active && m.Type == Input.Type)
                .Select(m => m.Code)
                .FirstOrDefault();
        }

        public class ManagementInputModel
        {
            [Required(ErrorMessage = "El año es obligatorio")]
            [Range(2000, 2100, ErrorMessage = "Año fuera de rango permitido")]
            [Display(Name = "Año")]
            public int Year { get; set; }

            [Required(ErrorMessage = "El semestre es obligatorio")]
            [Range(1, 2, ErrorMessage = "La gestión debe usar el semestre 1 o 2.")]
            [Display(Name = "Semestre")]
            public int Semester { get; set; }

            [Display(Name = "Descripción general")]
            [StringLength(1000)]
            public string? Description { get; set; }

            [Display(Name = "Fecha de Inicio")]
            [DataType(DataType.Date)]
            public DateTime? StartDate { get; set; }

            [Display(Name = "Fecha límite planificada")]
            [DataType(DataType.Date)]
            public DateTime? PlannedEndDate { get; set; }

            [Required]
            [Display(Name = "Estado Inicial")]
            public ManagementStatus Status { get; set; } = ManagementStatus.Active;

            [Required]
            [Display(Name = "Tipo de gestión")]
            public ManagementType Type { get; set; } = ManagementType.Preventive;

            [Display(Name = "Facultad Asociada")]
            public int? FacultyId { get; set; }
        }

        public async Task<IActionResult> OnPostAsync()
        {
            if (!Enum.IsDefined(typeof(ManagementType), Input.Type))
                ModelState.AddModelError("Input.Type", "Seleccione un tipo de gestión válido.");

            // Gestiones históricas (Type == PorConfirmar) son de solo consulta: defensa del servidor
            // aunque el select (FormSelectList) ya lo excluye en la UI.
            if (Input.Type == ManagementType.PorConfirmar)
                ModelState.AddModelError("Input.Type", "Las gestiones históricas importadas son de solo consulta; no se permite crear con tipo 'Por confirmar'.");

            if (!Enum.IsDefined(typeof(ManagementStatus), Input.Status) ||
                Input.Status == ManagementStatus.Deleted)
            {
                ModelState.AddModelError("Input.Status", "Seleccione un estado inicial válido.");
            }

            // Preventiva y correctiva son semestrales: ambas exigen semestre 1 o 2 (código CORR-AAAA-S).
            if (Input.Semester is < 1 or > 2)
            {
                ModelState.AddModelError("Input.Semester", "La gestión debe usar el semestre 1 o 2.");
            }

            if (Input.StartDate.HasValue && Input.PlannedEndDate.HasValue &&
                Input.PlannedEndDate.Value.Date < Input.StartDate.Value.Date)
            {
                ModelState.AddModelError("Input.PlannedEndDate",
                    "La fecha de cierre planificada no puede ser anterior a la fecha de inicio.");
            }

            if (Input.FacultyId.HasValue)
            {
                var facultyExists = await _context.Faculties.AnyAsync(faculty =>
                    faculty.Id == Input.FacultyId.Value && faculty.Status == GeneralStatus.Activo);
                if (!facultyExists)
                    ModelState.AddModelError("Input.FacultyId", "La facultad seleccionada no está disponible.");
            }

            if (!ModelState.IsValid)
            {
                LoadFaculties();
                return Page();
            }

            if (Input.Year > BoliviaTime.Now.Year + 1)
            {
                ModelState.AddModelError("Input.Year", "No se puede registrar una gestión para un año tan lejano en el futuro.");
                LoadFaculties();
                return Page();
            }

            try
            {
                await using var transaction = await _context.Database.BeginTransactionAsync(IsolationLevel.Serializable);

                var code = BuildManagementCode(Input.Type, Input.Year, Input.Semester);
                var exists = await _context.Managements.AnyAsync(m =>
                    m.Year == Input.Year &&
                    m.Semester == Input.Semester &&
                    m.Type == Input.Type &&
                    m.Status != ManagementStatus.Deleted);

                if (exists)
                {
                    ModelState.AddModelError(string.Empty, $"Ya existe una gestión registrada para {code}.");
                    LoadFaculties();
                    return Page();
                }

                var currentUser = await _userManager.GetUserAsync(User);
                var management = new Management
                {
                    Year = Input.Year,
                    Semester = Input.Semester,
                    Code = code,
                    Description = Input.Description?.Clean(),
                    StartDate = Input.StartDate,
                    PlannedEndDate = Input.PlannedEndDate,
                    Status = Input.Status,
                    Type = Input.Type,
                    FacultyId = Input.FacultyId,
                    Responsible = currentUser?.FullName ?? User.Identity?.Name ?? "Sistema",
                    CreatedById = currentUser?.Id,
                    CreatedDate = DateTime.UtcNow
                };

                _context.Managements.Add(management);

                var closedCount = 0;
                if (management.Status == ManagementStatus.Active)
                {
                    var activationResult = await _managementActivation.ActivateAsync(management);
                    closedCount = activationResult.ClosedCount;
                }

                await _context.SaveChangesAsync();
                await transaction.CommitAsync();
                _managementContext.InvalidateCache();

                var handoffMessage = closedCount > 0
                    ? $" Se cerró {closedCount} gestión activa anterior del mismo tipo."
                    : string.Empty;

                if (Input.Type == ManagementType.Preventive)
                {
                    TempData.Success($"La gestión {code} ha sido creada correctamente.{handoffMessage} Seleccione manualmente los activos que participarán en este mantenimiento preventivo.");
                    return RedirectToPage("./PlanAssets", new { id = management.Id });
                }

                TempData.Success($"La gestión correctiva {code} ha sido creada correctamente. Puede convivir con la gestión preventiva activa del semestre y está lista para recibir fallas.{handoffMessage}");
                return RedirectToPage("./Index", new { type = Input.Type.ToString() });
            }
            catch (DbUpdateException ex) when (ex.InnerException is Microsoft.Data.SqlClient.SqlException { Number: 2601 or 2627 } sqlError)
            {
                // Antes cualquier violación de unicidad terminaba en el mensaje genérico, sin decir qué choca.
                _logger.LogWarning(ex, "Unicidad al crear gestion {ManagementType} {Year}-{Semester}", Input.Type, Input.Year, Input.Semester);
                var attemptedCode = BuildManagementCode(Input.Type, Input.Year, Input.Semester);
                ModelState.AddModelError(string.Empty,
                    sqlError.Message.Contains("IX_Managements_Code", StringComparison.OrdinalIgnoreCase)
                        ? $"Ya existe una gestión con el código {attemptedCode}. Las gestiones importadas como «Por confirmar» ocupan los códigos AAAA-S: elija otro año o semestre."
                        : $"Ya hay otra gestión {TypeName()} activa. Ciérrela o déjela inactiva antes de activar otra del mismo tipo.");
                LoadFaculties();
                return Page();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error al crear gestion {ManagementType} {Year}-{Semester}", Input.Type, Input.Year, Input.Semester);
                ModelState.AddModelError(string.Empty,
                    "No se pudo crear la gestión. Intente nuevamente o contacte al administrador.");
                LoadFaculties();
                return Page();
            }
        }

        private static string BuildManagementCode(ManagementType type, int year, int semester)
        {
            return type == ManagementType.Corrective
                ? $"CORR-{year}-{semester}"
                : $"{year}-{semester}";
        }

        /// <summary>Nombre visible del tipo para mensajes (índice IX_Managements_Type_Status: una activa por tipo).</summary>
        private string TypeName() => Input.Type == ManagementType.Corrective ? "Correctiva" : "Preventiva";
    }
}
