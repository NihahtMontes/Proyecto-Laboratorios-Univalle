namespace Proyecto_Laboratorios_Univalle.Models
{
    /// <summary>Estados de reposición de un incidente de material (L-5). Se guardan como texto en RepositionStatus.</summary>
    public static class L5RepositionStatus
    {
        /// <summary>Texto exacto que ya está guardado en la base para los incidentes nuevos.</summary>
        public const string Pending = "Pendiente de Reposición";
        public const string Replaced = "Repuesto en especie";
        public const string Paid = "Pagado en dinero";
        public const string Waived = "Condonado";

        public static readonly IReadOnlyList<string> All = [Pending, Replaced, Paid, Waived];

        /// <summary>Null o vacío se trata como pendiente.</summary>
        public static bool IsPending(string? status) => string.IsNullOrWhiteSpace(status) || status == Pending;

        /// <summary>Resoluciones que se pueden registrar sobre un incidente pendiente.</summary>
        public static bool IsResolution(string? status) => status is Replaced or Paid or Waived;
    }
}
