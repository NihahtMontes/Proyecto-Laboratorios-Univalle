using Microsoft.EntityFrameworkCore;
using OfficeOpenXml;
using OfficeOpenXml.Style;
using Proyecto_Laboratorios_Univalle.Helpers;
using Proyecto_Laboratorios_Univalle.Models;
using Proyecto_Laboratorios_Univalle.Pages.LaboratoryOperations;

namespace Proyecto_Laboratorios_Univalle.Services
{
    /// <summary>
    /// Fila del informe L-9 de reprogramaciones y reposiciones de una gestión, ya formateada para
    /// mostrar. Tipo "Reprogramación" (movimiento manual de una práctica) o "Reposición"
    /// (reubicación de un bloque de un día suspendido, con el motivo de la suspensión y el del bloque).
    /// <paramref name="CodigoPractica"/> es el código del destino (se conserva por compatibilidad);
    /// <paramref name="CodigoOrigen"/>/<paramref name="CodigoDestino"/> los dos extremos del movimiento.
    /// </summary>
    public sealed record L9ReportRow(
        int Numero,
        string Tipo,
        string CodigoPractica,
        string Materia,
        string Practica,
        string Grupo,
        string Docente,
        DateTime FechaOrigen,
        string PeriodosOrigen,
        string LaboratorioOrigen,
        DateTime FechaDestino,
        string PeriodosDestino,
        string LaboratorioDestino,
        string Motivo,
        string RegistradoPor,
        DateTime FechaRegistro,
        string CodigoOrigen = "",
        string CodigoDestino = "",
        string DocenteOriginal = "",
        string EstadoDestino = "",
        int? Semana = null,
        int OrigenId = 0,
        int DestinoId = 0)
    {
        public bool EsReposicion => Tipo == "Reposición";
        /// <summary>El movimiento cambió de docente.</summary>
        public bool CambioDocente => !string.IsNullOrEmpty(DocenteOriginal) && DocenteOriginal != Docente;
    }

    /// <summary>
    /// Filtros del L-9. <see cref="Type"/>: <see cref="Reprogramacion"/> o <see cref="Reposicion"/> (vacío = ambos).
    /// El laboratorio y el docente se cumplen si coinciden con el ORIGEN o con el DESTINO; <see cref="Code"/> busca en el
    /// código de origen o de destino (PRA-… o SOL3-…). El rango filtra por la fecha original de la práctica.
    /// </summary>
    public sealed record L9Filter(int ManagementId, DateTime? From = null, DateTime? To = null, string? Type = null,
        int? LaboratoryId = null, int? TeacherPersonId = null, string? Code = null)
    {
        public const string Reprogramacion = "reprogramacion";
        public const string Reposicion = "reposicion";
    }

    /// <summary>Un paso del historial de movimientos de una práctica (origen → destino).</summary>
    public sealed record L9MovementStep(int ReschedulingId, string Tipo, int OrigenId, string CodigoOrigen, DateTime FechaOrigen,
        int DestinoId, string CodigoDestino, DateTime FechaDestino, string Motivo, string RegistradoPor, DateTime FechaRegistro,
        int ManagementId);

    public partial class ReportService
    {
        /// <summary>Cantidad máxima de saltos que se siguen hacia atrás y hacia adelante en el historial.</summary>
        public const int MaxMovementHops = 10;

        /// <summary>
        /// Filas del L-9 de una gestión ordenadas por fecha de registro (y luego por Id). El rango
        /// opcional filtra por la FECHA ORIGINAL de la práctica (la del calendario que se movió),
        /// que siempre pertenece al calendario académico de la gestión consultada.
        /// </summary>
        public Task<IReadOnlyList<L9ReportRow>> GetL9ReportRowsAsync(int managementId,
            DateTime? originFrom = null, DateTime? originTo = null, CancellationToken ct = default) =>
            GetL9ReportRowsAsync(new L9Filter(managementId, originFrom, originTo), ct);

        /// <summary>Filas del L-9 con todos los filtros (ver <see cref="L9Filter"/>).</summary>
        public async Task<IReadOnlyList<L9ReportRow>> GetL9ReportRowsAsync(L9Filter filter, CancellationToken ct = default)
        {
            var consulta = _context.Reschedulings.AsNoTracking()
                .Where(r => r.OriginPlanning.ManagementId == filter.ManagementId);
            if (filter.From.HasValue)
                consulta = consulta.Where(r => r.OriginDate >= filter.From.Value.Date);
            if (filter.To.HasValue)
                consulta = consulta.Where(r => r.OriginDate < filter.To.Value.Date.AddDays(1));
            if (filter.Type == L9Filter.Reposicion)
                consulta = consulta.Where(r => r.DayRecoveryId != null);
            else if (filter.Type == L9Filter.Reprogramacion)
                consulta = consulta.Where(r => r.DayRecoveryId == null);
            if (filter.LaboratoryId is int lab)
                consulta = consulta.Where(r => r.OriginLaboratoryId == lab || r.DestinationLaboratoryId == lab);
            if (filter.TeacherPersonId is int docente)
                consulta = consulta.Where(r => r.OriginTeacherPersonId == docente || r.DestinationTeacherPersonId == docente);

            var datos = await consulta
                .OrderBy(r => r.CreatedDate).ThenBy(r => r.Id)
                .Select(r => new
                {
                    r.Id,
                    EsReposicion = r.DayRecoveryId != null,
                    MotivoBloque = r.Reason,
                    MotivoCategoria = r.DayRecovery != null ? r.DayRecovery.ReasonCategory : null,
                    MotivoDia = r.DayRecovery != null ? r.DayRecovery.Reason : null,
                    FechaOrigen = r.OriginDate,
                    OrdenOrigen = r.OriginStartPeriod != null ? (int?)r.OriginStartPeriod.Order : null,
                    CantidadOrigen = r.OriginPeriodCount,
                    LabOrigen = r.OriginLaboratory != null
                        ? r.OriginLaboratory.Code + " · " + r.OriginLaboratory.Name : null,
                    FechaDestino = r.DestinationDate,
                    OrdenDestino = r.DestinationStartPeriod != null ? (int?)r.DestinationStartPeriod.Order : null,
                    CantidadDestino = (int?)r.DestinationPeriodCount,
                    LabDestino = r.DestinationLaboratory != null
                        ? r.DestinationLaboratory.Code + " · " + r.DestinationLaboratory.Name : null,
                    OrigenId = r.OriginPlanningId,
                    CodigoOrigen = r.OriginPlanning.Code,
                    DestinoId = r.DestinationPlanningId,
                    Codigo = r.DestinationPlanning.Code,
                    EstadoDestino = r.DestinationPlanning.Status,
                    Semana = r.DestinationPlanning.AcademicWeekRef != null
                        ? (int?)r.DestinationPlanning.AcademicWeekRef.Number
                        : r.DestinationPlanning.AcademicWeek > 0 ? (int?)r.DestinationPlanning.AcademicWeek : null,
                    Materia = r.DestinationPlanning.Subject != null ? r.DestinationPlanning.Subject.Name : null,
                    r.DestinationPlanning.PracticeName,
                    r.DestinationPlanning.PracticeNumber,
                    Grupo = r.DestinationPlanning.GroupName,
                    DocenteId = r.DestinationTeacherPersonId,
                    DocenteOriginalId = r.OriginTeacherPersonId,
                    CreadoPorId = r.CreatedById,
                    FechaRegistro = r.CreatedDate
                })
                .ToListAsync(ct);

            // Código: se compara contra el visible de cada extremo (persistido o PRA-xxxxx derivado del Id).
            var codigo = filter.Code?.Trim();
            if (!string.IsNullOrEmpty(codigo))
                datos = datos.Where(d =>
                        L3Codes.Format(d.OrigenId, d.CodigoOrigen).Contains(codigo, StringComparison.OrdinalIgnoreCase)
                        || L3Codes.Format(d.DestinoId, d.Codigo).Contains(codigo, StringComparison.OrdinalIgnoreCase))
                    .ToList();

            // Nombres visibles: docentes (Intern.Name) y usuarios del registro (FirstName + LastName);
            // Person.FullName es [NotMapped] y no se puede usar en consultas.
            var docenteIds = datos.Select(d => d.DocenteId).Concat(datos.Select(d => d.DocenteOriginalId)).Distinct().ToList();
            var docentes = await _context.Interns.AsNoTracking()
                .Where(t => docenteIds.Contains(t.Id))
                .ToDictionaryAsync(t => t.Id, t => t.Name, ct);
            var usuarioPorId = await UserNamesAsync(datos.Where(d => d.CreadoPorId.HasValue).Select(d => d.CreadoPorId!.Value), ct);

            // Catálogo de periodos para las horas reales de cada bloque (Id ≠ Order en SQL Server).
            var periodosPorOrden = (await _context.ClassPeriods.AsNoTracking().ToListAsync(ct))
                .ToDictionary(p => p.Order);

            var filas = new List<L9ReportRow>(datos.Count);
            foreach (var d in datos)
            {
                filas.Add(new L9ReportRow(
                    filas.Count + 1,
                    d.EsReposicion ? "Reposición" : "Reprogramación",
                    L3Codes.Format(d.DestinoId, d.Codigo),
                    d.Materia ?? "Sin materia",
                    string.IsNullOrWhiteSpace(d.PracticeNumber)
                        ? d.PracticeName
                        : $"{d.PracticeNumber} · {d.PracticeName}",
                    string.IsNullOrWhiteSpace(d.Grupo) ? "—" : d.Grupo!,
                    docentes.GetValueOrDefault(d.DocenteId, "—"),
                    d.FechaOrigen,
                    PeriodosConHoras(d.OrdenOrigen, d.CantidadOrigen, periodosPorOrden),
                    d.LabOrigen ?? "Sin laboratorio",
                    d.FechaDestino,
                    PeriodosConHoras(d.OrdenDestino, d.CantidadDestino, periodosPorOrden),
                    d.LabDestino ?? "Sin laboratorio",
                    MotivoL9(d.EsReposicion, d.MotivoCategoria, d.MotivoDia, d.MotivoBloque),
                    d.CreadoPorId is int uid && usuarioPorId.TryGetValue(uid, out var nombre) ? nombre : "Sistema",
                    BoliviaTime.ToLocal(d.FechaRegistro),
                    L3Codes.Format(d.OrigenId, d.CodigoOrigen),
                    L3Codes.Format(d.DestinoId, d.Codigo),
                    docentes.GetValueOrDefault(d.DocenteOriginalId, "—"),
                    PlanningStatus.Label(d.EstadoDestino),
                    d.Semana,
                    d.OrigenId,
                    d.DestinoId));
            }

            return filas;
        }

        /// <summary>
        /// Historial de movimientos de una práctica: la cadena de reprogramaciones y reposiciones en la que fue origen o
        /// destino, en orden (del movimiento más antiguo al más reciente). Sigue hasta <see cref="MaxMovementHops"/>
        /// saltos hacia atrás y hacia adelante, sin ciclos. Vacío si la práctica nunca se movió.
        /// </summary>
        public async Task<IReadOnlyList<L9MovementStep>> GetMovementHistoryAsync(int planningId, CancellationToken ct = default)
        {
            var anteriores = new List<int>();
            var siguientes = new List<int>();
            var vistos = new HashSet<int> { planningId };

            var actual = planningId;
            for (var i = 0; i < MaxMovementHops; i++)
            {
                var paso = await _context.Reschedulings.AsNoTracking()
                    .Where(r => r.DestinationPlanningId == actual)
                    .OrderByDescending(r => r.Id)
                    .Select(r => new { r.Id, r.OriginPlanningId })
                    .FirstOrDefaultAsync(ct);
                if (paso == null || !vistos.Add(paso.OriginPlanningId)) break;
                anteriores.Insert(0, paso.Id);
                actual = paso.OriginPlanningId;
            }
            actual = planningId;
            for (var i = 0; i < MaxMovementHops; i++)
            {
                var paso = await _context.Reschedulings.AsNoTracking()
                    .Where(r => r.OriginPlanningId == actual)
                    .OrderBy(r => r.Id)
                    .Select(r => new { r.Id, r.DestinationPlanningId })
                    .FirstOrDefaultAsync(ct);
                if (paso == null || !vistos.Add(paso.DestinationPlanningId)) break;
                siguientes.Add(paso.Id);
                actual = paso.DestinationPlanningId;
            }

            var ids = anteriores.Concat(siguientes).ToList();
            if (ids.Count == 0) return [];
            var datos = await _context.Reschedulings.AsNoTracking()
                .Where(r => ids.Contains(r.Id))
                .Select(r => new
                {
                    r.Id,
                    EsReposicion = r.DayRecoveryId != null,
                    MotivoBloque = r.Reason,
                    MotivoCategoria = r.DayRecovery != null ? r.DayRecovery.ReasonCategory : null,
                    MotivoDia = r.DayRecovery != null ? r.DayRecovery.Reason : null,
                    r.OriginPlanningId,
                    CodigoOrigen = r.OriginPlanning.Code,
                    r.OriginDate,
                    r.DestinationPlanningId,
                    CodigoDestino = r.DestinationPlanning.Code,
                    r.DestinationDate,
                    r.CreatedById,
                    r.CreatedDate,
                    r.OriginPlanning.ManagementId
                })
                .ToListAsync(ct);
            var usuarios = await UserNamesAsync(datos.Where(d => d.CreatedById.HasValue).Select(d => d.CreatedById!.Value), ct);
            var porId = datos.ToDictionary(d => d.Id);
            return ids.Where(porId.ContainsKey).Select(id =>
            {
                var d = porId[id];
                return new L9MovementStep(d.Id, d.EsReposicion ? "Reposición" : "Reprogramación",
                    d.OriginPlanningId, L3Codes.Format(d.OriginPlanningId, d.CodigoOrigen), d.OriginDate,
                    d.DestinationPlanningId, L3Codes.Format(d.DestinationPlanningId, d.CodigoDestino), d.DestinationDate,
                    MotivoL9(d.EsReposicion, d.MotivoCategoria, d.MotivoDia, d.MotivoBloque),
                    d.CreatedById is int uid && usuarios.TryGetValue(uid, out var nombre) ? nombre : "Sistema",
                    BoliviaTime.ToLocal(d.CreatedDate), d.ManagementId);
            }).ToList();
        }

        /// <summary>
        /// Motivo visible: en una reprogramación, el escrito al moverla; en una reposición, el de la suspensión del día
        /// («Categoría: motivo») y, si el bloque tiene uno propio distinto, « · Bloque: …».
        /// </summary>
        private static string MotivoL9(bool esReposicion, string? categoria, string? motivoDia, string? motivoBloque)
        {
            var bloque = motivoBloque?.Trim();
            if (!esReposicion) return string.IsNullOrWhiteSpace(bloque) ? "—" : bloque;
            var dia = string.IsNullOrWhiteSpace(categoria) ? motivoDia ?? "—" : $"{categoria}: {motivoDia}";
            return string.IsNullOrWhiteSpace(bloque) || string.Equals(bloque, motivoDia?.Trim(), StringComparison.OrdinalIgnoreCase)
                ? dia
                : $"{dia} · Bloque: {bloque}";
        }

        private async Task<Dictionary<int, string>> UserNamesAsync(IEnumerable<int> ids, CancellationToken ct)
        {
            var lista = ids.Distinct().ToList();
            if (lista.Count == 0) return [];
            var usuarios = await _context.Users.AsNoTracking()
                .Where(u => lista.Contains(u.Id))
                .Select(u => new { u.Id, u.FirstName, u.LastName })
                .ToListAsync(ct);
            return usuarios.ToDictionary(u => u.Id, u => $"{u.FirstName} {u.LastName}".Trim());
        }

        /// <summary>"Periodos 2–5 · 08:35–12:05" con las horas reales del catálogo; "Sin periodos" si el bloque falta.</summary>
        private static string PeriodosConHoras(int? startOrder, int? count, IReadOnlyDictionary<int, ClassPeriod> porOrden)
        {
            if (startOrder is not int orden || count is not int cantidad || cantidad < 1) return "Sin periodos";
            if (!porOrden.TryGetValue(orden, out var inicio)) return "Sin periodos";
            var texto = PlanningSlot.PeriodsText(orden, cantidad);
            if (!porOrden.TryGetValue(PlanningSlot.LastOrder(orden, cantidad), out var fin)) return texto;
            return $"{texto} · {inicio.StartTime:hh\\:mm}–{fin.EndTime:hh\\:mm}";
        }

        public Task<byte[]> GenerateL9ReprogramacionesExcel(int managementId,
            DateTime? originFrom = null, DateTime? originTo = null) =>
            GenerateL9ReprogramacionesExcel(new L9Filter(managementId, originFrom, originTo));

        /// <summary>
        /// Excel del L-9 (sin plantilla institucional: se arma con EPPlus desde cero). Encabezado
        /// sobrio con título, gestión, rango y filtros consultados y fecha de emisión; tabla con autofiltros,
        /// anchos legibles y paneles congelados. Sin filas muestra una nota en lugar de quedar vacío.
        /// </summary>
        public async Task<byte[]> GenerateL9ReprogramacionesExcel(L9Filter filter)
        {
            var management = await _context.Managements.AsNoTracking()
                .FirstOrDefaultAsync(m => m.Id == filter.ManagementId)
                ?? throw new KeyNotFoundException("Gestión no encontrada.");
            var filas = await GetL9ReportRowsAsync(filter);

            var gestionLabel = management.Semester is 1 or 2
                ? $"{(management.Semester == 1 ? "I" : "II")}/{management.Year}"
                : management.Code;
            var rangoLabel = filter.From.HasValue || filter.To.HasValue
                ? $"Periodo consultado: {(filter.From.HasValue ? filter.From.Value.ToString("dd/MM/yyyy") : "inicio")} al " +
                  $"{(filter.To.HasValue ? filter.To.Value.ToString("dd/MM/yyyy") : "hoy")} · por fecha original de la práctica"
                : "Periodo consultado: toda la gestión · por fecha original de la práctica";
            var filtros = new List<string>();
            if (filter.Type == L9Filter.Reprogramacion) filtros.Add("solo reprogramaciones");
            if (filter.Type == L9Filter.Reposicion) filtros.Add("solo reposiciones");
            if (filter.LaboratoryId is int labId)
                filtros.Add("laboratorio " + (await _context.Laboratories.AsNoTracking().Where(l => l.Id == labId).Select(l => l.Code).FirstOrDefaultAsync() ?? $"#{labId}"));
            if (filter.TeacherPersonId is int teacherId)
                filtros.Add("docente " + (await _context.Interns.AsNoTracking().Where(i => i.Id == teacherId).Select(i => i.Name).FirstOrDefaultAsync() ?? $"#{teacherId}"));
            if (!string.IsNullOrWhiteSpace(filter.Code)) filtros.Add($"código «{filter.Code.Trim()}»");

            string[] encabezados =
            [
                "N.º", "Tipo", "Código origen", "Código destino", "Materia", "N.º / nombre de práctica", "Grupo",
                "Docente original", "Docente",
                "Fecha original", "Periodos y horas de origen", "Laboratorio de origen",
                "Fecha de destino", "Periodos y horas de destino", "Laboratorio de destino", "Semana",
                "Motivo", "Estado actual", "Registrado por", "Fecha de registro"
            ];
            int[] anchos = [5, 15, 12, 12, 24, 26, 8, 24, 24, 12, 24, 22, 12, 24, 22, 8, 42, 16, 20, 17];
            const int filaEncabezado = 6;
            var ultimaColumna = encabezados.Length;

            using var package = new ExcelPackage();
            var ws = package.Workbook.Worksheets.Add("L-9");

            ws.Cells[1, 1].Value = "L-9 · INFORME DE REPROGRAMACIONES Y REPOSICIONES";
            ws.Cells[1, 1, 1, ultimaColumna].Merge = true;
            ws.Cells[1, 1].Style.Font.Bold = true;
            ws.Cells[1, 1].Style.Font.Size = 14;
            ws.Cells[1, 1].Style.VerticalAlignment = ExcelVerticalAlignment.Center;
            ws.Row(1).Height = 24;

            ws.Cells[2, 1].Value = $"Gestión: {gestionLabel}";
            ws.Cells[3, 1].Value = filtros.Count == 0 ? rangoLabel : $"{rangoLabel} · Filtros: {string.Join(", ", filtros)}";
            ws.Cells[4, 1].Value = $"Fecha de emisión: {BoliviaTime.ToLocal(DateTime.UtcNow):dd/MM/yyyy HH:mm}";
            ws.Cells[2, 1, 4, 1].Style.Font.Size = 11;

            for (var c = 0; c < encabezados.Length; c++)
            {
                var celda = ws.Cells[filaEncabezado, 1 + c];
                celda.Value = encabezados[c];
                celda.Style.Font.Bold = true;
                celda.Style.Font.Color.SetColor(255, 255, 255, 255);
                SetL9Fondo(celda, 48, 84, 150);
                celda.Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
                celda.Style.VerticalAlignment = ExcelVerticalAlignment.Center;
                celda.Style.WrapText = true;
                celda.Style.Border.BorderAround(ExcelBorderStyle.Thin);
                ws.Column(1 + c).Width = anchos[c];
            }
            ws.Row(filaEncabezado).Height = 30;

            var ultimaFila = filaEncabezado;
            foreach (var fila in filas)
            {
                ultimaFila++;
                object?[] valores =
                [
                    fila.Numero, fila.Tipo, fila.CodigoOrigen, fila.CodigoDestino, fila.Materia, fila.Practica, fila.Grupo,
                    fila.DocenteOriginal, fila.Docente,
                    fila.FechaOrigen, fila.PeriodosOrigen, fila.LaboratorioOrigen,
                    fila.FechaDestino, fila.PeriodosDestino, fila.LaboratorioDestino, fila.Semana,
                    fila.Motivo, fila.EstadoDestino, fila.RegistradoPor, fila.FechaRegistro
                ];
                for (var c = 0; c < valores.Length; c++)
                {
                    var celda = ws.Cells[ultimaFila, 1 + c];
                    celda.Value = valores[c];
                    celda.Style.Border.BorderAround(ExcelBorderStyle.Thin);
                    celda.Style.VerticalAlignment = ExcelVerticalAlignment.Top;
                }
                ws.Cells[ultimaFila, 10].Style.Numberformat.Format = "dd/MM/yyyy";
                ws.Cells[ultimaFila, 13].Style.Numberformat.Format = "dd/MM/yyyy";
                ws.Cells[ultimaFila, 17].Style.WrapText = true;
                ws.Cells[ultimaFila, 20].Style.Numberformat.Format = "dd/MM/yyyy HH:mm";
            }

            if (filas.Count == 0)
            {
                ultimaFila++;
                ws.Cells[ultimaFila, 1, ultimaFila, ultimaColumna].Merge = true;
                ws.Cells[ultimaFila, 1].Value = "Sin reprogramaciones ni reposiciones en el rango consultado.";
                ws.Cells[ultimaFila, 1].Style.Font.Italic = true;
                ws.Cells[ultimaFila, 1].Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
            }

            // Filtros por columna y encabezado fijo al hacer scroll.
            ws.Cells[filaEncabezado, 1, ultimaFila, ultimaColumna].AutoFilter = true;
            ws.View.FreezePanes(filaEncabezado + 1, 1);

            return SavePackage(package);
        }

        /// <summary>Relleno sólido con RGB directo (sin System.Drawing.Color, como en el resto de los parciales).</summary>
        private static void SetL9Fondo(ExcelRange celda, int r, int g, int b)
        {
            celda.Style.Fill.PatternType = ExcelFillStyle.Solid;
            celda.Style.Fill.BackgroundColor.SetColor(255, r, g, b);
        }
    }
}
