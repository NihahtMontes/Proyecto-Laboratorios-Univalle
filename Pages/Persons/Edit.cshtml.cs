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
    public class EditModel : PageModel
    {
        private readonly Proyecto_Laboratorios_Univalle.Data.ApplicationDbContext _context;
        private readonly UserManager<User> _userManager;
        private readonly ILogger<EditModel> _logger;

        public EditModel(
            Proyecto_Laboratorios_Univalle.Data.ApplicationDbContext context,
            UserManager<User> userManager,
            ILogger<EditModel> logger)
        {
            _context = context;
            _userManager = userManager;
            _logger = logger;
        }

        public class EditInputModel
        {
            public int Id { get; set; }
            public bool IsInternal { get; set; }

            [Required(ErrorMessage = "El nombre / razón social es obligatorio")]
            [StringLength(200)]
            [RegularExpression(FieldRules.OrgNamePattern, ErrorMessage = FieldRules.OrgNameError)]
            public string Name { get; set; } = string.Empty;

            [EmailAddress(ErrorMessage = "Email inválido")]
            [StringLength(100, ErrorMessage = "El correo no puede superar los 100 caracteres")]
            public string? Email { get; set; }

            [RegularExpression(BolivianIdentity.PhonePattern, ErrorMessage = BolivianIdentity.PersonPhoneError)]
            public string? PhoneNumber { get; set; }

            public GeneralStatus Status { get; set; }

            // Intern
            public GeneralStatus? InternStatus { get; set; }

            // Extern
            public bool IsEntity { get; set; }
            [StringLength(500, ErrorMessage = "La dirección no puede superar los 500 caracteres")]
            public string? Address { get; set; }
            public GeneralStatus? ExternStatus { get; set; }
        }

        [BindProperty]
        public EditInputModel Input { get; set; } = new();

        public Person Person { get; set; } = default!;

        public async Task<IActionResult> OnGetAsync(int? id)
        {
            if (id == null)
            {
                return NotFound();
            }

            var person = await _context.People
                .FirstOrDefaultAsync(m => m.Id == id);

            if (person == null)
            {
                return NotFound();
            }

            Person = person;
            Input = new EditInputModel
            {
                Id = person.Id,
                Name = person.FullName,
                Email = person.Email,
                PhoneNumber = person.PhoneNumber,
                Status = person.Status,
                IsInternal = person is Intern
            };

            if (person is Intern i)
            {
                Input.InternStatus = i.InternStatus;
            }
            else if (person is Extern e)
            {
                Input.IsEntity = e.IsEntity;
                Input.Address = e.Address;
                Input.ExternStatus = e.ExternStatus;
            }

            return Page();
        }

        public async Task<IActionResult> OnPostAsync()
        {
            var personToUpdate = await _context.People.AsTracking().FirstOrDefaultAsync(p => p.Id == Input.Id);
            if (personToUpdate == null) return NotFound();

            // F24: la baja lógica solo se hace desde la acción Eliminar (antes un POST manipulado ponía Eliminado).
            if (Input.Status == GeneralStatus.Eliminado)
            {
                ModelState.AddModelError("Input.Status", "El estado Eliminado solo se gestiona desde la opción Dar de Baja.");
            }

            // La dirección es obligatoria para externos (la regla existía solo en Create y en el atributo HTML).
            if (personToUpdate is Extern && string.IsNullOrWhiteSpace(Input.Address))
            {
                ModelState.AddModelError("Input.Address", "La dirección es obligatoria para externos.");
            }

            if (!ModelState.IsValid)
            {
                return await ShowFormAgainAsync();
            }

            // Update common fields
            personToUpdate.Email = Input.Email?.Trim().ToLower();
            personToUpdate.PhoneNumber = BolivianIdentity.NormalizePhone(Input.PhoneNumber);
            personToUpdate.Status = Input.Status;

            if (personToUpdate is Intern i)
            {
                i.Name = Input.Name.Clean();
                if (Input.InternStatus.HasValue) i.InternStatus = Input.InternStatus.Value;
            }
            else if (personToUpdate is Extern e)
            {
                e.Name = Input.Name.Clean();
                e.IsEntity = Input.IsEntity;
                e.Address = Input.Address ?? "";
                if (Input.ExternStatus.HasValue) e.ExternStatus = Input.ExternStatus.Value;
            }

            try
            {
                await _context.SaveChangesAsync();
                TempData.Success($"Datos de '{personToUpdate.FullName}' actualizados correctamente.");
                return RedirectToPage("./Index");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "No se pudo actualizar la persona {PersonId}.", Input.Id);
                TempData.Error("No se pudo actualizar la persona. Intente nuevamente.");
                return await ShowFormAgainAsync();
            }
        }

        /// <summary>Recarga <see cref="Person"/> desde la BD antes de volver a mostrar el formulario (la vista lo usa; antes daba un error 500).</summary>
        private async Task<IActionResult> ShowFormAgainAsync()
        {
            var person = await _context.People.FirstOrDefaultAsync(m => m.Id == Input.Id);
            if (person == null) return NotFound();
            Person = person;
            Input.IsInternal = person is Intern;
            return Page();
        }

        private bool PersonExists(int id)
        {
            return _context.People.Any(e => e.Id == id);
        }
    }
}
