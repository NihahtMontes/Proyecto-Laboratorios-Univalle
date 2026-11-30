namespace Proyecto_Laboratorios_Univalle.Services;

/// <summary>
/// Ventanas efectivas de una práctica para un artículo (Entrega 3): sin reparto vale lo pedido durante todo su
/// horario; con reparto, cada fila activa de <see cref="Models.MaterialAllocation"/> recorta la cantidad al mínimo
/// entre lo repartido y lo pedido, dentro de la intersección del periodo con el horario de la práctica.
/// </summary>
/// <param name="Requested">Lo pedido por el docente (no cambia con el reparto).</param>
/// <param name="Demands">Ventanas con carga: una por fila con cantidad &gt; 0 que cruza el horario.</param>
/// <param name="MaxAssigned">Máximo asignado entre las filas aplicables (0 si todas son 0 o ninguna cruza).</param>
/// <param name="HasAllocation">True si la práctica tiene filas activas (aunque sean todas 0).</param>
public sealed record AllocationWindows(
    TimeSpan? StartTime,
    TimeSpan? EndTime,
    decimal Requested,
    IReadOnlyList<TimedDemand> Demands,
    decimal MaxAssigned,
    bool HasAllocation)
{
    /// <summary>Cantidad que la práctica demanda del artículo: el máximo asignado con reparto (0 si todo es 0); lo pedido sin reparto.</summary>
    public decimal Quantity => HasAllocation ? MaxAssigned : Requested;
}

/// <summary>
/// Helper puro del reparto de material por periodo (Entrega 3). Lo comparten la disponibilidad
/// (<see cref="ArticleAvailabilityService"/>), la validación de destino (<see cref="SlotValidationService"/>),
/// el portal del docente (<c>TeacherRequestService</c>) y <see cref="MaterialAllocationService"/>.
/// </summary>
public static class MaterialAllocationWindows
{
    /// <summary>
    /// Ventanas de una práctica. Sin filas activas: un solo <see cref="TimedDemand"/> con lo pedido durante todo su
    /// horario (como hoy). Con filas: una por fila con cantidad &gt; 0, en la intersección del periodo con el horario
    /// de la práctica (sin horario, el periodo completo) y cantidad mín(fila, pedido); las filas sin intersección se
    /// ignoran. Devuelve además la cantidad máxima asignada y si hubo reparto.
    /// </summary>
    public static AllocationWindows Compute(TimeSpan? startTime, TimeSpan? endTime, decimal requested,
        IReadOnlyList<(decimal Quantity, TimeSpan Start, TimeSpan End)> rows)
    {
        if (rows.Count == 0)
            return new AllocationWindows(startTime, endTime, requested,
                [new TimedDemand(requested, startTime, endTime)], 0m, false);

        // Horario de la práctica con la misma regla que DemandPeak.Window: fin no posterior al inicio dura un minuto.
        var end = endTime is TimeSpan e && (startTime is null || e > startTime)
            ? e
            : startTime?.Add(TimeSpan.FromMinutes(1));

        var demands = new List<TimedDemand>();
        var max = 0m;
        var applicable = 0;
        foreach (var row in rows.OrderBy(r => r.Start).ThenBy(r => r.End))
        {
            var from = startTime is TimeSpan s && s > row.Start ? s : row.Start;
            var to = end is TimeSpan t && t < row.End ? t : row.End;
            if (from >= to) continue;   // el periodo no cruza el horario de la práctica: la fila se ignora
            applicable++;
            if (row.Quantity <= 0) continue;   // cruza, pero en ese periodo no le toca
            var quantity = Math.Min(row.Quantity, requested);
            demands.Add(new TimedDemand(quantity, from, to));
            if (quantity > max) max = quantity;
        }

        // Si ninguna fila cruza el horario vigente (la práctica cambió de horario), el reparto ya no describe nada:
        // vale lo pedido durante todo el horario, como sin reparto, para no esconder demanda real.
        if (applicable == 0)
            return new AllocationWindows(startTime, endTime, requested,
                [new TimedDemand(requested, startTime, endTime)], 0m, false);

        return new AllocationWindows(startTime, endTime, requested, demands, max, true);
    }

    /// <summary>
    /// «2 de 07:35 a 09:25; 0 de 09:25 a 11:15»: periodos ordenados por orden y los consecutivos con la misma
    /// cantidad se unen en un tramo. Lo usan el aviso al docente y el bloque «Reparto vigente» del panel.
    /// </summary>
    public static string RunsText(IReadOnlyList<(int Order, TimeSpan Start, TimeSpan End, decimal Quantity)> rows)
    {
        // Cada tramo guarda el ÚLTIMO orden que cubre, para unir P3, P4, P5… seguidos con la misma cantidad.
        var runs = new List<(int LastOrder, TimeSpan Start, TimeSpan End, decimal Quantity)>();
        foreach (var row in rows.OrderBy(r => r.Order))
        {
            if (runs.Count > 0 && runs[^1].LastOrder + 1 == row.Order && runs[^1].Quantity == row.Quantity)
                runs[^1] = (row.Order, runs[^1].Start, row.End, runs[^1].Quantity);
            else
                runs.Add((row.Order, row.Start, row.End, row.Quantity));
        }
        return string.Join("; ", runs.Select(r => $"{r.Quantity:0.##} de {Hora(r.Start)} a {Hora(r.End)}"));
    }

    private static string Hora(TimeSpan hora) => $"{hora:hh\\:mm}";
}
