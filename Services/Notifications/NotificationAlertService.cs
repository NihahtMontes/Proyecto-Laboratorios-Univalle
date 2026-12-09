using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Proyecto_Laboratorios_Univalle.Data;
using Proyecto_Laboratorios_Univalle.Helpers;
using Proyecto_Laboratorios_Univalle.Models;
using Proyecto_Laboratorios_Univalle.Models.Enums;
using Proyecto_Laboratorios_Univalle.Services;

namespace Proyecto_Laboratorios_Univalle.Services.Notifications;

/// <summary>
/// Fuente única de avisos: combina los persistidos del usuario con los calculados en tiempo real.
/// Todos los cálculos usan consultas AsNoTracking con proyecciones ligeras; los conteos son totales
/// aunque la lista de ítems se trunque (máx. 20 ítems traídos por categoría).
/// </summary>
public sealed partial class NotificationAlertService : INotificationAlertService
{
    private const int MaxItemsPerCategory = 20;
    private const string ConflictCachePrefix = "notif-conflicts-";

    /// <summary>Estados de unidad que no piden programar el preventivo sino confirmar/corregir sus datos.</summary>
    private static readonly HashSet<EquipmentStatus> DataReviewUnitStatuses =
    [
        EquipmentStatus.PorConfirmar,   // dato histórico importado sin confirmar
        EquipmentStatus.Decommissioned, // de baja
        EquipmentStatus.Dismantled,     // desmantelado
        EquipmentStatus.Deleted         // eliminada (excluida por el filtro global; se consulta con IgnoreQueryFilters)
    ];

    [GeneratedRegex(@"^/Maintenances/Details/(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex MaintenanceUrlRegex();

    /// <summary>Avisos de revisión de solicitudes docentes: /LaboratoryOperations/Solicitudes/Revisar?id={n}.</summary>
    [GeneratedRegex(@"^/LaboratoryOperations/Solicitudes/Revisar\?id=(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex RequestReviewUrlRegex();

    /// <summary>Avisos de revisión de pedidos de cambio de material: /LaboratoryOperations/Solicitudes/RevisarCambio?id={n}.</summary>
    [GeneratedRegex(@"^/LaboratoryOperations/Solicitudes/RevisarCambio\?id=(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex MaterialChangeReviewUrlRegex();

    /// <summary>
    /// Acciones del historial que abren o cierran un pedido de cambio de material (L-3): el pedido sigue
    /// pendiente mientras la más reciente de estas acciones sea «Pidió cambio de material» (la misma regla
    /// que SidebarCountsService y PendingMaterialChangeReviewAsync).
    /// </summary>
    private static readonly PlanningReviewAction[] MaterialChangeActions =
    [
        PlanningReviewAction.MaterialChangeRequested, PlanningReviewAction.MaterialChangeApproved,
        PlanningReviewAction.MaterialChangeRejected, PlanningReviewAction.MaterialChangeWithdrawn
    ];

    private readonly ApplicationDbContext _context;
    private readonly IArticleAvailabilityService _availability;
    private readonly IMemoryCache _cache;
    private readonly ILogger<NotificationAlertService> _logger;

    public NotificationAlertService(
        ApplicationDbContext context,
        IArticleAvailabilityService availability,
        IMemoryCache cache,
        ILogger<NotificationAlertService> logger)
    {
        _context = context;
        _availability = availability;
        _cache = cache;
        _logger = logger;
    }

    // ==================== Filas proyectadas ====================

    private sealed class MaintenanceRow
    {
        public int Id { get; set; }
        public int ManagementId { get; set; }
        public DateTime ScheduledDate { get; set; }
        public MaintenanceType MaintenanceType { get; set; }
        public string? InventoryNumber { get; set; }
        public string? EquipmentName { get; set; }
    }

    private sealed class LoanRow
    {
        public int Id { get; set; }
        public int ManagementId { get; set; }
        public DateTime EstimatedReturnDate { get; set; }
        public string? InventoryNumber { get; set; }
    }

    private sealed class AcquisitionRow
    {
        public int RequestId { get; set; }
        public int? ManagementId { get; set; }
        public DateTime Date { get; set; }
    }

    /// <summary>Práctica del docente para sus avisos calculados (hoy/mañana, observada, reposición).</summary>
    private sealed class TeacherPlanningRow
    {
        public int Id { get; set; }
        public DateTime ScheduledDate { get; set; }
        public TimeSpan? StartTime { get; set; }
        public TimeSpan? EndTime { get; set; }
        public string PracticeName { get; set; } = string.Empty;
        public string? SubjectName { get; set; }
    }

    /// <summary>Salida L-3 abierta de una práctica ya terminada del docente (material sin devolver).</summary>
    private sealed class TeacherDepartureRow
    {
        public int Id { get; set; }
        public int PlanningId { get; set; }
        public DateTime PlannedDate { get; set; }
        public string PracticeName { get; set; } = string.Empty;
        public string? SubjectName { get; set; }
    }

    private sealed class PersistedRow
    {
        public int Id { get; set; }
        public string Title { get; set; } = string.Empty;
        public string Message { get; set; } = string.Empty;
        public string? ActionUrl { get; set; }
        public string? IconClass { get; set; }
        public string? Scope { get; set; }
        public DateTime CreatedAt { get; set; }
        public bool IsRead { get; set; }
    }

    /// <summary>
    /// Resultado de una categoría calculada: <see cref="Total"/> es el conteo sin truncar y
    /// <see cref="Items"/> trae como máximo 20 ítems (o todos, en categorías evaluadas en memoria).
    /// </summary>
    private sealed class CategoryResult
    {
        public CategoryResult(int total, List<NotificationItem> items, bool uniformUrgency)
        {
            Total = total;
            Items = items;
            UniformUrgency = uniformUrgency;
        }

        public int Total { get; set; }
        public List<NotificationItem> Items { get; }

        /// <summary>True si toda la categoría comparte urgencia: el total cuenta como crítico o no según esa urgencia.</summary>
        public bool UniformUrgency { get; }
    }

    // ==================== Feed ====================

    public async Task<NotificationFeed> GetFeedAsync(NotificationQuery query, CancellationToken cancellationToken = default)
    {
        var today = query.Today.Date;
        var scope = NormalizeScope(query.Scope);
        var filterTerm = query.Filter?.Trim();

        // Dominios que esta combinación de página + rol puede ver.
        var includeMaintenance = query.Audience.CanSeeMaintenance && scope
            is NotificationScopes.Dashboard or NotificationScopes.All or NotificationScopes.Maintenance;
        var includePlanning = query.Audience.CanSeePlanning && scope
            is NotificationScopes.Dashboard or NotificationScopes.All or NotificationScopes.Planning;
        var includeAcquisitions = query.Audience.CanSeeAcquisitions && scope
            is NotificationScopes.Dashboard or NotificationScopes.All or NotificationScopes.Acquisition or NotificationScopes.Request;
        var includeDepartures = query.Audience.CanSeeDepartures && scope
            is NotificationScopes.Dashboard or NotificationScopes.All or NotificationScopes.Departure;
        var includeClosure = query.Audience.CanSeeClosure && scope
            is NotificationScopes.Dashboard or NotificationScopes.All or NotificationScopes.Planning;

        // ---------- Persistidos (la auto-resolución marca leídos y los saca del resultado) ----------
        var (persistedTotal, persistedItems, persistedGroupCounts, persistedMaintenancePaths, persistedTeacherRequestUrls) =
            await LoadPersistedAsync(query, scope, filterTerm, cancellationToken);

        // ---------- Calculados ----------
        var categories = new List<CategoryResult>();
        if (includeMaintenance)
        {
            categories.AddRange(await BuildMaintenanceCategoriesAsync(query, today, filterTerm, cancellationToken));
        }

        if (includeDepartures)
        {
            categories.AddRange(await BuildDepartureCategoriesAsync(query, today, filterTerm, cancellationToken));
        }

        if (includeAcquisitions)
        {
            categories.AddRange(await BuildAcquisitionCategoriesAsync(query, today, filterTerm, cancellationToken));
        }

        if (includePlanning)
        {
            categories.AddRange(await BuildPlanningCategoriesAsync(today, filterTerm, cancellationToken));
        }

        if (includeClosure)
        {
            categories.AddRange(await BuildClosureCategoriesAsync(today, filterTerm, cancellationToken));
        }

        // Docente (claim person_id): avisos de SUS prácticas en cualquier rol de gestión que combine.
        if (query.Audience.TeacherPersonId is int teacherPersonId && scope
            is NotificationScopes.Dashboard or NotificationScopes.All or NotificationScopes.Planning)
        {
            categories.AddRange(await BuildTeacherCategoriesAsync(teacherPersonId, today, filterTerm, cancellationToken));
        }

        // Filtro de texto exacto sobre los calculados (Title/Message, sin distinguir mayúsculas).
        if (!string.IsNullOrWhiteSpace(filterTerm))
        {
            foreach (var category in categories)
            {
                var removed = category.Items.RemoveAll(i => !MatchesFilter(i, filterTerm));
                category.Total = Math.Max(category.Total - removed, category.Items.Count);
            }
        }

        // Un "próximo" calculado no debe duplicar el aviso persistido (asignación) del mismo mantenimiento
        // (comparación por la ruta sin querystring). Vencidos y de hoy se muestran siempre: son más urgentes.
        var computed = new List<NotificationItem>();
        foreach (var category in categories)
        {
            foreach (var item in category.Items)
            {
                if (item.Urgency == NotificationUrgency.Info
                    && item.Domain == NotificationDomains.Maintenance
                    && item.Url != null
                    && item.Url.StartsWith("/Maintenances/Details/", StringComparison.OrdinalIgnoreCase)
                    && persistedMaintenancePaths.Contains(item.Url.Split('?')[0]))
                {
                    category.Total--;
                    continue;
                }

                // El docente ya tiene guardado el aviso de «Solicitud observada» de esa práctica (lo crea
                // TeacherRequestService al observarla): el calculado del mismo tipo y enlace no se duplica.
                if (item.Url != null
                    && item.SyntheticKey?.StartsWith("doc-observed-", StringComparison.Ordinal) == true
                    && persistedTeacherRequestUrls.Contains(item.Url))
                {
                    category.Total--;
                    continue;
                }

                computed.Add(item);
            }
        }

        // ---------- Totales (siempre sin truncar) ----------
        var computedTotal = categories.Sum(c => Math.Max(c.Total, 0));
        var computedCritical = categories.Sum(c => c.UniformUrgency
            ? (IsCritical(c.Items.Count > 0 ? c.Items[0] : null) ? Math.Max(c.Total, 0) : 0)
            : c.Items.Count(IsCritical));

        var groupCounts = NewGroupCounts();
        foreach (var (group, count) in persistedGroupCounts)
        {
            groupCounts[group] += count;
        }
        foreach (var category in categories)
        {
            if (category.Items.Select(i => i.Group).Distinct().Count() > 1)
            {
                // Categoría mixta (p. ej. preventivo: unidades normales + "revisar datos"): sus ítems no están
                // truncados, así que el total se reparte contando cada ítem en su propio grupo.
                foreach (var item in category.Items)
                {
                    groupCounts[item.Group] += 1;
                }
                continue;
            }

            var group = category.Items.Count > 0 ? category.Items[0].Group : NotificationGroups.Other;
            groupCounts[group] += Math.Max(category.Total, 0);
        }

        var items = persistedItems
            .Concat(computed)
            .OrderBy(i => NotificationUrgency.Rank(i.Urgency))
            .ThenBy(i => i.IsPersisted ? 1 : 0)
            // Calculados: el más próximo/antiguo primero. Persistidos: el más reciente primero.
            .ThenBy(i => i.IsPersisted ? -i.SortDate.Ticks : i.SortDate.Ticks)
            .Take(Math.Max(query.Take, 0))
            .ToList();

        return new NotificationFeed(
            Count: persistedTotal + computedTotal,
            CriticalCount: computedCritical,
            GroupCounts: groupCounts,
            Items: items);
    }

    // ==================== Persistidos ====================

    private async Task<(int Total, List<NotificationItem> Items, Dictionary<string, int> GroupCounts, HashSet<string> MaintenancePaths,
        HashSet<string> TeacherRequestUrls)>
        LoadPersistedAsync(NotificationQuery query, string scope, string? filterTerm, CancellationToken cancellationToken)
    {
        var persistedQuery = BuildPersistedQuery(query, scope);

        if (!string.IsNullOrWhiteSpace(filterTerm))
        {
            var term = filterTerm.Trim().ToLower();
            persistedQuery = persistedQuery.Where(n =>
                n.Title.ToLower().Contains(term) ||
                n.Message.ToLower().Contains(term) ||
                (n.ActionUrl != null && n.ActionUrl.ToLower().Contains(term)) ||
                (n.IconClass != null && n.IconClass.ToLower().Contains(term)));
        }

        // ---------- Auto-resolución ----------
        // Mantenimientos inexistentes o cerrados retiran su aviso; las solicitudes docentes cuya planificación
        // no existe, está borrada o ya no está en "Solicitada" también; y los pedidos de cambio de material ya
        // resueltos (aprobados, rechazados o retirados) retiran el aviso de su bandeja (limpia el backlog
        // histórico sin scripts).
        var unreadRaw = await persistedQuery
            .Select(n => new { n.Id, n.ActionUrl })
            .ToListAsync(cancellationToken);

        var maintenanceIdByNotification = new Dictionary<int, int>();
        var requestIdByNotification = new Dictionary<int, int>();
        var changeIdByNotification = new Dictionary<int, int>();
        foreach (var row in unreadRaw)
        {
            if (row.ActionUrl == null) continue;
            var maintenanceMatch = MaintenanceUrlRegex().Match(row.ActionUrl);
            if (maintenanceMatch.Success && int.TryParse(maintenanceMatch.Groups[1].Value, out var maintenanceId))
            {
                maintenanceIdByNotification[row.Id] = maintenanceId;
                continue;
            }
            var requestMatch = RequestReviewUrlRegex().Match(row.ActionUrl);
            if (requestMatch.Success && int.TryParse(requestMatch.Groups[1].Value, out var planningId))
            {
                requestIdByNotification[row.Id] = planningId;
                continue;
            }
            var changeMatch = MaterialChangeReviewUrlRegex().Match(row.ActionUrl);
            if (changeMatch.Success && int.TryParse(changeMatch.Groups[1].Value, out var changePlanningId))
            {
                changeIdByNotification[row.Id] = changePlanningId;
            }
        }

        var staleIds = new HashSet<int>();

        // (a) Mantenimientos: inexistentes, completados o cancelados.
        if (maintenanceIdByNotification.Count > 0)
        {
            var maintenanceIds = maintenanceIdByNotification.Values.Distinct().ToList();
            var statuses = await _context.Maintenances
                .AsNoTracking()
                .Where(m => maintenanceIds.Contains(m.Id))
                .Select(m => new { m.Id, m.Status })
                .ToListAsync(cancellationToken);
            var statusById = statuses.ToDictionary(x => x.Id, x => x.Status);

            var deadMaintenanceIds = maintenanceIds
                .Where(id => !statusById.TryGetValue(id, out var status)
                    || status is MaintenanceStatus.Completed or MaintenanceStatus.Cancelled)
                .ToHashSet();
            foreach (var (notificationId, maintenanceId) in maintenanceIdByNotification)
            {
                if (deadMaintenanceIds.Contains(maintenanceId)) staleIds.Add(notificationId);
            }
        }

        // (b) Solicitudes docentes y pedidos de cambio: planificación inexistente, borrada (filtro global
        // IsDeleted), ya resuelta o con el cambio de material ya resuelto.
        if (requestIdByNotification.Count > 0 || changeIdByNotification.Count > 0)
        {
            var planningIds = requestIdByNotification.Values.Concat(changeIdByNotification.Values).Distinct().ToList();
            // IgnoreQueryFilters: las borradas lógicamente también deben resolver su aviso.
            var plannings = await _context.Plannings
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Where(p => planningIds.Contains(p.Id))
                .Select(p => new { p.Id, p.IsDeleted, p.Status })
                .ToListAsync(cancellationToken);
            var planningById = plannings.ToDictionary(x => x.Id);

            foreach (var (notificationId, planningId) in requestIdByNotification)
            {
                if (!planningById.TryGetValue(planningId, out var plan)
                    || plan.IsDeleted
                    || plan.Status != PlanningStatus.Requested)
                {
                    staleIds.Add(notificationId);
                }
            }

            // (c) Pedidos de cambio de material: el pedido está pendiente cuando la última acción de cambio
            // (CreatedDate y luego Id) sigue siendo «Pidió cambio de material»; si ya se aprobó, rechazó o
            // retiró (o la planificación no existe o está borrada), el aviso de la bandeja se resuelve.
            if (changeIdByNotification.Count > 0)
            {
                var changes = await _context.PlanningReviews
                    .AsNoTracking()
                    .Where(r => planningIds.Contains(r.PlanningId) && MaterialChangeActions.Contains(r.Action))
                    .Select(r => new { r.PlanningId, r.Action, r.CreatedDate, r.Id })
                    .ToListAsync(cancellationToken);
                var pendingChangePlannings = changes
                    .GroupBy(r => r.PlanningId)
                    .Where(g => g.OrderByDescending(r => r.CreatedDate).ThenByDescending(r => r.Id).First().Action
                        == PlanningReviewAction.MaterialChangeRequested)
                    .Select(g => g.Key)
                    .ToHashSet();

                foreach (var (notificationId, planningId) in changeIdByNotification)
                {
                    if (!planningById.TryGetValue(planningId, out var plan)
                        || plan.IsDeleted
                        || !pendingChangePlannings.Contains(planningId))
                    {
                        staleIds.Add(notificationId);
                    }
                }
            }
        }

        var excludedIds = new HashSet<int>(staleIds);
        if (query.User != null)
        {
            foreach (var row in unreadRaw)
            {
                if (!NotificationLinkAccess.CanOpen(row.ActionUrl, query.User)) excludedIds.Add(row.Id);
            }
        }
        if (staleIds.Count > 0)
        {
            var staleNotifications = await _context.Notifications
                .AsTracking()
                .Where(n => staleIds.Contains(n.Id))
                .ToListAsync(cancellationToken);
            foreach (var notification in staleNotifications)
            {
                notification.IsRead = true;
            }

            if (staleNotifications.Count > 0)
            {
                await _context.SaveChangesAsync(cancellationToken);
            }
        }

        // Rutas de mantenimiento con aviso persistido vigente (para no duplicar los calculados).
        var maintenancePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in unreadRaw)
        {
            if (excludedIds.Contains(row.Id) || row.ActionUrl == null) continue;
            var path = row.ActionUrl.Split('?')[0];
            if (path.StartsWith("/Maintenances/Details/", StringComparison.OrdinalIgnoreCase))
            {
                maintenancePaths.Add(path);
            }
        }

        // Enlaces del portal docente con aviso persistido vigente (para no duplicar el calculado
        // «Solicitud observada» del mismo tipo y práctica).
        var teacherRequestUrls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in unreadRaw)
        {
            if (excludedIds.Contains(row.Id) || row.ActionUrl == null) continue;
            if (row.ActionUrl.StartsWith("/Docente/Solicitud", StringComparison.OrdinalIgnoreCase))
            {
                teacherRequestUrls.Add(row.ActionUrl);
            }
        }

        var total = unreadRaw.Count(r => !excludedIds.Contains(r.Id));

        var persistedTake = Math.Min(Math.Max(query.Take * 2, MaxItemsPerCategory), 100);
        var rows = await persistedQuery
            .Where(n => !excludedIds.Contains(n.Id))
            .OrderByDescending(n => n.CreatedAt)
            .Take(persistedTake)
            .Select(n => new PersistedRow
            {
                Id = n.Id,
                Title = n.Title,
                Message = n.Message,
                ActionUrl = n.ActionUrl,
                IconClass = n.IconClass,
                Scope = n.Scope,
                CreatedAt = n.CreatedAt,
                IsRead = n.IsRead
            })
            .ToListAsync(cancellationToken);

        var items = rows.Select(MapPersistedItem).ToList();

        // Totales por grupo (sin truncar), con el mismo filtro ya aplicado.
        var groupCounts = NewGroupCounts();
        var byScope = await persistedQuery
            .Where(n => !excludedIds.Contains(n.Id))
            .GroupBy(n => n.Scope)
            .Select(g => new { Scope = g.Key, Count = g.Count() })
            .ToListAsync(cancellationToken);
        foreach (var entry in byScope)
        {
            groupCounts[MapPersistedGroup(entry.Scope)] += entry.Count;
        }

        return (total, items, groupCounts, maintenancePaths, teacherRequestUrls);
    }

    /// <summary>
    /// Filtro base de los avisos guardados: usuario y no leídos; alcance de la página
    /// (<see cref="ApplyPersistedScope"/>); y gestión (ManagementId/ManagementType). Lo usan el feed
    /// y «Marcar todas como leídas», para que el marcado solo alcance lo que el usuario ve.
    /// La exclusión por <see cref="NotificationLinkAccess.CanOpen"/> se aplica en memoria después
    /// de traer las filas, igual que en <see cref="LoadPersistedAsync"/>.
    /// </summary>
    private IQueryable<Notification> BuildPersistedQuery(NotificationQuery query, string scope)
    {
        var persistedQuery = _context.Notifications
            .AsNoTracking()
            .Where(n => n.UserId == query.UserId && !n.IsRead);

        persistedQuery = ApplyPersistedScope(persistedQuery, scope);

        if (query.ManagementId.HasValue)
        {
            var token = $"managementid={query.ManagementId.Value}";
            persistedQuery = persistedQuery.Where(n =>
                n.ManagementId == query.ManagementId.Value ||
                (n.ManagementId == null &&
                    (n.ActionUrl == null ||
                     !n.ActionUrl.ToLower().Contains("managementid=") ||
                     n.ActionUrl.ToLower().Contains(token))));
        }

        if (query.ManagementType.HasValue)
        {
            var typeToken = $"managementtype={query.ManagementType.Value.ToString().ToLower()}";
            persistedQuery = persistedQuery.Where(n =>
                n.ManagementType == query.ManagementType.Value ||
                (n.ManagementType == null &&
                    (n.ActionUrl == null ||
                     !n.ActionUrl.ToLower().Contains("managementtype=") ||
                     n.ActionUrl.ToLower().Contains(typeToken))));
        }

        return persistedQuery;
    }

    private static NotificationItem MapPersistedItem(PersistedRow row) => new()
    {
        Id = row.Id,
        Title = row.Title,
        Message = row.Message,
        Url = row.ActionUrl,
        Icon = row.IconClass,
        SortDate = row.CreatedAt,
        Time = row.CreatedAt.ToBolivia().ToString("dd/MM HH:mm"),
        Group = MapPersistedGroup(row.Scope),
        Urgency = NotificationUrgency.Info,
        Domain = MapPersistedDomain(row.Scope),
        IsRead = row.IsRead
    };

    /// <summary>Filtro de alcance de los persistidos. Para dashboard/all no se filtra por scope.</summary>
    private static IQueryable<Notification> ApplyPersistedScope(IQueryable<Notification> query, string scope)
    {
        if (scope is NotificationScopes.Dashboard or NotificationScopes.All)
        {
            return query;
        }

        if (scope == NotificationScopes.Planning)
        {
            return query.Where(n => n.Scope == NotificationScopes.Planning);
        }

        if (scope == NotificationScopes.Maintenance)
        {
            return query.Where(n =>
                n.Scope == NotificationScopes.Maintenance ||
                (n.Scope == null &&
                    (n.Title.ToLower().Contains("mantenimiento") ||
                     n.Message.ToLower().Contains("mantenimiento") ||
                     (n.ActionUrl != null && n.ActionUrl.ToLower().Contains("/maintenances")) ||
                     (n.IconClass != null && (n.IconClass.ToLower().Contains("wrench") || n.IconClass.ToLower().Contains("tools"))))));
        }

        if (scope == NotificationScopes.Acquisition)
        {
            return query.Where(n =>
                n.Scope == NotificationScopes.Acquisition ||
                (n.Scope == null &&
                    (n.Title.ToLower().Contains("adquis") ||
                     n.Message.ToLower().Contains("adquis") ||
                     n.Title.ToLower().Contains("compra") ||
                     n.Message.ToLower().Contains("compra") ||
                     (n.ActionUrl != null && n.ActionUrl.ToLower().Contains("/acquisitions")) ||
                     (n.IconClass != null && (n.IconClass.ToLower().Contains("shopping") || n.IconClass.ToLower().Contains("cart"))))));
        }

        if (scope == NotificationScopes.Request)
        {
            return query.Where(n =>
                n.Scope == NotificationScopes.Request ||
                (n.Scope == null &&
                    (n.Title.ToLower().Contains("solicitud") ||
                     n.Message.ToLower().Contains("solicitud") ||
                     (n.ActionUrl != null && n.ActionUrl.ToLower().Contains("/requests"))) &&
                    !n.Title.ToLower().Contains("adquis") &&
                    !n.Message.ToLower().Contains("adquis") &&
                    !n.Title.ToLower().Contains("compra") &&
                    !n.Message.ToLower().Contains("compra") &&
                    (n.IconClass == null || (!n.IconClass.ToLower().Contains("shopping") && !n.IconClass.ToLower().Contains("cart")))));
        }

        if (scope == NotificationScopes.Departure)
        {
            return query.Where(n =>
                n.Scope == NotificationScopes.Departure ||
                (n.Scope == null &&
                    (n.Title.ToLower().Contains("préstamo") ||
                     n.Title.ToLower().Contains("prestamo") ||
                     n.Title.ToLower().Contains("salida") ||
                     n.Message.ToLower().Contains("préstamo") ||
                     n.Message.ToLower().Contains("prestamo") ||
                     n.Message.ToLower().Contains("salida") ||
                     (n.ActionUrl != null && n.ActionUrl.ToLower().Contains("/departures")))));
        }

        return query;
    }

    private static string MapPersistedGroup(string? scope) => scope switch
    {
        NotificationScopes.Maintenance => NotificationGroups.Upcoming,
        NotificationScopes.Acquisition => NotificationGroups.Acquisitions,
        NotificationScopes.Departure => NotificationGroups.Departures,
        NotificationScopes.Planning => NotificationGroups.Planning,
        _ => NotificationGroups.Other
    };

    private static string MapPersistedDomain(string? scope) => scope switch
    {
        NotificationScopes.Maintenance => NotificationDomains.Maintenance,
        NotificationScopes.Planning => NotificationDomains.Planning,
        NotificationScopes.Departure => NotificationDomains.Departure,
        NotificationScopes.Acquisition or NotificationScopes.Request => NotificationDomains.Acquisition,
        _ => NotificationDomains.General
    };

    /// <summary>
    /// Filtro por dominio traducido a consulta (espejo exacto de <see cref="MapPersistedDomain"/>):
    /// lo usa «Marcar todas como leídas» del Centro de notificaciones.
    /// </summary>
    private static IQueryable<Notification> ApplyPersistedDomain(IQueryable<Notification> query, string domain) => domain switch
    {
        NotificationDomains.Maintenance => query.Where(n => n.Scope == NotificationScopes.Maintenance),
        NotificationDomains.Planning => query.Where(n => n.Scope == NotificationScopes.Planning),
        NotificationDomains.Departure => query.Where(n => n.Scope == NotificationScopes.Departure),
        NotificationDomains.Acquisition => query.Where(n =>
            n.Scope == NotificationScopes.Acquisition || n.Scope == NotificationScopes.Request),
        NotificationDomains.General => query.Where(n =>
            n.Scope != NotificationScopes.Maintenance &&
            n.Scope != NotificationScopes.Planning &&
            n.Scope != NotificationScopes.Departure &&
            n.Scope != NotificationScopes.Acquisition &&
            n.Scope != NotificationScopes.Request),
        _ => query
    };

    // ==================== A) Mantenimientos ====================

    private async Task<List<CategoryResult>> BuildMaintenanceCategoriesAsync(
        NotificationQuery query, DateTime today, string? filterTerm, CancellationToken cancellationToken)
    {
        var typeQuery = query.ManagementType.HasValue ? $"&ManagementType={query.ManagementType.Value}" : string.Empty;

        var baseQuery = _context.Maintenances
            .AsNoTracking()
            .Where(m => m.ScheduledDate != null
                && m.Status != MaintenanceStatus.Completed
                && m.Status != MaintenanceStatus.Cancelled);

        if (query.ManagementId.HasValue)
        {
            baseQuery = baseQuery.Where(m => m.ManagementId == query.ManagementId.Value);
        }

        var projected = baseQuery.Select(m => new MaintenanceRow
        {
            Id = m.Id,
            ManagementId = m.ManagementId,
            ScheduledDate = m.ScheduledDate!.Value,
            MaintenanceType = m.MaintenanceType,
            InventoryNumber = m.EquipmentUnit != null ? m.EquipmentUnit.InventoryNumber : null,
            EquipmentName = m.EquipmentUnit != null && m.EquipmentUnit.Equipment != null ? m.EquipmentUnit.Equipment.Name : null
        });

        // Coincidencia aproximada en servidor: los términos típicos viven en unidad/equipo
        // (el título es constante por categoría y el filtro exacto se aplica al final).
        if (!string.IsNullOrWhiteSpace(filterTerm))
        {
            var term = filterTerm.Trim().ToLower();
            projected = projected.Where(m =>
                term == "mantenimiento" ||
                (m.InventoryNumber != null && m.InventoryNumber.ToLower().Contains(term)) ||
                (m.EquipmentName != null && m.EquipmentName.ToLower().Contains(term)));
        }

        var results = new List<CategoryResult>();

        // Vencidos: sin límite inferior (el corte antiguo a 30 días era un bug).
        var overdueQuery = projected.Where(m => m.ScheduledDate < today);
        var overdueTotal = await overdueQuery.CountAsync(cancellationToken);
        var overdueRows = await overdueQuery
            .OrderBy(m => m.ScheduledDate)
            .Take(MaxItemsPerCategory)
            .ToListAsync(cancellationToken);
        results.Add(new CategoryResult(overdueTotal, overdueRows.Select(m => BuildMaintenanceItem(
            m, today, typeQuery,
            title: "Mantenimiento vencido",
            group: NotificationGroups.Overdue,
            urgency: NotificationUrgency.Danger,
            icon: "fas fa-exclamation-triangle text-danger")).ToList(), uniformUrgency: true));

        // De hoy.
        var todayQuery = projected.Where(m => m.ScheduledDate >= today && m.ScheduledDate < today.AddDays(1));
        var todayTotal = await todayQuery.CountAsync(cancellationToken);
        var todayRows = await todayQuery
            .OrderBy(m => m.ScheduledDate)
            .Take(MaxItemsPerCategory)
            .ToListAsync(cancellationToken);
        results.Add(new CategoryResult(todayTotal, todayRows.Select(m => BuildMaintenanceItem(
            m, today, typeQuery,
            title: "Mantenimiento para hoy",
            group: NotificationGroups.Today,
            urgency: NotificationUrgency.Warning,
            icon: "fas fa-calendar-day text-warning")).ToList(), uniformUrgency: true));

        // Próximos: hoy+1 .. hoy+7.
        var upcomingQuery = projected.Where(m => m.ScheduledDate > today && m.ScheduledDate <= today.AddDays(7));
        var upcomingTotal = await upcomingQuery.CountAsync(cancellationToken);
        var upcomingRows = await upcomingQuery
            .OrderBy(m => m.ScheduledDate)
            .Take(MaxItemsPerCategory)
            .ToListAsync(cancellationToken);
        results.Add(new CategoryResult(upcomingTotal, upcomingRows.Select(m => BuildMaintenanceItem(
            m, today, typeQuery,
            title: m.MaintenanceType switch
            {
                MaintenanceType.Preventivo => "Mantenimiento preventivo próximo",
                MaintenanceType.Correctivo => "Mantenimiento correctivo próximo",
                _ => "Mantenimiento próximo"
            },
            group: NotificationGroups.Upcoming,
            urgency: NotificationUrgency.Info,
            icon: "fas fa-tools text-info")).ToList(), uniformUrgency: true));

        // Próximo preventivo sugerido (Kardex L-48): dato del equipo, sin filtro de gestión.
        results.Add(await BuildPreventiveCategoryAsync(today, cancellationToken));

        return results;
    }

    private static NotificationItem BuildMaintenanceItem(
        MaintenanceRow m, DateTime today, string typeQuery, string title, string group, string urgency, string icon)
    {
        var date = m.ScheduledDate.Date;
        // "Resolver" lleva a donde se actúa: vencidos y de hoy se editan; los próximos solo se consultan.
        var url = group == NotificationGroups.Upcoming
            ? $"/Maintenances/Details/{m.Id}?ManagementId={m.ManagementId}{typeQuery}"
            : $"/Maintenances/Edit?id={m.Id}&ManagementId={m.ManagementId}{typeQuery}";
        return new NotificationItem
        {
            Id = -1_000_000 - m.Id,
            Title = title,
            Message = $"Unidad {m.InventoryNumber ?? "S/N"} · {m.EquipmentName}: programado para el {date:dd/MM/yyyy}.",
            Url = url,
            Icon = icon,
            SortDate = date,
            Time = RelativeDayLabel(today, date),
            SyntheticKey = $"mait-{m.Id}",
            Group = group,
            Urgency = urgency,
            Domain = NotificationDomains.Maintenance
        };
    }

    /// <summary>
    /// Kardex L-48: por unidad, el último mantenimiento completado con fecha sugerida. Se avisa si la fecha
    /// sugerida ya llegó (hoy+30) y todavía no existe un mantenimiento posterior de esa unidad (no cancelado,
    /// creado después o programado desde la fecha del completado).
    /// </summary>
    private async Task<CategoryResult> BuildPreventiveCategoryAsync(DateTime today, CancellationToken cancellationToken)
    {
        var horizon = today.AddDays(30);
        var completed = await _context.Maintenances
            .AsNoTracking()
            .Where(m => m.Status == MaintenanceStatus.Completed
                && m.SuggestedNextMaintenanceDate != null
                && m.SuggestedNextMaintenanceDate <= horizon)
            .Select(m => new
            {
                m.Id,
                m.EquipmentUnitId,
                ReferenceDate = m.EndDate ?? m.ScheduledDate ?? m.CreatedDate,
                SuggestedDate = m.SuggestedNextMaintenanceDate!.Value,
                InventoryNumber = m.EquipmentUnit != null ? m.EquipmentUnit.InventoryNumber : null,
                EquipmentName = m.EquipmentUnit != null && m.EquipmentUnit.Equipment != null ? m.EquipmentUnit.Equipment.Name : null
            })
            .ToListAsync(cancellationToken);

        // Último completado con sugerencia por unidad (evaluación completa: el total no se trunca).
        var latestByUnit = completed
            .GroupBy(c => c.EquipmentUnitId)
            .Select(g => g.OrderByDescending(c => c.ReferenceDate).First())
            .ToList();
        if (latestByUnit.Count == 0)
        {
            return new CategoryResult(0, [], uniformUrgency: false);
        }

        // ¿Ya se creó o programó un mantenimiento posterior de la unidad?
        var unitIds = latestByUnit.Select(c => c.EquipmentUnitId).ToList();
        var unitMaintenances = await _context.Maintenances
            .AsNoTracking()
            .Where(m => unitIds.Contains(m.EquipmentUnitId) && m.Status != MaintenanceStatus.Cancelled)
            .Select(m => new { m.Id, m.EquipmentUnitId, m.CreatedDate, m.ScheduledDate })
            .ToListAsync(cancellationToken);
        var byUnit = unitMaintenances
            .GroupBy(m => m.EquipmentUnitId)
            .ToDictionary(g => g.Key, g => g.ToList());

        // Estado real de cada unidad sin el filtro global: las eliminadas también se avisan (datos por confirmar).
        var unitById = (await _context.EquipmentUnits
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Where(u => unitIds.Contains(u.Id))
                .Select(u => new { u.Id, u.CurrentStatus, u.InventoryNumber, EquipmentName = u.Equipment != null ? u.Equipment.Name : null })
                .ToListAsync(cancellationToken))
            .ToDictionary(u => u.Id);

        var items = new List<NotificationItem>();
        foreach (var completedMaintenance in latestByUnit)
        {
            // Con fecha programada manda esa fecha: CreatedDate de los importados históricos es la fecha de importación.
            var alreadyProgrammed = byUnit.TryGetValue(completedMaintenance.EquipmentUnitId, out var rows) && rows.Any(r =>
                r.Id != completedMaintenance.Id &&
                (r.ScheduledDate.HasValue
                    ? r.ScheduledDate.Value.Date >= completedMaintenance.ReferenceDate.Date
                    : r.CreatedDate > completedMaintenance.ReferenceDate));
            if (alreadyProgrammed)
            {
                continue;
            }

            var date = completedMaintenance.SuggestedDate.Date;
            var unit = unitById.GetValueOrDefault(completedMaintenance.EquipmentUnitId);
            var inventory = unit?.InventoryNumber ?? completedMaintenance.InventoryNumber ?? "S/N";
            var equipmentName = unit?.EquipmentName ?? completedMaintenance.EquipmentName;

            // Unidad con datos por confirmar (importada) o de baja/eliminada: no es una alarma de mantenimiento,
            // pide confirmar/corregir los datos de la unidad en su ficha. No cuenta en CriticalCount (secondary).
            if (unit != null && DataReviewUnitStatuses.Contains(unit.CurrentStatus))
            {
                items.Add(new NotificationItem
                {
                    Id = -2_000_000 - completedMaintenance.EquipmentUnitId,
                    Title = $"Confirmar datos del equipo {inventory}",
                    Message = $"Unidad {inventory} · {equipmentName}: estado «{EnumHelper.GetDisplayName(unit.CurrentStatus)}». " +
                              $"Confirma o corrige sus datos; el historial sugiere mantenimiento para el {date:dd/MM/yyyy}.",
                    Url = $"/EquipmentUnits/Edit?id={completedMaintenance.EquipmentUnitId}",
                    Icon = "fas fa-clipboard-check text-secondary",
                    SortDate = date,
                    Time = RelativeDayLabel(today, date),
                    SyntheticKey = $"prev-{completedMaintenance.EquipmentUnitId}",
                    Group = NotificationGroups.DataReview,
                    Urgency = NotificationUrgency.Secondary,
                    Domain = NotificationDomains.Maintenance
                });
                continue;
            }

            var (title, urgency) = date < today
                ? ("Preventivo vencido según el historial del equipo", NotificationUrgency.Danger)
                : date <= today.AddDays(7)
                    ? ("Preventivo por programar", NotificationUrgency.Warning)
                    : ("Preventivo sugerido", NotificationUrgency.Info);

            items.Add(new NotificationItem
            {
                Id = -2_000_000 - completedMaintenance.EquipmentUnitId,
                Title = title,
                Message = $"Unidad {inventory} · {equipmentName}: próximo mantenimiento sugerido para el {date:dd/MM/yyyy}. Aún no está programado.",
                // "Resolver" lleva al formulario donde se programa el preventivo de esa unidad.
                Url = $"/Maintenances/Create?equipmentUnitId={completedMaintenance.EquipmentUnitId}",
                Icon = "fas fa-calendar-check text-primary",
                SortDate = date,
                Time = RelativeDayLabel(today, date),
                SyntheticKey = $"prev-{completedMaintenance.EquipmentUnitId}",
                Group = NotificationGroups.Preventive,
                Urgency = urgency,
                Domain = NotificationDomains.Maintenance
            });
        }

        items.Sort((a, b) => a.SortDate.CompareTo(b.SortDate));
        return new CategoryResult(items.Count, items, uniformUrgency: false);
    }

    // ==================== B) Préstamos ====================

    private async Task<List<CategoryResult>> BuildDepartureCategoriesAsync(
        NotificationQuery query, DateTime today, string? filterTerm, CancellationToken cancellationToken)
    {
        var baseQuery = _context.Departures
            .AsNoTracking()
            .Where(d => d.ActualReturnDate == null
                && d.Status != LoanStatus.Returned
                && d.Status != LoanStatus.Cancelled
                && d.EstimatedReturnDate != null);

        if (query.ManagementId.HasValue)
        {
            baseQuery = baseQuery.Where(d => d.ManagementId == query.ManagementId.Value);
        }

        var projected = baseQuery.Select(d => new LoanRow
        {
            Id = d.Id,
            ManagementId = d.ManagementId,
            EstimatedReturnDate = d.EstimatedReturnDate!.Value,
            InventoryNumber = d.EquipmentUnit != null ? d.EquipmentUnit.InventoryNumber : null
        });

        if (!string.IsNullOrWhiteSpace(filterTerm))
        {
            var term = filterTerm.Trim().ToLower();
            projected = projected.Where(d => d.InventoryNumber != null && d.InventoryNumber.ToLower().Contains(term));
        }

        var results = new List<CategoryResult>();

        // Vencidos: sin límite inferior.
        var overdueQuery = projected.Where(d => d.EstimatedReturnDate < today);
        var overdueTotal = await overdueQuery.CountAsync(cancellationToken);
        var overdueRows = await overdueQuery
            .OrderBy(d => d.EstimatedReturnDate)
            .Take(MaxItemsPerCategory)
            .ToListAsync(cancellationToken);
        results.Add(new CategoryResult(overdueTotal, overdueRows.Select(d => BuildLoanItem(
            d, today,
            title: "Préstamo vencido",
            group: NotificationGroups.Overdue,
            urgency: NotificationUrgency.Danger,
            icon: "fas fa-exclamation-triangle text-danger")).ToList(), uniformUrgency: true));

        // Por vencer: hoy .. hoy+7.
        var dueSoonQuery = projected.Where(d => d.EstimatedReturnDate >= today && d.EstimatedReturnDate <= today.AddDays(7));
        var dueSoonTotal = await dueSoonQuery.CountAsync(cancellationToken);
        var dueSoonRows = await dueSoonQuery
            .OrderBy(d => d.EstimatedReturnDate)
            .Take(MaxItemsPerCategory)
            .ToListAsync(cancellationToken);
        results.Add(new CategoryResult(dueSoonTotal, dueSoonRows.Select(d => BuildLoanItem(
            d, today,
            title: "Préstamo por vencer",
            group: NotificationGroups.Departures,
            urgency: NotificationUrgency.Warning,
            icon: "fas fa-exchange-alt text-warning")).ToList(), uniformUrgency: true));

        return results;
    }

    private static NotificationItem BuildLoanItem(
        LoanRow d, DateTime today, string title, string group, string urgency, string icon)
    {
        var date = d.EstimatedReturnDate.Date;
        return new NotificationItem
        {
            Id = -3_000_000 - d.Id,
            Title = title,
            Message = $"Unidad {d.InventoryNumber ?? "S/N"}: devolución estimada el {date:dd/MM/yyyy}.",
            // "Resolver" lleva a la edición de la salida (registrar/corregir la devolución).
            Url = $"/Departures/Edit?id={d.Id}&ManagementId={d.ManagementId}",
            Icon = icon,
            SortDate = date,
            Time = RelativeDayLabel(today, date),
            SyntheticKey = $"dept-{d.Id}",
            Group = group,
            Urgency = urgency,
            Domain = NotificationDomains.Departure
        };
    }

    // ==================== C) Adquisiciones ====================

    private async Task<List<CategoryResult>> BuildAcquisitionCategoriesAsync(
        NotificationQuery query, DateTime today, string? filterTerm, CancellationToken cancellationToken)
    {
        var typeQuery = query.ManagementType.HasValue ? $"&ManagementType={query.ManagementType.Value}" : string.Empty;
        // Registrar la compra (paso 6 del asistente) es de administradores; el Supervisor abre el detalle normal.
        string RequestUrl(int requestId, int? managementId) => query.Audience.CanManageAcquisitions
            ? $"/Requests/Details/{requestId}?IsWizard=true&ManagementId={managementId}{typeQuery}&Step=6"
            : $"/Requests/Details/{requestId}";

        var plannedQuery = _context.ManagementPlans
            .AsNoTracking()
            .Where(p => p.AcquisitionRequestId != null
                && p.AcquisitionRequest!.Type == RequestType.Purchasing
                && p.AcquisitionRequest.Status == RequestStatus.Pending
                && p.PlannedDate != null
                && p.PlannedDate.Value.Date >= today
                && p.PlannedDate.Value.Date <= today.AddDays(14));

        if (query.ManagementId.HasValue)
        {
            plannedQuery = plannedQuery.Where(p => p.ManagementId == query.ManagementId.Value);
        }

        var plannedTotal = await plannedQuery.CountAsync(cancellationToken);
        var plannedRows = await plannedQuery
            .OrderBy(p => p.PlannedDate)
            .Take(MaxItemsPerCategory)
            .Select(p => new AcquisitionRow
            {
                RequestId = p.AcquisitionRequestId!.Value,
                ManagementId = p.ManagementId,
                Date = p.PlannedDate!.Value
            })
            .ToListAsync(cancellationToken);

        var plannedItems = plannedRows.Select(r =>
        {
            var date = r.Date.Date;
            return new NotificationItem
            {
                Id = -4_000_000 - r.RequestId,
                Title = "Adquisición pendiente",
                Message = $"Solicitud #{r.RequestId}: revisar antes del {date:dd/MM/yyyy}.",
                Url = RequestUrl(r.RequestId, r.ManagementId),
                Icon = "fas fa-shopping-cart text-success",
                SortDate = date,
                Time = RelativeDayLabel(today, date),
                SyntheticKey = $"acq-{r.RequestId}",
                Group = NotificationGroups.Acquisitions,
                Urgency = NotificationUrgency.Success,
                Domain = NotificationDomains.Acquisition
            };
        }).ToList();

        // Solicitudes de compra pendientes con más de 14 días, excluyendo las ya planificadas.
        var plannedRequestIds = plannedRows.Select(r => r.RequestId).Distinct().ToList();
        var staleQuery = _context.Requests
            .AsNoTracking()
            .Where(r => r.Type == RequestType.Purchasing
                && r.Status == RequestStatus.Pending
                && (r.RequestDate ?? r.CreatedDate).Date <= today.AddDays(-14)
                && !plannedRequestIds.Contains(r.Id));

        if (query.ManagementId.HasValue)
        {
            staleQuery = staleQuery.Where(r => r.ManagementId == query.ManagementId.Value);
        }

        var staleTotal = await staleQuery.CountAsync(cancellationToken);
        var staleRows = await staleQuery
            .OrderBy(r => r.RequestDate ?? r.CreatedDate)
            .Take(MaxItemsPerCategory)
            .Select(r => new AcquisitionRow
            {
                RequestId = r.Id,
                ManagementId = r.ManagementId,
                Date = r.RequestDate ?? r.CreatedDate
            })
            .ToListAsync(cancellationToken);

        var staleItems = staleRows.Select(r =>
        {
            var date = r.Date.Date;
            return new NotificationItem
            {
                Id = -5_000_000 - r.RequestId,
                Title = "Adquisición requiere seguimiento",
                Message = $"Solicitud #{r.RequestId}: pendiente desde el {date:dd/MM/yyyy}.",
                Url = RequestUrl(r.RequestId, r.ManagementId),
                Icon = "fas fa-shopping-cart text-success",
                SortDate = date,
                Time = RelativeDayLabel(today, date),
                SyntheticKey = $"stale-{r.RequestId}",
                Group = NotificationGroups.Acquisitions,
                Urgency = NotificationUrgency.Success,
                Domain = NotificationDomains.Acquisition
            };
        }).ToList();

        return
        [
            new CategoryResult(plannedTotal, plannedItems, uniformUrgency: true),
            new CategoryResult(staleTotal, staleItems, uniformUrgency: true)
        ];
    }

    // ==================== D) Planificación ====================

    private async Task<List<CategoryResult>> BuildPlanningCategoriesAsync(DateTime today, string? filterTerm, CancellationToken cancellationToken)
    {
        var results = new List<CategoryResult>();

        // Prácticas de hoy (que ocupan ambiente y material).
        var todayCount = await _context.Plannings
            .AsNoTracking()
            .CountAsync(p => !p.IsDeleted
                && p.ScheduledDate >= today && p.ScheduledDate < today.AddDays(1)
                && !PlanningStatus.NonOccupying.Contains(p.Status), cancellationToken);
        AddAggregate(results, todayCount, new NotificationItem
        {
            Id = -6_000_001,
            Title = "Planificaciones de hoy",
            Message = $"{todayCount} práctica(s) programada(s) para hoy.",
            Url = "/LaboratoryOperations/Index",
            Icon = "fas fa-flask text-primary",
            SortDate = today,
            Time = "Hoy",
            SyntheticKey = $"plan-today-{today:yyyyMMdd}",
            Group = NotificationGroups.Today,
            Urgency = NotificationUrgency.Info,
            Domain = NotificationDomains.Planning
        }, filterTerm);

        // Prácticas esperando reposición.
        var recoveryCount = await _context.Plannings
            .AsNoTracking()
            .CountAsync(p => !p.IsDeleted && p.Status == PlanningStatus.PendingRecovery, cancellationToken);
        AddAggregate(results, recoveryCount, new NotificationItem
        {
            Id = -6_000_002,
            Title = "Prácticas por reponer",
            Message = $"{recoveryCount} práctica(s) esperan reposición.",
            Url = "/LaboratoryOperations/Reposiciones",
            Icon = "fas fa-undo-alt text-warning",
            SortDate = today,
            Time = "Pendiente",
            SyntheticKey = "plan-recovery",
            Group = NotificationGroups.Planning,
            Urgency = NotificationUrgency.Warning,
            Domain = NotificationDomains.Planning
        }, filterTerm);

        // Conflictos de stock de la semana (lunes..domingo), cálculo costoso cacheado 2 minutos.
        var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        var conflictCount = await GetWeekConflictCountAsync(monday, cancellationToken);
        AddAggregate(results, conflictCount, new NotificationItem
        {
            Id = -6_000_003,
            Title = "Conflictos de material esta semana",
            Message = $"{conflictCount} conflicto(s) de stock esta semana.",
            Url = "/LaboratoryOperations/Conflictos",
            Icon = "fas fa-exclamation-circle text-danger",
            SortDate = monday,
            Time = "Esta semana",
            SyntheticKey = $"plan-conflict-{monday:yyyyMMdd}",
            Group = NotificationGroups.Planning,
            Urgency = NotificationUrgency.Danger,
            Domain = NotificationDomains.Planning
        }, filterTerm);

        // Las devoluciones (vencidas y sin devolver) viven en la categoría de cierre, que también ven los roles de
        // gestión: así nadie las recibe dos veces.
        return results;
    }

    // ==================== E) Cierre de práctica (rol de cierre y gestión) ====================

    private const string ClosureUrl = PracticeClosureAccess.HomePage;

    /// <summary>
    /// Avisos del cierre del día: material por entregar hoy, material sin devolver de las prácticas de HOY que terminaron
    /// hace más de 2 horas y devoluciones vencidas (días anteriores). Cada salida cuenta en un solo aviso y los tres
    /// llevan a «Cierre de práctica», la pantalla que el rol de cierre sí puede abrir.
    /// </summary>
    private async Task<List<CategoryResult>> BuildClosureCategoriesAsync(DateTime today, string? filterTerm, CancellationToken cancellationToken)
    {
        var results = new List<CategoryResult>();
        var tomorrow = today.AddDays(1);

        // Prácticas aprobadas de hoy que todavía no tienen salida L-3 (ni abierta ni cerrada).
        var toDeliverCount = await _context.Plannings
            .AsNoTracking()
            .CountAsync(p => !p.IsDeleted
                && p.ScheduledDate >= today && p.ScheduledDate < tomorrow
                && p.Status == PlanningStatus.Approved
                && !_context.Departures.Any(d => d.PlanningId == p.Id && d.Status != LoanStatus.Cancelled), cancellationToken);
        AddAggregate(results, toDeliverCount, new NotificationItem
        {
            Id = -6_000_006,
            Title = "Material por entregar hoy",
            Message = $"{toDeliverCount} práctica(s) de hoy sin entrega de material registrada.",
            Url = ClosureUrl,
            Icon = "fas fa-truck-loading text-info",
            SortDate = today,
            Time = "Hoy",
            SyntheticKey = $"close-deliver-{today:yyyyMMdd}",
            Group = NotificationGroups.Planning,
            Urgency = NotificationUrgency.Info,
            Domain = NotificationDomains.Planning
        }, filterTerm);

        var open = await _context.Departures
            .AsNoTracking()
            // d.Planning != null: una práctica borrada (IsDeleted) queda fuera por el filtro global y su fecha
            // no puede proyectarse (antes daba error 500 en los avisos de todo el personal).
            .Where(d => d.PlanningId != null && d.Planning != null && (d.Status == LoanStatus.Active || d.Status == LoanStatus.Overdue))
            .Select(d => new
            {
                d.EstimatedReturnDate,
                PlannedDate = d.Planning!.ScheduledDate,
                PlannedEnd = d.Planning.EndTime
            })
            .ToListAsync(cancellationToken);

        // Vencidas: la devolución estimada (o, sin ella, la fecha de la práctica) es anterior a hoy.
        var overdue = open.Where(d => (d.EstimatedReturnDate ?? d.PlannedDate).Date < today).ToList();
        // Sin devolver: prácticas de HOY que terminaron hace más de 2 horas (las de días anteriores ya son vencidas).
        var unreturnedCutoff = BoliviaTime.Now.AddHours(-2);
        var unreturnedCount = open
            .Where(d => (d.EstimatedReturnDate ?? d.PlannedDate).Date >= today
                && d.PlannedDate.Date == today
                && d.PlannedDate.Date + (d.PlannedEnd ?? new TimeSpan(23, 59, 59)) < unreturnedCutoff)
            .Count();

        AddAggregate(results, unreturnedCount, new NotificationItem
        {
            Id = -6_000_005,
            Title = "Material sin devolver",
            Message = $"{unreturnedCount} salida(s) de prácticas de hoy que ya terminaron sin registrar la devolución.",
            Url = ClosureUrl,
            Icon = "fas fa-box-open text-warning",
            SortDate = today,
            Time = "Hoy",
            SyntheticKey = $"close-unreturned-{today:yyyyMMdd}",
            Group = NotificationGroups.Planning,
            Urgency = NotificationUrgency.Warning,
            Domain = NotificationDomains.Planning
        }, filterTerm);

        var earliest = overdue.Count > 0 ? overdue.Min(d => (d.EstimatedReturnDate ?? d.PlannedDate).Date) : today;
        AddAggregate(results, overdue.Count, new NotificationItem
        {
            Id = -6_000_004,
            Title = "Devoluciones de práctica vencidas",
            Message = $"{overdue.Count} práctica(s) de días anteriores con material sin devolver.",
            Url = ClosureUrl,
            Icon = "fas fa-hourglass-end text-danger",
            SortDate = earliest,
            Time = RelativeDayLabel(today, earliest),
            SyntheticKey = "close-returns",
            Group = NotificationGroups.Planning,
            Urgency = NotificationUrgency.Danger,
            Domain = NotificationDomains.Planning
        }, filterTerm);

        return results;
    }

    // ==================== F) Prácticas del docente (claim person_id) ====================

    /// <summary>Horario de la práctica («07:35–09:25»); «sin horario» si no tiene horas definidas.</summary>
    private static string TeacherScheduleText(TimeSpan? start, TimeSpan? end) =>
        start.HasValue ? $"{start:hh\\:mm}–{(end ?? start.Value):hh\\:mm}" : "sin horario";

    /// <summary>
    /// Avisos calculados del docente (NotificationAudience.TeacherPersonId → Planning.TeacherPersonId): práctica
    /// aprobada hoy o mañana, solicitud observada, práctica pendiente de reposición y material sin devolver de
    /// una práctica ya terminada (salida L-3 activa o vencida cuya devolución estimada —o la fecha de la
    /// práctica— es anterior a hoy, el mismo criterio que las devoluciones vencidas del cierre). Consultas
    /// AsNoTracking proyectadas que excluyen IsDeleted; todos los enlaces van a su portal /Docente/Solicitud,
    /// que NotificationLinkAccess permite abrir al rol Docente.
    /// </summary>
    private async Task<List<CategoryResult>> BuildTeacherCategoriesAsync(int personId, DateTime today,
        string? filterTerm, CancellationToken cancellationToken)
    {
        var results = new List<CategoryResult>();
        var tomorrow = today.AddDays(1);

        // 1) Prácticas aprobadas de hoy o de mañana: un aviso por práctica.
        var practices = await _context.Plannings
            .AsNoTracking()
            .Where(p => !p.IsDeleted
                && p.TeacherPersonId == personId
                && p.Status == PlanningStatus.Approved
                && p.ScheduledDate >= today
                && p.ScheduledDate < tomorrow.AddDays(1))
            .OrderBy(p => p.ScheduledDate)
            .Select(p => new TeacherPlanningRow
            {
                Id = p.Id,
                ScheduledDate = p.ScheduledDate,
                StartTime = p.StartTime,
                EndTime = p.EndTime,
                PracticeName = p.PracticeName,
                SubjectName = p.Subject != null ? p.Subject.Name : null
            })
            .ToListAsync(cancellationToken);

        var todayItems = practices
            .Where(p => p.ScheduledDate.Date == today)
            .Select(p => BuildTeacherPlanningItem(p, today, isToday: true))
            .Where(i => MatchesFilter(i, filterTerm))
            .ToList();
        results.Add(new CategoryResult(todayItems.Count, todayItems, uniformUrgency: true));

        var tomorrowItems = practices
            .Where(p => p.ScheduledDate.Date == tomorrow)
            .Select(p => BuildTeacherPlanningItem(p, today, isToday: false))
            .Where(i => MatchesFilter(i, filterTerm))
            .ToList();
        results.Add(new CategoryResult(tomorrowItems.Count, tomorrowItems, uniformUrgency: true));

        // 2) Solicitudes observadas: corrija y vuelva a enviar (sin duplicar el aviso guardado del mismo tipo).
        var observed = await _context.Plannings
            .AsNoTracking()
            .Where(p => !p.IsDeleted && p.TeacherPersonId == personId && p.Status == PlanningStatus.Observed)
            .OrderBy(p => p.ScheduledDate)
            .Select(p => new TeacherPlanningRow
            {
                Id = p.Id,
                ScheduledDate = p.ScheduledDate,
                StartTime = p.StartTime,
                EndTime = p.EndTime,
                PracticeName = p.PracticeName,
                SubjectName = p.Subject != null ? p.Subject.Name : null
            })
            .ToListAsync(cancellationToken);

        var observedItems = observed
            .Select(p => BuildTeacherStateItem(p, today, -7_500_000 - p.Id, $"doc-observed-{p.Id}",
                title: "Solicitud observada",
                message: $"Solicitud observada: corrija y vuelva a enviar · {p.SubjectName ?? "Sin materia"} · {p.PracticeName} ({p.ScheduledDate:dd/MM}).",
                urgency: NotificationUrgency.Warning,
                icon: "fas fa-comment-dots text-warning"))
            .Where(i => MatchesFilter(i, filterTerm))
            .ToList();
        results.Add(new CategoryResult(observedItems.Count, observedItems, uniformUrgency: true));

        // 3) Prácticas pendientes de reposición (día suspendido que espera reprogramación).
        var recovery = await _context.Plannings
            .AsNoTracking()
            .Where(p => !p.IsDeleted && p.TeacherPersonId == personId && p.Status == PlanningStatus.PendingRecovery)
            .OrderBy(p => p.ScheduledDate)
            .Select(p => new TeacherPlanningRow
            {
                Id = p.Id,
                ScheduledDate = p.ScheduledDate,
                StartTime = p.StartTime,
                EndTime = p.EndTime,
                PracticeName = p.PracticeName,
                SubjectName = p.Subject != null ? p.Subject.Name : null
            })
            .ToListAsync(cancellationToken);

        var recoveryItems = recovery
            .Select(p => BuildTeacherStateItem(p, today, -8_000_000 - p.Id, $"doc-recovery-{p.Id}",
                title: "Práctica por reponer",
                message: $"Práctica por reprogramar o reponer · {p.SubjectName ?? "Sin materia"} · {p.PracticeName} ({p.ScheduledDate:dd/MM}).",
                urgency: NotificationUrgency.Info,
                icon: "fas fa-undo-alt text-info"))
            .Where(i => MatchesFilter(i, filterTerm))
            .ToList();
        results.Add(new CategoryResult(recoveryItems.Count, recoveryItems, uniformUrgency: true));

        // 4) Material sin devolver de una práctica suya ya terminada: salida abierta cuya devolución estimada
        // (o la fecha de la práctica) es anterior a hoy. Grupo y dominio «Planificación»: el docente no puede
        // filtrar por «Préstamos» (ese filtro es de gestión).
        var unreturned = await _context.Departures
            .AsNoTracking()
            .Where(d => d.PlanningId != null
                && (d.Status == LoanStatus.Active || d.Status == LoanStatus.Overdue)
                && d.Planning!.TeacherPersonId == personId
                && !d.Planning.IsDeleted
                && (d.EstimatedReturnDate ?? d.Planning.ScheduledDate) < today)
            .OrderBy(d => d.Planning!.ScheduledDate)
            .Select(d => new TeacherDepartureRow
            {
                Id = d.Id,
                PlanningId = d.PlanningId!.Value,
                PlannedDate = d.Planning!.ScheduledDate,
                PracticeName = d.Planning.PracticeName,
                SubjectName = d.Planning.Subject != null ? d.Planning.Subject.Name : null
            })
            .ToListAsync(cancellationToken);

        var unreturnedItems = unreturned
            .Select(d => new NotificationItem
            {
                Id = -8_500_000 - d.Id,
                Title = "Material sin devolver",
                Message = $"Material sin devolver de su práctica del {d.PlannedDate:dd/MM} · {d.SubjectName ?? "Sin materia"} · {d.PracticeName}.",
                Url = $"/Docente/Solicitud?id={d.PlanningId}",
                Icon = "fas fa-box-open text-danger",
                SortDate = d.PlannedDate.Date,
                Time = RelativeDayLabel(today, d.PlannedDate.Date),
                SyntheticKey = $"doc-unreturned-{d.Id}",
                Group = NotificationGroups.Planning,
                Urgency = NotificationUrgency.Danger,
                Domain = NotificationDomains.Planning
            })
            .Where(i => MatchesFilter(i, filterTerm))
            .ToList();
        results.Add(new CategoryResult(unreturnedItems.Count, unreturnedItems, uniformUrgency: true));

        return results;
    }

    /// <summary>«Práctica hoy» / «Práctica mañana»: materia, práctica y horario, hacia el portal del docente.</summary>
    private static NotificationItem BuildTeacherPlanningItem(TeacherPlanningRow p, DateTime today, bool isToday) => new()
    {
        Id = -7_000_000 - p.Id,
        Title = isToday ? "Práctica hoy" : "Práctica mañana",
        Message = $"{p.SubjectName ?? "Sin materia"} · {p.PracticeName} · {TeacherScheduleText(p.StartTime, p.EndTime)}.",
        Url = $"/Docente/Solicitud?id={p.Id}",
        Icon = isToday ? "fas fa-flask text-warning" : "fas fa-flask text-info",
        SortDate = p.ScheduledDate.Date,
        Time = RelativeDayLabel(today, p.ScheduledDate.Date),
        SyntheticKey = $"doc-today-{p.Id}",
        Group = isToday ? NotificationGroups.Today : NotificationGroups.Upcoming,
        Urgency = isToday ? NotificationUrgency.Warning : NotificationUrgency.Info,
        Domain = NotificationDomains.Planning
    };

    /// <summary>Aviso de estado de una solicitud del docente (observada o por reponer) hacia su portal.</summary>
    private static NotificationItem BuildTeacherStateItem(TeacherPlanningRow p, DateTime today, int id, string syntheticKey,
        string title, string message, string urgency, string icon) => new()
    {
        Id = id,
        Title = title,
        Message = message,
        Url = $"/Docente/Solicitud?id={p.Id}",
        Icon = icon,
        SortDate = p.ScheduledDate.Date,
        Time = RelativeDayLabel(today, p.ScheduledDate.Date),
        SyntheticKey = syntheticKey,
        Group = NotificationGroups.Planning,
        Urgency = urgency,
        Domain = NotificationDomains.Planning
    };

    /// <summary>Agrega un aviso agregado de planificación solo si su conteo es positivo (y pasa el filtro).</summary>
    private static void AddAggregate(List<CategoryResult> results, int count, NotificationItem item, string? filterTerm)
    {
        if (count <= 0) return;
        if (!string.IsNullOrWhiteSpace(filterTerm) && !MatchesFilter(item, filterTerm)) return;
        results.Add(new CategoryResult(1, [item], uniformUrgency: true));
    }

    /// <summary>Conflictos de material de la semana: cacheado 2 minutos por fecha; ante error, 0.</summary>
    private async Task<int> GetWeekConflictCountAsync(DateTime monday, CancellationToken cancellationToken)
    {
        var cacheKey = $"{ConflictCachePrefix}{monday:yyyyMMdd}";
        if (_cache.TryGetValue(cacheKey, out int cached))
        {
            return cached;
        }

        try
        {
            var week = await _availability.GetRangeAsync(monday, monday.AddDays(6));
            _cache.Set(cacheKey, week.ConflictCount, TimeSpan.FromMinutes(2));
            return week.ConflictCount;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "No se pudieron calcular los conflictos de material de la semana del {Monday:dd/MM/yyyy}.", monday);
            return 0;
        }
    }

    // ==================== Historial y marcado ====================

    public async Task<IReadOnlyList<NotificationItem>> GetHistoryAsync(int userId, int take = 100, CancellationToken cancellationToken = default)
    {
        var rows = await _context.Notifications
            .AsNoTracking()
            .Where(n => n.UserId == userId)
            .OrderByDescending(n => n.CreatedAt)
            .Take(take)
            .Select(n => new PersistedRow
            {
                Id = n.Id,
                Title = n.Title,
                Message = n.Message,
                ActionUrl = n.ActionUrl,
                IconClass = n.IconClass,
                Scope = n.Scope,
                CreatedAt = n.CreatedAt,
                IsRead = n.IsRead
            })
            .ToListAsync(cancellationToken);

        return rows.Select(MapPersistedItem).ToList();
    }

    public async Task MarkAsReadAsync(int userId, int notificationId, CancellationToken cancellationToken = default)
    {
        if (notificationId <= 0) return;

        var notification = await _context.Notifications
            .AsTracking()
            .FirstOrDefaultAsync(n => n.Id == notificationId && n.UserId == userId, cancellationToken);
        if (notification == null || notification.IsRead) return;

        notification.IsRead = true;
        await _context.SaveChangesAsync(cancellationToken);
    }

    public async Task MarkAllAsReadAsync(int userId, CancellationToken cancellationToken = default)
    {
        var unread = await _context.Notifications
            .AsTracking()
            .Where(n => n.UserId == userId && !n.IsRead)
            .ToListAsync(cancellationToken);
        if (unread.Count == 0) return;

        foreach (var notification in unread)
        {
            notification.IsRead = true;
        }

        await _context.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// «Marcar todas como leídas» respetando lo que el usuario ve: solo los avisos guardados que pasan
    /// <see cref="BuildPersistedQuery"/> (usuario, no leídos, alcance y gestión) y cuyo enlace puede
    /// abrir su rol; con <paramref name="domain"/>, además solo ese dominio. Devuelve cuántos marcó.
    /// </summary>
    public async Task<int> MarkAllAsReadAsync(NotificationQuery query, string? domain = null, CancellationToken cancellationToken = default)
    {
        var scope = NormalizeScope(query.Scope);
        var persistedQuery = BuildPersistedQuery(query, scope);

        if (!string.IsNullOrWhiteSpace(domain))
        {
            persistedQuery = ApplyPersistedDomain(persistedQuery, domain.Trim().ToLowerInvariant());
        }

        // La exclusión por enlace que el rol no puede abrir es una comprobación en memoria
        // (NotificationLinkAccess), igual que en LoadPersistedAsync.
        var rows = await persistedQuery
            .Select(n => new { n.Id, n.ActionUrl })
            .ToListAsync(cancellationToken);

        var excludedIds = new HashSet<int>();
        if (query.User != null)
        {
            foreach (var row in rows)
            {
                if (!NotificationLinkAccess.CanOpen(row.ActionUrl, query.User)) excludedIds.Add(row.Id);
            }
        }

        var ids = rows.Where(r => !excludedIds.Contains(r.Id)).Select(r => r.Id).ToList();
        if (ids.Count == 0) return 0;

        var unread = await _context.Notifications
            .AsTracking()
            .Where(n => ids.Contains(n.Id))
            .ToListAsync(cancellationToken);
        foreach (var notification in unread)
        {
            notification.IsRead = true;
        }

        await _context.SaveChangesAsync(cancellationToken);
        return unread.Count;
    }

    // ==================== Utilidades ====================

    private static string NormalizeScope(string? scope)
    {
        var normalized = scope?.Trim().ToLowerInvariant();
        return string.IsNullOrEmpty(normalized) ? NotificationScopes.Dashboard : normalized;
    }

    private static Dictionary<string, int> NewGroupCounts() =>
        NotificationGroups.Order.ToDictionary(g => g, _ => 0);

    private static bool IsCritical(NotificationItem? item) =>
        item != null && item.Urgency is NotificationUrgency.Danger or NotificationUrgency.Warning;

    private static bool MatchesFilter(NotificationItem item, string? filterTerm) =>
        string.IsNullOrWhiteSpace(filterTerm)
        || item.Title.Contains(filterTerm.Trim(), StringComparison.OrdinalIgnoreCase)
        || item.Message.Contains(filterTerm.Trim(), StringComparison.OrdinalIgnoreCase);

    private static string RelativeDayLabel(DateTime today, DateTime targetDate)
    {
        var days = (targetDate.Date - today.Date).Days;
        return days switch
        {
            < 0 => $"Vencido hace {Math.Abs(days)} día(s)",
            0 => "Hoy",
            1 => "Mañana",
            _ => $"En {days} días"
        };
    }
}
