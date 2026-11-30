# Publicación en la nube — 2026-11-30

Se publican juntas tres entregas que estaban solo en local:
- las correcciones del 27/11;
- la validación de campos;
- la hora de Bolivia.

PR #21, fusionado en `master` con el merge `0aa3371`.

| Dato | Valor |
|---|---|
| Sitio | `site94647` · https://losherederosgastro.runasp.net |
| Commit publicado | `0aa3371` (merge del PR #21) |
| Paquete | `dotnet publish -c Release -r win-x86 --self-contained false` desde un worktree limpio de `origin/master`, fuera de OneDrive |
| Publicación | `Tools/Deploy/Publicar-MonsterAsp.ps1`: simulación previa (0 borrados, 11 agregados, 2487 actualizados) y después la publicación real |
| Base `db70630` | Pasó de 38 a 39 migraciones: se creó la tabla `MaterialAllocations` |
| Respaldo previo de la base | `.bacpac` exportado con SqlPackage en `C:\Users\Public\BackupsUnivalle\NUBE_PRE_REPARTO_20261130\` (fuera del repositorio) |

## Qué se publicó

### 1. Correcciones del 27/11
- **L-9 de reprogramaciones y reposiciones:** en pantalla y en Excel, con historial en cada práctica.
- **Cantidades:** las flechas suben de a 1 y el servidor exige enteros según la unidad.
- **Reposiciones:** el destino hereda los estudiantes y los orígenes; los consumibles sin usar vuelven al stock.
- **Avisos:** cada rol ve solo los suyos.
- **L-3 oficial en PDF** (FORM L3.3).
- **Plantilla de planificación** al día.
- **Conflictos de material:** bandeja «Por resolver», grilla limpia y reparto por práctica y periodo.

### 2. Validación de campos
- Ayuda en vivo en usuarios, personas, registro, números, cantidades y fechas.
- Contraseña con un solo ojo.
- Teléfonos de Bolivia y del extranjero.
- Mensajes del servidor en español.

### 3. Hora de Bolivia
- **Hallazgo:** el servidor de MonsterASP está en la zona de Montaña de EE. UU. (UTC−7), 3 horas detrás de Bolivia. La app no fijaba ninguna zona. Por eso «hoy», la ventana de pedidos del docente, los saludos y las horas de «Generado» o «Emitida» de los PDF salían corridos.
- **Arreglo:** `Helpers/BoliviaTime.cs` es el único reloj (UTC−4 fijo, sin horario de verano):
  - `BoliviaTime.Now` y `BoliviaTime.Today` reemplazan a `DateTime.Now` y `DateTime.Today`;
  - `.ToBolivia()` reemplaza a `ToLocalTime()`.
- Las fechas de creación y modificación se guardan en UTC y en 57 pantallas se mostraban 4 horas adelantadas (también en la PC). Ahora se muestran en hora de Bolivia.
- `BoliviaTimeTests` falla si vuelve a aparecer `DateTime.Now`, `DateTime.Today` o `ToLocalTime()` en el código de la app.

## Orden de los pasos
1. Lectura previa de la base (solo lectura):
   - 38 migraciones, la última `20261124121019_WidenPlanningReviewActions`;
   - sin `MaterialAllocations`;
   - 63 usuarios.
2. Respaldo `.bacpac` de la base (2 min 50 s).
3. `Tools/Sql/20261127_MaterialAllocations_idempotente.sql` con `sqlcmd -I`. Quedaron 39 migraciones y la tabla con sus 4 índices.

   La base va antes que la web: la web nueva usa la tabla y la vieja la ignora.
4. Publicación de la web (simulación y después la publicación real).

## Cómo se verificó
- **Pruebas automáticas:** 979/979.
- **Copia desechable `DB_Laboratorios_Univalle_QA_HORA`**, restaurada de un respaldo `COPY_ONLY` de EXP y borrada al terminar junto con su `.bak`:

| Suite | Resultado |
|---|---|
| `validacion_campos` (Chrome y Edge) | 150/150 |
| `docente_casos` | 23/23 |
| `cambio_material` | 20/20 |
| `conflictos_reparto` | 17/17 |
| `http_cases_roles` | 249/249 (antes 246/249: el script ahora acepta que la raíz lleve a `/Inicio`) |

- **En la copia:** un registro guardado a las 21:11 UTC se muestra a las 17:11 (hora de Bolivia).
- **En la nube, después de publicar** (solo lectura, con la cuenta de administrador de QA):
  - 11 pantallas responden 200: Inicio, Operaciones, Conflictos, L-9, Solicitudes, Reportes, Usuarios, Stock, Cupos, Avisos y Registro;
  - Inicio muestra la fecha de Bolivia;
  - Registro ya trae la ayuda en vivo y el mensaje «El semestre debe estar entre 1 y 10.».

## Pendiente que no se tocó
- **Horas viejas:** las filas que la nube guardó antes del 30/11 con `DateTime.Now` (por ejemplo, horas de entrega o de devolución) quedaron con la hora del servidor, 3 horas menos que Bolivia. No se corrigen porque no se puede saber cuáles son.
- **Docente duplicado:** sigue la ficha duplicada del docente de 2027-1 (sección 9 del tablero).

## Volver atrás
- **Web:** publicar de nuevo `ad07883` (merge del PR #20) con el mismo script.
- **Base:** la tabla `MaterialAllocations` no molesta a la web vieja. Si hiciera falta volver la base entera, está el `.bacpac` del 30/11.
