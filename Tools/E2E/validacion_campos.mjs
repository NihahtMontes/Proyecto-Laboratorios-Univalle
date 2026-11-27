// E2E de SOLO LECTURA del componente de contraseñas (field-feedback): Login, Registro, Users/Create,
// Users/Edit y Account/CambiarClave. No envía formularios que cambien la base: los POST de prueba se
// abortan con page.route y el envío de Registro queda bloqueado en el cliente.
// Uso: E2E_BASE=http://localhost:5000 E2E_DB=<COPIA desechable> E2E_CRED_FILE=<archivo de Tools/QaTestUsers> \
//      [E2E_ADMIN_PW=<clave de admin.qa>] [E2E_CHANNELS=chrome,msedge] [E2E_EXTRA=<valores.json>] node validacion_campos.mjs
import { chromium } from "playwright";
import { execSync } from "node:child_process";
import { mkdirSync, readFileSync } from "node:fs";
import { dirname, resolve } from "node:path";
import { fileURLToPath } from "node:url";

const BASE = process.env.E2E_BASE || "http://localhost:5000";
const DB = process.env.E2E_DB || "";
if (!DB || /^(DB_Laboratorios_Univalle|DB_Laboratorios_Univalle_REAL|DB_Laboratorios_Univalle_EXP)$/i.test(DB)) { console.error("SEGURIDAD: indique E2E_DB con una COPIA desechable (nunca REAL, EXP ni la oficial)."); process.exit(2); }
const creds = Object.fromEntries([...readFileSync(process.env.E2E_CRED_FILE, "utf8").matchAll(/\|\s*`([^`]+)`\s*\|[^|]*\|\s*`([^`]+)`\s*\|/g)].map(m => [m[1], m[2]]));
const ADMIN = "admin.qa";
const ADMIN_PW = process.env.E2E_ADMIN_PW || creds[ADMIN];
if (!ADMIN_PW) { console.error("Falta la clave de admin.qa (E2E_ADMIN_PW o E2E_CRED_FILE)."); process.exit(2); }
const EXTRA = process.env.E2E_EXTRA ? JSON.parse(readFileSync(process.env.E2E_EXTRA, "utf8")) : {};
const CHANNELS = (process.env.E2E_CHANNELS || "chrome,msedge").split(",").map(s => s.trim()).filter(Boolean);
function sql0(q) {
  const oneLine = q.replace(/\s*\r?\n\s*/g, " ").replace(/"/g, '\\"');
  return execSync(`sqlcmd -S localhost -d ${DB} -E -C -W -h -1 -I -Q "SET NOCOUNT ON; ${oneLine}"`, { encoding: "utf8" }).trim();
}
const ADMIN_ID = sql0(`SELECT Id FROM Users WHERE UserName='${ADMIN}'`);
const OUT = resolve(dirname(fileURLToPath(import.meta.url)), "..", "..", "outputs", "e2e", "validacion_campos");
mkdirSync(OUT, { recursive: true });
const results = [];
const check = (name, ok, detail = "") => { results.push({ name, ok: !!ok, detail }); console.log(`${ok ? "OK  " : "FALLA"} ${name}${detail ? " · " + detail : ""}`); };

// Secciones: cada entrega siguiente agrega la suya con section("nombre", fn);
// fn recibe { mk, anon, admin, shot, channel } y abre y cierra sus propias páginas.
const sections = [];
const section = (nombre, fn) => sections.push({ nombre, fn });
let currentTag = "";

// Se ejecuta al final del archivo, después de registrar todas las secciones.
async function run() {
for (const channel of CHANNELS) {
  let browser;
  try { browser = await chromium.launch({ channel, headless: true }); }
  catch (e) { check(`canal ${channel} · arranque del navegador`, false, String(e.message).split("\n")[0]); continue; }
  const jsErrors = [];
  const mk = async (viewport) => { const ctx = await browser.newContext({ locale: "es-BO", viewport }); const page = await ctx.newPage(); page.on("pageerror", e => jsErrors.push(`${page.url()} · ${e.message}`)); return page; };
  const anon = () => mk({ width: 1400, height: 950 });
  const admin = async () => { const page = await anon(); await login(page, ADMIN, ADMIN_PW); return page; };
  const shot = (page, suffix = "") => page.screenshot({ path: resolve(OUT, `${currentTag}${suffix}.png`), fullPage: true }).catch(() => {});
  for (const { nombre, fn } of sections) {
    currentTag = `${channel}-${nombre}`;
    try { await fn({ mk, anon, admin, shot, channel }); }
    catch (e) { check(`${currentTag} · excepción`, false, String(e.message).split("\n")[0]); }
  }
  check(`canal ${channel} · sin errores de JavaScript`, jsErrors.length === 0, jsErrors.join(" | ").slice(0, 200));
  await browser.close();
}
const fails = results.filter(r => !r.ok);
console.log(`\n${results.length - fails.length} OK, ${fails.length} FALLA`);
if (fails.length) process.exit(1);
}

// ==== Helpers compartidos ====
const eyeBtn = (id) => `button.ff-toggle[data-ff-toggle="${id}"]`;
const txt = async (page, sel) => ((await page.textContent(sel).catch(() => "")) || "").replace(/\s+/g, " ").trim();
const vis = (page, sel) => page.isVisible(sel).catch(() => false);

async function login(page, user, pw) {
  await page.goto(`${BASE}/Login`);
  await page.fill('[name="Input.UserName"]', user);
  await page.fill('[name="Input.Password"]', pw);
  await Promise.all([page.waitForNavigation({ waitUntil: "load" }), page.click(".btn-login-glow")]);
  if (page.url().includes("/Login")) throw new Error(`no se pudo iniciar sesión como ${user}`);
}

// El ojo alterna el type y SIEMPRE refleja el estado en aria-pressed (text → "true") y en title.
async function eyeState(page, id) {
  return page.$eval(eyeBtn(id), (btn) => {
    const input = document.getElementById(btn.getAttribute("data-ff-toggle"));
    return { type: input.type, pressed: btn.getAttribute("aria-pressed"), title: btn.title, label: btn.getAttribute("aria-label") };
  });
}
const eyeOk = (st) => st.pressed === (st.type === "text" ? "true" : "false");
const metRules = (page, id) => page.$$eval(`#${id}-ffreqs li[data-rule]`, lis => lis.map(li => ({ rule: li.getAttribute("data-rule"), met: li.classList.contains("ff-met") })));

// 1) Login sin sesión: presencia del ojo y alternancia de 4 clics.
section("01-login", async ({ anon, shot }) => {
  const page = await anon();
  try {
    await page.goto(`${BASE}/Login`);
    check("login · ojo presente", await vis(page, eyeBtn("Input_Password")));
    let st = await eyeState(page, "Input_Password");
    check("login · ojo inicial: aria-label y title «Mostrar contraseña», aria-pressed=false", st.label === "Mostrar contraseña" && st.title === "Mostrar contraseña" && st.pressed === "false", JSON.stringify(st));
    let ok = eyeOk(st);
    for (let i = 1; i <= 4; i++) {
      await page.click(eyeBtn("Input_Password"));
      st = await eyeState(page, "Input_Password");
      ok = ok && eyeOk(st) && st.type === (i % 2 === 1 ? "text" : "password");
    }
    check("login · 4 clics alternan password/text y aria-pressed coincide siempre", ok);
    await shot(page);
  } finally { await page.context().close(); }
});

// 2) Registro sin sesión: lista de requisitos, mensajes de ok/error y bloqueo del envío corto.
section("02-registro", async ({ mk, anon, shot }) => {
  const page = await anon();
  try {
    await page.goto(`${BASE}/Registro`);
    const pw = '[name="Input.Password"]', cf = '[name="Input.ConfirmPassword"]';
    const pwMsg = '[data-valmsg-for="Input.Password"]', cfMsg = '[data-valmsg-for="Input.ConfirmPassword"]';

    await page.fill(pw, "abc");
    const rules = await metRules(page, "Input_Password");
    check("registro · «abc» cumple solo minúscula", rules.length > 1 && rules.filter(r => r.met).map(r => r.rule).join(",") === "lower", JSON.stringify(rules));
    await page.locator(pw).blur();
    check("registro · salir con «abc»: error rojo visible", (await vis(page, pwMsg)) && (await txt(page, pwMsg)).length > 0, await txt(page, pwMsg));
    check("registro · aria-invalid=true", (await page.getAttribute(pw, "aria-invalid")) === "true");

    await page.fill(pw, "Clave#Segura2026");
    const met = await metRules(page, "Input_Password");
    check("registro · clave segura cumple todos los requisitos", met.length > 0 && met.every(r => r.met), JSON.stringify(met));
    check("registro · «Correcto» visible", (await vis(page, "#Input_Password-ffok")) && (await txt(page, "#Input_Password-ffok")) === "Correcto");
    check("registro · aria-invalid=false", (await page.getAttribute(pw, "aria-invalid")) === "false");

    await page.fill(cf, "Clave#Segura2025");
    await page.locator(cf).blur();
    check("registro · confirmación distinta: error «no coinciden»", (await vis(page, cfMsg)) && /no coinciden/i.test(await txt(page, cfMsg)), await txt(page, cfMsg));

    await page.fill(cf, "Clave#Segura2026");
    check("registro · corregida sin salir del campo: «Las contraseñas coinciden»", (await vis(page, "#Input_ConfirmPassword-ffok")) && /coinciden/i.test(await txt(page, "#Input_ConfirmPassword-ffok")));
    await shot(page, "-ok");

    // Enviar con 10 caracteres válidos salvo el largo: lo bloquea el cliente, no debe salir POST.
    let postSeen = false;
    await page.route("**/Registro", (route) => { if (route.request().method() === "POST") postSeen = true; return route.abort(); });
    await page.fill(pw, "Clav3#2026");
    await page.fill(cf, "Clav3#2026");
    await page.click('button[type="submit"]');
    await page.waitForTimeout(1500);
    check("registro · Enviar con 10 caracteres: no navega", !postSeen && page.url().includes("/Registro"), postSeen ? "se emitió un POST" : "");
  } finally { await page.context().close(); }

  // Vista de teléfono 390x844: sin desborde horizontal y el ojo a la vista.
  const phone = await mk({ width: 390, height: 844 });
  try {
    await phone.goto(`${BASE}/Registro`);
    const noOverflow = await phone.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth);
    check("registro · móvil 390x844 sin desborde horizontal", noOverflow);
    check("registro · móvil: ojo visible", await vis(phone, eyeBtn("Input_Password")));
    await shot(phone, "-movil");
  } finally { await phone.context().close(); }
});

// 3) Users/Create con sesión admin.qa: generar, ojo y respaldo de copia sin clipboard seguro.
section("03-users-create", async ({ admin, shot }) => {
  const page = await admin();
  try {
    await page.goto(`${BASE}/Users/Create`);
    const id = "passwordInput", input = '[name="Input.Password"]';
    check("create · ojo presente dentro del grupo", await vis(page, eyeBtn(id)));

    await page.click('button[title="Generar automática"]');
    let st = await eyeState(page, id);
    check("create · generar: type=text y aria-pressed=true", st.type === "text" && st.pressed === "true" && eyeOk(st), JSON.stringify(st));
    check("create · generar: campo lleno (12+ caracteres)", ((await page.inputValue(input)) || "").length >= 12);

    await page.click(eyeBtn(id));
    st = await eyeState(page, id);
    check("create · clic en el ojo: password y aria-pressed=false", st.type === "password" && st.pressed === "false" && eyeOk(st), JSON.stringify(st));

    // Respaldo de copia sin contexto seguro: el tipo del input no debe cambiar.
    await page.evaluate(() => Object.defineProperty(window, "isSecureContext", { get: () => false }));
    await page.click('button[title="Copiar contraseña"]');
    await page.waitForTimeout(400);
    st = await eyeState(page, id);
    check("create · copiar sin clipboard seguro: el tipo NO cambia y el ojo sigue sincronizado", st.type === "password" && eyeOk(st), JSON.stringify(st));
    await page.waitForTimeout(2000); // deja cerrarse el aviso «Copiada» (timer 1800 ms)

    for (let i = 0; i < 6; i++) await page.click(eyeBtn(id));
    st = await eyeState(page, id);
    check("create · 6 clics seguidos terminan en password", st.type === "password" && st.pressed === "false" && eyeOk(st), JSON.stringify(st));
    await shot(page);
  } finally { await page.context().close(); }
});

// 4) Users/Edit de admin.qa: vacía = conservar la actual (sin error); corta = error visible. NO se guarda.
section("04-users-edit", async ({ admin, shot }) => {
  const page = await admin();
  try {
    await page.goto(`${BASE}/Users/Edit/${ADMIN_ID}`);
    const pw = '[name="Input.NewPassword"]', pwMsg = '[data-valmsg-for="Input.NewPassword"]';
    await page.fill(pw, "");
    await page.locator(pw).blur();
    const vacio = await txt(page, pwMsg);
    check("edit · vacía y salir: sin error", vacio.length === 0, vacio || "(sin texto)");

    await page.fill(pw, "corta1!");
    await page.locator(pw).blur();
    const err = await txt(page, pwMsg);
    check("edit · «corta1!»: error visible", (await vis(page, pwMsg)) && err.length > 0, err);
    check("edit · aria-invalid=true", (await page.getAttribute(pw, "aria-invalid")) === "true");
    await shot(page);
  } finally { await page.context().close(); }
});

// 5) Account/CambiarClave: match de confirmación. NO se envía el formulario.
section("05-cambiar-clave", async ({ admin, shot }) => {
  const page = await admin();
  try {
    await page.goto(`${BASE}/Account/CambiarClave`);
    const np = '[name="Input.NewPassword"]', cp = '[name="Input.ConfirmPassword"]', cpMsg = '[data-valmsg-for="Input.ConfirmPassword"]';
    await page.fill(np, "Clave#Segura2026");
    await page.fill(cp, "Clave#Segura2025");
    await page.locator(cp).blur();
    const err = await txt(page, cpMsg);
    check("clave · confirmación distinta: error visible", (await vis(page, cpMsg)) && /no coinciden/i.test(err), err);
    await page.fill(cp, "Clave#Segura2026");
    check("clave · igual: «Las contraseñas coinciden»", (await vis(page, "#Input_ConfirmPassword-ffok")) && /coinciden/i.test(await txt(page, "#Input_ConfirmPassword-ffok")));
    await shot(page);
  } finally { await page.context().close(); }
});

// 6) Enviar un formulario con la contraseña visible: vuelve a type=password antes de salir de la página.
//    El listener de la prueba se registra DESPUÉS del componente (mismo document, fase burbuja): anota el tipo
//    que dejó el componente y cancela el envío, así no hay POST ni navegación (nada toca la base).
section("06-submit-tipo", async ({ anon, shot }) => {
  const page = await anon();
  try {
    await page.goto(`${BASE}/Login`);
    await page.fill('[name="Input.UserName"]', "usuario.inexistente.e2e");
    await page.fill('[name="Input.Password"]', "clave-mala-a-proposito");
    await page.click(eyeBtn("Input_Password"));
    const antes = await page.getAttribute('[name="Input.Password"]', "type");
    await page.evaluate(() => document.addEventListener("submit", (e) => {
      window.__tipoAlEnviar = document.querySelector('[name="Input.Password"]').type;
      e.preventDefault();
    }));
    await page.click(".btn-login-glow");
    await page.waitForTimeout(500);
    const tipo = await page.evaluate(() => window.__tipoAlEnviar || null);
    const st = await eyeState(page, "Input_Password");
    check("envío · antes de enviar la contraseña estaba visible", antes === "text", `tipo: ${antes}`);
    check("envío · al enviar vuelve a type=password y el ojo queda sincronizado", tipo === "password" && eyeOk(st), `tipo al enviar: ${tipo} · ${JSON.stringify(st)}`);
    await shot(page);
  } finally { await page.context().close(); }
});

// ==== Ejecución (al final: las secciones ya están registradas) ====
await run();
