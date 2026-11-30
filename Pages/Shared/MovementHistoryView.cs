using Proyecto_Laboratorios_Univalle.Services;

namespace Proyecto_Laboratorios_Univalle.Pages.Shared;

/// <summary>
/// Modelo del partial _MovementHistory: cadena de reprogramaciones y reposiciones de una práctica.
/// <paramref name="CurrentPlanningId"/> resalta el extremo que es la práctica abierta; <paramref name="ShowL9Link"/>
/// ofrece «Ver en el L-9» (solo roles de gestión: el docente no tiene acceso a esa pantalla).
/// </summary>
public sealed record MovementHistoryView(IReadOnlyList<L9MovementStep> Steps, int? CurrentPlanningId, bool ShowL9Link);
