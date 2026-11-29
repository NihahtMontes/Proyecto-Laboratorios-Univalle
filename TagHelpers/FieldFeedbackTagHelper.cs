using System.Globalization;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Razor.TagHelpers;
using Microsoft.Extensions.Options;
using Proyecto_Laboratorios_Univalle.Helpers;

namespace Proyecto_Laboratorios_Univalle.TagHelpers;

/// <summary>
/// Prepara un input para la validación con ayuda en vivo (wwwroot/js/field-feedback.js):
/// escribe data-ff, el ejemplo y el formato de Helpers/FieldRules, la política de contraseña
/// tomada de IdentityOptions y el botón que muestra/oculta la clave.
/// Corre DESPUÉS del InputTagHelper (Order 1000), que ya escribió id, name, type y los
/// data-val-*: este helper no los toca (salvo type, solo en las contraseñas).
/// </summary>
[HtmlTargetElement("input", Attributes = "ff-kind")]
public sealed class FieldFeedbackTagHelper : TagHelper
{
    private const string PasswordInputClass = "ff-password-input";

    private readonly IdentityOptions _identity;

    public FieldFeedbackTagHelper(IOptions<IdentityOptions> identityOptions)
    {
        _identity = identityOptions.Value;
    }

    /// <summary>Alto: el InputTagHelper (Order -1) ya escribió id, name, type y los data-val-*.</summary>
    public override int Order => 1000;

    /// <summary>Tipo de campo (ci | phone | mobile | email | email-student | name | org-name | username | integer | date | password-current | password-new | password-confirm).</summary>
    [HtmlAttributeName("ff-kind")]
    public string? Kind { get; set; }

    /// <summary>Ejemplo que reemplaza al de FieldRules (opcional).</summary>
    [HtmlAttributeName("ff-example")]
    public string? Example { get; set; }

    /// <summary>Formato que reemplaza al de FieldRules (opcional).</summary>
    [HtmlAttributeName("ff-format")]
    public string? Format { get; set; }

    /// <summary>Id del campo que debe igualarse (solo password-confirm).</summary>
    [HtmlAttributeName("ff-match")]
    public string? Match { get; set; }

    /// <summary>Cómo se envuelve el botón del ojo: group (por defecto) | append | none.</summary>
    [HtmlAttributeName("ff-wrap")]
    public string? Wrap { get; set; }

    public override void Process(TagHelperContext context, TagHelperOutput output)
    {
        var kind = Kind?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(kind))
        {
            return;
        }

        // Los ff-* son de configuración, no van al HTML: Razor los quita al bindearlos;
        // se retiran también del output por si llegaran por otro camino (pruebas unitarias).
        output.Attributes.RemoveAll("ff-kind");
        output.Attributes.RemoveAll("ff-example");
        output.Attributes.RemoveAll("ff-format");
        output.Attributes.RemoveAll("ff-match");
        output.Attributes.RemoveAll("ff-wrap");

        output.Attributes.SetAttribute("data-ff", kind);

        AddHint(kind, output);
        AddInputDefaults(kind, output);
        AlignRangeMessages(output);

        // El mismo dominio que exige el servidor al registrar (StudentAccess.IsInstitutionalEmail).
        if (kind == FieldRules.EmailStudent && !output.Attributes.ContainsName("data-ff-domain"))
        {
            output.Attributes.SetAttribute("data-ff-domain", StudentAccess.InstitutionalDomain);
        }

        if (FieldRules.IsPasswordKind(kind))
        {
            PreparePassword(kind, output);
            AddEyeButton(output);
        }
    }

    /// <summary>Ejemplo y formato en data-ff-example / data-ff-format, salvo en password-current y password-confirm.</summary>
    private void AddHint(string kind, TagHelperOutput output)
    {
        // La clave actual se ingresa (no se crea) y la confirmación repite otra clave: sin ayuda.
        if (kind is FieldRules.PasswordCurrent or FieldRules.PasswordConfirm)
        {
            return;
        }

        var example = string.IsNullOrWhiteSpace(Example) ? FieldRules.ExampleOf(kind) : Example.Trim();
        var format = string.IsNullOrWhiteSpace(Format) ? FieldRules.FormatOf(kind) : Format.Trim();

        if (!string.IsNullOrEmpty(example))
        {
            output.Attributes.SetAttribute("data-ff-example", example);
        }

        if (!string.IsNullOrEmpty(format))
        {
            output.Attributes.SetAttribute("data-ff-format", format);
        }
    }

    /// <summary>inputmode/autocomplete por defecto SOLO si la vista no los trae. Nunca maxlength: no se bloquea la escritura.</summary>
    private static void AddInputDefaults(string kind, TagHelperOutput output)
    {
        if (!output.Attributes.ContainsName("inputmode"))
        {
            var inputmode = kind switch
            {
                FieldRules.Ci => "text",
                FieldRules.Phone => "tel",
                FieldRules.Mobile => "tel",
                FieldRules.Email => "email",
                FieldRules.EmailStudent => "email",
                FieldRules.Integer => "numeric",
                _ => null,
            };

            if (inputmode is not null)
            {
                output.Attributes.SetAttribute("inputmode", inputmode);
            }
        }

        if (!output.Attributes.ContainsName("autocomplete"))
        {
            var autocomplete = kind switch
            {
                FieldRules.Ci => "off",
                FieldRules.Phone => "tel",
                FieldRules.Mobile => "tel",
                FieldRules.Email => "email",
                FieldRules.EmailStudent => "email",
                FieldRules.Name => "off",
                FieldRules.PasswordCurrent => "current-password",
                FieldRules.PasswordNew => "new-password",
                FieldRules.PasswordConfirm => "new-password",
                _ => null,
            };

            if (autocomplete is not null)
            {
                output.Attributes.SetAttribute("autocomplete", autocomplete);
            }
        }
    }

    /// <summary>
    /// Con [Range] en el InputModel, los min/max del HTML (que quedan para las flechas del navegador) son
    /// también reglas min/max de jQuery Validate que se evalúan ANTES del range y traen su texto genérico
    /// («Escriba un valor menor o igual a 10.»). data-msg-min/max hacen que digan el mensaje del servidor.
    /// </summary>
    private static void AlignRangeMessages(TagHelperOutput output)
    {
        if (!output.Attributes.TryGetAttribute("data-val-range", out var range) || range.Value is null)
        {
            return;
        }

        foreach (var name in new[] { "data-msg-min", "data-msg-max" })
        {
            if (!output.Attributes.ContainsName(name))
            {
                output.Attributes.SetAttribute(name, range.Value);
            }
        }
    }

    /// <summary>Clase de contraseña, política de Identity (password-new) y campo a igualar (password-confirm).</summary>
    private void PreparePassword(string kind, TagHelperOutput output)
    {
        // type solo se fuerza en las contraseñas: en el resto lo define la vista o el InputTagHelper.
        output.Attributes.SetAttribute("type", "password");
        AppendClass(output, PasswordInputClass);

        if (kind == FieldRules.PasswordNew)
        {
            // La política sale de IdentityOptions (Program.cs), nunca de números fijos en este archivo.
            var password = _identity.Password;
            output.Attributes.SetAttribute("data-ff-pw-min", password.RequiredLength.ToString(CultureInfo.InvariantCulture));
            output.Attributes.SetAttribute("data-ff-pw-unique", password.RequiredUniqueChars.ToString(CultureInfo.InvariantCulture));
            output.Attributes.SetAttribute("data-ff-pw-upper", ToJsBoolean(password.RequireUppercase));
            output.Attributes.SetAttribute("data-ff-pw-lower", ToJsBoolean(password.RequireLowercase));
            output.Attributes.SetAttribute("data-ff-pw-digit", ToJsBoolean(password.RequireDigit));
            output.Attributes.SetAttribute("data-ff-pw-symbol", ToJsBoolean(password.RequireNonAlphanumeric));
        }

        if (kind == FieldRules.PasswordConfirm && !string.IsNullOrWhiteSpace(Match))
        {
            output.Attributes.SetAttribute("data-ff-match", Match.Trim());
        }
    }

    /// <summary>Botón del ojo envuelto según ff-wrap: group | append | none.</summary>
    private void AddEyeButton(TagHelperOutput output)
    {
        // El botón controla el input por su id (o su name si no tiene id).
        var inputId = output.Attributes["id"]?.Value?.ToString()
            ?? output.Attributes["name"]?.Value?.ToString()
            ?? string.Empty;

        var wrap = (Wrap ?? string.Empty).Trim().ToLowerInvariant();
        if (wrap is not ("append" or "none"))
        {
            wrap = "group";
        }

        var button = BuildToggleButton(inputId);

        if (wrap == "group")
        {
            var group = HtmlElement.StartTag("div")
                .Attribute("class", "input-group ff-password-group");
            output.PreElement.SetHtmlContent(group);
            output.PostElement.SetHtmlContent(new CompositeHtmlContent(
                HtmlElement.StartTag("div").Attribute("class", "input-group-append"),
                button,
                HtmlElement.EndTag("div"),
                HtmlElement.EndTag("div")));
            return;
        }

        if (wrap == "append")
        {
            // El input ya está dentro de un .input-group de la página.
            output.PostElement.SetHtmlContent(new CompositeHtmlContent(
                HtmlElement.StartTag("div").Attribute("class", "input-group-append"),
                button,
                HtmlElement.EndTag("div")));
            return;
        }

        // none: contenedor propio de la página (p. ej. el flex de Login).
        output.PostElement.SetHtmlContent(button);
    }

    /// <summary>Botón del ojo: cada valor de atributo se codifica con el encoder de Razor al escribirse.</summary>
    private static IHtmlContent BuildToggleButton(string inputId)
    {
        var icon = new HtmlElement("i")
            .Attribute("class", "fas fa-eye")
            .Attribute("aria-hidden", "true");

        return new HtmlElement("button", icon)
            .Attribute("type", "button")
            .Attribute("class", "btn ff-toggle")
            .Attribute("data-ff-toggle", inputId)
            .Attribute("aria-controls", inputId)
            .Attribute("aria-pressed", "false")
            .Attribute("aria-label", "Mostrar contraseña")
            .Attribute("title", "Mostrar contraseña");
    }

    private static void AppendClass(TagHelperOutput output, string cssClass)
    {
        var current = output.Attributes["class"]?.Value?.ToString();
        if (string.IsNullOrWhiteSpace(current))
        {
            output.Attributes.SetAttribute("class", cssClass);
            return;
        }

        output.Attributes.SetAttribute("class", $"{current.TrimEnd()} {cssClass}");
    }

    private static string ToJsBoolean(bool value) => value ? "true" : "false";

    /// <summary>Concatena varios IHtmlContent al escribirse, sin strings sin codificar.</summary>
    private sealed class CompositeHtmlContent : IHtmlContent
    {
        private readonly IHtmlContent[] _children;

        public CompositeHtmlContent(params IHtmlContent[] children)
        {
            _children = children;
        }

        public void WriteTo(TextWriter writer, HtmlEncoder encoder)
        {
            foreach (var child in _children)
            {
                child.WriteTo(writer, encoder);
            }
        }
    }

    /// <summary>
    /// Elemento HTML mínimo: escribe los atributos en orden de inserción y codifica cada valor
    /// con el encoder recibido en WriteTo (el de Razor), nunca concatena datos sin codificar.
    /// Los nombres de elemento y de atributo son literales de este código, no datos externos.
    /// </summary>
    private sealed class HtmlElement : IHtmlContent
    {
        private readonly string _tagName;
        private readonly bool _startOnly;
        private readonly bool _endOnly;
        private readonly List<KeyValuePair<string, string>> _attributes = new();
        private readonly IHtmlContent? _child;

        public HtmlElement(string tagName, IHtmlContent? child = null)
        {
            _tagName = tagName;
            _child = child;
        }

        private HtmlElement(string tagName, bool startOnly, bool endOnly)
        {
            _tagName = tagName;
            _startOnly = startOnly;
            _endOnly = endOnly;
        }

        public static HtmlElement StartTag(string tagName)
        {
            return new HtmlElement(tagName, startOnly: true, endOnly: false);
        }

        public static HtmlElement EndTag(string tagName)
        {
            return new HtmlElement(tagName, startOnly: false, endOnly: true);
        }

        public HtmlElement Attribute(string name, string value)
        {
            _attributes.Add(new KeyValuePair<string, string>(name, value));
            return this;
        }

        public void WriteTo(TextWriter writer, HtmlEncoder encoder)
        {
            if (_endOnly)
            {
                writer.Write("</");
                writer.Write(_tagName);
                writer.Write('>');
                return;
            }

            writer.Write('<');
            writer.Write(_tagName);
            foreach (var attribute in _attributes)
            {
                writer.Write(' ');
                writer.Write(attribute.Key);
                writer.Write("=\"");
                writer.Write(encoder.Encode(attribute.Value));
                writer.Write('"');
            }

            writer.Write('>');

            if (_startOnly)
            {
                return;
            }

            _child?.WriteTo(writer, encoder);
            writer.Write("</");
            writer.Write(_tagName);
            writer.Write('>');
        }
    }
}
