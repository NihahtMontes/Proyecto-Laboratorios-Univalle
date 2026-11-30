using System.Globalization;
using System.Text;

namespace Proyecto_Laboratorios_Univalle.Helpers
{
    /// <summary>
    /// Regla de cantidades del material: el negocio cuenta en unidades enteras (Pieza, Juego, Paquete, Rollo…)
    /// y solo las unidades de medida (Metro, Kg, Litro…) admiten decimales. La misma lista alimenta el
    /// cliente (<c>wwwroot/js/qty-step.js</c>, <c>window.QtyStep</c>) y la validación del servidor.
    /// </summary>
    public static class QuantityRules
    {
        /// <summary>
        /// Unidades de medida con decimales permitidas, normalizadas (sin acentos, sin espacios ni puntos, en mayúsculas).
        /// Toda otra unidad (Pieza, Juego, Paquete, Rollo, UNIDAD…) se cuenta por enteros.
        /// </summary>
        private static readonly HashSet<string> MeasureUnits = new(StringComparer.Ordinal)
        {
            "METRO", "METROS", "M", "MT", "MTS", "CM",
            "KG", "KGS", "KILO", "KILOS", "KILOGRAMO", "KILOGRAMOS", "G", "GR", "GRS", "GRAMO", "GRAMOS",
            "L", "LT", "LTS", "LITRO", "LITROS", "ML", "MILILITRO", "MILILITROS", "CC",
            "OZ", "ONZA", "ONZAS", "LB", "LIBRA", "LIBRAS"
        };

        /// <summary>Normaliza la unidad: sin acentos, sin espacios ni puntos y en mayúsculas.</summary>
        private static string Normalize(string? unit)
        {
            if (string.IsNullOrWhiteSpace(unit)) return string.Empty;

            var formD = unit.Normalize(NormalizationForm.FormD);
            var builder = new StringBuilder(formD.Length);
            foreach (var character in formD)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(character) == UnicodeCategory.NonSpacingMark) continue;
                if (char.IsWhiteSpace(character) || character == '.') continue;
                builder.Append(char.ToUpperInvariant(character));
            }
            return builder.ToString();
        }

        /// <summary>
        /// true si la unidad se cuenta por enteros. Sin unidad se asume conteo por unidades (comportamiento
        /// por defecto del negocio); false solo para unidades de medida (Metro, Kg, Litro…).
        /// </summary>
        public static bool IsWholeUnit(string? unit)
        {
            var normalized = Normalize(unit);
            return normalized.Length == 0 || !MeasureUnits.Contains(normalized);
        }

        /// <summary>Paso del input de cantidad: «1» en unidades enteras y «any» en unidades de medida.</summary>
        public static string Step(string? unit) => IsWholeUnit(unit) ? "1" : "any";

        /// <summary>
        /// Mensaje de error si la unidad es entera y la cantidad tiene parte decimal; null si está bien.
        /// No duplica los límites ya existentes (máximo, 2 decimales): solo la regla de enteros.
        /// </summary>
        public static string? Validate(decimal quantity, string? unit, string articleName)
        {
            if (!IsWholeUnit(unit)) return null;
            if (decimal.Truncate(quantity) == quantity) return null;

            var readable = unit?.Trim();
            var countedBy = string.IsNullOrEmpty(readable) ? "unidad" : readable.ToLowerInvariant();
            return $"La cantidad de {articleName} debe ser un número entero (se cuenta por {countedBy}).";
        }
    }
}
