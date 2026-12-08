"""
Regresión de los pendientes cerrados el 08/12/2026 (rama feat/pendientes-2026-12-08).

Casos:
- P1: el mismo número de avisos en la campana (API), el Centro y el Inicio; «Marcar leídas» con alcance solo marca ese alcance.
- P2: el docente recibe el aviso calculado «Práctica mañana» de su práctica; el admin no.
- P3/P5: «Conflictos y reparto de material» en el menú, la página abre y el glosario tiene «Asignar material».
- P4: registrar la reposición de un incidente L-5 pendiente devuelve el material al stock del laboratorio elegido.
- P5: el PDF del L-3 de una práctica con consumibles trae la hoja de misceláneos (2 páginas o más).
- P6: «Grupos del docente» asigna un grupo sin horario a otro docente y no toca las planificaciones.
- P7: la ficha unificada (DropId) ya no tiene referencias y quedó inactiva (después de correr Tools/Sql/Unificar_Personas.sql).

ESCRIBE en la base: avisos de prueba, una fecha de práctica, la reposición y el docente de un grupo.
Por eso SOLO corre contra una copia desechable (doble guarda).

Uso (la app corriendo contra la copia, en Development; correr después de qa_externa_casos.py y docente_casos.mjs):
    E2E_DB=<copia> E2E_USER=admin.qa E2E_PW=... E2E_TEACHER_USER=docente.b E2E_TEACHER_PW=... \
    [E2E_MERGED_ID=52] python -X utf8 pendientes_casos.py
"""
import datetime as dt
import json
import os
import re
import sys

import pyodbc

import e2e_lib
from e2e_lib import CONN, DB_NAME, Result
from http_forms import Client, DISPOSABLE_COPIES  # al importar, http_forms corta si la base no es desechable

if DB_NAME not in DISPOSABLE_COPIES or DB_NAME.endswith("_EXP"):  # doble guarda: este script escribe
    sys.exit(f"SEGURIDAD: solo contra una copia desechable distinta de EXP ({DB_NAME!r})")

results = []


def check(name, ok, detail=""):
    results.append(Result(name, True, bool(ok), detail))


def sql_write(sql, *params):
    with pyodbc.connect(CONN, autocommit=True) as cn:
        cn.cursor().execute(sql, *params)


def number_by_id(html, element_id):
    m = re.search(r'id="' + re.escape(element_id) + r'"[^>]*>\s*(\d+)\s*<', html)
    return int(m.group(1)) if m else None


today = (dt.datetime.now(dt.timezone.utc) - dt.timedelta(hours=4)).date()  # hora de Bolivia (UTC-4)
tomorrow = today + dt.timedelta(days=1)
if tomorrow.weekday() == 6:  # domingo: no hay prácticas
    tomorrow += dt.timedelta(days=1)
admin = Client()
admin_id = e2e_lib.db_scalar("SELECT Id FROM Users WHERE UserName = ?", os.environ.get("E2E_USER", "admin.qa"))

# ── P1: mismo número en la API de la campana, el Centro y el Inicio ─────────────────────
st, body = admin.get("/Api/Notifications?handler=Unread&scope=dashboard&take=30")
api = json.loads(body) if st == 200 else {}
api_count = api.get("actionableCount")
_, centro = admin.get("/Notifications")
_, inicio = admin.get("/Inicio")
kpi_centro, kpi_inicio = number_by_id(centro, "kpi-pendientes"), number_by_id(inicio, "ip-kpi-pendientes")
check("P1 la API devuelve actionableCount", isinstance(api_count, int), f"api={api_count}")
check("P1 Centro = campana", kpi_centro == api_count, f"centro={kpi_centro} api={api_count}")
check("P1 Inicio = campana", kpi_inicio == api_count, f"inicio={kpi_inicio} api={api_count}")

# «Marcar leídas» con alcance de mantenimiento no toca un aviso de planificación.
mark = f"E2E-PEND-{dt.datetime.now().timestamp():.0f}"
for scope, url in (("maintenance", "/Maintenances"), ("planning", "/LaboratoryOperations")):
    sql_write("INSERT INTO Notifications (UserId, Title, Message, ActionUrl, Scope, IsRead, CreatedAt) "
              "VALUES (?, ?, ?, ?, ?, 0, SYSUTCDATETIME())", admin_id, mark, mark + " " + scope, url, scope)
admin.raw_post("/Api/Notifications?handler=MarkAllAsRead", [("scope", "maintenance")], follow=False, token_from="/Notifications")
state = dict(e2e_lib.db_rows("SELECT Scope, CAST(IsRead AS int) FROM Notifications WHERE Title = ?", mark))
check("P1 «Marcar leídas» de mantenimiento marca el de mantenimiento", state.get("maintenance") == 1, f"{state}")
check("P1 … y deja sin leer el de planificación", state.get("planning") == 0, f"{state}")

# ── P2: aviso calculado del docente ─────────────────────────────────────────────────────
t_user, t_pw = os.environ.get("E2E_TEACHER_USER", "docente.b"), os.environ.get("E2E_TEACHER_PW")
t_person = e2e_lib.db_scalar("SELECT PersonId FROM Users WHERE UserName = ? AND Status = 0", t_user)
plan_t = e2e_lib.db_scalar(
    "SELECT TOP 1 p.Id FROM Plannings p JOIN Managements m ON m.Id = p.ManagementId "
    "WHERE p.IsDeleted = 0 AND p.TeacherPersonId = ? AND m.Status IN (0, 1) "
    "AND NOT EXISTS (SELECT 1 FROM Departures d WHERE d.PlanningId = p.Id) ORDER BY p.Id DESC", t_person) if t_person else None
if t_pw and plan_t:
    sql_write("UPDATE Plannings SET ScheduledDate = ?, Status = N'Aprobada' WHERE Id = ?", tomorrow, plan_t)
    teacher = Client(t_user, t_pw)
    st, body = teacher.get("/Api/Notifications?handler=Unread&scope=dashboard&take=60")
    keys = [i.get("syntheticKey") for i in (json.loads(body).get("items", []) if st == 200 else [])]
    check("P2 el docente ve «Práctica mañana» de su práctica", f"doc-today-{plan_t}" in keys, f"PRA {plan_t}; claves={keys[:6]}")
    _, body = admin.get("/Api/Notifications?handler=Unread&scope=dashboard&take=200")
    admin_keys = [i.get("syntheticKey") for i in json.loads(body).get("items", [])]
    check("P2 el admin no recibe avisos del docente", not any((k or "").startswith("doc-") for k in admin_keys))
else:
    check("P2 hay docente de prueba con práctica en gestión editable", False, f"usuario={t_user} persona={t_person} práctica={plan_t}")

# ── P3/P5: menú, Conflictos y glosario ──────────────────────────────────────────────────
st, page = admin.get("/LaboratoryOperations/Conflictos")
check("P3 Conflictos abre", st == 200, f"status={st}")
check("P5 el menú tiene «Conflictos y reparto de material»", "Conflictos y reparto de material" in page)
_, ayuda = admin.get("/Ayuda")
check("P5 el glosario tiene «Asignar material»", "Asignar material" in ayuda)

# ── P4: reposición de un incidente L-5 pendiente ────────────────────────────────────────
inc = e2e_lib.db_rows(
    "SELECT TOP 1 i.Id, i.PlanningId, i.ArticleId, i.AffectedQuantity FROM L5Incidents i "
    "JOIN Plannings p ON p.Id = i.PlanningId JOIN Managements m ON m.Id = p.ManagementId "
    "WHERE i.RepositionStatus = N'Pendiente de Reposición' AND i.ArticleId IS NOT NULL AND i.EquipmentUnitId IS NULL "
    "AND p.IsDeleted = 0 AND m.Status IN (0, 1) "
    "AND EXISTS (SELECT 1 FROM ArticleStocks s WHERE s.ArticleId = i.ArticleId) ORDER BY i.Id DESC")
if inc:
    inc_id, inc_plan, inc_art, inc_qty = inc[0]
    lab = e2e_lib.db_scalar("SELECT TOP 1 LaboratoryId FROM ArticleStocks WHERE ArticleId = ? ORDER BY LaboratoryId", inc_art)
    before = e2e_lib.db_scalar("SELECT AvailableQuantity FROM ArticleStocks WHERE ArticleId = ? AND LaboratoryId = ?", inc_art, lab)
    _, l3 = admin.get(f"/LaboratoryOperations/L3?id={inc_plan}")
    check("P4 la L-3 ofrece «Registrar reposición»", "Registrar reposición" in l3, f"PRA {inc_plan}")
    admin.raw_post(f"/LaboratoryOperations/L3?id={inc_plan}&handler=ResolveIncident",
                   [("incidentId", inc_id), ("resolution", "Repuesto en especie"), ("laboratoryId", lab)],
                   token_from=f"/LaboratoryOperations/L3?id={inc_plan}")
    after = e2e_lib.db_scalar("SELECT AvailableQuantity FROM ArticleStocks WHERE ArticleId = ? AND LaboratoryId = ?", inc_art, lab)
    status = e2e_lib.db_scalar("SELECT RepositionStatus FROM L5Incidents WHERE Id = ?", inc_id)
    check("P4 el incidente queda «Repuesto en especie»", status == "Repuesto en especie", f"estado={status}")
    check("P4 el material vuelve al stock del laboratorio", float(after) == float(before) + float(inc_qty), f"antes={before} después={after} (+{inc_qty})")
else:
    check("P4 hay un incidente L-5 pendiente (correr antes qa_externa_casos.py)", False)

# ── P5: hoja de misceláneos en el PDF del L-3 ───────────────────────────────────────────
plan_misc = e2e_lib.db_scalar(
    "SELECT TOP 1 r.PlanningId FROM PlanningRequirements r JOIN Articles a ON a.Id = r.ArticleId "
    "JOIN Plannings p ON p.Id = r.PlanningId WHERE a.ArticleType = 3 AND p.IsDeleted = 0 AND p.Status = N'Aprobada' "
    "AND EXISTS (SELECT 1 FROM PlanningRequirements r2 JOIN Articles a2 ON a2.Id = r2.ArticleId "
    "            WHERE r2.PlanningId = r.PlanningId AND ISNULL(a2.ArticleType, 0) <> 3) ORDER BY r.PlanningId DESC")
if plan_misc:
    st, pdf = admin.get(f"/LaboratoryOperations/L3?id={plan_misc}&handler=Pdf")
    pages = len(re.findall(r"/Type\s*/Page(?!s)", pdf))
    check("P5 el PDF del L-3 se genera", st == 200 and pdf.startswith("%PDF"), f"PRA {plan_misc} status={st}")
    check("P5 el PDF trae la hoja de misceláneos (2 páginas o más)", pages >= 2, f"páginas={pages}")
else:
    check("P5 hay una práctica aprobada con consumibles y utensilios", False)

# ── P6: Grupos del docente ──────────────────────────────────────────────────────────────
grp = e2e_lib.db_rows(
    "SELECT TOP 1 g.Id, g.ManagementId, g.TeacherPersonId FROM CourseGroups g JOIN Managements m ON m.Id = g.ManagementId "
    "WHERE g.Status = 0 AND m.Status IN (0, 1) AND NOT EXISTS (SELECT 1 FROM CourseGroupScheduleSlots s WHERE s.CourseGroupId = g.Id) "
    "ORDER BY g.Id DESC")
if grp:
    g_id, g_mgmt, g_teacher = grp[0]
    new_teacher = e2e_lib.db_scalar(
        "SELECT TOP 1 i.Id FROM Interns i JOIN People p ON p.Id = i.Id WHERE p.Category = 2 AND p.Status = 0 AND i.InternStatus = 0 "
        "AND i.Id <> ? ORDER BY i.Id", g_teacher)
    plans_before = e2e_lib.db_scalar("SELECT COUNT(*) FROM Plannings WHERE CourseGroupId = ? AND TeacherPersonId = ?", g_id, g_teacher)
    path = f"/Catalogs/CourseGroups/Docente?teacherId={new_teacher}&managementId={g_mgmt}"
    st, page = admin.get(path)
    check("P6 «Grupos del docente» abre", st == 200 and "Grupos del docente" in page, f"status={st}")
    admin.raw_post("/Catalogs/CourseGroups/Docente",
                   [("TeacherId", new_teacher), ("ManagementId", g_mgmt), ("SelectedIds", g_id)], token_from=path)
    now_teacher = e2e_lib.db_scalar("SELECT TeacherPersonId FROM CourseGroups WHERE Id = ?", g_id)
    plans_after = e2e_lib.db_scalar("SELECT COUNT(*) FROM Plannings WHERE CourseGroupId = ? AND TeacherPersonId = ?", g_id, g_teacher)
    check("P6 el grupo pasa al docente elegido", now_teacher == new_teacher, f"grupo {g_id}: {g_teacher} → {now_teacher}")
    check("P6 las planificaciones conservan su docente", plans_after == plans_before, f"antes={plans_before} después={plans_after}")
else:
    check("P6 hay un grupo sin horario en una gestión editable", False)

# ── P7: ficha unificada ─────────────────────────────────────────────────────────────────
merged = os.environ.get("E2E_MERGED_ID")
if merged:
    refs = e2e_lib.db_scalar(
        "SELECT (SELECT COUNT(*) FROM Plannings WHERE TeacherPersonId = ?) + (SELECT COUNT(*) FROM CourseGroups WHERE TeacherPersonId = ?) "
        "+ (SELECT COUNT(*) FROM PracticeSchedules WHERE TeacherPersonId = ?)", merged, merged, merged)
    inactive = e2e_lib.db_scalar("SELECT Status FROM People WHERE Id = ?", merged)
    check("P7 la ficha unificada no tiene referencias", refs == 0, f"referencias={refs}")
    check("P7 la ficha unificada quedó inactiva", inactive == 1, f"estado={inactive}")

sys.exit(1 if e2e_lib.run_all([lambda: results]) else 0)
