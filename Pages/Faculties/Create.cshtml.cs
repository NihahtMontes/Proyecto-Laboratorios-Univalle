using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Proyecto_Laboratorios_Univalle.Helpers;
using Proyecto_Laboratorios_Univalle.Models;
using Proyecto_Laboratorios_Univalle.Models.Enums;
using System.ComponentModel.DataAnnotations;

namespace Proyecto_Laboratorios_Univalle.Pages.Faculties
{
    [Authorize(Roles = AuthorizationHelper.AdminRoles)]
    public class CreateModel : PageModel
    {
        private readonly Proyecto_Laboratorios_Univalle.Data.ApplicationDbContext _context;
        private readonly UserManager<User> _userManager;

        public CreateModel(Proyecto_Laboratorios_Univalle.Data.ApplicationDbContext context, UserManager<User> userManager)
        {
            _context = context;
            _userManager = userManager;
        }

        public IActionResult OnGet()
        {
            return Page();
        }

        [BindProperty]
        public InputModel Input { get; set; } = new();

        public class InputModel
        {
            [Required(ErrorMessage = "El nombre de la facultad es obligatorio")]
            [Display(Name = "Nombre de la Facultad")]
            // F27: el largo de la columna Faculty.Name es 200 (Models/Faculty.cs); el cliente ya pedía 200.
            [StringLength(200, ErrorMessage = "El nombre no puede superar los 200 caracteres")]
            public string Name { get; set; } = string.Empty;

            [Display(Name = "Descripción")]
            [StringLength(500, ErrorMessage = "La descripción no puede superar los 500 caracteres")]
            public string? Description { get; set; }
        }

        public async Task<IActionResult> OnPostAsync()
        {
            if (!ModelState.IsValid)
            {
                return Page();
            }

            // Normalization
            var normalizedName = Input.Name.Clean().ToLower();

            // Duplicate Validation
            var exists = await _context.Faculties
                .AnyAsync(f => f.Name.Trim().ToLower() == normalizedName && 
                               f.Status != GeneralStatus.Eliminado);

            if (exists)
            {
                ModelState.AddModelError("Input.Name", "Ya existe una facultad con este nombre en el sistema institucional.");
                return Page();
            }

            // Entity Mapping
            var faculty = new Faculty
            {
                Name = Input.Name.Clean(),
                Code = null,
                Description = Input.Description?.Clean(),
                Status = GeneralStatus.Activo,
                CreatedDate = DateTime.UtcNow
            };

            // Set current auditor
            var currentUser = await _userManager.GetUserAsync(User);
            if (currentUser != null)
            {
                faculty.CreatedById = currentUser.Id;
            }

            _context.Faculties.Add(faculty);
            await _context.SaveWithCodeAsync(
                _context.Faculties.IgnoreQueryFilters().Select(x => (string?)x.Code),
                CatalogCodes.Faculty,
                code => faculty.Code = code);

            TempData.Success($"Unidad Académica '{faculty.Code}' ({faculty.Name}) registrada exitosamente.");
            return RedirectToPage("/Laboratories/Index", null, "faculties");
        }
    }
}
