namespace Proyecto_Laboratorios_Univalle.Helpers;

/// <summary>
/// Ejemplo y formato por tipo de campo para el componente de validación con ayuda en vivo
/// (TagHelpers/FieldFeedbackTagHelper + wwwroot/js/field-feedback.js).
/// Los ejemplos son GENÉRICOS: el repositorio es público y nunca deben aparecer datos reales.
/// Aquí viven también los patrones de texto (Name/OrgName/UserName) que comparten los InputModel:
/// el data-val-regex del cliente y la validación del servidor usan la MISMA constante.
/// Son sintaxis válida en .NET y en JavaScript (sin \p{…}, grupos con nombre ni lookbehind).
/// </summary>
public static class FieldRules
{
    /// <summary>Nombre o apellido: letras (con tildes o ñ), espacios, apóstrofo, guion o punto.</summary>
    public const string NamePattern = @"^[A-Za-zÀ-ÖØ-öø-ÿ][A-Za-zÀ-ÖØ-öø-ÿ '’.\-]*$";
    public const string NameError = "Escribe solo letras (con tildes o ñ), espacios, apóstrofo, guion o punto. Ejemplo: María José";

    /// <summary>Razón social u organización: letras, números y . , - &amp; ' ( ) /.</summary>
    public const string OrgNamePattern = @"^[A-Za-zÀ-ÖØ-öø-ÿ0-9][A-Za-zÀ-ÖØ-öø-ÿ0-9 '’.,&()/\-]*$";
    public const string OrgNameError = "Usa letras, números, espacios y . , - & ' ( ) /. Ejemplo: Distribuidora Pérez S.R.L.";

    /// <summary>Nombre de usuario: los caracteres que permite Identity por defecto, sin espacios.</summary>
    public const string UserNamePattern = @"^[A-Za-z0-9._@+\-]+$";
    public const string UserNameError = "Usa solo letras sin tilde, números y . _ - @ +, sin espacios. Ejemplo: jperez";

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
        [Ci] = new Rule("1234567", "5 a 8 dígitos; con complemento: 1234567-1A"),
        [Phone] = new Rule("71234567", "8 dígitos (celular 6 o 7, fijo 2, 3 o 4); del extranjero: +56 9 1234 5678"),
        [Mobile] = new Rule("71234567", "8 dígitos que empiezan en 6 o 7; del extranjero: +56 9 1234 5678"),
        [Email] = new Rule("jperez@univalle.edu", "nombre@dominio"),
        [EmailStudent] = new Rule("nombre.apellido@est.univalle.edu", "solo correos @est.univalle.edu"),
        [Name] = new Rule("María José", "letras con tildes o ñ, espacio, guion o apóstrofo"),
        [OrgName] = new Rule("Distribuidora Pérez S.R.L.", "letras, números, espacio y . , - & ' ( ) /"),
        [Username] = new Rule("jperez", "sin espacios ni tildes; letras, números y . _ - @ +"),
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
