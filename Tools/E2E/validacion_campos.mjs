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

// ==== E2 — Usuarios y Personas: cédula, teléfono, nombres, correo y usuario con ayuda en vivo ====
// Sufijo único por sección y por canal (usuario, correo y cédula de prueba): se calcula al usarse.
const e2Stamp = () => Date.now().toString().slice(-7);
const E2 = {
  ciOk: ["1234567", "12345678", "1234567-1A"].concat(EXTRA.ci?.ok || []),
  ciBad: ["0123456", "1234", "1234567-1", "12345678A"].concat(EXTRA.ci?.bad || []),
  phoneOk: ["71234567", "+56 9 1234 5678", "+55 11 91234 5678", "+51 912 345 678", "+54 9 11 1234 5678"].concat(EXTRA.phone?.ok || []),
  phoneBad: ["5123456", "7123456", "+56 9 1234 567", "56912345678"].concat(EXTRA.phone?.bad || []),
};
let E2UserCreado = { id: "0", userName: "", telefonoBd: "" };
let E2PersonaId = "0";

// jQuery Validate le da id «<input>-error» al elemento de error y lo agrega a aria-describedby
// (junto a la ayuda). El texto de la AYUDA también contiene «1234567-1A» (es parte del formato),
// así que se comprueba que el id señalado esté DENTRO del span[data-valmsg-for].
const ariaConError = (page, sel) => page.$eval(sel, (input) => {
  const ids = (input.getAttribute("aria-describedby") || "").split(/\s+/).filter(Boolean);
  return input.getAttribute("aria-invalid") === "true"
    && ids.some((id) => { const el = document.getElementById(id); return !!el && !!el.closest("[data-valmsg-for]"); });
});

// 7) Users/Create con sesión admin.qa: cédula, teléfono, nombres, usuario y correo con ayuda en vivo.
section("07-e2-crear-usuario", async ({ admin, mk, shot }) => {
  const page = await admin();
  try {
    await page.goto(`${BASE}/Users/Create`);
    const ci = '[name="Input.IdentityCard"]', ciMsg = '[data-valmsg-for="Input.IdentityCard"]';

    let okCi = true;
    for (const valor of E2.ciOk) {
      await page.fill(ci, valor);
      okCi = okCi && (await vis(page, "#Input_IdentityCard-ffok")) && (await txt(page, "#Input_IdentityCard-ffok")) === "Correcto";
    }
    check("e2 crear · cédulas válidas muestran «Correcto» mientras se escribe, sin salir del campo", okCi);

    let badCi = true;
    for (const valor of E2.ciBad) {
      await page.fill(ci, valor);
      await page.locator(ci).blur();
      badCi = badCi && (await vis(page, ciMsg)) && (await txt(page, ciMsg)).includes("1234567-1A") && (await ariaConError(page, ci));
    }
    check("e2 crear · cédulas inválidas: error al salir con «1234567-1A», aria-invalid=true e id del error en aria-describedby", badCi);

    await page.fill(ci, "1234567");
    check("e2 crear · al corregir sin volver a salir del campo, el error desaparece", !(await vis(page, ciMsg)) && (await vis(page, "#Input_IdentityCard-ffok")));

    const tel = '[name="Input.PhoneNumber"]', telMsg = '[data-valmsg-for="Input.PhoneNumber"]';
    let okTel = true;
    for (const valor of E2.phoneOk) {
      await page.fill(tel, valor);
      okTel = okTel && (await vis(page, "#Input_PhoneNumber-ffok"));
    }
    check("e2 crear · teléfonos válidos (Bolivia, Chile, Brasil, Perú, otro) dan «Correcto»", okTel);
    let badTel = true;
    for (const valor of E2.phoneBad) {
      await page.fill(tel, valor);
      await page.locator(tel).blur();
      badTel = badTel && (await vis(page, telMsg)) && (await txt(page, telMsg)).includes("+56 9 1234 5678");
    }
    check("e2 crear · teléfonos inválidos muestran el error al salir del campo", badTel);

    const fn = '[name="Input.FirstName"]', fnMsg = '[data-valmsg-for="Input.FirstName"]';
    await page.fill(fn, "Juan2");
    check("e2 crear · «Juan2» se queda escrito (nada se borra)", (await page.inputValue(fn)) === "Juan2");
    await page.locator(fn).blur();
    check("e2 crear · «Juan2» al salir muestra el error", (await vis(page, fnMsg)) && (await txt(page, fnMsg)).includes("letras"));
    let okNombres = true;
    for (const valor of ["María José", "O'Brien"]) {
      await page.fill(fn, valor);
      okNombres = okNombres && (await vis(page, "#Input_FirstName-ffok"));
    }
    check("e2 crear · «María José» y «O'Brien» dan «Correcto»", okNombres);

    const un = '[name="Input.UserName"]', unMsg = '[data-valmsg-for="Input.UserName"]';
    await page.fill(un, "j perez");
    await page.locator(un).blur();
    check("e2 crear · usuario «j perez»: error al salir del campo", (await vis(page, unMsg)) && (await txt(page, unMsg)).includes("sin espacios"));

    const em = '[name="Input.Email"]', emMsg = '[data-valmsg-for="Input.Email"]';
    await page.fill(em, "jperez@");
    await page.locator(em).blur();
    check("e2 crear · correo «jperez@»: error al salir del campo", (await vis(page, emMsg)) && (await txt(page, emMsg)).length > 0);
    await page.fill(em, "jperez@univalle.edu");
    check("e2 crear · correo «jperez@univalle.edu» da «Correcto»", await vis(page, "#Input_Email-ffok"));

    const ayudaArriba = await page.$eval("#Input_IdentityCard", (input) => {
      const hint = document.getElementById(input.id + "-ffhint");
      return !!hint && hint.getBoundingClientRect().top < input.getBoundingClientRect().top;
    });
    check("e2 crear · la ayuda está ARRIBA del input", ayudaArriba);

    const movil = await mk({ width: 390, height: 844 });
    try {
      await movil.goto(`${BASE}/Users/Create`);
      const sinDesborde = await movil.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth);
      check("e2 crear · móvil 390x844: /Users/Create sin desborde horizontal", sinDesborde);
    } finally { await movil.context().close(); }
    await shot(page);
  } finally { await page.context().close(); }
});

// 8) El servidor sigue validando: se quitan los data-val* de la cédula (y las reglas que
//    unobtrusive ya copió al validador), se envía «0123» y la respuesta rechaza el POST.
section("08-e2-servidor", async ({ admin, shot }) => {
  const page = await admin();
  const userName = "qa.s" + e2Stamp();
  try {
    await page.goto(`${BASE}/Users/Create`);
    await page.evaluate(() => {
      const input = document.querySelector('[name="Input.IdentityCard"]');
      input.getAttributeNames().filter((n) => n.startsWith("data-val")).forEach((n) => input.removeAttribute(n));
      const $ = window.jQuery;
      if ($ && $(input.form).data("validator")) $(input).rules("remove"); // las reglas se copian al parsear
    });
    await page.fill('[name="Input.UserName"]', userName);
    await page.fill('[name="Input.FirstName"]', "Sofía");
    await page.fill('[name="Input.LastName"]', "Quispe");
    await page.fill('[name="Input.IdentityCard"]', "0123");
    await page.fill('[name="Input.Email"]', `${userName}@ejemplo.edu`);
    await page.selectOption('[name="Input.Role"]', "1"); // Administrador
    await page.fill('[name="Input.PhoneNumber"]', "71234567");
    await page.fill('[name="Input.Password"]', "Clave#E2E2026x");
    await Promise.all([
      page.waitForNavigation({ waitUntil: "load" }).catch(() => {}),
      page.click('.form-actions button[type="submit"]'),
    ]);
    const ciMsg = '[data-valmsg-for="Input.IdentityCard"]';
    const errServidor = await txt(page, ciMsg);
    check("e2 servidor · la respuesta del servidor muestra el error de la cédula", errServidor.includes("Formato de cédula"), errServidor);
    const filas = sql0(`SELECT COUNT(*) FROM Users WHERE UserName='${userName}'`);
    check("e2 servidor · el usuario NO se creó en la base", filas === "0", "filas: " + filas);
    await shot(page);
  } finally { await page.context().close(); }
});

// 9) Creación real en la COPIA (E2E_DB): usuario «José Peña» con teléfono extranjero
//    y persona «Distribuidora Pérez S.R.L.» con teléfono boliviano; se comprueba la base.
section("09-e2-crear-registros", async ({ admin, shot }) => {
  const page = await admin();
  const userName = "qa.j" + e2Stamp();
  const ciUser = "1" + e2Stamp(); // cédula única por ejecución (la de E2E_EXTRA se prueba solo en vivo)
  try {
    await page.goto(`${BASE}/Users/Create`);
    await page.fill('[name="Input.UserName"]', userName);
    await page.fill('[name="Input.FirstName"]', "José");
    await page.fill('[name="Input.LastName"]', "Peña");
    await page.fill('[name="Input.IdentityCard"]', ciUser);
    await page.fill('[name="Input.Email"]', `${userName}@ejemplo.edu`);
    await page.selectOption('[name="Input.Role"]', "1"); // Administrador (no pide docente)
    await page.fill('[name="Input.PhoneNumber"]', "+56 9 1234 5678");
    await page.fill('[name="Input.Password"]', "Clave#E2E2026x");
    await Promise.all([
      page.waitForNavigation({ waitUntil: "load" }).catch(() => {}),
      page.click('.form-actions button[type="submit"]'),
    ]);
    E2UserCreado = {
      id: sql0(`SELECT Id FROM Users WHERE UserName='${userName}'`),
      userName,
      telefonoBd: sql0(`SELECT PhoneNumber FROM Users WHERE UserName='${userName}'`),
    };
    check("e2 creación · usuario «José Peña» creado", /^\d+$/.test(E2UserCreado.id), "id: " + (E2UserCreado.id || "(vacío)"));
    check("e2 creación · el teléfono extranjero queda +56912345678 en la base", E2UserCreado.telefonoBd === "+56912345678", "bd: " + E2UserCreado.telefonoBd);

    const persona = await admin();
    try {
      await persona.goto(`${BASE}/Persons/Create`);
      await persona.fill('[name="Input.Name"]', "Distribuidora Pérez S.R.L.");
      await persona.fill('[name="Input.PhoneNumber"]', "+591 71234567");
      await Promise.all([
        persona.waitForNavigation({ waitUntil: "load" }).catch(() => {}),
        persona.click('.form-actions button[type="submit"]'),
      ]);
      E2PersonaId = sql0(`SELECT TOP 1 p.Id FROM People p LEFT JOIN Interns i ON i.Id = p.Id LEFT JOIN Externs e ON e.Id = p.Id WHERE ISNULL(i.Name, e.Name) LIKE 'Distribuidora%' ORDER BY p.Id DESC`);
      const telPersona = sql0(`SELECT TOP 1 p.PhoneNumber FROM People p LEFT JOIN Interns i ON i.Id = p.Id LEFT JOIN Externs e ON e.Id = p.Id WHERE ISNULL(i.Name, e.Name) LIKE 'Distribuidora%' ORDER BY p.Id DESC`);
      check("e2 creación · persona «Distribuidora Pérez S.R.L.» creada", /^\d+$/.test(E2PersonaId), "id: " + (E2PersonaId || "(vacío)"));
      check("e2 creación · el teléfono boliviano queda 71234567 en la base", telPersona === "71234567", "bd: " + telPersona);
    } finally { await persona.context().close(); }
    await shot(page);
  } finally { await page.context().close(); }
});

// 10) /Users/Edit/<id>: con cédula inválida Guardar NO abre la confirmación (jQuery Validate
//     bloquea y muestra los errores); con datos válidos sí la abre y se cancela.
section("10-e2-editar-usuario", async ({ admin, shot }) => {
  const page = await admin();
  try {
    await page.goto(`${BASE}/Users/Edit/${E2UserCreado.id}`);
    const ci = '[name="Input.IdentityCard"]';
    await page.fill(ci, "0123");
    await page.click('.form-actions button[type="submit"]');
    await page.waitForTimeout(800);
    const popups = await page.$$eval(".swal2-popup:not(.swal2-toast)", (els) => els.length);
    check("e2 editar usuario · cédula inválida: Guardar NO abre la confirmación", popups === 0, "popups: " + popups);
    check("e2 editar usuario · el envío quedó bloqueado en el cliente", page.url().includes("/Users/Edit/"));

    await page.fill(ci, EXTRA.ci?.ok?.[0] || "1234567");
    await page.click('.form-actions button[type="submit"]');
    await page.waitForSelector(".swal2-popup:not(.swal2-toast)", { timeout: 5000 });
    check("e2 editar usuario · datos válidos: Guardar SÍ abre la confirmación", await vis(page, ".swal2-popup:not(.swal2-toast)"));
    await page.click(".swal2-cancel");
    await page.waitForTimeout(600);
    check("e2 editar usuario · Cancelar no guarda (sigue en el formulario)", page.url().includes("/Users/Edit/"));
    await shot(page);
  } finally { await page.context().close(); }
});

// 11) /Persons/Edit/<id>: Guardar abre la confirmación y Confirmar guarda (regla del proyecto:
//     editar pide confirmación; antes esta vista guardaba sin preguntar).
section("11-e2-editar-persona", async ({ admin, shot }) => {
  const page = await admin();
  try {
    await page.goto(`${BASE}/Persons/Edit?id=${E2PersonaId}`);
    await page.click('.form-actions button[type="submit"]');
    await page.waitForSelector(".swal2-popup:not(.swal2-toast)", { timeout: 5000 });
    check("e2 editar persona · Guardar abre la confirmación SweetAlert", await vis(page, ".swal2-popup:not(.swal2-toast)"));
    await page.click(".swal2-confirm");
    await page.waitForNavigation({ waitUntil: "load" }).catch(() => {});
    check("e2 editar persona · Confirmar guarda y vuelve al índice", !page.url().includes("/Persons/Edit/"), page.url());
    await shot(page);
  } finally { await page.context().close(); }
});

// ==== E3 — Entrega 3: Registro (correo de estudiante, celular, nombres, semestre y móvil) ====
section("12-e3-registro", async ({ anon, mk, shot }) => {
  const page = await anon();
  try {
    await page.goto(`${BASE}/Registro`);
    const em = '[name="Input.Email"]', emMsg = '[data-valmsg-for="Input.Email"]';
    await page.fill(em, "ana@gmail.com");
    await page.locator(em).blur();
    check("e3 registro · «ana@gmail.com» al salir: error con el dominio institucional", (await vis(page, emMsg)) && (await txt(page, emMsg)).includes("@est.univalle.edu"), await txt(page, emMsg));
    await page.fill(em, "ana.perez@est.univalle.edu");
    check("e3 registro · «ana.perez@est.univalle.edu» da «Correcto»", (await vis(page, "#Input_Email-ffok")) && (await txt(page, "#Input_Email-ffok")) === "Correcto");

    const tel = '[name="Input.Phone"]', telMsg = '[data-valmsg-for="Input.Phone"]';
    let okTel = true;
    for (const valor of ["71234567", "+56 9 1234 5678"]) {
      await page.fill(tel, valor);
      okTel = okTel && (await vis(page, "#Input_Phone-ffok"));
    }
    check("e3 registro · celulares válidos (Bolivia 6/7 y Chile) dan «Correcto»", okTel);
    let badTel = true;
    for (const valor of ["22123456", "5123456"]) {
      await page.fill(tel, valor);
      await page.locator(tel).blur();
      badTel = badTel && (await vis(page, telMsg)) && (await txt(page, telMsg)).length > 0;
    }
    check("e3 registro · «22123456» (fijo) y «5123456» (corto): error al salir", badTel);

    const fn = '[name="Input.FirstName"]', fnMsg = '[data-valmsg-for="Input.FirstName"]';
    await page.fill(fn, "Juan2");
    await page.locator(fn).blur();
    check("e3 registro · «Juan2» al salir muestra el error de nombres", (await vis(page, fnMsg)) && (await txt(page, fnMsg)).includes("letras"), await txt(page, fnMsg));
    await page.fill(fn, "María José");
    check("e3 registro · «María José» da «Correcto»", await vis(page, "#Input_FirstName-ffok"));

    const sem = '[name="Input.Semester"]', semMsg = '[data-valmsg-for="Input.Semester"]';
    await page.fill(sem, "11"); await page.locator(sem).blur();
    check("e3 registro · semestre «11»: error del servidor «entre 1 y 10»", (await vis(page, semMsg)) && /entre 1 y 10/i.test(await txt(page, semMsg)), await txt(page, semMsg));
    await page.fill(sem, "0"); await page.locator(sem).blur();
    check("e3 registro · semestre «0»: error del servidor «entre 1 y 10»", (await vis(page, semMsg)) && /entre 1 y 10/i.test(await txt(page, semMsg)), await txt(page, semMsg));
    await page.fill(sem, "3");
    check("e3 registro · semestre «3» da «Correcto»", await vis(page, "#Input_Semester-ffok"));

    const ayudaArriba = await page.evaluate(() => ["Input_Email", "Input_Phone", "Input_FirstName", "Input_Semester"].every((id) => {
      const input = document.getElementById(id);
      const hint = document.getElementById(id + "-ffhint");
      return !!input && !!hint && hint.getBoundingClientRect().top < input.getBoundingClientRect().top;
    }));
    check("e3 registro · la ayuda está ARRIBA de cada campo (correo, celular, nombre y semestre)", ayudaArriba);

    const movil = await mk({ width: 390, height: 844 });
    try {
      await movil.goto(`${BASE}/Registro`);
      check("e3 registro · móvil 390x844 sin desborde horizontal", await movil.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth));
      await shot(movil, "-movil");
    } finally { await movil.context().close(); }
    await shot(page);
  } finally { await page.context().close(); }
});

// ==== E3 — Números importantes: grupo de curso (estudiantes 0–1000) ====
section("13-e3-numeros", async ({ admin, shot }) => {
  const page = await admin();
  try {
    await page.goto(`${BASE}/Catalogs/CourseGroups/Create`);
    const sc = '[name="Input.StudentCount"]', scMsg = '[data-valmsg-for="Input.StudentCount"]';
    await page.fill(sc, "1001"); await page.locator(sc).blur();
    check("e3 números · estudiantes «1001»: error «entre 0 y 1000»", (await vis(page, scMsg)) && /entre 0 y 1000/i.test(await txt(page, scMsg)), await txt(page, scMsg));
    await page.fill(sc, "30");
    check("e3 números · estudiantes «30» da «Correcto» y quita el error", (await vis(page, "#Input_StudentCount-ffok")) && !(await vis(page, scMsg)));
    await shot(page);
  } finally { await page.context().close(); }
});

// ==== E3 — Fechas: gestión (cierre ≥ inicio) y cupos (fecha futura, capacidad 1–30) ====
section("14-e3-fechas", async ({ anon, admin, shot }) => {
  const page = await admin();
  try {
    await page.goto(`${BASE}/Managements/Create`);
    const ini = '[name="Input.StartDate"]', fin = '[name="Input.PlannedEndDate"]';
    const finMsg = '[data-valmsg-for="Input.PlannedEndDate"]';
    await page.fill(ini, "2027-03-10");
    await page.fill(fin, "2027-03-01");
    await page.locator(fin).blur();
    const errFin = await txt(page, finMsg);
    check("e3 fechas · cierre anterior al inicio: error con el mensaje del servidor", (await vis(page, finMsg)) && errFin.includes("no puede ser anterior"), errFin);
    await page.fill(ini, "2027-02-20");
    await page.waitForTimeout(300);
    check("e3 fechas · al corregir SOLO el inicio, el error del fin desaparece sin tocarlo", (await txt(page, finMsg)).length === 0 && (await page.inputValue(fin)) === "2027-03-01" && (await vis(page, "#Input_PlannedEndDate-ffok")), "fin: " + (await page.inputValue(fin)));
    await shot(page);
  } finally { await page.context().close(); }

  // /PracticaLibre/Cupos: sin jQuery Validate (validación nativa + mensajes de los atributos del InputModel).
  const cupos = await admin();
  try {
    await cupos.goto(`${BASE}/PracticaLibre/Cupos`);
    await cupos.fill('[name="Input.Capacity"]', "31"); await cupos.locator('[name="Input.Capacity"]').blur();
    check("e3 fechas · capacidad «31»: error «entre 1 y 30»", /entre 1 y 30/i.test(await txt(cupos, "#Input_Capacity-fferr")), await txt(cupos, "#Input_Capacity-fferr"));
    const ayer = new Date(Date.now() - 24 * 60 * 60 * 1000);
    const iso = ayer.getFullYear() + "-" + String(ayer.getMonth() + 1).padStart(2, "0") + "-" + String(ayer.getDate()).padStart(2, "0");
    await cupos.fill('[name="Input.Date"]', iso);
    check("e3 fechas · fecha de ayer: «La fecha ya pasó.»", /ya pasó/i.test(await txt(cupos, "#Input_Date-fferr")), await txt(cupos, "#Input_Date-fferr"));
    await shot(cupos, "-cupos");
  } finally { await cupos.context().close(); }

  // Vista de teléfono de /Managements/Create (con sesión, 390x844).
  const movil = await anon();
  try {
    await login(movil, ADMIN, ADMIN_PW);
    await movil.goto(`${BASE}/Managements/Create`);
    check("e3 fechas · móvil 390x844: /Managements/Create sin desborde horizontal", await movil.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth));
    await shot(movil, "-movil");
  } finally { await movil.context().close(); }
});

// ==== E3 — Cantidades: requisito con unidad de conteo en el detalle de práctica (NO se guarda) ====
section("15-e3-cantidades", async ({ admin, shot }) => {
  const page = await admin();
  try {
    // Unidad de conteo = cualquier unidad que NO sea de medida (misma lista que qty-step.js;
    // el collate _AI quita acentos para comparar, igual que la normalización del cliente).
    const fila = sql0(`SELECT TOP 1 CAST(r.PracticeId AS varchar(10)) + '|' + CAST(r.Id AS varchar(10)) + '|' + a.UnitOfMeasure
FROM PracticeRequirements r JOIN Articles a ON a.Id = r.ArticleId JOIN Practices p ON p.Id = r.PracticeId
WHERE r.IsRemoved = 0 AND p.Status <> 2 AND UPPER(REPLACE(REPLACE(a.UnitOfMeasure, '.', ''), ' ', ''))
COLLATE SQL_Latin1_General_CP1_CI_AI NOT IN ('METRO','METROS','M','MT','MTS','CM','KG','KGS','KILO','KILOS','KILOGRAMO','KILOGRAMOS','G','GR','GRS','GRAMO','GRAMOS','L','LT','LTS','LITRO','LITROS','ML','MILILITRO','MILILITROS','CC','OZ','ONZA','ONZAS','LB','LIBRA','LIBRAS')
ORDER BY r.Id DESC`);
    if (!/^\d+\|\d+\|/.test(fila)) {
      check("e3 cantidades · requisito con unidad de conteo", false, "pendiente: la copia no tiene requisitos con unidad de conteo");
      return;
    }
    const [practiceId, reqId, unidad] = fila.split("|");
    await page.goto(`${BASE}/Catalogs/Practices/Details/${practiceId}`);
    const btn = `.js-edit-requirement[data-id="${reqId}"]`;
    if (!(await vis(page, btn))) {
      check("e3 cantidades · abrir la edición del requisito", false, "pendiente: el botón de edición no está en la página");
      return;
    }
    await page.click(btn);
    await page.waitForSelector("#editRequirementModal", { state: "visible", timeout: 5000 });
    check("e3 cantidades · el modal aplica la unidad de conteo (step=1 y unidad)", (await page.getAttribute("#editReqQuantity", "data-ff-unit")) === unidad && (await page.getAttribute("#editReqQuantity", "step")) === "1", "unidad: " + unidad);
    const qMsg = '[data-valmsg-for="RequirementUpdate.Quantity"]';
    await page.fill("#editReqQuantity", "1.5"); await page.locator("#editReqQuantity").blur();
    check("e3 cantidades · «1.5» en unidad de conteo: aviso «se cuenta de a 1»", (await txt(page, qMsg)).includes("se cuenta de a 1"), await txt(page, qMsg));
    await page.fill("#editReqQuantity", "2");
    check("e3 cantidades · «2» queda sin error y con «Correcto»", (await txt(page, qMsg)).length === 0 && (await vis(page, "#editReqQuantity-ffok")));
    check("e3 cantidades · no se guarda nada (sigue en el detalle)", page.url().includes("/Catalogs/Practices/Details/"));
    await shot(page);
  } finally { await page.context().close(); }
});

// ==== Ejecución (al final: las secciones ya están registradas) ====
await run();
