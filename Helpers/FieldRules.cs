namespace Proyecto_Laboratorios_Univalle.Helpers;

/// <summary>
/// Ejemplo y formato por tipo de campo para el componente de validación con ayuda en vivo
/// (TagHelpers/FieldFeedbackTagHelper + wwwroot/js/field-feedback.js).
/// Los ejemplos son GENÉRICOS: el repositorio es público y nunca deben aparecer datos reales.
/// Aquí no hay patrones: las reglas siguen siendo las del servidor (los data-val-*).
/// </summary>
public static class FieldRules
{
    /// <summary>Cédula de identidad boliviana.</summary>
    public const string Ci = "ci";

    /// <summary>Teléfono fijo o celular de Bolivia.</summary>
    public const string Phone = "phone";

    /// <summary>Celular de Bolivia.</summary>
    public const string Mobile = "mobile";

    /// <summary>Correo electrónico.</summary>
    public const string Email = "email";

    /// <summary>Correo de estudiante (@est.univalle.edu).</summary>
    public const string EmailStudent = "email-student";

    /// <summary>Nombre o apellido de persona.</summary>
    public const string Name = "name";

    /// <summary>Razón social o nombre de organización.</summary>
    public const string OrgName = "org-name";

    /// <summary>Nombre de usuario.</summary>
    public const string Username = "username";

    /// <summary>Número entero.</summary>
    public const string Integer = "integer";

    /// <summary>Fecha.</summary>
    public const string Date = "date";

    /// <summary>Contraseña actual (se ingresa, no se crea).</summary>
    public const string PasswordCurrent = "password-current";

    /// <summary>Contraseña nueva.</summary>
    public const string PasswordNew = "password-new";

    /// <summary>Confirmación de contraseña.</summary>
    public const string PasswordConfirm = "password-confirm";

    private sealed record Rule(string? Example, string? Format);

    private static readonly Dictionary<string, Rule> Rules = new(StringComparer.OrdinalIgnoreCase)
    {
        [Ci] = new Rule("1234567", "5 a 8 dígitos sin puntos; con complemento: 1234567-1A"),
        [Phone] = new Rule("71234567", "8 dígitos (celular 6 o 7, fijo 2, 3 o 4); del extranjero con + y código: +56 9 1234 5678"),
        [Mobile] = new Rule("71234567", "8 dígitos que empiezan en 6 o 7; del extranjero con + y código: +56 9 1234 5678"),
        [Email] = new Rule("jperez@univalle.edu", "nombre@dominio"),
        [EmailStudent] = new Rule("nombre.apellido@est.univalle.edu", "solo correos @est.univalle.edu"),
        [Name] = new Rule("María José", "letras (con tildes o ñ), espacios, apóstrofo, guion o punto"),
        [OrgName] = new Rule("Distribuidora Pérez S.R.L.", "letras, números, espacios y . , - & '"),
        [Username] = new Rule("jperez", "letras sin tilde, números y . _ - @ +"),
        [Integer] = new Rule(null, "solo números enteros"),
        [Date] = new Rule(null, "elige la fecha en el calendario"),
    };

    /// <summary>Ejemplo genérico del tipo de campo (null si no aplica o el tipo no se conoce).</summary>
    public static string? ExampleOf(string? kind)
    {
        return kind is not null && Rules.TryGetValue(kind, out var rule) ? rule.Example : null;
    }

    /// <summary>Descripción del formato del tipo de campo (null si no aplica o el tipo no se conoce).</summary>
    public static string? FormatOf(string? kind)
    {
        return kind is not null && Rules.TryGetValue(kind, out var rule) ? rule.Format : null;
    }

    /// <summary>
    /// Los tipos password-*: el tag helper les agrega el botón del ojo y (a password-new)
    /// la política de contraseña tomada de IdentityOptions.
    /// </summary>
    public static bool IsPasswordKind(string? kind)
    {
        return string.Equals(kind, PasswordCurrent, StringComparison.OrdinalIgnoreCase)
            || string.Equals(kind, PasswordNew, StringComparison.OrdinalIgnoreCase)
            || string.Equals(kind, PasswordConfirm, StringComparison.OrdinalIgnoreCase);
    }
}
