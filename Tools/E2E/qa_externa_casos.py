"""
Regresión de los hallazgos de la QA externa (Testiny TR-7, 01/12/2026) que se arreglaron sin decisión de negocio.

Casos:
- A1: estados de devolución en español (con una devolución parcial creada por el script).
- A2: «Registrar incidente» solo con faltante descubierto.
- A3: «Para hoy» cuenta las prácticas de hoy.
- A4: cantidades enteras al agregar requerimientos.
- A5: indicadores 1, 2 y 3 del panel.
- A6: ficha con el docente.
- A7: quién aprobó y cuándo.

ESCRIBE en la base: prepara una práctica «Planificada» para hoy, agrega requerimientos, la aprueba,
registra la salida L-3, una devolución parcial y un incidente L-5.
Por eso SOLO corre contra una copia desechable; la guarda de http_forms corta si E2E_DB no lo es.

Uso (la app corriendo contra la copia, en Development):
    E2E_DB=<copia> E2E_USER=admin.qa E2E_PW=... python -X utf8 qa_externa_casos.py
"""
import datetime as dt
import re
import sys

import pyodbc

import e2e_lib
from e2e_lib import CONN, DB_NAME, Result
from http_forms import Client, DISPOSABLE_COPIES  # al importar, http_forms corta si la base no es desechable

if DB_NAME not in DISPOSABLE_COPIES:  # doble guarda: este script escribe
    sys.exit(f"SEGURIDAD: solo contra una copia desechable {sorted(DISPOSABLE_COPIES)}")

results = []


def check(name, ok, detail=""):
    results.append(Result(name, True, bool(ok), detail))


def sql_write(sql, *params):
    with pyodbc.connect(CONN, autocommit=True) as cn:
        cn.cursor().execute(sql, *params)


def visible_text(html):
    body = re.sub(r"<script.*?</script>|<style.*?</style>|<[^>]+>", " ", html, flags=re.S)
    return re.sub(r"\s+", " ", body)


today = (dt.datetime.now(dt.timezone.utc) - dt.timedelta(hours=4)).date()  # hora de Bolivia (UTC-4)
c = Client()

# ── Preparación: práctica «Planificada» de hoy (copia desechable) ───────────────────────
plan_id = e2e_lib.db_scalar(
    "SELECT TOP 1 p.Id FROM Plannings p JOIN Managements m ON m.Id = p.ManagementId "
    "WHERE p.IsDeleted = 0 AND p.Status = N'Aprobada' AND m.Status IN (0, 1) "
    "AND NOT EXISTS (SELECT 1 FROM Departures d WHERE d.PlanningId = p.Id) "
    "AND NOT EXISTS (SELECT 1 FROM L5Incidents i WHERE i.PlanningId = p.Id) "
    "AND EXISTS (SELECT 1 FROM PlanningRequirements r WHERE r.PlanningId = p.Id) "
    "AND p.TeacherPersonId > 0 AND p.SubjectId IS NOT NULL ORDER BY p.Id DESC")
if not plan_id:
    sys.exit("Sin práctica aprobada para preparar el caso")
sql_write("UPDATE Plannings SET Status = N'Planificada', ScheduledDate = DATEADD(day, DATEDIFF(day, ScheduledDate, ?), ScheduledDate) "
          "WHERE Id = ?", today.isoformat(), plan_id)
print(f"Preparada PRA {plan_id}: Planificada para {today:%d/%m/%Y}")

# ── A3: «Para hoy» cuenta las prácticas de hoy ───────────────────────────────────────────
status, html = c.get("/Notifications")
kpi = (re.search(r'id="kpi-hoy"[^>]*>\s*(\d+)\s*<', html)  # desde el 08/12: «Avisos para hoy» con id
       or re.search(r'mb-0">\s*(\d+)\s*</div>\s*<div class="small text-muted font-weight-bold">(?:Avisos para hoy|Para hoy)<', html))
check("A3 «Para hoy» ≥ 1 con una práctica de hoy", status == 200 and kpi and int(kpi.group(1)) >= 1,
      f"KPI={kpi.group(1) if kpi else 'no encontrado'}")
text = visible_text(html)
if "Prácticas por reponer" in text:
    check("A3 «Prácticas por reponer» dice «Pendiente», no «Hoy»",
          re.search(r"Prácticas por reponer.{0,300}?Pendiente", text) is not None)

# ── A4: cantidades enteras al agregar requerimientos ─────────────────────────────────────
piece = e2e_lib.db_rows(
    "SELECT TOP 1 a.Id, a.Name FROM Articles a LEFT JOIN MeasurementUnits u ON u.Id = a.MeasurementUnitId "
    "WHERE a.Status = 0 AND a.EquipmentId IS NULL AND COALESCE(u.Name, a.UnitOfMeasure) = N'Pieza' AND ISNULL(a.ArticleType, 0) <> 3 "
    "AND NOT EXISTS (SELECT 1 FROM PlanningRequirements r WHERE r.PlanningId = ? AND r.ArticleId = a.Id) ORDER BY a.Id", plan_id)
art_id, art_name = piece[0]
req_page = f"/LaboratoryOperations/Requerimientos?planId={plan_id}"
add = f"/LaboratoryOperations/Requerimientos?handler=AddBatch&planId={plan_id}"
res = c.raw_post(add, [("Batch.Articles[0].Id", art_id), ("Batch.Articles[0].Quantity", "0.91")], token_from=req_page, name="A4 0.91")
saved = e2e_lib.db_scalar("SELECT COUNT(*) FROM PlanningRequirements WHERE PlanningId = ? AND ArticleId = ?", plan_id, art_id)
msgs = " | ".join(t for _, t in getattr(res, "toasts", []))
check("A4 0,91 de una «Pieza» se rechaza", saved == 0 and "número entero" in msgs, f"guardadas={saved}; aviso={msgs[:120]}")
res = c.raw_post(add, [("Batch.Articles[0].Id", art_id), ("Batch.Articles[0].Quantity", "2")], token_from=req_page, name="A4 2")
saved = e2e_lib.db_scalar("SELECT RequestedQuantity FROM PlanningRequirements WHERE PlanningId = ? AND ArticleId = ?", plan_id, art_id)
check("A4 2 de una «Pieza» se acepta", saved == 2, f"guardado={saved}")

# ── A5: indicadores 1, 2 y 3 del panel de Nueva planificación ─────────────────────────────
status, html = c.get("/LaboratoryOperations/Planificacion")
check("A5 indicadores alineados arriba y sin estirarse", status == 200 and html.count("align-self-start flex-shrink-0") >= 3)

# ── A6: ficha con el docente ──────────────────────────────────────────────────────────────
teacher = e2e_lib.db_scalar(
    "SELECT COALESCE(i.Name, e.Name) FROM Plannings p LEFT JOIN Interns i ON i.Id = p.TeacherPersonId "
    "LEFT JOIN Externs e ON e.Id = p.TeacherPersonId WHERE p.Id = ?", plan_id)
subject = e2e_lib.db_scalar("SELECT s.Name FROM Plannings p JOIN Subjects s ON s.Id = p.SubjectId WHERE p.Id = ?", plan_id)
for page in (req_page, f"/LaboratoryOperations/Disponibilidad?planId={plan_id}"):
    status, html = c.get(page)
    text = visible_text(html)
    check(f"A6 ficha con docente y materia en {page.split('?')[0].rsplit('/', 1)[-1]}",
          status == 200 and teacher and teacher.strip() in text and subject and subject.strip() in text and "Docente" in text,
          f"docente={teacher!r}")

# ── A7: quién aprobó y cuándo ───────────────────────────────────────────────────────────────
disp = f"/LaboratoryOperations/Disponibilidad?planId={plan_id}"
last_review = e2e_lib.db_scalar("SELECT COALESCE(MAX(Id), 0) FROM PlanningReviews")
c.raw_post(f"/LaboratoryOperations/Disponibilidad?handler=Approve&planId={plan_id}", [("Acknowledged", "true")], token_from=disp, name="A7")
st = e2e_lib.db_scalar("SELECT Status FROM Plannings WHERE Id = ?", plan_id)
rev = e2e_lib.db_rows(
    "SELECT r.UserId, r.FromStatus, r.ToStatus, r.Comment, u.UserName FROM PlanningReviews r JOIN Users u ON u.Id = r.UserId "
    "WHERE r.PlanningId = ? AND r.Action = 4 AND r.Id > ?", plan_id, last_review)
check("A7 la práctica quedó Aprobada", st == "Aprobada", f"estado={st}")
check("A7 hay una fila de aprobación con el usuario", len(rev) == 1 and rev[0][4].lower() == "admin.qa"
      and rev[0][1] == "Planificada" and rev[0][2] == "Aprobada", f"filas={[tuple(r) for r in rev]}")
status, html = c.get(disp)
check("A7 la ficha dice «Aprobada por … el …»", status == 200 and re.search(r"Aprobada por .{2,80} el \d{2}/\d{2}/\d{4} \d{2}:\d{2}", visible_text(html)) is not None)

# ── A1 y A2: entrega, devolución parcial e incidente (el recorrido de PRA-01647 del informe) ─────────
def items_row(html, code):
    """Fila de la tabla de ítems de la salida (no la del formulario de devolución) que contiene el código."""
    for tr in html.split("<tr")[1:]:
        tr = tr.split("</tr>", 1)[0]
        if code in tr and 'name="Return.Lines' not in tr and ("Registrar incidente" in tr or "Cerrado" in tr or "Cubierto" in tr
                                                               or "text-danger" in tr):
            return tr
    return ""


def rows_with_button_ok(html):
    """Toda fila con «Registrar incidente» debe mostrar un Descubierto mayor que 0 (en rojo)."""
    bad = 0
    for tr in html.split("<tr")[1:]:
        tr = tr.split("</tr>", 1)[0]
        if "Registrar incidente" in tr and 'font-weight-bold text-danger">' not in tr:
            bad += 1
    return bad == 0


l3 = f"/LaboratoryOperations/L3?id={plan_id}"
# Se entrega solo el artículo de A4 (las demás líneas pueden no tener stock libre y la L-3 bloquea con razón).
action, dep_fields = c.form(l3, "handler=Departure")
detail_id = e2e_lib.db_scalar("SELECT Id FROM PlanningRequirements WHERE PlanningId = ? AND ArticleId = ? AND EquipmentUnitId IS NULL",
                              plan_id, art_id)
keep = [(k, v) for k, v in dep_fields if not k.startswith("Departure.Lines[")]
res = c.raw_post(action, keep + [("Departure.Lines[0].DetailId", detail_id), ("Departure.Lines[0].Quantity", "2")], name="salida L-3")
check("A1 salida L-3 registrada", any("registrada" in t for _, t in res.toasts), f"avisos={[t[:60] for _, t in res.toasts][:2]}")
_, fields = c.form(l3, "handler=Return")
values = dict(fields)
# La línea del artículo «Pieza» que A4 agregó con 2 unidades (reutilizable): se devuelve 1 y falta 1.
item_of = {int(v): e2e_lib.db_scalar("SELECT ArticleId FROM DepartureItems WHERE Id = ?", int(v))
           for k, v in fields if k.endswith(".DepartureItemId")}
target = next(k.replace(".DepartureItemId", ".Quantity") for k, v in fields
              if k.endswith(".DepartureItemId") and item_of[int(v)] == art_id)
art = art_id
code = e2e_lib.db_scalar("SELECT Code FROM Articles WHERE Id = ?", art)
res = c.submit(l3, {target: str(int(float(values[target].replace(",", "."))) - 1)}, action_contains="handler=Return", name="devolución parcial")
check("A1 devolución parcial registrada", any("parcial" in t.lower() for _, t in res.toasts), f"avisos={[t[:60] for _, t in res.toasts][:2]}")

status, html = c.get(l3)
section = html.split("DEVOLUCIONES REGISTRADAS", 1)[-1].split("</table>", 1)[0] if "DEVOLUCIONES REGISTRADAS" in html else ""
check("A1 la tabla «Devoluciones registradas» dice «Parcial»", re.search(r">\s*Parcial\s*<", section) is not None)
check("A1 sin estados en inglés (Complete/Partial)", section != "" and not re.search(r">\s*(Complete|Partial|WithShortages|PorConfirmar)\s*<", section))
row = items_row(html, code)
check("A2 con 1 unidad descubierta aparece «Registrar incidente»", "Registrar incidente" in row, f"artículo {code}")

res = c.submit(f"/LaboratoryOperations/L5?planId={plan_id}&articleId={art}",
               {"Input.ArticleId": str(art), "Input.AffectedQuantity": "1", "Input.IncidentType": "Rotura",
                "Input.ResponsibleType": "ESTUDIANTE", "Input.ResponsibleName": "Estudiante QA",
                "Input.DamageDescription": "Rotura durante la práctica (prueba de regresión de la QA externa)."}, name="incidente L-5")
covered = e2e_lib.db_scalar("SELECT COUNT(*) FROM L5Incidents WHERE PlanningId = ? AND ArticleId = ?", plan_id, art)
check("A2 incidente L-5 registrado", covered == 1, f"incidentes={covered}; errores={res.errors[:2]}")
status, html = c.get(l3)
row = items_row(html, code)
check("A2 con Descubierto = 0 la fila dice «Cubierto» y no ofrece «Registrar incidente»",
      "Cubierto" in row and "Registrar incidente" not in row, f"artículo {code}")
check("A2 ninguna fila ofrece «Registrar incidente» sin faltante descubierto", rows_with_button_ok(html))

sys.exit(1 if e2e_lib.run_all([lambda: results]) else 0)
