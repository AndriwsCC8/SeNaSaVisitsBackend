# Fase 5C.4 — Auditoría de implementación HTTP de visitas

**Proyecto:** SeNaSaVisits  
**Estado actual:** seis endpoints HTTP implementados y validados offline en la
reanudación de Fase 5C.4; concurrencia real de SQL Server no certificada.\
**Fecha:** 2026-12-03

## 1. Resultado ejecutivo de la auditoría original

No se creó controlador ni se añadieron rutas de visitas. La inspección encontró
un riesgo de concurrencia material en el cambio de estado de visitas:

- Application lee la visita y valida `ACTIVE` antes de abrir el scope transaccional.
- Infrastructure actualiza con `WHERE id=@id`, sin condicionar el estado
  anterior ni el branch.
- Dos solicitudes concurrentes pueden leer `ACTIVE`, completar/cancelar desde
  copias obsoletas, guardar ambas y registrar ambos eventos.

La corrección segura necesita cambiar Application y/o Infrastructure (lectura
dentro del scope y actualización condicional/CAS con conflicto cuando no se
afecta una fila). La autorización de esta fase prohíbe modificar esas capas y
ordena detenerse ante este hallazgo. Por ello, no se implementa una API que
afirme proteger las transiciones ni se modifica código funcional.

## 2. Línea base observada

- Rama: `main`.
- Commit: `f27bcc3` (`continuacion con la migracion de python a .NET`).
- Había cambios locales preexistentes en API, proyecto de pruebas y
  documentación. Se conservaron.
- No se hicieron cambios de rama, commits, reset, restore destructivo ni clean.
- SQL Server no fue utilizado; no se ejecutaron scripts ni migraciones.

## 3. Rutas Python verificadas

| Método | Ruta | Entrada / filtros | Respuesta / éxito | Permiso / alcance | Auditoría |
| --- | --- | --- | --- | --- | --- |
| GET | `/api/visits` | `page=1`, `page_size=20` (1..100), `status?`, `visitor_id?`, `reason_id?`, `date_from?`, `date_to?`, `search<=100` | `VisitListResponse`, 200 | `VIEW_VISITS` BRANCH; contexto resuelto server-side, query filtrada por branch; rango temporal `[from,to)` | Ninguna |
| GET | `/api/visits/{visit_id}` | `visit_id` | `VisitResponse`, 200 | `VIEW_VISITS` BRANCH; branch forma parte de la consulta; visita externa se devuelve como inexistente | Ninguna |
| POST | `/api/visits` | `VisitCreate(visitor_id,reason_id,entry_at?,destination?,visited_person?,notes?)` | `VisitResponse`, 201 | `CREATE_VISIT` BRANCH; branch y actor del servidor; visitor y reason deben existir y estar activos | `CREATE_VISIT` |
| PATCH | `/api/visits/{visit_id}` | `VisitUpdate(reason_id?,destination?,visited_person?,notes?)` | `VisitResponse`, 200 | `UPDATE_VISIT` BRANCH; visita debe pertenecer al branch actual y seguir ACTIVE | `UPDATE_VISIT` |
| POST | `/api/visits/{visit_id}/complete` | `VisitCompleteRequest(exit_at?)` | `VisitResponse`, 200 | `UPDATE_VISIT` BRANCH; solo ACTIVE; salida no anterior a entrada | `CHECKOUT_VISIT` |
| POST | `/api/visits/{visit_id}/cancel` | `VisitCancelRequest(cancellation_reason 1..500)` | `VisitResponse`, 200 | `UPDATE_VISIT` BRANCH; solo ACTIVE; motivo requerido | `CANCEL_VISIT` |

Errores documentados por Python: auth 401; permiso/scope 403; recursos 404;
validación 422; conflictos de estado/integridad 409. Python status validado:
`ACTIVE`, `COMPLETED`, `CANCELLED`. No existe una operación de reapertura.

La respuesta incluye visitante (identificación enmascarada, nombres, compañía),
branch, usuario que registró, motivo, campos de visita y actor/fechas
terminales. No incluye teléfono ni correo del visitante.

## 4. Contratos y repositorios existentes

- `VisitManagementService`: búsqueda, detalle, creación, actualización,
  completar y cancelar.
- `IVisitRepository`: `GetInBranchAsync`, `SearchInBranchAsync`, `AddAsync`, `SaveChangesAsync`.
- `IVisitReferenceReader`: visitante, motivo, sucursal y usuario.
- `SqlVisitRepository`: consultas SQL parametrizadas con branch en
  detalle/listado; joins para cargar referencias; inserción y actualización.
- `Visit` Domain: estado con setter privado; transiciones `Complete`/`Cancel` y
  validaciones públicas.
- Auditoría: `AuditService` / `IAuditWriter`; se invoca desde Application.

No se identificó un contrato de escritura de Domain que se deba cambiar para el
transporte HTTP básico. Sí se identificó el bloqueo transaccional de estado
descrito abajo.

## 5. Bloqueo: transición no atómica respecto a la lectura

### Application

En `VisitManagementService.UpdateAsync`, `CompleteAsync` y `CancelAsync`:

1. Se resuelve la sucursal y se comprueba permiso.
2. `GetVisit` consulta la visita y filtra branch.
3. Se valida en memoria que el estado cargado sea `ACTIVE`.
4. Solo después se llama a `ITransactionRunner.ExecuteAsync` para
   `SaveChangesAsync` y auditoría.

La lectura que establece la decisión de transición queda fuera de la transacción
de escritura.

### Infrastructure

`SqlVisitRepository.SaveChangesAsync` actualiza todas las columnas mutables con
`WHERE id=@id`; no tiene predicado `status='ACTIVE'`, branch ni estado esperado,
ni comprueba/reporta un resultado de cero filas como conflicto.

### Escenario concurrente

1. Solicitud A lee la visita como ACTIVE.
2. Solicitud B también lee ACTIVE.
3. A decide completar; B decide cancelar (o completar en paralelo).
4. Cada una entra luego en una transacción independiente.
5. Ambas actualizan por ID y pueden insertar sus respectivos eventos de auditoría.
6. El último update sobrescribe el estado anterior; los dos clientes pueden
   recibir éxito.

La transacción actual asegura atomicidad de cada `UPDATE` con su auditoría, pero
no hace atómica la lectura de estado con la transición.
`Visit.Complete`/`Cancel` protegen la copia de entidad en memoria, no la carrera
entre copias.

Python también carga/valida estado antes de modificar y hace commit sin lock
explícito, de modo que no se afirma que Python resuelva esta carrera. Sin
embargo, la API .NET no debe declarar garantía de transición única ni que
errores concurrentes siempre se traduzcan a 409.

### Cambio mínimo que requiere autorización

Para ofrecer transición segura sin esquema nuevo:

- mover la lectura de visita branch-scoped y la validación ACTIVE dentro del
  scope transaccional, y
- hacer la actualización condicional por `id`, `branch_id` y estado previo
  ACTIVE (o mecanismo equivalente), comprobando filas afectadas y transformando
  el conflicto en el error de Application apropiado;
- incluir auditoría en ese mismo scope y rollback si la actualización
  condicional no gana la carrera.

Esto exige cambiar contratos/uso de `IVisitRepository`, Application e
Infrastructure. No se implementó por las restricciones de la Fase 5C.4. No
requiere necesariamente modificar Domain ni esquema, pero requiere autorización
específica sobre Application/Infrastructure.

## 6. Seguridad evaluada

Los casos de uso existentes resuelven `ICurrentUser`, branch vigente y permiso
`VIEW_VISITS`/`CREATE_VISIT`/`UPDATE_VISIT`. Detail/search reciben el branch
confiable del contexto y el repositorio aplica `branch_id` en SQL. No se debe
aceptar `branch_id` de cliente para ampliar alcance.

La serialización Application enmascara identificación y excluye contacto
personal. Crear un controlador no corregiría ni sustituiría estas reglas; la
capa HTTP debe reutilizar el servicio sin leer repositorios directamente.

## 7. Estado de implementación

| Endpoint | API .NET actual | Estado de esta fase |
| --- | --- | --- |
| GET `/api/visits` | No existe | No implementado |
| GET `/api/visits/{visit_id}` | No existe | No implementado |
| POST `/api/visits` | No existe | No implementado |
| PATCH `/api/visits/{visit_id}` | No existe | Bloqueado por transición/actualización concurrente sin condición atómica |
| POST `/api/visits/{visit_id}/complete` | No existe | Bloqueado por carrera ACTIVE→COMPLETED |
| POST `/api/visits/{visit_id}/cancel` | No existe | Bloqueado por carrera ACTIVE→CANCELLED |

No se creó ningún controlador, DTO HTTP ni endpoint en esta fase; se detuvo el
trabajo al confirmar que tres rutas de escritura dependen de una decisión de
estado no serializada.

## 8. Próximo paso requerido

Solicitar autorización limitada para corregir la lectura/transición de visitas
en Application e Infrastructure, sin modificar Domain ni esquema. Después se
podrá implementar y probar el controlador HTTP con fakes, incluido conflicto
concurrente contractual. Las pruebas offline no certificarán locks, aislamiento
ni rollback de SQL Server; Fase 4C seguirá necesaria para eso.

**Resultado al cierre de esta auditoría:** NO-GO, según las restricciones
entonces vigentes. El bloqueo fue resuelto en la Fase 5C.4.0; véase
[phase-5c4-0-visit-concurrency-review.md](phase-5c4-0-visit-concurrency-review.md).
La corrección no implementó rutas.\
**Fase 5C.4 HTTP:** el bloqueo recibió aprobación GO en Fase 5C.4.0 y esta fase
se reanudó con autorización expresa. Resultado de implementación: véase §9.\
**Fase 5C.5 y 5C.6:** no iniciadas.

## 9. Reanudación HTTP de Fase 5C.4

### Resultado y línea base

Se reanudó después de la autorización expresa del usuario. La línea base Git
observada antes de editar fue rama `main`, commit `f27bcc3`; el árbol contenía
cambios locales preexistentes de 5C.2.1, 5C.3 y 5C.4.0, además de
API/configuración local. Se conservaron todos; no se hizo commit,
checkout/reset, limpieza ni modificación de Domain/Application/Infrastructure.

Python se mantiene en **40 rutas**; .NET pasó de **25 a 31**; quedan **9** rutas
del inventario histórico: `/api/auth/permissions/{permission_code}`,
`/api/health/db`, `/api/audit-logs`, cuatro `/api/dashboard/*` y dos
`/api/reports/visits*`.

### Controlador y rutas

Se añadió `VisitsController` en API, con `[Authorize]`, prefix `/api/visits`,
OpenAPI responses y delegación exclusiva a `VisitManagementService`. No contiene
SQL, consulta repositorios ni toma decisiones de estado/sucursal. Sus seis
operaciones exactas, comprobadas por atributos, OpenAPI y el endpoint data
source:

| Método y path | Permiso Application | Éxito | Contrato |
| --- | --- | ---: | --- |
| `GET /api/visits` | `VIEW_VISITS` BRANCH | 200 | `page=1`, `page_size=20` (1..100), `status?`, `visitor_id?`, `reason_id?`, `date_from?`, `date_to?`, `search<=100`; `PageResult<VisitDto>`. |
| `GET /api/visits/{visit_id}` | `VIEW_VISITS` BRANCH | 200 | Visit DTO; 404 para inexistente/otra sucursal. |
| `POST /api/visits` | `CREATE_VISIT` BRANCH | 201 | `visitor_id` y `reason_id` requeridos; `entry_at?`, `destination?`, `visited_person?`, `notes?`. Branch/actor solo de contexto confiable. |
| `PATCH /api/visits/{visit_id}` | `UPDATE_VISIT` BRANCH | 200 | PATCH plano `reason_id?`, `destination?`, `visited_person?`, `notes?`; body `{}` no-op. |
| `POST /api/visits/{visit_id}/complete` | `UPDATE_VISIT` BRANCH | 200 | Body `{}` o `exit_at?`; omitido/null usa reloj UTC de Application. |
| `POST /api/visits/{visit_id}/cancel` | `UPDATE_VISIT` BRANCH | 200 | `cancellation_reason` requerido, 1..500 caracteres. |

No se inventaron rutas REST adicionales. Los paths concretos corresponden a `app/api/routes/visits.py`.

### DTOs, binding y OpenAPI

Los cuatro request DTOs HTTP están en `VisitHttpRequests.cs`; no exponen
`FieldUpdate<T>` al JSON. El DTO PATCH usa setters que retienen la presencia:
omitido conserva; `destination`, `visited_person` o `notes` null limpia; string
vacío sigue las reglas actuales del servicio y se normaliza a null;
`reason_id: null` produce 422. Se rechazan propiedades JSON extra, igual que los
modelos Pydantic `extra=forbid`. JSON tipo incorrecto/malformado o campos
requeridos ausentes se rechazan con 422 por el comportamiento `[ApiController]`
existente.

Swagger describe los nombres snake_case y tipos; `VisitRequestSchemaFilter`
establece `additionalProperties: false` para las cuatro solicitudes estrictas.
Fechas se publican como `date-time`. El middleware mapea
`DomainRuleViolationException` a 422 para fecha de salida anterior a entrada y
motivo cancelación whitespace-only; antes esas invariantes Domain terminaban
como error genérico 500. No se convierte el marcador SQL 51001 en texto público;
Infrastructure aprobado lo traduce antes a conflicto Application.

### Ejemplos de payload

Crear:

```json
{
"visitor_id": 33,
 "reason_id": 44,
"entry_at": "2026-12-03T08:30:00-04:00",
"destination": "Main entrance",
"visited_person": "Fictional Person",
"notes": "purpose"
}
```

Respuesta simulada devuelve 201 y fechas UTC, p. ej.
`entry_at: 2026-12-03T12:30:00Z`; branch y actor provienen de servidor.

Actualizar:

```json
{"destination": null, "notes": "updated"}
```

Completar con hora UTC de servidor: `{}`. Completar con instante solicitado:
`{"exit_at":"2026-12-03T12:30:00Z"}`. Cancelar:
`{"cancellation_reason":"No show"}`.

### Autenticación, permisos y aislamiento

JWT existente, validación de token y `ActiveUserMiddleware` siguen en el
pipeline. `ICurrentUser`, `PermissionService`, `BranchAccessService`, resolución
de asignación activa y orden `DENY > ALLOW > RolePermission` permanecen sin
sustitución. Permisos efectivos por operación: lectura/lista `VIEW_VISITS`; alta
`CREATE_VISIT`; PATCH/completar/cancelar `UPDATE_VISIT`.

Application exige contexto de sucursal activo para cada operación.
Listado/detail SQL mantienen su filtro branch-scoped. El controlador no acepta
`branch_id` como filtro; si aparece en query no amplía el scope. Los DTOs de
mutación rechazan `branch_id` extra. IDs de visita en otra sucursal devuelven
404 y no producen escritura/auditoría. La autorización global no se eleva
automáticamente: el evaluador existente no interpreta `VIEW_VISITS` GLOBAL con
branch local; la ruta es BRANCH conforme al contrato.

### Registro, transiciones y fechas

Se delega todo al servicio Application: visitante/motivo deben existir y estar
activos; `ACTIVE` es el estado inicial; actor y branch se resuelven desde
identidad/asignación. No se exponen setters Domain. Actualización ordinaria solo
aplica a `ACTIVE`; completar es `ACTIVE → COMPLETED`; cancelar es
`ACTIVE → CANCELLED`; terminales no se reabren ni se sobrescriben. Fecha
anterior a entrada y motivo de cancelación inválido producen 422. Repeticiones o
transición incompatible producen 409.

Los timestamps aceptan ISO 8601 con offset (`Z` o `±HH:MM`) y Application los
normaliza a UTC; fecha sin offset se interpreta como UTC según
`ApplicationTime`. `date_from` es inclusive, `date_to` exclusive. El frontend
debe enviar ISO 8601 con offset, recomendado UTC con `Z`.

### Privacidad y auditoría

La respuesta se serializa desde `VisitDto`, no Domain: visitante incluye
identificación enmascarada, nombres y compañía; branch, motivo, usuario
registrador, estado y marcas terminales. No incluye teléfono ni correo; no
existe un permiso de contacto que añada esos campos a estas respuestas. Los
errores/logs HTTP no devuelven datos personales, SQL o secretos.

No se duplicó auditoría desde el controlador. Application conserva
`CREATE_VISIT`, `UPDATE_VISIT`, `CHECKOUT_VISIT` y `CANCEL_VISIT`; las
mutaciones usan el scope transaccional aprobado en 5C.4.0. Fallo/conflicto no
deja auditoría de éxito; error al insertar audit revierte el write según el
runner.

### Errores HTTP

401 autenticación ausente/inválida/expirada o usuario inactivo; 403 permiso,
scope o asignación no autorizados; 404 visita fuera del branch/inexistente o
referencia ausente; 409 estado incompatible o conflicto condicional; 422
binding/modelo/fechas/reglas Domain; 503 fallos de persistencia reconocidos por
middleware; 500 error inesperado (incluye fallo audit, mensaje genérico, no
detalle técnico). El middleware de persistencia actual conserva el texto
genérico existente “Authentication service temporarily unavailable” también para
timeout de visitas; no se alteró ese contrato transversal en esta subfase.

### Pruebas HTTP y diferencias Python/.NET

`VisitsControllerTests` atraviesa `WebApplicationFactory`/TestServer, usa JWT
firmado de prueba con validación JWT real, conserva `ActiveUserMiddleware`,
`BranchAccessService`, `PermissionService`, `VisitManagementService` y el
middleware de errores, y reemplaza repositorios/clock/runner/audit con fakes.
Las pruebas verifican las seis rutas, endpoint source (31 total), Swagger,
payloads, snake_case, páginas/filtros/fechas, 404 cross-branch, 201/create,
PATCH omitido/null, transiciones, 409 condicional sin marcador, rollback tras
fallo audit, 401/403, role/direct DENY/ALLOW, GLOBAL no convertido,
asignación/sucursal activa, privacidad y 503.

Diferencias deliberadas: fechas de salida antes de entrada y cancelación
whitespace ahora responden 422 en lugar de la respuesta accidental 500 que
generaba la excepción Domain sin mapeo. Datos JSON extra se rechazan
estrictamente conforme Pydantic; ciertos query parameters desconocidos siguen
ignorados por MVC como FastAPI. No se certifica concurrencia real de SQL Server
y Python conserva su patrón de concurrencia anterior descrito históricamente en
§§1–8.

### Archivos propios de la reanudación

Nuevos: `dotnet/src/SeNaSaVisits.API/Controllers/VisitsController.cs`;
`dotnet/src/SeNaSaVisits.API/DTOs/VisitHttpRequests.cs`;
`dotnet/src/SeNaSaVisits.API/DTOs/VisitRequestSchemaFilter.cs`;
`dotnet/tests/SeNaSaVisits.UnitTests/API/VisitsControllerTests.cs`.

Modificados por esta reanudación: `dotnet/src/SeNaSaVisits.API/Program.cs`
(DI/OpenAPI);
`dotnet/src/SeNaSaVisits.API/Middleware/ExceptionHandlingMiddleware.cs` (Domain
validation 422); este informe y `phase-5c-contract-audit.md`. Los cambios de
API/test/docs previos a esta solicitud se conservan y no se atribuyen a la
reanudación.

### Validación final y límites

- Baseline antes de iniciar: 148 aprobadas, 0 fallidas, 0 omitidas.
- Pruebas HTTP nuevas: 23 casos xUnit (incluye teorías parametrizadas; contando
  casos descubiertos). Suite final completa: **171 total, 171 aprobadas, 0
  fallidas, 0 omitidas**.
- Build final `dotnet build SeNaSaVisits.sln`: correcto, sin
  errores/advertencias reportadas.
- `dotnet list SeNaSaVisits.sln package --vulnerable --include-transitive`:
  ningún paquete vulnerable informado.
- `git diff --check`: correcto.
- Rutas Python 40; rutas .NET **31**; rutas pendientes **9**, enumeradas arriba.
  Las seis nuevas son las rutas exactas de esta sección.
- No se conectó SQL Server, no se ejecutó query real/batch, script, migración ni
  seed. No se cambió esquema, Alembic o modelos SQLAlchemy.
- La verificación OpenAPI, fakes y mocks no certifica SQL Server real, locking,
  triggers, rollback real, políticas de proxy ni integración frontend.

### Evaluación

**GO offline para Fase 5C.4 HTTP**, condicionado a la certificación de
persistencia/concurrencia en una fase autorizada y sin afirmar el backend entero
terminado. Los seis endpoints existen y las pruebas pasan. La Fase 5C.5
(consulta de auditoría) **no iniciada**; esperar autorización antes de empezar.
