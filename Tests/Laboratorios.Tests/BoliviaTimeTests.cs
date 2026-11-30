using System.Text.RegularExpressions;
using Proyecto_Laboratorios_Univalle.Helpers;
using Xunit;

namespace Laboratorios.Tests;

/// <summary>
/// La app usa un solo reloj, la hora de Bolivia, aunque el servidor de la nube esté en otra zona.
/// La prueba de guardia impide volver a usar la hora del servidor.
/// </summary>
public class BoliviaTimeTests
{
    [Fact]
    public void Now_es_UTC_menos_4_horas_sin_importar_la_zona_del_servidor()
    {
        var antes = DateTime.UtcNow.AddHours(-4);
        var ahora = BoliviaTime.Now;
        var despues = DateTime.UtcNow.AddHours(-4);

        Assert.InRange(ahora, antes.AddSeconds(-1), despues.AddSeconds(1));
        Assert.Equal(DateTimeKind.Unspecified, ahora.Kind);
    }

    [Fact]
    public void Today_es_la_fecha_de_Now_a_medianoche()
    {
        var hoy = BoliviaTime.Today;
        Assert.Equal(TimeSpan.Zero, hoy.TimeOfDay);
        Assert.Equal(BoliviaTime.Now.Date, hoy);
    }

    [Fact]
    public void ToBolivia_resta_4_horas_y_cambia_de_dia_despues_de_las_20()
    {
        var utc = new DateTime(2026, 11, 30, 1, 30, 0, DateTimeKind.Utc);
        var local = utc.ToBolivia();
        Assert.Equal(new DateTime(2026, 11, 29, 21, 30, 0), local);
        Assert.Equal(utc, BoliviaTime.ToUtc(local));
    }

    // DateTime.Now, DateTime.Today y ToLocalTime() dependen de la zona del servidor.
    private static readonly Regex HoraDelServidor = new(@"\bDateTime\.(Now|Today)\b|\.ToLocalTime\(\)", RegexOptions.Compiled);

    [Fact]
    public void El_codigo_de_la_app_no_usa_la_hora_del_servidor()
    {
        var raiz = RaizDelProyecto();
        var excluidas = new[] { "bin", "obj", "Tests", "Tools", "SqlServerMigrations", "Migrations", "node_modules", "wwwroot", "outputs", "database" };
        var propio = Path.Combine(raiz, "Helpers", "BoliviaTime.cs");

        var fuentes = Archivos(raiz, excluidas)
            .Where(f => f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".cshtml", StringComparison.OrdinalIgnoreCase))
            .Where(f => !string.Equals(f, propio, StringComparison.OrdinalIgnoreCase))
            .ToList();
        // Que la prueba no pase en vacío: Pages y Services tienen cientos de archivos.
        Assert.True(fuentes.Count > 300, $"Solo se encontraron {fuentes.Count} archivos en {raiz}.");
        Assert.Contains(fuentes, f => f.EndsWith(Path.Combine("Pages", "Login.cshtml"), StringComparison.OrdinalIgnoreCase));

        var usos = fuentes
            .SelectMany(f => File.ReadLines(f).Select((linea, i) => (f, i, linea)))
            .Where(x => HoraDelServidor.IsMatch(x.linea))
            .Select(x => $"{Path.GetRelativePath(raiz, x.f)}:{x.i + 1}: {x.linea.Trim()}")
            .ToList();

        Assert.True(usos.Count == 0,
            "Usar BoliviaTime.Now / BoliviaTime.Today / .ToBolivia() en lugar de la hora del servidor:\n" + string.Join("\n", usos));
    }

    // Recorre sin entrar en carpetas excluidas ni ocultas (.git, .vs…), que pueden tener miles de archivos.
    private static IEnumerable<string> Archivos(string dir, string[] excluidas)
    {
        foreach (var archivo in Directory.EnumerateFiles(dir))
        {
            yield return archivo;
        }
        foreach (var sub in Directory.EnumerateDirectories(dir))
        {
            var nombre = Path.GetFileName(sub);
            if (nombre.StartsWith('.') || excluidas.Contains(nombre, StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }
            foreach (var archivo in Archivos(sub, excluidas))
            {
                yield return archivo;
            }
        }
    }

    private static string RaizDelProyecto()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Proyecto Laboratorios Univalle.csproj")))
        {
            dir = dir.Parent;
        }
        return dir?.FullName ?? throw new InvalidOperationException("No se encontró la raíz del proyecto.");
    }
}
