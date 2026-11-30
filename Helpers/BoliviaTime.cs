namespace Proyecto_Laboratorios_Univalle.Helpers
{
    /// <summary>
    /// Reloj único de la aplicación: hora de Bolivia (UTC-4, sin horario de verano), sin importar
    /// la zona del servidor donde se publique. Las fechas de auditoría y el historial de estados se
    /// guardan en UTC; «hoy», «ahora» y lo que se muestra al usuario van en hora de Bolivia.
    /// No usar DateTime.Now, DateTime.Today ni ToLocalTime(): toman la zona del servidor
    /// (lo vigila BoliviaTimeTests).
    /// </summary>
    public static class BoliviaTime
    {
        private static readonly TimeSpan Offset = TimeSpan.FromHours(-4);

        /// <summary>Fecha y hora actuales en Bolivia.</summary>
        public static DateTime Now => ToLocal(DateTime.UtcNow);

        /// <summary>Fecha de hoy en Bolivia (00:00).</summary>
        public static DateTime Today => Now.Date;

        /// <summary>Fecha/hora local escrita por el usuario → UTC.</summary>
        public static DateTime ToUtc(DateTime local) =>
            local.Kind == DateTimeKind.Utc ? local : DateTime.SpecifyKind(local - Offset, DateTimeKind.Utc);

        /// <summary>Fecha/hora guardada en UTC → hora local de Bolivia para mostrar.</summary>
        public static DateTime ToLocal(DateTime utc) =>
            DateTime.SpecifyKind(utc + Offset, DateTimeKind.Unspecified);

        /// <summary>Atajo para las vistas: <c>item.CreatedDate.ToBolivia().ToString(...)</c>.</summary>
        public static DateTime ToBolivia(this DateTime utc) => ToLocal(utc);
    }
}
