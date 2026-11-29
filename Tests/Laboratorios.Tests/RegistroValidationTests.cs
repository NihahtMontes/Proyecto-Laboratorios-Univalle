using System.ComponentModel.DataAnnotations;
using System.Reflection;
using Proyecto_Laboratorios_Univalle.Helpers;
using Xunit;

namespace Laboratorios.Tests;

/// <summary>
/// Reglas del formulario de Registro (Entrega 3): el celular usa MobilePattern (Bolivia 6/7 o
/// extranjero con +), los nombres usan NamePattern de FieldRules y el grupo de estudiantes
/// limita 0–1000 con el mismo mensaje que StudentGroupService. Por reflexión se comprueba que
/// el cliente recibe la MISMA regla y el MISMO mensaje que valida el servidor.
/// </summary>
public class RegistroValidationTests
{
    // ───────────────── MobilePattern: celular de Bolivia o extranjero ─────────────────

    [Theory]
    [InlineData("71234567")]            // Bolivia, celular
    [InlineData("+591 61234567")]       // Bolivia con código de país
    [InlineData("+56 9 1234 5678")]     // Chile
    [InlineData("+55 11 91234 5678")]   // Brasil
    public void MobilePattern_acepta_celulares_validos(string value)
        => Assert.True(BolivianIdentity.IsValidMobile(value), $"«{value}» debe ser un celular válido.");

    [Theory]
    [InlineData("22123456")]            // Bolivia, fijo (empieza en 2)
    [InlineData("5123456")]             // 7 dígitos
    [InlineData("+56 8 1234 5678")]     // Chile, no empieza en 9
    public void MobilePattern_rechaza_celulares_invalidos(string value)
        => Assert.False(BolivianIdentity.IsValidMobile(value), $"«{value}» no debe ser un celular válido.");

    // ───────────────── Números int con [Range]: el aviso de vacío también en español ─────────────────

    // Un int sin [Required] propio recibe el implícito de ASP.NET («The X field is required.»),
    // que el componente muestra si el campo se vacía.
    [Theory]
    [InlineData(typeof(Proyecto_Laboratorios_Univalle.Pages.RegistroModel.InputModel), "Semester")]
    [InlineData(typeof(Proyecto_Laboratorios_Univalle.Pages.PracticaLibre.CuposModel.InputModel), "PeriodCount")]
    [InlineData(typeof(Proyecto_Laboratorios_Univalle.Pages.PracticaLibre.CuposModel.InputModel), "Capacity")]
    public void Numeros_con_range_tienen_required_en_espanol(Type model, string property)
    {
        var required = model.GetProperty(property)!.GetCustomAttribute<RequiredAttribute>();
        Assert.NotNull(required);
        Assert.False(string.IsNullOrWhiteSpace(required!.ErrorMessage));
        Assert.DoesNotContain("field is required", required.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    // ───────────────── Registro.InputModel usa las constantes (por reflexión) ─────────────────

    [Fact]
    public void Registro_UsaMobilePatternYLosPatronesDeNombres()
    {
        var input = typeof(Proyecto_Laboratorios_Univalle.Pages.RegistroModel.InputModel);
        UsaPatron(input, "Phone", BolivianIdentity.MobilePattern, BolivianIdentity.MobileError);
        UsaPatron(input, "FirstName", FieldRules.NamePattern, FieldRules.NameError);
        UsaPatron(input, "LastName", FieldRules.NamePattern, FieldRules.NameError);
        UsaPatron(input, "SecondLastName", FieldRules.NamePattern, FieldRules.NameError);
    }

    // ───────────────── StudentGroupForm.StudentCount: Range 0–1000 ─────────────────

    [Fact]
    public void StudentGroupForm_StudentCount_TieneRange0a1000()
    {
        var info = typeof(Proyecto_Laboratorios_Univalle.Pages.Catalogs.StudentGroups.StudentGroupFormInput)
            .GetProperty("StudentCount")
            ?? throw new InvalidOperationException("No existe StudentGroupFormInput.StudentCount.");

        var atributo = info.GetCustomAttributes(typeof(RangeAttribute), inherit: false)
            .Cast<RangeAttribute>()
            .Single();

        Assert.Equal(0, atributo.Minimum);
        Assert.Equal(1000, atributo.Maximum);
        Assert.Equal("El número de estudiantes debe estar entre 0 y 1000.", atributo.ErrorMessage);
    }

    // ───────────────── Helpers ─────────────────

    private static void UsaPatron(Type contenedor, string propiedad, string patron, string mensaje)
    {
        var info = contenedor.GetProperty(propiedad)
            ?? throw new InvalidOperationException($"No existe la propiedad {contenedor.Name}.{propiedad}.");

        var atributo = info.GetCustomAttributes(typeof(RegularExpressionAttribute), inherit: false)
            .Cast<RegularExpressionAttribute>()
            .Single();

        Assert.Equal(patron, atributo.Pattern);
        Assert.Equal(mensaje, atributo.ErrorMessage);
    }
}
