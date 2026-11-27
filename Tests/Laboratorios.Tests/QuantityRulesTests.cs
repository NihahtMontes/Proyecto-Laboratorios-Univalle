using Proyecto_Laboratorios_Univalle.Helpers;

namespace Laboratorios.Tests;

/// <summary>
/// Regla de cantidades: Pieza/Juego/Paquete/Rollo (y cualquier unidad desconocida) se cuentan por enteros;
/// solo las unidades de medida (Metro, Kg, Litro…) admiten decimales. Ver también wwwroot/js/qty-step.js.
/// </summary>
public class QuantityRulesTests
{
    // ───────────────────────────── IsWholeUnit ─────────────────────────────

    [Theory]
    [InlineData("Pieza", true)]
    [InlineData("Juego", true)]
    [InlineData("Paquete", true)]
    [InlineData("Rollo", true)]
    [InlineData("UNIDAD", true)]
    [InlineData(null, true)]          // sin unidad se asume conteo por unidades
    [InlineData("", true)]
    [InlineData("   ", true)]
    [InlineData("Piezas", true)]
    [InlineData("METRO", false)]
    [InlineData("Metros", false)]
    [InlineData("M", false)]
    [InlineData("mts", false)]
    [InlineData("Kg", false)]
    [InlineData("KILOGRAMO", false)]
    [InlineData("gramo", false)]
    [InlineData("LITRO", false)]
    [InlineData("Mililitro", false)]
    [InlineData("Libra", false)]
    [InlineData("Onza", false)]
    public void IsWholeUnit_DistingueConteoDeMedida(string? unit, bool expected)
    {
        Assert.Equal(expected, QuantityRules.IsWholeUnit(unit));
    }

    [Fact]
    public void IsWholeUnit_IgnoraAcentosEspaciosYPuntos()
    {
        // Acentos, espacios y puntos se normalizan antes de comparar: siguen reconociendo la unidad de medida.
        Assert.False(QuantityRules.IsWholeUnit("  M e t.r.o "));  // ruidoso pero sigue siendo Metro → medida
        Assert.False(QuantityRules.IsWholeUnit("kílo"));          // acento + minúscula → medida
        Assert.False(QuantityRules.IsWholeUnit("Li.Tr.o"));       // con puntos → medida
        Assert.True(QuantityRules.IsWholeUnit("P I E Z A"));      // con espacios → entera
        Assert.True(QuantityRules.IsWholeUnit("Juego."));         // con punto → entera
    }

    // ───────────────────────────── Step ─────────────────────────────

    [Theory]
    [InlineData("Pieza", "1")]
    [InlineData("Juego", "1")]
    [InlineData(null, "1")]
    [InlineData("Metro", "any")]
    [InlineData("MTS", "any")]
    public void Step_DevuelveUnoEnterosYAnyMedida(string? unit, string expected)
    {
        Assert.Equal(expected, QuantityRules.Step(unit));
    }

    // ───────────────────────────── Validate ─────────────────────────────

    [Fact]
    public void Validate_Entera_Acepta2YRechaza2_5Y0_5()
    {
        Assert.Null(QuantityRules.Validate(2m, "Pieza", "Vaso de precipitados"));

        var conDecimal = QuantityRules.Validate(2.5m, "Pieza", "Vaso de precipitados");
        Assert.NotNull(conDecimal);
        Assert.Contains("Vaso de precipitados", conDecimal);
        Assert.Contains("entero", conDecimal);
        Assert.Contains("pieza", conDecimal);

        var medio = QuantityRules.Validate(0.5m, "Pieza", "Vaso de precipitados");
        Assert.NotNull(medio);
    }

    [Fact]
    public void Validate_Medida_AceptaDecimales()
    {
        Assert.Null(QuantityRules.Validate(2m, "Metro", "Cable"));
        Assert.Null(QuantityRules.Validate(2.5m, "Metro", "Cable"));
        Assert.Null(QuantityRules.Validate(0.5m, "Metro", "Cable"));
    }

    [Fact]
    public void Validate_SinUnidad_SeCuentaPorUnidad()
    {
        Assert.Null(QuantityRules.Validate(3m, null, "Probeta"));

        var error = QuantityRules.Validate(3.5m, null, "Probeta");
        Assert.NotNull(error);
        Assert.Contains("Probeta", error);
        Assert.Contains("unidad", error);
    }

    [Fact]
    public void Validate_Entera_AceptaEnterosConCeros()
    {
        Assert.Null(QuantityRules.Validate(2.00m, "Rollo", "Cinta"));
        Assert.Null(QuantityRules.Validate(0m, "Paquete", "Guantera"));
    }
}
