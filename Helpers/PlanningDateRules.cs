namespace Proyecto_Laboratorios_Univalle.Helpers
{
    /// <summary>
    /// Regla de fechas de la planificación (decisión del 09/12/2026): no se planifica, reprograma,
    /// repone, aprueba ni suspende antes de hoy (hora de Bolivia); hoy, solo en periodos que no empezaron.
    /// Una práctica que ya ocurrió no se mueve. La carga masiva desde Excel solo avisa (permite el histórico).
    /// </summary>
    public static class PlanningDateRules
    {
        public const string PastDateMessage = "No se puede usar una fecha pasada. Elija hoy o una fecha posterior.";
        public const string StartedPeriodMessage = "Ese periodo de hoy ya empezó. Elija un periodo posterior u otra fecha.";
        public const string AlreadyHappenedMessage = "La práctica ya ocurrió; no se puede mover.";
        public const string ApprovalPastMessage = "La práctica ya terminó; no se puede aprobar una solicitud con fecha pasada.";
        public const string PastDaySuspendMessage = "No se puede suspender un día que ya pasó.";

        /// <summary>
        /// «Ahora» en Bolivia según el reloj inyectado. Los servicios reciben un <see cref="TimeProvider"/> opcional
        /// (null en producción = reloj del sistema) para que las pruebas fijen la fecha.
        /// </summary>
        public static DateTime NowFrom(TimeProvider? time) =>
            time is null ? BoliviaTime.Now : BoliviaTime.ToLocal(time.GetUtcNow().UtcDateTime);

        /// <summary>Fecha de hoy en Bolivia en formato ISO, para el atributo <c>min</c> de los <c>input type=date</c>.</summary>
        public static string TodayIso => BoliviaTime.Today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>True si la fecha es anterior a hoy (Bolivia).</summary>
        public static bool IsPastDate(DateTime date, DateTime? now = null) =>
            date.Date < (now ?? BoliviaTime.Now).Date;

        /// <summary>True si el bloque ya empezó: fecha pasada, o hoy con la hora de inicio alcanzada.</summary>
        public static bool HasStarted(DateTime date, TimeSpan? startTime, DateTime? now = null)
        {
            var current = now ?? BoliviaTime.Now;
            if (date.Date != current.Date) return date.Date < current.Date;
            return startTime.HasValue && current.TimeOfDay >= startTime.Value;
        }

        /// <summary>True si el bloque ya terminó: fecha pasada, o hoy con la hora de fin alcanzada.</summary>
        public static bool HasEnded(DateTime date, TimeSpan? endTime, DateTime? now = null)
        {
            var current = now ?? BoliviaTime.Now;
            if (date.Date != current.Date) return date.Date < current.Date;
            return endTime.HasValue && current.TimeOfDay >= endTime.Value;
        }

        /// <summary>Mensaje de error si un bloque nuevo (crear, reprogramar o reponer) cae en el pasado; null si es válido.</summary>
        public static string? ValidateNewSlot(DateTime date, TimeSpan? startTime, DateTime? now = null)
        {
            if (IsPastDate(date, now)) return PastDateMessage;
            if (HasStarted(date, startTime, now)) return StartedPeriodMessage;
            return null;
        }
    }
}
