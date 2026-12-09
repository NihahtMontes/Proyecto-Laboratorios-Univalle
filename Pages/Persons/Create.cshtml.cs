using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Proyecto_Laboratorios_Univalle.Helpers;
using Proyecto_Laboratorios_Univalle.Models;
using Proyecto_Laboratorios_Univalle.Models.Enums;

namespace Proyecto_Laboratorios_Univalle.Pages.Persons
{
    [Authorize(Roles = AuthorizationHelper.AdminRoles)]
    public class CreateModel : PageModel
    {
        private readonly Proyecto_Laboratorios_Univalle.Data.ApplicationDbContext _context;
        private readonly UserManager<User> _userManager;
        private readonly ILogger<CreateModel> _logger;

        public CreateModel(
            Proyecto_Laboratorios_Univalle.Data.ApplicationDbContext context,
            UserManager<User> userManager,
            ILogger<CreateModel> logger)
        {
            _context = context;
            _userManager = userManager;
            _logger = logger;
        }

        public IActionResult OnGet()
        {
            return Page();
        }

        public class InputModel
        {
            [Required(ErrorMessage = "El tipo de registro es obligatorio")]
            public bool IsInternal { get; set; }

            [Required(ErrorMessage = "El nombre / razón social es obligatorio")]
            [StringLength(200)]
            [RegularExpression(FieldRules.OrgNamePattern, ErrorMessage = FieldRules.OrgNameError)]
            public string Name { get; set; } = string.Empty;

            // F26: la entidad ya limita Email a 100 y Address (Extern) a 500; sin el tope aquí un POST
            // directo llegaba a la base y terminaba en error 500.
            [EmailAddress(ErrorMessage = "Email inválido")]
            [StringLength(100, ErrorMessage = "El correo no puede superar los 100 caracteres")]
            public string? Email { get; set; }

            [RegularExpression(BolivianIdentity.PhonePattern, ErrorMessage = BolivianIdentity.PersonPhoneError)]
            public string? PhoneNumber { get; set; }

            // Extern fields
            public bool IsEntity { get; set; }
            [StringLength(500, ErrorMessage = "La dirección no puede superar los 500 caracteres")]
            public string? Address { get; set; }
        }

        [BindProperty]
        public InputModel Input { get; set; } = new();

        public async Task<IActionResult> OnPostAsync()
        {
            if (!ModelState.IsValid)
            {
                return Page();
            }

            Person newPerson;

            if (Input.IsInternal)
            {
                newPerson = new Intern
                {
                    Name = Input.Name.Clean(),
                    InternStatus = GeneralStatus.Activo
                };
            }
            else
            {
                if (string.IsNullOrWhiteSpace(Input.Address))
                {
                    ModelState.AddModelError("Input.Address", "La dirección es obligatoria para externos.");
                    return Page();
                }

                newPerson = new Extern
                {
                    Name = Input.Name.Clean(),
                    Address = Input.Address.Trim(),
                    IsEntity = Input.IsEntity,
                    ExternStatus = GeneralStatus.Activo
                };
            }

            // Common fields
            newPerson.Email = Input.Email?.Trim().ToLower();
            newPerson.PhoneNumber = BolivianIdentity.NormalizePhone(Input.PhoneNumber);
            newPerson.Status = GeneralStatus.Activo;

            try
            {
                _context.People.Add(newPerson);
                await _context.SaveChangesAsync();
                TempData.Success($"Registro de '{newPerson.FullName}' completado exitosamente.");
                return RedirectToPage("./Index");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "No se pudo registrar la persona.");
                TempData.Error("No se pudo registrar la persona. Intente nuevamente.");
                return Page();
            }
        }
    }
}
