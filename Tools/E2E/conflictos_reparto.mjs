// Conflictos de material: bandeja + grilla limpia + reparto por práctica y periodo (correcciones del 27/11/2026).
// Recorre la pantalla como la Inge (Administrador) y como el docente de una práctica involucrada:
//  1. La bandeja «Por resolver» es la vista por defecto, sin «Sin stock registrado», y muestra el conflicto elegido.
//  2. La pestaña «Sin stock» lista artículos sin existencias, que no son choques.
//  3. La grilla limpia muestra como máximo 3 fichas por celda.
//  4. «Repartir material»: matriz práctica × periodo, «Repartir parejo», guardar, ficha «Repartido» y pestaña «Resueltos».
//  5. El docente recibe el aviso y ve el reparto en su práctica.
//  6. «Quitar reparto» devuelve el conflicto a «Por resolver».
// Escribe en la base (guarda y quita un reparto), así que solo corre contra una COPIA.
//
// Uso: E2E_BASE=http://localhost:5099 E2E_DB=DB_Laboratorios_Univalle_QA_FIX E2E_CRED_FILE=<archivo de Tools/QaTestUsers> \
//      E2E_TEACHER_PW=<clave del docente en la copia> [E2E_DATE=2026-08-20] [E2E_ARTICLE=317] node conflictos_reparto.mjs
import { chromium } from "playwright";
import { execSync } from "node:child_process";
import { mkdirSync, readFileSync } from "node:fs";
import { dirname, resolve } from "node:path";
import { fileURLToPath } from "node:url";

const BASE = process.env.E2E_BASE || "http://localhost:5099";
const DB = process.env.E2E_DB || "";
if (!DB || /^(DB_Laboratorios_Univalle|DB_Laboratorios_Univalle_REAL|DB_Laboratorios_Univalle_EXP)$/i.test(DB)) {
  console.error("SEGURIDAD: indique E2E_DB con una COPIA desechable (nunca REAL, EXP ni la oficial).");
  process.exit(2);
}
const creds = Object.fromEntries([...readFileSync(process.env.E2E_CRED_FILE, "utf8").matchAll(/\|\s*`([^`]+)`\s*\|[^|]*\|\s*`([^`]+)`\s*\|/g)].map(m => [m[1], m[2]]));
const ADMIN = process.env.E2E_ADMIN_USER || "admin.qa";
const ADMIN_PW = creds[ADMIN];
if (!ADMIN_PW) { console.error(`Sin clave de ${ADMIN} en E2E_CRED_FILE`); process.exit(2); }
const TEACHER_PW = process.env.E2E_TEACHER_PW;
if (!TEACHER_PW) { console.error("Falta E2E_TEACHER_PW (clave del docente en la copia)."); process.exit(2); }
const DATE = process.env.E2E_DATE || "2026-08-20";
const ARTICLE = Number(process.env.E2E_ARTICLE || 317);   // Mixer

const OUT = resolve(dirname(fileURLToPath(import.meta.url)), "..", "..", "outputs", "e2e", "conflictos_reparto");
mkdirSync(OUT, { recursive: true });
// Una sola línea: cmd.exe corta el -Q en los saltos de línea. -b hace fallar el comando ante un error de SQL.
const sql = (q) => execSync(`sqlcmd -S localhost -d ${DB} -E -C -W -h -1 -I -b -Q "SET NOCOUNT ON; ${q.replace(/\s+/g, " ").replace(/"/g, '\\"')}"`, { encoding: "utf8" }).trim();
const results = [];
const check = (name, ok, detail = "") => { results.push({ name, ok: !!ok }); console.log(`${ok ? "OK  " : "FALLA"} ${name}${detail ? " · " + detail : ""}`); };

const browser = await chromium.launch({ headless: true });
const jsErrors = [];
async function session(user, pw, viewport = { width: 1500, height: 950 }) {
  const ctx = await browser.newContext({ locale: "es-BO", viewport });
  const page = await ctx.newPage();
  page.on("pageerror", e => jsErrors.push(`${page.url()} · ${e.message}`));
  await page.goto(`${BASE}/Login`);
  await page.fill('[name="Input.UserName"]', user);
  await page.fill('[name="Input.Password"]', pw);
  await Promise.all([page.waitForLoadState("networkidle"), page.locator('form button[type="submit"]').first().click()]);
  return page;
}

try {
  // Datos de partida: la gestión de la fecha y el docente de una práctica que pide el artículo ese día.
  const managementId = Number(sql(`SELECT TOP 1 w.ManagementId FROM AcademicWeeks w WHERE '${DATE}' BETWEEN w.StartDate AND w.EndDate ORDER BY w.ManagementId`));
  const teacherUser = sql(`SELECT TOP 1 u.UserName FROM Plannings p JOIN PlanningRequirements r ON r.PlanningId=p.Id JOIN Users u ON u.PersonId=p.TeacherPersonId
    WHERE CAST(p.ScheduledDate AS date)='${DATE}' AND r.ArticleId=${ARTICLE} AND p.IsDeleted=0 AND u.Status=0 ORDER BY p.StartTime`);
  check("Hay gestión para la fecha", managementId > 0, `gestión ${managementId}`);
  const before = Number(sql(`SELECT COUNT(*) FROM MaterialAllocations WHERE IsDeleted=0`));

  const admin = await session(ADMIN, ADMIN_PW);

  // 1) Bandeja por defecto.
  await admin.goto(`${BASE}/LaboratoryOperations/Conflictos?managementId=${managementId}&date=${DATE}`);
  await admin.screenshot({ path: `${OUT}/01_bandeja.png`, fullPage: true });
  const tabs = await admin.locator('[aria-current="page"]').allInnerTexts();
  check("Vista por defecto: bandeja «Por resolver»", tabs.some(t => /Por resolver/i.test(t)), tabs.join(" | "));
  const body = await admin.locator("main, .container-fluid").first().innerText();
  check("La bandeja muestra el Mixer", /Mixer/i.test(body));
  check("La bandeja no lista «Sin stock registrado»", !/Sin stock registrado/i.test(await admin.locator(`#dia-${DATE}`).innerText().catch(() => "")));

  // 2) Pestaña Sin stock.
  await admin.goto(`${BASE}/LaboratoryOperations/Conflictos?managementId=${managementId}&date=${DATE}&bandeja=sinstock`);
  const noStockText = await admin.locator("body").innerText();
  check("Pestaña «Sin stock» explica que no son choques", /no son choques/i.test(noStockText));

  // 3) Grilla limpia: máximo 3 fichas por celda.
  await admin.goto(`${BASE}/LaboratoryOperations/Conflictos?managementId=${managementId}&date=${DATE}&vista=grilla`);
  const maxChips = await admin.evaluate(() => Math.max(0, ...[...document.querySelectorAll(".gr-cell")].map(c => c.querySelectorAll(".cf-chip").length)));
  check("Grilla: como máximo 3 fichas por celda", maxChips <= 3, `máximo ${maxChips}`);
  await admin.screenshot({ path: `${OUT}/02_grilla.png`, fullPage: true });

  // 4) Repartir material.
  await admin.goto(`${BASE}/LaboratoryOperations/Conflictos?managementId=${managementId}&selDate=${DATE}&articleId=${ARTICLE}`);
  const repartir = admin.getByRole("button", { name: /Repartir material/i });
  check("Panel: botón «Repartir material» habilitado", await repartir.isEnabled().catch(() => false));
  await repartir.click();
  const modal = admin.locator("#modal-repartir");
  await modal.waitFor({ state: "visible" });
  const cells = modal.locator('input[type="number"]');
  check("Modal: matriz con celdas", (await cells.count()) > 1, `${await cells.count()} celdas`);
  await modal.getByRole("button", { name: /Repartir parejo/i }).click();
  await admin.screenshot({ path: `${OUT}/03_modal_parejo.png` });
  const save = modal.getByRole("button", { name: /Guardar reparto/i });
  check("Modal: «Guardar reparto» habilitado tras repartir parejo", await save.isEnabled());
  await save.click();
  // Confirmación SweetAlert v7.
  await admin.locator(".swal2-confirm").click();
  await admin.waitForLoadState("networkidle");
  await admin.screenshot({ path: `${OUT}/04_guardado.png`, fullPage: true });
  const after = Number(sql(`SELECT COUNT(*) FROM MaterialAllocations WHERE IsDeleted=0`));
  check("Se guardaron filas de reparto", after > before, `${before} → ${after}`);
  check("Mensaje de éxito", /reparto/i.test(await admin.locator(".swal2-popup, .toast, body").first().innerText()));

  await admin.goto(`${BASE}/LaboratoryOperations/Conflictos?managementId=${managementId}&date=${DATE}&bandeja=resueltos`);
  check("El conflicto pasa a «Resueltos»", /Mixer/i.test(await admin.locator("body").innerText()));

  // 5) Docente: aviso y reparto en su práctica.
  if (teacherUser) {
    const teacher = await session(teacherUser, TEACHER_PW);
    const notices = Number(sql(`SELECT COUNT(*) FROM Notifications n JOIN Users u ON u.Id=n.UserId WHERE u.UserName='${teacherUser}' AND n.Title LIKE 'Reparto%'`));
    check("El docente recibe el aviso de reparto", notices > 0, teacherUser);
    const planningId = sql(`SELECT TOP 1 p.Id FROM Plannings p JOIN Users u ON u.PersonId=p.TeacherPersonId JOIN MaterialAllocations a ON a.PlanningId=p.Id AND a.IsDeleted=0
      WHERE u.UserName='${teacherUser}' AND a.ArticleId=${ARTICLE}`);
    if (planningId) {
      await teacher.goto(`${BASE}/Docente/Solicitud?id=${planningId}`);
      check("El docente ve «Reparto de material»", /Reparto de material/i.test(await teacher.locator("body").innerText()));
      await teacher.screenshot({ path: `${OUT}/05_docente.png`, fullPage: true });
    }
  } else console.log("INFO sin cuenta docente activa para esa fecha");

  // 6) Quitar reparto.
  await admin.goto(`${BASE}/LaboratoryOperations/Conflictos?managementId=${managementId}&selDate=${DATE}&articleId=${ARTICLE}`);
  await admin.getByRole("button", { name: /Quitar reparto/i }).click();
  await admin.locator(".swal2-confirm").click();
  await admin.waitForLoadState("networkidle");
  const left = Number(sql(`SELECT COUNT(*) FROM MaterialAllocations WHERE IsDeleted=0`));
  check("«Quitar reparto» deja el día sin reparto", left === before, `${after} → ${left}`);

  // Teléfono: sin scroll horizontal en la bandeja.
  const phone = await session(ADMIN, ADMIN_PW, { width: 360, height: 780 });
  await phone.goto(`${BASE}/LaboratoryOperations/Conflictos?managementId=${managementId}&date=${DATE}`);
  const overflow = await phone.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
  check("Teléfono: sin scroll horizontal de la página", overflow <= 1, `${overflow}px`);
  await phone.screenshot({ path: `${OUT}/06_telefono.png`, fullPage: true });

  check("Sin errores de JavaScript", jsErrors.length === 0, jsErrors.slice(0, 3).join(" | "));
} catch (e) {
  check("Recorrido sin excepción", false, e.message);
} finally {
  await browser.close();
}
const okCount = results.filter(r => r.ok).length;
console.log(`\n${okCount}/${results.length} comprobaciones correctas. Capturas en ${OUT}`);
process.exit(okCount === results.length ? 0 : 1);
