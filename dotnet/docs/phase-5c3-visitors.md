# Fase 5C.3 — Endpoints HTTP de visitantes

**Proyecto:** SeNaSaVisits  
**Estado:** implementada y validada offline  
**Fecha:** 2026-12-03

## Resumen

Se implementaron exclusivamente las seis rutas de visitantes encontradas en
Python. El controlador delegado usa `VisitorManagementService`; no consulta
repositorios ni implementa reglas de negocio. La autenticación JWT y la
comprobación de usuario activo se mantienen en el pipeline existente.

## Línea base y conteo de rutas

- Rama: `main`.
- Commit observado al iniciar esta fase: `f27bcc3`.
- El árbol ya contenía cambios locales de Fase 5C.2.1; se conservaron.
- Python: 40 rutas (39 `/api` + `/`).
- .NET después de esta fase: 25 rutas.
- Rutas aún pendientes de las 40 Python: 15.
- No se conectó SQL Server ni se ejecutaron scripts/migraciones.

## Matriz de correspondencia

| Método | Ruta Python | Ruta .NET | Permiso | Servicio Application | Éxito | Paridad |
| --- | --- | --- | --- | --- | ---: | --- |
| GET | `/api/visitors` | `/api/visitors` | `VIEW_VISITORS` en BRANCH; `VIEW_VISITOR_CONTACT` permite campos/contacto y búsqueda por email/teléfono | `VisitorManagementService.SearchAsync` | 200 | EXACTO en contrato/política |
| GET | `/api/visitors/{visitor_id}` | `/api/visitors/{visitorId}` | `VIEW_VISITORS`; contacto con `VIEW_VISITOR_CONTACT` | `VisitorManagementService.GetAsync` | 200 | EXACTO en contrato/política |
| POST | `/api/visitors` | `/api/visitors` | `CREATE_VISITOR`; contacto de respuesta con `VIEW_VISITOR_CONTACT` | `VisitorManagementService.CreateAsync` | 201 | EXACTO en campos y código; formato payload flat |
| PATCH | `/api/visitors/{visitor_id}` | `/api/visitors/{visitorId}` | `UPDATE_VISITOR`; contacto de respuesta con `VIEW_VISITOR_CONTACT` | `VisitorManagementService.UpdateAsync` | 200 | EXACTO en campos y parcialidad, con diferencia nullable documentada |
| POST | `/api/visitors/{visitor_id}/activate` | `/api/visitors/{visitorId}/activate` | `UPDATE_VISITOR`; contacto de respuesta con `VIEW_VISITOR_CONTACT` | `VisitorManagementService.SetActiveAsync(true)` | 200 | EXACTO |
| POST | `/api/visitors/{visitor_id}/deactivate` | `/api/visitors/{visitorId}/deactivate` | `UPDATE_VISITOR`; contacto de respuesta con `VIEW_VISITOR_CONTACT` | `VisitorManagementService.SetActiveAsync(false)` | 200 | EXACTO |

### Parámetros y respuestas

Listado: `page=1`, `page_size=20` (1..100), `search` (máximo 100), `is_active?`,
`visitor_type_id?`. Los aliases son snake_case. Las respuestas usan
`VisitorDto`, `PageResult<VisitorDto>`, contacto enmascarado cuando falte el
permiso y el tipo de visitante opcional.

Creación usa `first_name`, `last_name`, `identification?`, `phone?`, `email?`,
`company?`, `visitor_type_id?`. Actualización acepta esas propiedades como PATCH
plano y preserva la distinción entre omitido y presente.

## Permisos, identidad y alcance

- El actor viene de JWT validado y `ICurrentUser`.
- Se requiere una asignación vigente única y branch activa para el contexto de permiso.
- Las reglas `DENY > ALLOW > RolePermission` permanecen en `PermissionService`.
- `Visitor` no recibe `BranchId`; los perfiles son registros globales y no se
  filtran por sucursal.
- El permiso de contacto se comprueba por separado; otros permisos no lo implican.

## Identificación y normalización

Se reutiliza `VisitorIdentification` sin añadir reglas de documentos nacionales
ni modificar columnas:

- se conserva el valor original con trim exterior;
- la forma normalizada elimina whitespace y convierte a mayúsculas;
- se conservan guiones y puntuación;
- `null` y cadena exactamente vacía resultan sin identificación;
- una entrada compuesta por whitespace puede conservar original vacío con forma
  normalizada null, como el flujo Python;
- duplicidad compara la columna lógica normalizada y termina como conflicto.

No se probó el índice filtrado ni concurrencia real porque no se utilizó SQL Server.

## Auditoría y errores

Se reutiliza `AuditService`; alta registra `CREATE_VISITOR`, actualización
`UPDATE_VISITOR` y activación/desactivación `UPDATE_VISITOR`. Identificación se
redacciona. No se exponen teléfono/email en respuesta sin autorización.

Respuestas centrales: 401 sin autenticación, 403 permiso/scope denegado, 404
referencia o visitante inexistente, 409 identificación duplicada, 422 validación
y 503 ante fallos reconocidos de disponibilidad SQL.

### Diferencia deliberada nullable

Python actual produce error interno accidental al actualizar `phone: null` o
`company: null`, porque llama `.strip()` en null. Application .NET define
explícitamente esa situación como validación 422 (y no borra el campo). Se
mantiene la diferencia intencional previa: no se reproduce un fallo 500
accidental. Para `identification`, `email` y `visitor_type_id`, el null
explícito sí está soportado según el flujo Application. Campo omitido conserva
su valor.

## Pruebas

Se añadieron pruebas HTTP en memoria con `WebApplicationFactory`/TestServer y
dobles, atraviesan el pipeline real y no se conectan a SQL Server. Cubren:

- las seis rutas y exigencia de autenticación;
- listado, filtros, página y control de búsqueda protegida por contacto;
- detalle y masking;
- creación 201 y no filtración de contacto;
- duplicidad y tipo inactivo;
- PATCH, identificación nullable y tratamiento explícito de `phone: null`;
- activar/desactivar y auditoría;
- ausencia de asignación vigente y permiso insuficiente.

Resultados completos de build/tests/NuGet quedan consignados en el cierre de la
fase. Las pruebas offline no certifican SQL Server.

## Archivos

- Nuevo `dotnet/src/SeNaSaVisits.API/Controllers/VisitorsController.cs`.
- Nuevo `dotnet/src/SeNaSaVisits.API/DTOs/VisitorUpdateHttpRequest.cs`.
- Modificado registro DI en `dotnet/src/SeNaSaVisits.API/Program.cs`.
- Nuevas pruebas `dotnet/tests/SeNaSaVisits.UnitTests/API/VisitorsControllerTests.cs`.

No se modificaron Python, frontend, Domain, Application, Infrastructure, Alembic
ni esquema SQL. Fase 5C.4 no iniciada.
