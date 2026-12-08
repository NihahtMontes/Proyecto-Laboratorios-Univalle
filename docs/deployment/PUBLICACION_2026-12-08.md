# Publicación en la nube — 2026-12-08

Se publican juntos dos bloques que estaban solo en local:
- los arreglos de la QA externa del 01/12;
- el cierre de todos los pendientes del tablero del 08/12.

PR #23, fusionado en `master` con el merge `feeffd3`.

| Dato | Valor |
|---|---|
| Sitio | `site94647` · https://losherederosgastro.runasp.net |
| Commit publicado | `feeffd3` (merge del PR #23) |
| Paquete | `dotnet publish -c Release -r win-x86 --self-contained false` desde un worktree limpio de `origin/master`, fuera de OneDrive |
| Publicación | `Tools/Deploy/Publicar-MonsterAsp.ps1`. La simulación previa dio 0 borrados, 0 agregados y 2497 actualizados; después vino la publicación real |
| Base `db70630` | Sin migraciones (siguen 39). Solo un cambio de datos: se unificó una ficha de docente duplicada |
| Respaldo previo de la base | `.bacpac` exportado con SqlPackage en `C:\Users\Public\BackupsUnivalle\NUBE_PRE_PENDIENTES_20261208\`, fuera del repositorio |

## Qué se publicó

### 1. QA externa (01/12)
- Estados de devolución en español y otras 13 vistas que mostraban el enum crudo.
- «Registrar incidente» solo aparece si queda algo sin cubrir.
- «Para hoy» cuenta las prácticas de hoy.
- Las unidades enteras exigen cantidades enteras al agregar requerimientos.
- Los indicadores del panel ya no se estiran.
- Ficha de la práctica con el docente, y registro de quién aprobó y cuándo.

### 2. Pendientes del tablero (08/12)
- **Notificaciones:**
  - la campana, el Centro y el Inicio muestran el mismo número;
  - «Marcar leídas» solo marca lo visible;
  - el aviso flotante sale una vez por día.
- **Avisos:**
  - el docente recibe avisos de sus prácticas: hoy o mañana, observada, por reponer y material sin devolver;
  - las solicitudes nuevas avisan a Supervisor y Administrador (se configura en `TeacherRequests:NotifyRoles`).
- **Conflictos:** descuentan el material reutilizable que sigue sin devolver de prácticas que ya terminaron.
- **L-5:** la reposición del material roto o perdido se registra desde la L-3: en especie, pagada o condonada.
- **L-3:** el PDF trae una hoja aparte de misceláneos.
- **Menú y glosario:** «Conflictos y reparto de material» en el menú y el término «Asignar material» en el glosario.
- **Grupos del docente:** se asignan varios grupos de una vez, con aviso de choques.
- **Importación:** reconoce al docente por el apellido cuando es único.

## Orden de los pasos
1. **Lectura previa de la base**, sin cambios: 39 migraciones (la última es `MaterialAllocations`) y 63 usuarios. La ficha duplicada tenía los mismos ids que en EXP.
2. **Respaldo `.bacpac`** de la base: 1 min 43 s.
3. **Unificación de la ficha duplicada** con `Tools/Sql/Unificar_Personas.sql`: primero el ensayo (`Apply=0`) y después `Apply=1`.
   - Se repuntaron 21 planificaciones, 21 horarios, 3 grupos y 1 devolución.
   - La ficha unificada quedó inactiva y no se borró.
4. **Publicación de la web:** primero la simulación y después la real.

## Cómo se verificó
- **Pruebas automáticas:** 1044/1044.
- **Copia desechable `DB_Laboratorios_Univalle_QA_E2E`:** se restauró de un respaldo `COPY_ONLY` de EXP y se borró al terminar.

| Suite | Resultado |
|---|---|
| `qa_externa_casos` | 17/17 |
| `validacion_campos` | 150/150 |
| `docente_casos` | 23/23 (con `E2E_DAY=2026-12-15`: su fecha por defecto ya pasó) |
| `cambio_material` | 20/20 |
| `conflictos_reparto` | 17/17 |
| `http_cases_roles` | 249/249 |
| `pendientes_casos` (nuevo) | 20/20 |

- **En la nube, después de publicar** (solo lectura, con la cuenta de administrador de QA):
  - 13 pantallas responden 200: Inicio, Operaciones, Conflictos, L-9, Solicitudes, Reportes, Usuarios, Stock, Cupos, Avisos, Grupos del docente, Ayuda y Registro;
  - la API de avisos devuelve `actionableCount`;
  - el menú muestra «Conflictos y reparto de material»;
  - la ficha duplicada ya no aparece.

## Volver atrás
- **Web:** publicar de nuevo `33dff52`, el master anterior, con el mismo script.
- **Base:** el cambio de datos solo repunta referencias e inactiva una ficha. Para volver atrás, restaurar el `.bacpac` del 08/12.
