using System.ComponentModel.DataAnnotations;
using System.Reflection;
using Proyecto_Laboratorios_Univalle.Helpers;
using Xunit;

namespace Laboratorios.Tests;

/// <summary>
/// Patrones de texto de FieldRules (Name/OrgName/UserName): la misma constante valida en el
/// servidor (RegularExpressionAttribute) y en el cliente (data-val-regex → jQuery Validate),
/// así que debe compilar igual en .NET y en JavaScript.
/// </summary>
public class FieldRulesTests
{
    // ───────────────── Patrón de nombres ─────────────────

    [Theory]
    [InlineData("María José")]
    [InlineData("O'Brien")]
    [InlineData("O’Brien")]
    [InlineData("Pérez-Ríos")]
    [InlineData("Ma.")]
    [InlineData("Zoë Müller")]
    public void Nombre_valido(string value) => Assert.Matches(FieldRules.NamePattern, value);

    [Theory]
    [InlineData("Juan2")]
    [InlineData(" Juan")]   // empieza con espacio
    [InlineData("juan@")]
    public void Nombre_invalido(string value) => Assert.DoesNotMatch(FieldRules.NamePattern, value);

    // ───────────────── Patrón de razón social ─────────────────

    [Theory]
    [InlineData("Distribuidora Pérez S.R.L.")]
    [InlineData("Ing. ever / cormaq")]
    [InlineData("Paola peña")]
    public void Razon_social_valida(string value) => Assert.Matches(FieldRules.OrgNamePattern, value);

    [Theory]
    [InlineData("#Taller")]
    public void Razon_social_invalida(string value) => Assert.DoesNotMatch(FieldRules.OrgNamePattern, value);

    // ───────────────── Patrón de nombre de usuario ─────────────────

    [Theory]
    [InlineData("jperez")]
    [InlineData("j.perez_2")]
    public void Usuario_valido(string value) => Assert.Matches(FieldRules.UserNamePattern, value);

    [Theory]
    [InlineData("j perez")]
    [InlineData("jpérez")]
    public void Usuario_invalido(string value) => Assert.DoesNotMatch(FieldRules.UserNamePattern, value);

    // ───────────────── Los InputModel usan las constantes (por reflexión) ─────────────────

    [Fact]
    public void UsersCreate_UsaLosPatronesDeFieldRules()
    {
        var input = typeof(Proyecto_Laboratorios_Univalle.Pages.Users.CreateModel.InputModel);
        UsaPatron(input, "FirstName", FieldRules.NamePattern, FieldRules.NameError);
        UsaPatron(input, "LastName", FieldRules.NamePattern, FieldRules.NameError);
        UsaPatron(input, "SecondLastName", FieldRules.NamePattern, FieldRules.NameError);
        UsaPatron(input, "UserName", FieldRules.UserNamePattern, FieldRules.UserNameError);
    }

    [Fact]
    public void UsersEdit_UsaElPatronDeNombres()
    {
        var input = typeof(Proyecto_Laboratorios_Univalle.Pages.Users.EditModel.UserInputModel);
        UsaPatron(input, "FirstName", FieldRules.NamePattern, FieldRules.NameError);
        UsaPatron(input, "LastName", FieldRules.NamePattern, FieldRules.NameError);
        UsaPatron(input, "SecondLastName", FieldRules.NamePattern, FieldRules.NameError);
    }

    [Fact]
    public void PersonsCreate_UsaElPatronDeRazonSocial()
    {
        UsaPatron(typeof(Proyecto_Laboratorios_Univalle.Pages.Persons.CreateModel.InputModel),
            "Name", FieldRules.OrgNamePattern, FieldRules.OrgNameError);
    }

    [Fact]
    public void PersonsEdit_UsaElPatronDeRazonSocial()
    {
        UsaPatron(typeof(Proyecto_Laboratorios_Univalle.Pages.Persons.EditModel.EditInputModel),
            "Name", FieldRules.OrgNamePattern, FieldRules.OrgNameError);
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
