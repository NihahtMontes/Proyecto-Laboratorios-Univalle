using System.ComponentModel.DataAnnotations;
using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Unicode;
using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Razor.TagHelpers;
using Microsoft.Extensions.Options;
using Proyecto_Laboratorios_Univalle.Helpers;
using Proyecto_Laboratorios_Univalle.Pages;
using Proyecto_Laboratorios_Univalle.TagHelpers;

namespace Laboratorios.Tests;

/// <summary>
/// FieldFeedbackTagHelper: data-ff, ayuda de FieldRules, política de contraseña tomada de
/// IdentityOptions y botón del ojo, sin pisar lo que ya escribió el InputTagHelper
/// (id, name, type salvo contraseñas, data-val-* ni autocomplete de la vista).
/// </summary>
public class FieldFeedbackTagHelperTests
{
    // Codificador permisivo para las aserciones: deja ñ y tildes tal cual en los atributos.
    private static readonly HtmlEncoder Encoder = HtmlEncoder.Create(UnicodeRanges.All);

    // Botón esperado para un input con id Input_Password (plantilla de la entrega, orden exacto).
    private const string ExpectedButton =
        "<button type=\"button\" class=\"btn ff-toggle\" data-ff-toggle=\"Input_Password\" "
        + "aria-controls=\"Input_Password\" aria-pressed=\"false\" aria-label=\"Mostrar contraseña\" "
        + "title=\"Mostrar contraseña\"><i class=\"fas fa-eye\" aria-hidden=\"true\"></i></button>";

    // ───────────────── Política de contraseña (data-ff-pw-*) ─────────────────

    [Fact]
    public void PasswordNew_ConPoliticaDeProgram_EscribeMin12Unique4YTodoRequerido()
    {
        var output = Run(FieldRules.PasswordNew, IdentityConfigured(
            requiredLength: 12, uniqueChars: 4, upper: true, lower: true, digit: true, symbol: true));

        Assert.Equal("password-new", Attr(output, "data-ff"));
        Assert.Equal("12", Attr(output, "data-ff-pw-min"));
        Assert.Equal("4", Attr(output, "data-ff-pw-unique"));
        Assert.Equal("true", Attr(output, "data-ff-pw-upper"));
        Assert.Equal("true", Attr(output, "data-ff-pw-lower"));
        Assert.Equal("true", Attr(output, "data-ff-pw-digit"));
        Assert.Equal("true", Attr(output, "data-ff-pw-symbol"));
    }

    [Fact]
    public void PasswordNew_ConOtraPolitica_ReflejaLosValoresDeIdentity()
    {
        var output = Run(FieldRules.PasswordNew, IdentityConfigured(
            requiredLength: 8, uniqueChars: 1, upper: true, lower: true, digit: true, symbol: false));

        Assert.Equal("8", Attr(output, "data-ff-pw-min"));
        Assert.Equal("1", Attr(output, "data-ff-pw-unique"));
        Assert.Equal("true", Attr(output, "data-ff-pw-digit"));
        Assert.Equal("false", Attr(output, "data-ff-pw-symbol"));
    }

    // ───────────────── Ayuda de FieldRules (data-ff-example / data-ff-format) ─────────────────

    [Fact]
    public void Ci_EscribeEjemploYFormatoDeFieldRules()
    {
        var output = Run(FieldRules.Ci, seed: a => a.Add(new TagHelperAttribute("ff-kind", "ci")));

        Assert.Equal("ci", Attr(output, "data-ff"));
        Assert.Equal("1234567", Attr(output, "data-ff-example"));
        Assert.Equal(FieldRules.FormatOf(FieldRules.Ci), Attr(output, "data-ff-format"));
        Assert.Equal("text", Attr(output, "inputmode"));
        Assert.Equal("off", Attr(output, "autocomplete"));
        Assert.Null(Attr(output, "ff-kind")); // el atributo de configuración no va al HTML
    }

    [Fact]
    public void EmailStudent_EscribeElDominioQueExigeElServidor()
    {
        var output = Run(FieldRules.EmailStudent);

        Assert.Equal(StudentAccess.InstitutionalDomain, Attr(output, "data-ff-domain"));
        Assert.Equal("email", Attr(output, "inputmode"));
        Assert.Null(Attr(Run(FieldRules.Email), "data-ff-domain"));
    }

    [Fact]
    public void Ci_ConEjemploExplicito_UsaEseYElFormatoDeFieldRules()
    {
        var output = Run(FieldRules.Ci, example: "9876543");

        Assert.Equal("9876543", Attr(output, "data-ff-example"));
        Assert.Equal(FieldRules.FormatOf(FieldRules.Ci), Attr(output, "data-ff-format"));
    }

    // ───────────────── Botón del ojo y envoltorios (ff-wrap) ─────────────────

    [Fact]
    public void PasswordNew_Group_EnvuelveConInputGroupYBotonDelOjo()
    {
        var output = Run(FieldRules.PasswordNew,
            seed: a => a.Add(new TagHelperAttribute("id", "Input_Password")));

        Assert.Equal("<div class=\"input-group ff-password-group\">", Render(output.PreElement));
        Assert.Equal(
            "<div class=\"input-group-append\">" + ExpectedButton + "</div></div>",
            Render(output.PostElement));
    }

    [Fact]
    public void PasswordNew_Append_SoloAgregaElDivAppend()
    {
        var output = Run(FieldRules.PasswordNew, wrap: "append",
            seed: a => a.Add(new TagHelperAttribute("id", "Input_Password")));

        Assert.Equal(string.Empty, Render(output.PreElement));
        Assert.Equal(
            "<div class=\"input-group-append\">" + ExpectedButton + "</div>",
            Render(output.PostElement));
    }

    [Fact]
    public void PasswordNew_None_SoloElBoton()
    {
        var output = Run(FieldRules.PasswordNew, wrap: "none",
            seed: a => a.Add(new TagHelperAttribute("id", "Input_Password")));

        Assert.Equal(string.Empty, Render(output.PreElement));
        Assert.Equal(ExpectedButton, Render(output.PostElement));
    }

    [Fact]
    public void PasswordCurrent_SoloElOjoSinAyuda()
    {
        var output = Run(FieldRules.PasswordCurrent, example: "no-deberia-usarse",
            seed: a => a.Add(new TagHelperAttribute("id", "Input_Password")));

        Assert.Equal("current-password", Attr(output, "autocomplete"));
        Assert.Null(Attr(output, "data-ff-example")); // la clave actual no lleva ayuda
        Assert.Null(Attr(output, "data-ff-format"));
        Assert.Null(Attr(output, "data-ff-pw-min"));
        // Sin ff-wrap explícito se usa group, igual que en password-new.
        Assert.Equal(
            "<div class=\"input-group-append\">" + ExpectedButton + "</div></div>",
            Render(output.PostElement));
    }

    [Fact]
    public void PasswordConfirm_EscribeDataFfMatchYBoton()
    {
        var output = Run(FieldRules.PasswordConfirm, match: "Input_Password",
            seed: a => a.Add(new TagHelperAttribute("id", "Input_ConfirmPassword")));

        Assert.Equal("Input_Password", Attr(output, "data-ff-match"));
        Assert.Equal("new-password", Attr(output, "autocomplete"));
        Assert.Contains("aria-controls=\"Input_ConfirmPassword\"", Render(output.PostElement));
        Assert.Null(Attr(output, "data-ff-pw-min"));
    }

    [Fact]
    public void PasswordNew_FuerzaTypePasswordYAgregaClaseSinPisarla()
    {
        var output = Run(FieldRules.PasswordNew,
            seed: a =>
            {
                a.Add(new TagHelperAttribute("type", "text"));
                a.Add(new TagHelperAttribute("class", "form-control"));
            });

        Assert.Equal("password", Attr(output, "type"));
        Assert.Equal("form-control ff-password-input", Attr(output, "class"));
    }

    // ───────────────── No pisar lo que ya escribió la vista o el InputTagHelper ─────────────────

    [Fact]
    public void NoPisaIdNameDataValNiAutocompleteDeLaVista()
    {
        var output = Run(FieldRules.PasswordNew, seed: a =>
        {
            a.Add(new TagHelperAttribute("id", "Input_Password"));
            a.Add(new TagHelperAttribute("name", "Input.Password"));
            a.Add(new TagHelperAttribute("data-val", "true"));
            a.Add(new TagHelperAttribute("data-val-required", "La contraseña es obligatoria."));
            a.Add(new TagHelperAttribute("autocomplete", "off"));
        });

        Assert.Equal("Input_Password", Attr(output, "id"));
        Assert.Equal("Input.Password", Attr(output, "name"));
        Assert.Equal("true", Attr(output, "data-val"));
        Assert.Equal("La contraseña es obligatoria.", Attr(output, "data-val-required"));
        Assert.Equal("off", Attr(output, "autocomplete")); // la vista lo trae: no se cambia
    }

    [Fact]
    public void CampoNoPassword_NoCambiaTypeNiAgregaBoton()
    {
        var output = Run(FieldRules.Email,
            seed: a => a.Add(new TagHelperAttribute("type", "email")));

        Assert.Equal("email", Attr(output, "type"));
        Assert.Null(Attr(output, "data-ff-pw-min"));
        Assert.Equal(string.Empty, Render(output.PreElement));
        Assert.Equal(string.Empty, Render(output.PostElement));
    }

    // ───────────────── inputmode / autocomplete por defecto ─────────────────

    [Fact]
    public void Phone_PorDefectoInputmodeYAutocompleteTel()
    {
        var output = Run(FieldRules.Phone);

        Assert.Equal("tel", Attr(output, "inputmode"));
        Assert.Equal("tel", Attr(output, "autocomplete"));
    }

    [Fact]
    public void Phone_NoPisaInputmodeDeLaVista()
    {
        var output = Run(FieldRules.Phone,
            seed: a => a.Add(new TagHelperAttribute("inputmode", "text")));

        Assert.Equal("text", Attr(output, "inputmode"));
    }

    [Fact]
    public void Integer_PorDefectoInputmodeNumericSinAutocomplete()
    {
        var output = Run(FieldRules.Integer);

        Assert.Equal("numeric", Attr(output, "inputmode"));
        Assert.Null(Attr(output, "autocomplete"));
    }

    // ───────────────── [Range]: min/max del HTML con el mensaje del servidor ─────────────────

    [Fact]
    public void Integer_ConDataValRange_MinYMaxDicenElMensajeDelServidor()
    {
        const string message = "El semestre debe estar entre 1 y 10.";
        var output = Run(FieldRules.Integer, seed: a =>
        {
            a.Add(new TagHelperAttribute("min", "1"));
            a.Add(new TagHelperAttribute("max", "10"));
            a.Add(new TagHelperAttribute("data-val-range", message));
        });

        Assert.Equal(message, Attr(output, "data-msg-min"));
        Assert.Equal(message, Attr(output, "data-msg-max"));
        Assert.Equal(message, Attr(output, "data-val-range"));
        Assert.Equal("10", Attr(output, "max")); // las flechas del navegador siguen con su límite
    }

    [Fact]
    public void Integer_NoPisaDataMsgDeLaVistaYSinRangeNoAgregaNada()
    {
        var output = Run(FieldRules.Integer, seed: a =>
        {
            a.Add(new TagHelperAttribute("data-val-range", "Entre 1 y 30."));
            a.Add(new TagHelperAttribute("data-msg-max", "Como máximo 30 por periodo."));
        });

        Assert.Equal("Como máximo 30 por periodo.", Attr(output, "data-msg-max"));
        Assert.Equal("Entre 1 y 30.", Attr(output, "data-msg-min"));

        var sinRange = Run(FieldRules.Integer, seed: a => a.Add(new TagHelperAttribute("max", "10")));
        Assert.Null(Attr(sinRange, "data-msg-min"));
        Assert.Null(Attr(sinRange, "data-msg-max"));
    }

    // ───────────────── InputModel de Registro ─────────────────

    [Fact]
    public void Registro_Password_ExigeMinimo12Caracteres()
    {
        var property = typeof(RegistroModel.InputModel).GetProperty(nameof(RegistroModel.InputModel.Password));
        Assert.NotNull(property);

        var attribute = property!.GetCustomAttributes(typeof(StringLengthAttribute), inherit: false)
            .Cast<StringLengthAttribute>()
            .Single();

        Assert.Equal(12, attribute.MinimumLength);
    }

    // ───────────────── Helpers de construcción ─────────────────

    private static TagHelperOutput Run(
        string kind,
        IdentityOptions? identity = null,
        string? example = null,
        string? format = null,
        string? match = null,
        string? wrap = null,
        Action<TagHelperAttributeList>? seed = null)
    {
        var context = new TagHelperContext(
            tagName: "input",
            allAttributes: new TagHelperAttributeList(),
            items: new Dictionary<object, object>(),
            uniqueId: "ff-test");

        var output = new TagHelperOutput(
            "input",
            new TagHelperAttributeList(),
            getChildContentAsync: (useCachedResult, encoder) =>
                Task.FromResult<TagHelperContent>(new DefaultTagHelperContent()));

        seed?.Invoke(output.Attributes);

        var helper = new FieldFeedbackTagHelper(Options.Create(identity ?? new IdentityOptions()))
        {
            Kind = kind,
            Example = example,
            Format = format,
            Match = match,
            Wrap = wrap,
        };
        helper.Process(context, output);
        return output;
    }

    private static IdentityOptions IdentityConfigured(
        int requiredLength, int uniqueChars, bool upper, bool lower, bool digit, bool symbol)
    {
        var identity = new IdentityOptions();
        identity.Password.RequiredLength = requiredLength;
        identity.Password.RequiredUniqueChars = uniqueChars;
        identity.Password.RequireUppercase = upper;
        identity.Password.RequireLowercase = lower;
        identity.Password.RequireDigit = digit;
        identity.Password.RequireNonAlphanumeric = symbol;
        return identity;
    }

    private static string? Attr(TagHelperOutput output, string name)
        => output.Attributes[name]?.Value?.ToString();

    private static string Render(IHtmlContent content)
    {
        using var writer = new StringWriter();
        content.WriteTo(writer, Encoder);
        return writer.ToString();
    }
}
