using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Proyecto_Laboratorios_Univalle.Helpers;

namespace Proyecto_Laboratorios_Univalle.Services.Notifications;

/// <summary>
/// Si un usuario puede abrir el enlace de un aviso. Así la campana y el centro no muestran avisos guardados que llevan a
/// pantallas que su rol no abre (p. ej. un «Mantenimiento asignado» que le llegó a un docente).
/// <list type="bullet">
/// <item>Docente, estudiante y cierre «puros»: las mismas rutas que permiten sus middlewares de alcance
/// (<see cref="TeacherAccess"/>, <see cref="StudentAccess"/> y <see cref="PracticeClosureAccess"/>).</item>
/// <item>Gestión: mapa de prefijo → roles verificado contra los [Authorize] de las páginas (gana el prefijo más largo).</item>
/// <item>Sin enlace o con un prefijo desconocido: se muestra (la página destino igual se protege sola).</item>
/// </list>
/// </summary>
public static class NotificationLinkAccess
{
    private static readonly (string Prefix, string Roles)[] RoleMap =
    [
        ("/Maintenances", AuthorizationHelper.AdminRoles),
        ("/Kardex", AuthorizationHelper.AdminRoles),
        ("/Departures", AuthorizationHelper.AdminRoles),
        ("/Acquisitions/Create", AuthorizationHelper.AdminRoles),
        ("/Acquisitions", AuthorizationHelper.ManagementRoles),
        ("/Requests/Delete", AuthorizationHelper.AdminRoles),
        ("/Requests", AuthorizationHelper.ManagementRoles),
        ("/EquipmentUnits", AuthorizationHelper.ManagementRoles),
        ("/LaboratoryOperations/Importar", AuthorizationHelper.RoleSuperAdmin),
        ("/LaboratoryOperations/L3", AuthorizationHelper.ClosureRoles),
        ("/LaboratoryOperations/L5", AuthorizationHelper.ClosureRoles),
        ("/LaboratoryOperations/Solicitudes", AuthorizationHelper.ReviewerRoles),
        ("/LaboratoryOperations", AuthorizationHelper.ManagementRoles),
        ("/Cierre", AuthorizationHelper.ClosureRoles),
        ("/Docente", AuthorizationHelper.RoleTeacher),
        ("/Estudiante", AuthorizationHelper.RoleStudent),
        ("/PracticaLibre/Cuentas", AuthorizationHelper.AdminRoles),
        ("/PracticaLibre/Ficha", AuthorizationHelper.AdminRoles),
        ("/PracticaLibre/Asistencia", AuthorizationHelper.AttendanceRoles),
        ("/PracticaLibre", AuthorizationHelper.ManagementRoles),
        ("/Reports", AuthorizationHelper.ManagementRoles)
    ];

    public static bool CanOpen(string? url, ClaimsPrincipal user)
    {
        var path = PathOf(url);
        if (path == null) return true;

        // Roles con alcance acotado por middleware: fuera de sus rutas la página los devuelve a su portal.
        if (TeacherAccess.IsTeacherOnly(user)) return path == "/" || TeacherAccess.IsAllowedPath(path);
        if (StudentAccess.IsStudentOnly(user)) return path == "/" || StudentAccess.IsAllowedPath(path);
        if (PracticeClosureAccess.IsClosureOnly(user)) return path == "/" || PracticeClosureAccess.IsAllowedPath(path);

        var rule = RoleMap
            .Where(r => new PathString(path).StartsWithSegments(r.Prefix, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(r => r.Prefix.Length)
            .Select(r => r.Roles)
            .FirstOrDefault();
        return rule == null || rule.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Any(user.IsInRole);
    }

    /// <summary>Ruta del enlace sin consulta ni ancla ("/Maintenances/Details/3"); null si no hay enlace.</summary>
    private static string? PathOf(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        var text = url.Trim();
        if (Uri.TryCreate(text, UriKind.Absolute, out var absolute) && absolute.Scheme is "http" or "https")
            text = absolute.AbsolutePath;
        var cut = text.IndexOfAny(['?', '#']);
        if (cut >= 0) text = text[..cut];
        if (!text.StartsWith('/')) text = "/" + text;
        return text.Length > 1 ? text.TrimEnd('/') : text;
    }
}
