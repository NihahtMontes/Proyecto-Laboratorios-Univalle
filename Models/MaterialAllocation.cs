using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Proyecto_Laboratorios_Univalle.Models.Interfaces;

namespace Proyecto_Laboratorios_Univalle.Models
{
    /// <summary>
    /// Reparto de material decidido por la Inge en un conflicto (27/11/2026): cuántas unidades de un artículo usa una
    /// práctica en un periodo de clase. No toca lo pedido por el docente (<see cref="PlanningRequirement"/>): si una
    /// práctica no tiene filas activas para un artículo, vale lo pedido durante todo su horario.
    /// Una fila con <see cref="Quantity"/> = 0 dice que en ese periodo no le toca. Las filas se reemplazan con borrado
    /// lógico (<see cref="IsDeleted"/>) para conservar el historial de repartos.
    /// </summary>
    public class MaterialAllocation : IAuditable
    {
        [Key]
        public int Id { get; set; }

        /// <summary>Práctica (planificación) a la que se le asigna el material.</summary>
        public int PlanningId { get; set; }
        [ForeignKey(nameof(PlanningId))]
        public Planning? Planning { get; set; }

        public int ArticleId { get; set; }
        [ForeignKey(nameof(ArticleId))]
        public Article? Article { get; set; }

        /// <summary>Periodo de clase (P1…P12) en el que la práctica usa esa cantidad.</summary>
        public int ClassPeriodId { get; set; }
        [ForeignKey(nameof(ClassPeriodId))]
        public ClassPeriod? ClassPeriod { get; set; }

        /// <summary>Unidades asignadas en el periodo (0 = no le toca en ese periodo).</summary>
        [Column(TypeName = "decimal(12,2)")]
        [Range(0, 999999)]
        public decimal Quantity { get; set; }

        public bool IsDeleted { get; set; }
        public DateTime? DeletedDate { get; set; }

        public int? CreatedById { get; set; }
        public DateTime CreatedDate { get; set; } = DateTime.UtcNow;
        public int? ModifiedById { get; set; }
        public DateTime? LastModifiedDate { get; set; }
    }
}
