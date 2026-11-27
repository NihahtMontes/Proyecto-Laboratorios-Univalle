using Proyecto_Laboratorios_Univalle.Helpers;
using Xunit;

namespace Laboratorios.Tests;

public class BolivianIdentityTests
{
    [Theory]
    [InlineData("12345")]
    [InlineData("1234567")]
    [InlineData("12345678")]
    [InlineData("1234567-1A")]
    [InlineData("1234567-1a")]
    public void Cedula_valida(string value) => Assert.True(BolivianIdentity.IsValidCi(value));

    [Theory]
    [InlineData("")]
    [InlineData("1234")]
    [InlineData("123456789")]
    [InlineData("0123456")]
    [InlineData("QA0001")]
    [InlineData("QA-SUPER-1")]
    [InlineData("1234567-A1")]
    [InlineData("12 3456")]
    public void Cedula_invalida(string value) => Assert.False(BolivianIdentity.IsValidCi(value));

    [Theory]
    [InlineData("70000001")]
    [InlineData("60012345")]
    [InlineData("44251234")]
    [InlineData("22123456")]
    [InlineData("33123456")]
    [InlineData("+59170000001")]
    [InlineData("591 70000001")]
    [InlineData("+591-70000001")]
    // Extranjeros (decisión del usuario: se aceptan con «+» y código de país)
    [InlineData("+54 70000001")]
    [InlineData("+56 9 1234 5678")]
    [InlineData("+56912345678")]
    [InlineData("+55 11 91234 5678")]
    [InlineData("+55 (11) 91234-5678")]
    [InlineData("+51 912 345 678")]
    [InlineData("+54 9 11 1234 5678")]
    [InlineData("+1 202 555 0123")]
    public void Telefono_valido(string value) => Assert.True(BolivianIdentity.IsValidPhone(value));

    [Theory]
    [InlineData("")]
    [InlineData("7000000")]
    [InlineData("700000001")]
    [InlineData("50000001")]
    [InlineData("80000001")]
    [InlineData("abc")]
    [InlineData("+56 9 1234 567")]   // Chile: le falta un dígito
    [InlineData("+56 8 1234 5678")]  // Chile móvil empieza en 9
    [InlineData("+51 812 345 678")]  // Perú móvil empieza en 9
    [InlineData("+55 11 1234")]      // Brasil: le faltan los 8 o 9 dígitos
    [InlineData("56912345678")]      // sin «+» no es extranjero ni boliviano
    [InlineData("+591 50000001")]    // Bolivia: el 5 no es celular ni fijo válido
    [InlineData("+0 1234567")]       // código de país que empieza en 0
    public void Telefono_invalido(string value) => Assert.False(BolivianIdentity.IsValidPhone(value));

    [Theory]
    [InlineData("71234567")]
    [InlineData("60012345")]
    [InlineData("+591 60000001")]
    [InlineData("+56 9 1234 5678")]
    public void Movil_valido(string value) => Assert.True(BolivianIdentity.IsValidMobile(value));

    [Theory]
    [InlineData("")]
    [InlineData("22123456")]
    [InlineData("44251234")]
    [InlineData("+591 22123456")]
    [InlineData("+55 11 1234")]
    public void Movil_invalido(string value) => Assert.False(BolivianIdentity.IsValidMobile(value));

    [Theory]
    [InlineData("+591 70000001", "70000001")]
    [InlineData(" 70000001 ", "70000001")]
    [InlineData("  ", null)]
    [InlineData(null, null)]
    [InlineData("+56 9 1234 5678", "+56912345678")]
    [InlineData("+55 (11) 91234-5678", "+5511912345678")]
    public void Telefono_se_guarda_con_ocho_digitos(string? value, string? expected) =>
        Assert.Equal(expected, BolivianIdentity.NormalizePhone(value));
}
