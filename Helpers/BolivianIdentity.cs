using System.Text.RegularExpressions;

namespace Proyecto_Laboratorios_Univalle.Helpers
{
    /// <summary>
    /// Formatos bolivianos de cédula y teléfono. Validan la forma del dato; no confirman que exista en SEGIP o en una operadora.
    /// El teléfono acepta además números extranjeros escritos con «+» y el código del país.
    /// </summary>
    public static class BolivianIdentity
    {
        /// <summary>C.I.: 5 a 8 dígitos sin cero inicial y complemento opcional, por ejemplo 1234567-1A.</summary>
        public const string CiPattern = @"^[1-9]\d{4,7}(-\d[A-Za-z])?$";
        public const string CiError = "Formato de cédula inválido: usa de 5 a 8 dígitos y, si corresponde, el complemento (1234567-1A).";

        /// <summary>
        /// Tramo extranjero: «+» y código de país. Chile +56 9 y 8 dígitos; Brasil +55 con DDD y 8 o 9 dígitos;
        /// Perú +51 9 y 8 dígitos; otro país, + y de 8 a 15 dígitos en total.
        /// La sintaxis es válida también en JavaScript porque jQuery Validate compila el patrón tal cual.
        /// </summary>
        private const string Extranjero = @"\+(?:56[ -]?9(?:[ -]?\d){8}|55[ -]?\(?[1-9]\d\)?(?:[ -]?\d){8,9}|51[ -]?9(?:[ -]?\d){8}|(?!591|56|55|51)[1-9](?:[ -]?\d){7,14})";

        /// <summary>Tramo boliviano: 8 dígitos, celular (6 o 7) o fijo (2, 3 o 4), con +591 opcional.</summary>
        private const string Bolivia = @"^(?:\+?591[ -]?)?[23467]\d{7}$";

        /// <summary>Teléfono: Bolivia (fijo o celular) o extranjero con + y código de país.</summary>
        public const string PhonePattern = "^(?:(?:\\+?591[ -]?)?[23467]\\d{7}|" + Extranjero + ")$";
        public const string UserPhoneError = "Teléfono inválido: usa 8 dígitos de Bolivia (celular 6 o 7, fijo 2, 3 o 4) o, si es del extranjero, + y el código del país (por ejemplo +56 9 1234 5678).";
        public const string PersonPhoneError = "Teléfono inválido: usa 8 dígitos de Bolivia (celular 6 o 7, fijo 2, 3 o 4) o, si es del extranjero, + y el código del país (por ejemplo +56 9 1234 5678).";

        /// <summary>Celular: Bolivia (8 dígitos que empiezan en 6 o 7) o extranjero con + y código de país.</summary>
        public const string MobilePattern = "^(?:(?:\\+?591[ -]?)?[67]\\d{7}|" + Extranjero + ")$";
        public const string MobileError = "Celular inválido: usa 8 dígitos que empiecen en 6 o 7 o, si es del extranjero, + y el código del país (por ejemplo +56 9 1234 5678).";

        public static bool IsValidCi(string? value) => value != null && Regex.IsMatch(value, CiPattern);

        public static bool IsValidPhone(string? value) => value != null && Regex.IsMatch(value, PhonePattern);

        public static bool IsValidMobile(string? value) => value != null && Regex.IsMatch(value, MobilePattern);

        /// <summary>
        /// Bolivia guarda solo los 8 dígitos nacionales; un número extranjero guarda «+» y solo los dígitos
        /// (+56 9 1234 5678 → +56912345678); un valor vacío queda null y uno no válido se devuelve sin cambios.
        /// </summary>
        public static string? NormalizePhone(string? value)
        {
            var text = value?.Trim();
            if (string.IsNullOrEmpty(text)) return null;
            if (!IsValidPhone(text)) return text;
            var digits = new string(text.Where(char.IsDigit).ToArray());
            return Regex.IsMatch(text, Bolivia) ? digits[^8..] : "+" + digits;
        }
    }
}
