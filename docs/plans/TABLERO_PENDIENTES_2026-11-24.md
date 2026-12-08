# Tablero único de pendientes (2026-11-24)

Un solo lugar con **todo lo que pidió el usuario**, de cada fuente, y en qué estado está. Se revisa al empezar cada sesión y se actualiza al terminar cada tarea.

**Fuentes**
- Capturas «Mejoras Final Sprint».
- Excel del generador de la Inge (`outputs/insumos-2026-11-23/GENERADOR_PEDIDO_1-2027.xlsm`).
- PDF de la conversación con la Inge (`outputs/insumos-2026-11-23/Correcciones_Inge.pdf` / `.txt`).
- Pedidos en el chat.

**Estados:** ✅ hecho · 🔄 en curso · ⏸ espera una decisión · ❌ sin empezar · 🚫 fuera de alcance por decisión del usuario.

## 1. Capturas «Mejoras Final Sprint»

| # | Pedido | Estado | Detalle |
|---|---|---|---|
| 1 | La grilla del H-05 debe verse igual para el docente y para el SuperAdmin («global» para todos) | ✅ | `ILabWeekOccupancyService` (fuente única: cualquier gestión + cupos de práctica libre) para la grilla del admin, Disponibilidad, NuevaSolicitud y reprogramar o reponer. E2E `grilla_unica.mjs`: 11/11, con las mismas celdas ocupadas para el admin y el docente. |
| 2 | Limpieza de 10 min (12:05–12:15, 13:55–14:05) | ✅ | La regla permite prácticas pegadas. La franja muestra la hora real: el receso si existe, o los últimos 10 minutos de la práctica. **24/11:** se comprobó 13:55–14:05 con una práctica que termina en P7 (E2E y captura al usuario). Si dos prácticas comparten el día, la hora baja a dos líneas en vez de cortarse. En 2026 hubo 60 prácticas que terminan en P7. Las de P7 a P10 (215) siguen después de las 13:55, así que su limpieza va al final. |
| 3 | «Tuya» → nombre de la práctica | ✅ | Comprobado en el E2E: ya no aparece «Tuya». |
| 4 | Material por periodos: de qué hora a qué hora | ✅ | Conflictos muestra la franja de cada práctica en el panel («07:35–09:25 · P1–P2») y el periodo con su hora en cada chip. |
| 5 | Al reprogramar o reponer, que se agregue a los detalles del L-9 | ✅ | Reporte nuevo «L-9 · Reprogramaciones y reposiciones» en Reportes (Excel, filtro por gestión y fechas). Probado con datos reales de 2026-2. Cuando la Inge pase el formato oficial, se ajusta. |

## 2. Excel del generador (planificación 2027-1)

| Pedido | Estado | Detalle |
|---|---|---|
| Cargar la planificación en la base | ✅ | En EXP hay 422 prácticas aprobadas (todas las del Excel), con 0 choques. |
| Corregir la tabla de semanas (semana 6 = 29/03; las 3 de la semana 20 pasan a la 19) | ✅ | Recargado en EXP el 23/11, con respaldo previo. |
| Ubicar las 11 filas que no entraron (IGA3G8-A con varias prácticas el mismo día; choques de Pedro Guereca) | ✅ | Planificador nuevo (sesión compartida del grupo y reacomodo del día por docente), hecho por GLM-5.3 y revisado por Claude. Recargado en EXP el 24/11 con respaldo previo `EXP_PRE_PLANIFICADOR_20261124.bak`: **422/422 aprobadas**, 0 choques de laboratorio y 0 de docente. |
| Recetas, PRODUCTO (1.121 insumos con costos) y COSTOMATERIA | 🚫 | El usuario eligió «Solo planificación». |
| Datos sucios del Excel (314 insumos inactivos, código 50258 duplicado, unidades distintas, hojas vacías) | 🚫 | No son del sistema: la Inge los corrige en su Excel. La importación ya avisa (decisión del 08/12). |
| ZABALA figura como dos personas | ✅ | 08/12: era la misma ficha duplicada de la sección 9. Se unificó con `Tools/Sql/Unificar_Personas.sql` (en EXP; en la nube al publicar). Además, la importación reconoce al docente por el apellido cuando solo un docente activo lo tiene (`f0aa056`). |

## 3. PDF con la Inge (Correcciones_Inge)

| # | Pedido | Estado | Detalle |
|---|---|---|---|
| 1 | Los estudiantes reservan práctica libre (hasta 6 por laboratorio; la Inge aprueba; faltas y sanción) | ✅ | Fase 2. La migración se aplicó en EXP el 24/11. |
| 2 | Práctica para el examen de grado (mínimo 3 veces, menú de tres tiempos, periodo de decoración) | 🚫 | El usuario lo dejó para después. |
| 3 | Un L-3 por práctica, siempre, separado en insumos y utensilios | 🚫 | Los insumos son la comida del menú y el sistema no los tiene: están en las recetas del Excel, que el usuario dejó fuera («solo planificación»). 08/12: queda fuera mientras no se carguen las recetas. Lo que sí se separa son los utensilios y los misceláneos (fila 6). |
| 4 | Reporte de cambios del docente a su material («Pedro Guereca modificó 8 veces su material este mes»; 60 observaciones en el último mes) | ✅ | **Reporte (24/11, `d0dfe01`).** Compara cada solicitud del portal con el kit escalado y descuenta los ajustes de la Inge. Separa los cambios de **cantidad** de los de **artículo**. **Llamada de atención:** 3 o más artículos agregados o quitados en una práctica. **Último momento:** menos de 7 días de anticipación. **«Pedir cambio de material» (24/11, `21b8304`…`84509bb`).** El docente pide cambiar el L-3 de una práctica aprobada (las 422 de 2027-1 incluidas) con un motivo y la Inge aprueba o rechaza desde «Cambios de material». La práctica sigue aprobada, todo queda en el historial y el reporte muestra los pedidos como «Cambio de L-3». Migración mínima `WidenPlanningReviewActions` aplicada en EXP con respaldo `EXP_PRE_CAMBIO_MATERIAL_20261124.bak`. |
| 5 | Calendario por laboratorio con todas las actividades (prácticas, reprogramaciones y reservas de estudiantes) | ✅ | La grilla única muestra las prácticas de cualquier gestión, los cupos de práctica libre y las marcas de reprogramación y reposición. |
| 6 | Misceláneos (papel absorbente y similares) en otro formulario | ✅ | En el audio (pág. 14 del PDF), la Inge dice que los misceláneos (papeles absorbentes y similares) los entrega con **otro formulario**, aparte del L-3. Lo más parecido en el sistema son 16 artículos de «Material operativo» marcados como consumibles (papel film, papel aluminio, papel manteca, bolsas…), que hoy van dentro del L-3. **08/12 (`ae095be`):** el PDF del L-3 trae una segunda hoja, «Misceláneos (material de un solo uso)», con los consumibles. Si la Inge pasa la foto de su formulario, se ajusta el formato. |

## 4. Preguntas abiertas para la Inge

**Resueltas con los datos el 08/12** (se mantiene lo que ya hace el sistema):
- **Misma letra en materias distintas:** se tratan como grupos independientes. El plan que arma el generador de la Inge pone la misma letra en otro laboratorio a la misma hora 53 veces, y no hay datos de estudiantes por grupo.
- **Mismo día y mismo laboratorio:** por turnos. En 2027-1 hay 0 cruces: los 116 pares van seguidos.
- **Mismo grupo con varias prácticas el mismo día:** se reparte el bloque. Así lo arma el generador de la Inge (4 casos de IGA3G8-A).

Preguntas originales:
- ¿La misma letra de grupo en materias distintas son los mismos estudiantes?
- ¿Los grupos que caen el mismo día en el mismo laboratorio comparten el laboratorio al mismo tiempo, o van por turnos? Hoy se cargan por turnos.
- ¿Las prácticas del mismo grupo el mismo día (IGA3G8-A) van en una sola sesión? Hoy se reparte su bloque entre ellas.

## 5. Herramientas
- **ECC** (Everything Claude Code v2.2.3) está instalado, pero la sesión del 23–24/11 no lo cargó, porque se instaló con la sesión ya abierta. Se activa abriendo Claude Code de nuevo en este proyecto (`claude --continue`). Conviene esperar a que terminen los trabajadores GLM, porque al cerrar la sesión se cortan. Uso previsto:
  - `csharp-reviewer` y `database-reviewer` para revisar los diffs;
  - `e2e-runner` para los recorridos.
- **GLM:** un trabajador por tarea, con archivos distintos y su propia carpeta de compilación (`obj/wk-<nombre>`). Claude revisa cada diff y corre las pruebas.
- **Prácticas de ECC adoptadas sin reiniciar** (24/11, el usuario está en remoto): `.agents/skills/verificacion-ecc/SKILL.md` adapta `csharp-reviewer`, `silent-failure-hunter` y `verification-loop` a .NET y a este proyecto. La skill `trabajador-glm` la exige antes de entregar, y Claude la usa para revisar cada diff. El plugin completo se activa la próxima vez que se abra Claude Code en la PC.

## 6. Pruebas del 24/11
Se corrieron sobre una copia de EXP, nunca sobre EXP.

**Unitarias**
- 646/646.
- Build sin errores.

**E2E**
- `grilla_unica.mjs` (nuevo): 11/11.
- `planificacion_semestre.mjs`: 46/46.
- `docente_extra.mjs`: 22/22.
- `docente_flow.mjs`: 12/12.
- `docente_inicio.mjs`: 32/32.
- `http_cases_planificacion.py`: 35/35.
- `docente_casos.mjs`: 21/22. Falla «Por solicitar» porque el script cancela una práctica fija del 27/11 que no existe en EXP. La misma función quedó probada en `docente_extra`.
- Recorrido de estudiantes: todas las acciones verificadas en la base.

**Errores corregidos**
- **S20 (de octubre):** dos envíos simultáneos de «Registrar salida» creaban dos salidas. Ahora `L3CircuitService` toma el bloqueo de la planificación y vuelve a revisar dentro de la transacción.
- Insignia morada en «Mi semana» del docente.

**E2E actualizados**
- Regla de limpieza: una práctica pegada se acepta.
- Choque de docente bloqueado (decisión del 21/10).
- `/AccesoDenegado`.
- Supervisor configurable por variable de entorno.
- Fila «nueva» de la importación: IGA3G8-C ya tiene todo planificado desde el 18/11.

**Pendiente**
- ~~Refactorizar `GeneratorPeriodPlanner.Plan` en métodos más chicos~~ (hecho el 08/12, `ec7f00f`, con una prueba de referencia que fija el resultado).
- ~~Actualizar `docente_casos.mjs` para que no dependa del 27/11~~ (hecho el 24/11).

## 7. Ronda del 24/11 (mañana)

**Commits locales en sprint-3, sin push (el repositorio es público):**
- `9959dd7` a `c1ddaee`: lo probado el 23 y 24/11, en 7 commits por tema.
- `d0dfe01`: reporte de cambios de material.
- `8c3daa1`: hora de limpieza en bloques angostos.
- `f0e2e35`: E2E.

**Pruebas (sobre una copia de EXP recién restaurada)**
- 656/656 unitarias.
- `docente_casos` 23/23 (ya no depende del 27/11).
- `grilla_unica` 13/13 (con la limpieza de 13:55 y la hora visible).
- `http_cases_planificacion` 35/35.
- Descarga del reporte desde la app: 2 docentes, 10 solicitudes, 127 cambios; 2 filas verificadas a mano contra la base.

**Bases de datos (al 24/11)**

| Base | Qué es | Usuarios | Prácticas | Migraciones |
|---|---|---|---|---|
| REAL | La original, desde el Excel | 3 | 1.038 | 32 |
| NUBE_20261103 | Foto de la nube del 03/11 (REAL + 3 usuarios) | 6 | 1.038 | 32 |
| EXP | Copia del Sprint 3 | 58 | 1.643 | 38 (desde el mediodía del 24/11) |

- EXP tiene, además: 5 migraciones (portal docente, consumibles, número de estudiantes, motivo de reposición y estudiantes), 2027-1 con 422 prácticas y 183 prácticas de prueba de 2026-2 (12–20/11).
- Para pasar algo a REAL o a la nube no se copia EXP: se aplican las migraciones y se vuelve a importar el Excel 2027-1.
- Las copias desechables `EXP_IMPORT_PRUEBA` y `QA_E2E` se borraron al terminar.

## 8. «Pedir cambio de material» (24/11, mediodía)

**Commits locales en sprint-3, sin push:**
- `21b8304`: acciones 8-11 y migración mínima.
- `b1bb350`: servicio y pruebas.
- `7dc4306`: el reporte suma los cambios de L-3.
- `918dcac`: pantallas del docente y de la Inge.
- `84509bb`: E2E.

**Quién lo hizo**
- El backend lo hizo GLM-5.3 y las pantallas GLM-5.3-Flash; Claude revisó, corrigió e hizo la migración y el E2E.
- Correcciones de Claude:
  - un «agregado» cuyo artículo ya está en el L-3 ajusta la cantidad en vez de duplicar la línea;
  - el estado real queda en el historial al retirar o rechazar;
  - el resumen en vivo del docente leía la cantidad vigente de la celda y no de la fila, y contaba todo como agregado;
  - un artículo agregado desde el buscador arrancaba en 0;
  - se usaba un icono que no existe en Font Awesome 5.0.9.

**Pruebas**
- 678/678 unitarias, con las de aprobación de antes sin cambios.
- E2E `cambio_material` 20/20:
  - pedido con aumento, quitado y agregado;
  - número del menú y bandeja;
  - aprobación, también con faltantes;
  - rechazo y retiro;
  - carrera aprobar/rechazar con una sola decisión;
  - reporte.
- Regresión: `docente_casos` 23/23, `grilla_unica` 13/13 y `http_cases_planificacion` 35/35.

**Bases**
- EXP quedó con 38 migraciones; la regla de acciones del historial ahora acepta 1–11.
- REAL sigue con 32 migraciones.
- La copia QA_E2E se borró al terminar.

**Siguiente / observaciones**
- Al pasar todo a REAL o a la nube, aplicar las 6 migraciones que EXP tiene y REAL no: las 5 de antes más `WidenPlanningReviewActions`.
- ✅ (26/11) Ya existía: el icono `fa-check-double` no está en el Font Awesome del tema y se ve vacío en 12 pantallas (Notificaciones, Kardex, Mantenimientos…). Se cambió por `mdi-check-all`.
- ✅ (26/11) Ya existía: el aviso flotante «Tienes N avisos que requieren atención» tapa 7 s los botones de arriba a la derecha y se queda fijo con el mouse encima. Ahora sale abajo a la derecha.
- Ya existía: `docente_casos.mjs` tiene escritas las claves de las cuentas de prueba. Pasarlas a variables de entorno, como `cambio_material.mjs`.
- Opcional: en el portal docente, escribir la hora de la limpieza en la celda. Hoy es una línea naranja y la hora solo aparece al pasar el mouse.

## 9. Pruebas del equipo en la nube (25–26/11, noche)

Detalle completo: `docs/deployment/PUBLICACION_CORRECCIONES_2026-11-26.md`. Rama `fix/nube-redirecciones-docentes`.

| Pedido o falla | Estado |
|---|---|
| Cuentas de «Cierre de práctica» con cambio de clave obligatorio quedaban en bucle (ERR_TOO_MANY_REDIRECTS) | ✅ publicado |
| Campana con el menú contraído se salía de la pantalla | ✅ publicado |
| Login cortado abajo en laptops y teléfonos | ✅ publicado |
| Crear un docente nuevo desde Usuarios (no estaba en el catálogo) | ✅ publicado |
| Saber dónde se asignan los grupos de un docente y ver sus grupos por gestión | ✅ publicado |
| Enlaces que el Supervisor y el rol de cierre veían pero no podían abrir | ✅ publicado |
| Zona horaria del servidor: confirmar la de MonsterASP y, si no es Bolivia, un reloj único con `America/La_Paz` | ✅ publicado el 30/11 (el servidor está en UTC−7; la app usa `BoliviaTime`, ver sección 12) |
| Dos fichas para un mismo docente de 2027-1 (una con nombre completo y otra solo con el apellido) | ✅ 08/12: unificadas en la ficha con el nombre completo (script `Tools/Sql/Unificar_Personas.sql`; EXP hecho, la nube al publicar) |
| «Asignar el material» que buscaba Danilo: aclarar qué pantalla esperaba | ✅ 08/12: «Conflictos y reparto de material» entra al menú y el glosario explica «Asignar material» (Requerimientos, Origen, Reparto y Kit) |
| Pantalla que parta del docente para asignarle varios grupos a la vez | ✅ 08/12: «Grupos del docente» (`/Catalogs/CourseGroups/Docente`), con aviso de choques |

## 10. Correcciones del 27/11 (checklist + audio)

Rama `feat/correcciones-2026-11-27`, que sale de master (ad07883). Un commit local por entrega, sin push. Las entregas 1 a 3 se hicieron con GLM y revisión de Claude; GLM agotó dos veces su ventana de 5 horas y, a pedido del usuario, Claude hizo directamente las entregas 4 a 8. Las pruebas en el navegador se hicieron sobre la copia `QA_FIX`, restaurada de `EXP_PRE_CORRECCIONES_20261127.bak` (borrada al terminar). **Todo hecho el 27/11: 898 pruebas en verde.**

**Regresión E2E sobre `QA_FIX` (27/11):**

| Suite | Resultado |
|---|---|
| `docente_casos` | 23/23 |
| `cambio_material` | 20/20 |
| `grilla_unica` | 13/13 |
| `planificacion_semestre` | 46/46 (incluye la carga con la plantilla nueva) |
| `http_cases_roles` | 246/249 |
| `http_cases_planificacion` | 17/17 sin fixtures |

- `http_cases_roles`: las 3 fallas son de antes de esta rama. El script espera la raíz `/` y desde el 16/11 esa ruta redirige a `/Inicio`.
- `http_cases_planificacion`: los casos con los fixtures QA-CF no corren en esta copia.
- El script de la migración `MaterialAllocations` para publicar está en `Tools/Sql/20261127_MaterialAllocations_idempotente.sql`.

**Hallazgo que guió el rediseño de Conflictos (EXP, 2027-1)**
- El 91 % de los avisos (3.347 de 3.692 artículo-día) eran «sin stock registrado», en 459 artículos.
- Solo había 22 choques reales entre prácticas, casi todos del Mixer (4 en stock).

| # | Pedido | Estado | Detalle |
|---|---|---|---|
| 1 | Al reprogramar o reponer, que se agregue al detalle del L-9 | ✅ | `11bc601`. Pantalla «L-9 Reprogramaciones» (menú de Planificación): filtros por fecha, tipo, laboratorio, docente y código; código de origen → destino, docente anterior → nuevo, estado actual, semana y, en reposiciones, el motivo del día y el del bloque. Excel con los mismos filtros. «Historial de movimientos» en la planificación y en la solicitud del docente. 21/21 en el navegador. |
| 2 | Las flechas de los inputs de cantidad suben en decimales | ✅ | `98bc330`. Pieza, Juego, Paquete y Rollo van de a 1, Metro admite decimales y los costos usan `step="any"`. El servidor exige enteros por unidad. 786 pruebas y 7/7 controles en el navegador. |
| 3 | Actualizar stock en las prácticas de reposición | ✅ | `f79bbdb`. El destino hereda estudiantes y orígenes del material; «Devolver sin usar» suma al stock los consumibles de un origen movido; el L-3 del destino avisa si el origen dejó material afuera; Reposiciones muestra el material de cada bloque y si alcanza en la fecha nueva. 22/22 en el navegador con el flujo real (entrega → día suspendido → reposición). Regla vigente: una práctica con material entregado no se reprograma a mano. |
| 4 | Notificaciones según los roles | ✅ | `e6cebcb`. El rol de cierre recibe «Material por entregar hoy», «Material sin devolver» y «Devoluciones vencidas» (sin contar dos veces); los avisos guardados se filtran por el enlace que el rol puede abrir; «Mantenimiento asignado» solo a administradores activos; el Supervisor abre la adquisición sin asistente; el Centro muestra solo los filtros del rol. 17/17 en el navegador. |
| 5 | PDF de solicitudes y de cambio de material en formato L-3 | ✅ | `df898a1`. FORM L3.3 v3.0 en PDF (logo, bloques, tabla, firma y notas) desde la planificación, con o sin salida, y variante del pedido de cambio («antes N», «nuevo», «quitado»). Docente: detalle e inicio; Inge: bandeja, Revisar, RevisarCambio y Entrega/devolución. 17/17 en el navegador. |
| 6 | Actualizar el Excel de cargar planificaciones | ✅ | `a3ec70e`. Columna «Descripción de práctica» (llena el catálogo vacío, no pisa uno distinto), el generador pasa descripción y semana, fecha de ejemplo del calendario, instrucciones del `.xlsm`, grupos con su materia y colores sin `System.Drawing.Color`. 12/12 en el navegador, también con el generador real (422 filas). |
| 7 | Conflictos más claros y reparto por práctica y periodo | ✅ | **Bandeja + grilla limpia ✅** (`ac1a518`): pestañas Por resolver / Rotaciones / Resueltos / Sin stock y un máximo de 3 fichas por celda. La semana del 09/03/2027 pasó de unas 200 fichas a 6 por resolver. 804 pruebas y 13/13 en el navegador. **Tabla `MaterialAllocations` ✅** (`adcab03`): migración aplicada en EXP con el respaldo `EXP_PRE_REPARTO_20261127.bak` (39 migraciones). **Reparto ✅** (`b5cd56d`): matriz práctica × periodo con total contra stock, «Repartir parejo», aviso al docente y reparto visible en su práctica y en el L-3. E2E `conflictos_reparto` 17/17. |

**Hallazgo al probar el generador real (27/11)**
- En 326 de 422 filas la SEMANA_ACADEMICA del Excel no coincide con la semana del calendario del sistema: desde la semana 7, el Excel cuenta una más (la semana 6 de CONFIG repite las fechas de la 3). El aviso no bloquea y el sistema usa su semana; conviene que la Inge corrija la semana 6 en CONFIG.

**Anotado sin hacer (fuera del alcance elegido)**
- Contadores distintos entre la campana, el Centro y el Inicio. ✅ 08/12 (sección 14).
- «Marcar leídas» lo marca todo. ✅ 08/12 (sección 14).
- El aviso flotante se repite al cambiar de módulo. ✅ 08/12 (sección 14).
- Avisos calculados para el docente. ✅ 08/12 (sección 14).
- Solicitudes nuevas solo a quien revisa. ✅ 08/12 (sección 14).
- Reutilizables sin devolver que no se ven en Conflictos. ✅ 08/12 (sección 14).
- Reposición de material roto del L-5. ✅ 08/12 (sección 14).
- L-3 separado en insumos y utensilios. 🚫 08/12 (sección 3, fila 3).
- Zona horaria de la nube. ✅ 30/11 (sección 12).

## 11. Validación de campos con ayuda en vivo (27–29/11)

Rama `feat/validacion-campos`, que sale de `feat/correcciones-2026-11-27` (352b4e9). Un commit local por entrega, sin push. Las pruebas en el navegador se hicieron sobre la copia `QA_CAMPOS`, restaurada de `EXP_COPIA_VALIDACION_20261127.bak`; la copia y el respaldo se borraron al terminar y EXP no se modificó. **Todo hecho el 29/11: 975 pruebas en verde.**

| # | Entrega | Estado | Detalle |
|---|---|---|---|
| 1 | Componente de ayuda en vivo y contraseña | ✅ | `04ef57e`. `ff-kind` en el `<input asp-for>`: ejemplo y formato arriba del campo, «Correcto» en verde apenas el valor es válido y el error en rojo al salir del campo. Usa las reglas del servidor (`data-val-*`). Las contraseñas tienen un solo ojo propio que siempre se puede volver a ocultar (Login, Registro, Usuarios y Cambiar clave). |
| 2 | Usuarios y Personas | ✅ | `a46c0f2`. Cédula, teléfono, nombres, correo y usuario. Teléfonos de Bolivia (8 dígitos) y del extranjero con «+» y el código del país. |
| 3 | Registro, números, cantidades y fechas | ✅ | `8b4505b`. Correo `@est.univalle.edu`, celular, nombres y semestre del Registro; estudiantes, cupos y semestre; cantidades que van de a 1 según la unidad; fechas desde hoy y cierre de gestión no anterior al inicio. |
| 4 | Mensaje del servidor en los números con mínimo y máximo | ✅ | `5bd82e9`. El semestre decía «Escriba un valor menor o igual a 10.»: jQuery Validate revisa los `min`/`max` del HTML antes que el `[Range]`. Ahora el componente les pone el texto del servidor («El semestre debe estar entre 1 y 10.»). El semestre y los cupos tienen además el aviso de campo vacío en español (antes salía «The Semestre field is required.»). |

**Pruebas (29/11, sobre `QA_CAMPOS`)**

| Suite | Resultado |
|---|---|
| Unitarias | 975/975 |
| `validacion_campos` (Chrome y Edge, también 390×844) | 150/150 |
| `docente_casos` (`E2E_DAY=2026-12-08`) | 23/23 |
| `cambio_material` | 20/20 |
| `http_cases_roles` | 246/249 |

- `http_cases_roles`: las 3 fallas son de antes de esta rama (la raíz `/` redirige a `/Inicio` desde el 16/11), igual que el 27/11.
- `cambio_material` usa la clave con la que `docente_casos` crea las cuentas (la del script + «x»); la primera corrida falló por pasarle la clave sin la «x».
- `MaterialChangeRequestTests` fallaba todos los domingos (17 pruebas): la práctica de prueba se armaba a 14 días y caía en domingo. Quedó corregido en `5bd82e9`.

**Errores de antes que quedaron corregidos**
- Personas rechazaba nombres con tilde o ñ en el servidor, así que 8 fichas de la base no se podían editar.
- El Registro decía 8 caracteres, pero la clave real exige 12.
- El Registro no cargaba jQuery Validate.
- Los formularios ya no borran letras mientras se escribe (no se usa `maxlength` para bloquear).
- El ojo nativo de Edge servía una sola vez, y en Usuarios había dos ojos que «Copiar» desincronizaba.

**Notas**
- En pantalla solo hay ejemplos genéricos (1234567, 1234567-1A, 71234567): el repositorio es público.
- GLM-5.3 «high» se cortó tres veces al generar archivos largos. El JavaScript del componente lo escribió Claude y el resto GLM-5.3-Flash con ediciones de hasta 120 líneas.

## 12. Hora de Bolivia y publicación en la nube (30/11)

Detalle: `docs/deployment/PUBLICACION_2026-11-30.md`. PR #21 (`0aa3371`) fusionado en master y publicado en `site94647`.

| Pedido | Estado | Detalle |
|---|---|---|
| Un solo reloj con la hora de Bolivia | ✅ | `cfaacf3`. `BoliviaTime.Now`/`Today` en lugar de `DateTime.Now`/`Today` (48 archivos), `.ToBolivia()` en lugar de `ToLocalTime()` y 57 fechas de creación y modificación que salían 4 horas adelantadas. Una prueba de guardia impide volver a usar la hora del servidor. |
| Las 3 fallas conocidas de `http_cases_roles` | ✅ | `dd83d08`. La raíz que lleva a `/Inicio` cuenta como correcta y el script usa la última planificación aprobada: 249/249. |
| Subir las correcciones del 27/11, la validación de campos y la hora | ✅ | PR #21, fusionado con commit de merge. |
| Tabla `MaterialAllocations` en la nube | ✅ | Respaldo `.bacpac` previo; script idempotente aplicado; la nube pasó de 38 a 39 migraciones. |
| Web publicada | ✅ | 0 archivos borrados; humo en 11 pantallas, todas 200. |

**Pruebas (copia desechable `QA_HORA`, borrada al terminar):** 979 unitarias; `validacion_campos` 150/150, `docente_casos` 23/23, `cambio_material` 20/20, `conflictos_reparto` 17/17 y `http_cases_roles` 249/249.

**Pendiente que no se tocó:** las filas que la nube guardó antes del 30/11 con `DateTime.Now` quedaron con la hora del servidor (3 horas menos que Bolivia). No se corrigen porque no se puede saber cuáles son.

## 13. QA externa: Testiny TR-7 y planilla de 14 bugs (01/12)

- **Plan y análisis:** `docs/plans/PLAN_QA_EXTERNO_TESTINY_2026-12-01.md`.
- **Rama:** `fix/qa-externa` (sale de master `33dff52`), commits locales sin push.

| Pedido | Estado | Detalle |
|---|---|---|
| A1 · Devoluciones con estado en inglés (bug 12) | ✅ | `7da93af`. «Completa/Parcial». GLM corrigió además otras 13 vistas con enums crudos (rol, mantenimiento, solicitudes, verificaciones, equipo). |
| A2 · «Registrar incidente» con Descubierto = 0 (bug 13) | ✅ | `7da93af`. El botón depende de lo descubierto; con todo cubierto se ve «Cubierto». |
| A3 · «Para hoy» en 0 (bug 14) | ✅ | `7da93af`. «Planificaciones de hoy» cuenta en «Para hoy»; «Prácticas por reponer» dice «Pendiente». |
| A4 · 0,91 de una «Pieza» (bug 09) | ✅ | `7da93af`. Agregar requerimientos también exige enteros en el servidor. |
| A5 · Indicador «1» estirado (bug 10) | ✅ | `7da93af`. Los tres indicadores miden igual (14×18) en teléfono y en escritorio. |
| A6 · Docente ausente en el resumen (bug 04) | ✅ | `d5f18db`. Ficha en Requerimientos, Disponibilidad, L-3 y L-5: materia, grupo, docente, fecha, horario y laboratorio. |
| A7 · Quién aprobó y cuándo (bug 05, 2.ª parte) | ✅ | `d5f18db`. Aprobar deja una fila en `PlanningReviews` (sin migración) y la ficha dice «Aprobada por … el …». |
| D1-D4 · Fecha pasada, grupo inexistente, «Por confirmar», regla de uso | 🚫 | **No se hacen** (decisión del 02/12). Los requerimientos cambiaron y la Inge no los necesita. La regla de uso (D4) no es un defecto. |
| F1-F6 · Historial completo, desglose por estado, cola semanal, propuesta de compra y otras | 🚫 | **No se hacen** (decisión del 02/12), por el mismo motivo. |
| Respuesta al tester | ✅ | Tabla por caso en la sección 5 del plan. |

**Pruebas (copia desechable `QA_EXTERNA`, borrada al terminar):**
- 986 unitarias.
- `qa_externa_casos.py` (nuevo, `28205ef`): 17/17.
- `validacion_campos` 150/150, `docente_casos` 23/23, `cambio_material` 20/20, `conflictos_reparto` 17/17 y `http_cases_roles` 249/249.

**Notas:**
- En EXP todas las devoluciones e incidentes son de prácticas borradas. Por eso el script nuevo crea su propia entrega, una devolución parcial y un incidente, igual que el caso PRA-01647 del informe.
- La L-3 bloquea con razón una entrega si un artículo no tiene unidades libres (pasó con una licuadora del Economato).

## 14. Cierre de todos los pendientes (08/12)

El usuario pidió «analízalo y resuélvelo tú mismo». Las decisiones las tomó Claude con los datos de EXP (secciones 2, 3, 4 y 9).
- **Rama:** `feat/pendientes-2026-12-08`, que sale de `fix/qa-externa`. Commits locales, sin push.
- **Quién lo hizo:** GLM y subagentes de Claude. Cuando GLM falló o se quedó sin cupo, siguieron los subagentes.

| # | Entrega | Commit | Detalle |
|---|---|---|---|
| P1 | Notificaciones | `6d083df` | Mismo número en la campana, el Centro y el Inicio («Revisar datos» aparte). «Marcar leídas» solo marca lo que se ve. El aviso flotante sale una vez por usuario y día. |
| P2 | Avisos del docente y de solicitudes | `c9a74ab`, `ec76c3c` | El docente recibe «Práctica hoy o mañana», «Solicitud observada», «Práctica por reponer» y «Material sin devolver». Las solicitudes nuevas avisan a Supervisor y Administrador (`TeacherRequests:NotifyRoles`; si no hay ninguno activo, a todos los revisores). Se resuelven los avisos de cambios de material ya atendidos. |
| P3 | Sin devolver en Conflictos | `cfe0cb9` | El material reutilizable de prácticas terminadas que sigue afuera baja el disponible desde hoy. Conflictos lo muestra como «Sin devolver: N». |
| P4 | Reposición del L-5 | `cc3d5b2` | Desde la L-3 se registra «Repuesto en especie» (vuelve al stock del laboratorio elegido), «Pagado en dinero» o «Condonado». |
| P5 | Misceláneos, menú y glosario | `ae095be` | Segunda hoja de misceláneos en el PDF del L-3, «Conflictos y reparto de material» en el menú y el término «Asignar material». |
| P6 | Grupos del docente | `63eab7d`, `f17b630` | Asignar varios grupos de una vez, con aviso de choques. No toca las planificaciones. |
| P7 | Importación y fichas duplicadas | `f0aa056` | El docente se reconoce por el apellido si es único. `Tools/Sql/Unificar_Personas.sql` es idempotente, no borra nada y con `Apply=0` hace un ensayo. |
| P8 | Refactor del generador | `ec7f00f` | `Plan` quedó como orquestador corto; una prueba de referencia fija el resultado. |
| P9 | E2E nuevo | `f17b630` | `Tools/E2E/pendientes_casos.py`: 20 comprobaciones de P1 a P7. |

**Pruebas**
- **Unitarias:** 1044/1044.
- **E2E** sobre la copia desechable `QA_E2E` de EXP, ya borrada:
  - `qa_externa` 17/17;
  - `validacion_campos` 150/150;
  - `docente_casos` 23/23 (con `E2E_DAY=2026-12-15`, porque su fecha por defecto ya pasó);
  - `cambio_material` 20/20;
  - `conflictos_reparto` 17/17;
  - `http_cases_roles` 249/249;
  - `pendientes_casos` 20/20.
- **Revisión visual:** 390 y 1366 px, sin desborde ni errores de JavaScript.

**Datos**
- La ficha duplicada 52 se unificó en la 37 en EXP. El respaldo previo es `C:\Users\Public\BackupsUnivalle\EXP_PRE_PENDIENTES_20261208.bak`. REAL no se tocó.

**Publicado el 08/12:** PR #23 (merge `feeffd3`) en la nube, con `.bacpac` previo; la ficha duplicada también se unificó en la nube. Detalle: `docs/deployment/PUBLICACION_2026-12-08.md`.

**Queda opcional**
- Otros duplicados que no son docentes (técnicos y proveedores, por ejemplo 18/19): se pueden unificar con el mismo script si el usuario lo pide.
