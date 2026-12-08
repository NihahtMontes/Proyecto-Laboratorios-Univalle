using Microsoft.EntityFrameworkCore;
using Proyecto_Laboratorios_Univalle.Data;
using Proyecto_Laboratorios_Univalle.Models.Enums;

namespace Proyecto_Laboratorios_Univalle.Services;

/// <summary>
/// Reparto por laboratorio de origen de la existencia afectada por un incidente L-5 de un artículo (sin unidad).
/// Se reparte empezando por el origen que entregó más; sin salida se usa el Economato; el excedente va al origen principal.
/// Lo usan el descuento al guardar el incidente y la reposición posterior.
/// </summary>
public static class L5StockShares
{
    public static async Task<List<(int LabId, decimal Quantity)>> ComputeAsync(
        ApplicationDbContext db, int articleId, int? planningId, decimal quantity, CancellationToken ct = default)
    {
        var deliveredByOrigin = planningId is int pid
            ? (await db.DepartureItems.AsNoTracking()
                .Where(i => i.ArticleId == articleId
                    && i.Departure!.PlanningId == pid
                    && i.Departure.Status != LoanStatus.Cancelled)
                .Select(i => new { Origin = i.OriginLaboratoryId ?? i.Departure!.OriginLaboratoryId, i.Quantity })
                .ToListAsync(ct))
                .Where(x => x.Origin != null)
                .GroupBy(x => x.Origin!.Value)
                .Select(g => (LabId: g.Key, Delivered: g.Sum(x => x.Quantity ?? 0m)))
                .OrderByDescending(x => x.Delivered).ThenBy(x => x.LabId)
                .ToList()
            : [];
        if (deliveredByOrigin.Count == 0)
        {
            var economatoId = await db.Laboratories.AsNoTracking()
                .Where(l => l.Code == "ECONO").Select(l => (int?)l.Id).FirstOrDefaultAsync(ct);
            if (economatoId is not int econo) return [];
            deliveredByOrigin.Add((econo, quantity));
        }

        decimal remaining = quantity;
        var shares = new List<(int LabId, decimal Quantity)>();
        foreach (var (labId, delivered) in deliveredByOrigin)
        {
            if (remaining <= 0) break;
            var take = Math.Min(remaining, delivered);
            if (take > 0) shares.Add((labId, take));
            remaining -= take;
        }
        // Si se reporta más de lo entregado, el excedente va al origen principal.
        if (remaining > 0) shares.Add((deliveredByOrigin[0].LabId, remaining));
        return shares;
    }
}
