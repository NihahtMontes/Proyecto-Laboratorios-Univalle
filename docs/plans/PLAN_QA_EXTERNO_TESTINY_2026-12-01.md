# Plan: hallazgos de la QA externa (Testiny TR-7) — 01/12/2026

## Fuente
- **Corrida Testiny TR-7**, «Gastronomía — Planificación y control de utensilios»:
  - 38 casos: 24 pasaron, 8 fallaron y 6 quedaron bloqueados;
  - probados en la nube del 17/11 al 30/11.
- **Planilla «ReporteBugs_Gastronomía»**: 14 bugs.

Casi todo se probó antes de la publicación del 30/11. Tres casos se repitieron la noche del 30/11, ya con la versión nueva, y pasaron: TC41, TC43 y TC56.

Cada hallazgo se comparó con `master` en `33dff52` y, en solo lectura, con la base EXP.

## 1. Siguen en el código y se arreglan sin decisión

**Hecho el 01/12** en la rama `fix/qa-externa` (`7da93af`, `d5f18db`, `28205ef`; sin push). Ver la sección 13 del tablero.

| # | Bug | Dónde está | Arreglo |
|---|---|---|---|
| A1 | 12: «Complete» y «Partial» en inglés en «Devoluciones registradas» | `Pages/LaboratoryOperations/L3.cshtml:515` muestra el enum crudo (`@r.Status`) | Mostrar el nombre en español del enum (`EnumHelper.GetDisplayName`) y buscar otros enums que se muestren crudos en las vistas |
| A2 | 13: «Registrar incidente» sigue activo con Descubierto = 0 | `L3.cshtml:305` decide con `pending > 0`, así que la rama «Cubierto» nunca se ve | Decidir con lo descubierto (`uncovered > 0`) |
| A3 | 14: «Para hoy» marca 0 aunque haya avisos de hoy | `Notifications/Index.cshtml.cs:82` y `:90` cuentan solo el grupo «hoy» (mantenimientos). «Planificaciones de hoy» está en el grupo «planificación». «Prácticas por reponer» dice «Hoy» sin ser de hoy | Contar las prácticas de hoy en «Para hoy» y cambiar la etiqueta de «por reponer» a «Pendiente» |
| A4 | 09: 0,91 de un artículo por «Pieza» | El 27/11 se arregló al cambiar una cantidad, en el L-3, en el docente y en conflictos. Agregar artículos en Requerimientos (`Requerimientos.cshtml.cs:261`, `OnPostAddBatchAsync`) no aplica `QuantityRules` en el servidor | Aplicar `QuantityRules.Validate` también al agregar, con su prueba |
| A5 | 10: el «1» del panel de Nueva planificación se estira | `Planificacion.cshtml:403-405`: las insignias dentro de `d-flex` se estiran al alto del texto | Insignias de tamaño fijo, alineadas arriba |
| A6 | 04: el resumen de la planificación no muestra al docente | Requerimientos y Disponibilidad encabezan solo con la fecha | Ficha común en el encabezado de los pasos: materia, grupo, docente, fecha, horario y laboratorio |
| A7 | 05: no se ve quién aprobó ni cuándo | Aprobar desde Disponibilidad (`Disponibilidad.cshtml.cs:208`) solo cambia el estado. La tabla `PlanningReviews` ya existe, pero solo la usan las solicitudes del docente | Registrar en `PlanningReviews` la aprobación y los demás cambios de estado (finalizar, cancelar). No hace falta migración |

## 2. Reglas de negocio: no se cambian

**Decisión del 02/12:** no se hace ninguna. Los requerimientos cambiaron y la Inge no las necesita. Así se le responde al tester (sección 5).

| # | Bug | Dato de EXP | Recomendación |
|---|---|---|---|
| D1 | 01: deja programar con fecha pasada | Hoy no hay ningún control (solo domingo). De 1471 prácticas, 831 tienen fecha pasada y salen de la carga de octubre; en noviembre se cargó a mano solo 1 | Rechazar fechas pasadas en prácticas nuevas y al cambiar la fecha. Solo SuperAdmin puede, con confirmación («registrar práctica ya realizada»). Editar una práctica pasada sin tocar la fecha sigue permitido |
| D2 | 11: el grupo acepta «3232» | Las 1471 prácticas usan un grupo registrado (hay 147) y ninguno es solo números | Exigir que el grupo exista en la materia y la gestión. Si la materia no tiene grupos, avisar con un enlace a Grupos › Nuevo |
| D3 | 03 y 08: catálogos «Por confirmar» seleccionables y contados en Demanda | 700 de 1374 artículos están por confirmar y el 81 % de los requerimientos los usan (13.635 de 16.874). Bloquearlos frena la operación | No bloquearlos. «Ocultar Por confirmar» viene marcado y se avisa al agregar uno. En Demanda, un filtro «Solo confirmados / Todos» y totales separados |
| D4 | 02: utensilio sin «regla de uso» | «Fija» o «Escalable» es una propiedad de la receta. La línea de la práctica ya tiene la cantidad final | No es un defecto. Opcional: mostrar si la línea vino de la receta o se agregó a mano |

## 3. Funciones que faltan (casos bloqueados): no entran

**Decisión del 02/12:** no se hace ninguna, por el mismo motivo. La columna «Recomendación» queda como registro del análisis.

| # | Caso | Esfuerzo | Recomendación |
|---|---|---|---|
| F1 | TC70 y bug 07: historial completo de la práctica | Medio, sin migración | **Sí.** Línea de tiempo con datos que ya existen: aprobaciones y cambios de estado (A7), reprogramaciones y reposiciones (L-9), salida y devolución del L-3, incidentes del L-5 y cambios de material |
| F2 | TC52 y bug 06: desglose por estado en Disponibilidad | Medio | **Sí.** Hoy solo los equipos muestran «en préstamo» o «en mantenimiento», y solo cuando hay. Falta «reservado por otras prácticas aprobadas en ese horario» para los artículos |
| F3 | TC59: cola semanal de reservas aprobadas | Chico a medio | Sí. Vista «Semana» en Cierre de práctica, que hoy filtra por día |
| F4 | TC74: propuesta de compra desde Demanda | Chico a medio | Sí, como Excel de faltantes que no crea ninguna compra |
| F5 | TC57-58 préstamo entre laboratorios, TC60 estado «Preparada», TC61 sustituciones al entregar, TC62 estado «Entregada» | Grande (cambian el proceso) | No por ahora. Primero confirmar con la Inge y el equipo si el proceso real lo necesita |
| F6 | Foto de evidencia en el L-5, imagen del artículo, exportar en PDF, devoluciones en la grilla | Chico a medio cada una | Más adelante |

Solo verificar: TC45 (cantidad 0 sin mensaje) quedó probablemente cubierto con la validación de campos del 27/11.

## 4. Entregas propuestas (rama `fix/qa-externa`, que sale de `master`)

E1 y E2 están hechas y verificadas. E3 a E5 no se hacen (decisión del 02/12).
1. **E1. Arreglos directos (A1 a A5):** cambios de pocas líneas en 5 archivos, con sus pruebas unitarias.
2. **E2. Ficha y aprobaciones (A6 y A7):** encabezado común de la planificación y registro de quién aprobó o cambió el estado.
3. **E3. Reglas de negocio (D1 a D3),** según lo que decidas.
4. **E4. Historial de la práctica (F1).**
5. **E5. Desglose, cola semanal y propuesta de compra (F2 a F4),** si se aprueban.
6. **Verificación:**
   - `dotnet build -m:1` y las pruebas unitarias;
   - copia desechable de EXP (`QA_EXTERNA`), que se borra al terminar;
   - las suites E2E de siempre;
   - un script E2E nuevo que repite los 14 bugs del informe y queda como regresión.
7. **Cierre:** commit local; push, PR y publicación en la nube solo cuando lo pidas.

## 5. Respuesta al tester (02/12)

| Caso | Hallazgo | Respuesta |
|---|---|---|
| Bug 04 · TC49 | Falta el docente en el resumen | **Arreglado.** Ficha de la práctica con materia, grupo, docente, fecha, horario y laboratorio en Requerimientos, Disponibilidad, L-3 y L-5. |
| Bug 05 · TC59 | Quién aprobó y cuándo | **Arreglado.** La aprobación queda registrada y la ficha dice «Aprobada por … el …». |
| Bug 09 | 0,91 de una «Pieza» | **Arreglado.** Las unidades enteras (pieza, juego…) solo aceptan enteros, también al agregar requerimientos. |
| Bug 10 | Indicador «1» estirado | **Arreglado.** Los tres indicadores miden igual. |
| Bug 12 | «Complete» y «Partial» en inglés | **Arreglado.** «Completa» y «Parcial»; se corrigieron otras 13 pantallas con el mismo problema. |
| Bug 13 | «Registrar incidente» con Descubierto = 0 | **Arreglado.** Con todo cubierto se ve «Cubierto» y no aparece el botón. |
| Bug 14 | «Para hoy» en 0 | **Arreglado.** Las planificaciones de hoy cuentan en «Para hoy». «Prácticas por reponer» dice «Pendiente». |
| Bug 02 · TC47 | Utensilio sin regla de uso | **No es un defecto.** «Fija» o «Escalable» es una propiedad de la receta; la línea de la práctica ya guarda la cantidad final. |
| TC51 | Disponibilidad con intervalo inválido | **No es un defecto.** La pantalla no deja elegir un intervalo inválido y el servidor lo rechaza. |
| Bug 01 · TC42 | Fecha pasada | **No se cambia.** Los requerimientos cambiaron y la responsable del laboratorio no pidió esa restricción. |
| Bug 11 | Grupo «3232» | **No se cambia,** por el mismo motivo. |
| Bug 03 · TC48 y bug 08 · TC73 | Artículos «Por confirmar» | **No se cambia,** por el mismo motivo. El laboratorio usa esos artículos mientras termina de revisar el catálogo. |
| Bug 05 · TC59 | Cola semanal | **Fuera de alcance:** los requerimientos cambiaron y la responsable no necesita esa función. |
| Bug 06 · TC52 | Desglose por estado | **Fuera de alcance,** por el mismo motivo. |
| Bug 07 · TC70 | Historial completo | **Fuera de alcance,** por el mismo motivo. Quién aprobó y cuándo ya se ve en la ficha. |
| TC57 y TC58 | Préstamo entre laboratorios | **Fuera de alcance,** por el mismo motivo. |
| TC60 y TC61 | Estado «Preparada» y sustituciones | **Fuera de alcance,** por el mismo motivo. |
| TC74 | Propuesta de compra | **Fuera de alcance,** por el mismo motivo. |
| Comentarios de casos aprobados | Foto en el L-5, imagen del artículo, PDF, devoluciones en la grilla | **Fuera de alcance,** por el mismo motivo. |

Los arreglos estarán en la próxima publicación en la nube.
