# Fase 5C.0 - Auditoria integral de contratos REST

**Proyecto:** SeNaSaVisits  
**Fecha:** 2026-11-11  
**Estado:** auditoria completada; Fase 5C.1 no iniciada

## 1. Alcance y estado inicial

Se inspeccionaron los routers, handlers, dependencias, servicios, DTOs y
handlers de excepciones del backend Python, además de los contratos Application,
servicios, repositorios Infrastructure y controladores API .NET existentes.

- Rama: `main`.
- Commit base: `f3516fe`.
- El árbol ya contenía cambios locales de Fases 4A, 4B, 4B.1, 5A, 5B.0, 5B.1 y
  5B.2; todos fueron conservados.
- No se modificaron Python, frontend, Domain, Application, Alembic ni el esquema
  SQL Server.
- No se conectó SQL Server, no se ejecutaron migraciones, seeds ni scripts.

La auditoria confirma **40 rutas Python reales**: 39 bajo `/api` y una ruta raíz
`/`. La API .NET actual expone cuatro rutas: `/`, `/api/health`,
`/api/auth/login` y `/api/auth/me`. No se implementaron endpoints de negocio
durante esta fase.

### Clasificación

- **LISTA:** existen contratos Application, servicio de caso de uso y
  repositorio Infrastructure suficientes; falta únicamente el controlador API
  cuando se indique.
- **PARCIAL:** hay parte de la superficie, pero falta un contrato, operación,
  respuesta o ruta técnica.
- **BLOQUEADA:** no debe implementarse sin resolver una discrepancia funcional,
  de seguridad o de contrato.
- **NO EXISTE EN PYTHON:** fuera del alcance de migración.

## 2. Inventario completo Python

### Raíz y health: 3 rutas

| Método | Ruta | Entrada / salida | Éxito | Errores / seguridad / efectos |
| --- | --- | --- | ---: | --- |
| GET | `/` | Sin entrada; objeto `service`, `docs` | 200 | Técnica; sin autenticación. |
| GET | `/api/health` | Sin entrada; `status`, `service` | 200 | Técnica; no comprueba DB. |
| GET | `/api/health/db` | Sin entrada; estado API/DB | 200 o 503 | Ejecuta `SELECT 1`; 503 `database=unavailable`; técnica, sin auth. |

### Autenticación: 3 rutas

| Método | Ruta | Entrada / salida | Éxito | Seguridad / efectos |
| --- | --- | --- | ---: | --- |
| POST | `/api/auth/login` | `LoginRequest(username,password)` -> `LoginResponse(access_token,token_type,user)` | 200 | 401 credencial inválida; 503 SQLAlchemy; Argon2; JWT HS256; audita `LOGIN` solo en éxito. |
| GET | `/api/auth/me` | Sin entrada -> usuario autenticado | 200 | Bearer obligatorio; 401 token inválido, ausente, usuario inexistente o inactivo. |
| GET | `/api/auth/permissions/{permission_code}` | `permission_code`, query `branch_id?` -> `{permission,allowed}` | 200 | Bearer; consulta efectiva de permiso; no concede acceso por sí misma. |

### Catálogos: 5 rutas

| Método | Ruta | Entrada / salida | Éxito | Permisos, scope y filtros |
| --- | --- | --- | ---: | --- |
| GET | `/api/branches` | `include_inactive=false` -> lista catálogo | 200 | Scope global por permisos globales; usuario local ve su sucursal resuelta por servidor. Inactivos requieren `MANAGE_BRANCHES`. |
| GET | `/api/branch-types` | `include_inactive=false` -> lista | 200 | Requiere `MANAGE_BRANCHES`; sin escritura. |
| GET | `/api/visitor-types` | `include_inactive=false` -> lista | 200 | Global `MANAGE_VISITOR_TYPES` o permisos branch de visitantes/visitas; inactivos requieren gestión global. |
| GET | `/api/visit-reasons` | `include_inactive=false` -> lista | 200 | Global `VIEW_GLOBAL_REPORTS`/`MANAGE_VISIT_REASONS` o permisos branch; inactivos requieren `MANAGE_VISIT_REASONS`. |
| GET | `/api/roles` | Sin query -> roles | 200 | Requiere `MANAGE_USERS`; solo activos. |

### Usuarios, roles y asignaciones: 10 rutas

| Método | Ruta | Entrada / salida | Éxito | Permiso y efectos |
| --- | --- | --- | ---: | --- |
| GET | `/api/users` | `page=1`, `page_size=20..100`, `search<=100`, `is_active?`, `branch_id?`, `role_code<=50` -> página | 200 | `MANAGE_USERS`; filtro branch por asignación vigente; no muta. |
| GET | `/api/users/{user_id}` | ID -> usuario | 200 | `MANAGE_USERS`; 404 si no existe. |
| POST | `/api/users` | `UserCreate` -> usuario | 201 | `MANAGE_USERS`; branch inicial exige `ASSIGN_USER_BRANCH` global; crea usuario, rol/asignación opcionales y audita. |
| PATCH | `/api/users/{user_id}` | `UserUpdate` -> usuario | 200 | `MANAGE_USERS`; unicidad, rol, auditoría. |
| POST | `/api/users/{user_id}/activate` | Sin body -> usuario | 200 | `MANAGE_USERS`; cambia activo y audita. |
| POST | `/api/users/{user_id}/deactivate` | Sin body -> usuario | 200 | `MANAGE_USERS`; cambia activo y audita. |
| GET | `/api/users/{user_id}/assignments` | ID -> historial | 200 | `MANAGE_USERS`; devuelve branch y orden histórico. |
| POST | `/api/users/{user_id}/assignments` | `UserAssignmentCreate` -> asignación | 201 | `ASSIGN_USER_BRANCH`; valida usuario/branch activos, fechas y solapamientos; audita. |
| POST | `/api/users/{user_id}/transfer` | `UserTransferRequest` -> asignación | 200 | `MOVE_USER_BRANCH`; lectura protegida, cierre, alta y auditoría atómica. |
| GET | `/api/users/{user_id}/roles` | ID -> roles activos | 200 | `MANAGE_USERS`; solo roles y asignaciones activas. |

### Visitantes: 6 rutas

| Método | Ruta | Entrada / salida | Éxito | Permisos, privacidad y efectos |
| --- | --- | --- | ---: | --- |
| GET | `/api/visitors` | `page`, `page_size<=100`, `search<=100`, `is_active?`, `visitor_type_id?` -> página | 200 | `VIEW_VISITORS` en branch actual; contacto solo con `VIEW_VISITOR_CONTACT`; sin `BranchId`. |
| GET | `/api/visitors/{visitor_id}` | ID -> visitante | 200 | `VIEW_VISITORS`; 404; contacto enmascarado salvo permiso. |
| POST | `/api/visitors` | `VisitorCreate` -> visitante | 201 | `CREATE_VISITOR`; normaliza identificación, valida tipo/unicidad y audita. |
| PATCH | `/api/visitors/{visitor_id}` | `VisitorUpdate` -> visitante | 200 | `UPDATE_VISITOR`; valida duplicados/tipo y audita. |
| POST | `/api/visitors/{visitor_id}/activate` | Sin body -> visitante | 200 | `UPDATE_VISITOR`; audita. |
| POST | `/api/visitors/{visitor_id}/deactivate` | Sin body -> visitante | 200 | `UPDATE_VISITOR`; audita. |

El visitante es un registro global. Python controla el permiso mediante la
sucursal actual, pero no agrega aislamiento de datos por sucursal ni `BranchId`.

### Visitas: 6 rutas

| Método | Ruta | Entrada / salida | Éxito | Permisos, aislamiento y reglas |
| --- | --- | --- | ---: | --- |
| GET | `/api/visits` | `page`, `page_size<=100`, `status?`, `visitor_id?`, `reason_id?`, `date_from?`, `date_to?`, `search<=100` -> página | 200 | `VIEW_VISITS`; scope branch resuelto; rango `[from,to)`; estados solo ACTIVE/COMPLETED/CANCELLED. |
| GET | `/api/visits/{visit_id}` | ID -> visita | 200 | `VIEW_VISITS`; la sucursal del contexto forma parte de la consulta; 404 si es externa/inexistente. |
| POST | `/api/visits` | `VisitCreate` -> visita | 201 | `CREATE_VISIT`; branch/actor del servidor, visitor/reason activos; audita. |
| PATCH | `/api/visits/{visit_id}` | `VisitUpdate` -> visita | 200 | `UPDATE_VISIT`; solo ACTIVE; audita. |
| POST | `/api/visits/{visit_id}/complete` | `VisitCompleteRequest` -> visita | 200 | `UPDATE_VISIT`; solo ACTIVE; `exit_at>=entry_at`; audita. |
| POST | `/api/visits/{visit_id}/cancel` | `VisitCancelRequest` -> visita | 200 | `UPDATE_VISIT`; solo ACTIVE; motivo obligatorio; audita. |

### Auditoría: 1 ruta

| Método | Ruta              | Entrada / salida                                                             | Éxito | Seguridad                                                             |
| ------ | ----------------- | ---------------------------------------------------------------------------- | ----: | --------------------------------------------------------------------- |
| GET    | `/api/audit-logs` | `page=1`, `page_size<=100`, actor/action/type/entity/branch/fechas -> página | 200   | `VIEW_AUDIT_LOGS` global; redacción de datos sensibles; solo lectura. |

### Dashboard: 4 rutas

| Método | Ruta | Entrada / salida | Seguridad |
| --- | --- | --- | --- |
| GET | `/api/dashboard/summary` | `date_from?`, `date_to?` -> totales | `VIEW_GLOBAL_REPORTS` global o `VIEW_REPORTS` en branch actual. |
| GET | `/api/dashboard/visits-by-day` | Fechas -> serie diaria UTC | Igual; agregación SQL-first. |
| GET | `/api/dashboard/visits-by-status` | Fechas -> distribución | Igual; estados reales. |
| GET | `/api/dashboard/visits-by-reason` | Fechas -> distribución | Igual; motivos reales. |

### Reportes: 2 rutas

| Método | Ruta | Entrada / salida | Seguridad |
| --- | --- | --- | --- |
| GET | `/api/reports/visits` | `page`, `page_size<=100`, fechas, status, reason, visitor, registered_by, branch, search -> detalle | Global `VIEW_GLOBAL_REPORTS` o branch `VIEW_REPORTS`; branch solicitado debe coincidir; 404 para referencias inexistentes. |
| GET | `/api/reports/visits/summary` | `group_by` obligatorio (`status`, `reason`, `registered_by`, `branch`) y filtros -> grupos | Group by branch solo global; mismos filtros y permisos. |

## 3. Inventario .NET actual

Rutas implementadas:

- `GET /`.
- `GET /api/health`.
- `POST /api/auth/login`.
- `GET /api/auth/me`.

No existen todavía controladores .NET para permisos diagnósticos, catálogos,
usuarios, visitantes, visitas, auditoría, dashboard, reportes ni
`/api/health/db`.

## 4. Matriz Application / Infrastructure

| Módulo | Application | Infrastructure | Clasificación para API |
| --- | --- | --- | --- |
| Auth login/me | `AuthenticationService`, DTOs, `ICurrentUser`, puertos de auth | `SqlUserRepository`, Argon2, JWT, middleware | **LISTA**, ya expuesto. |
| Auth permissions | `PermissionService`, `IPermissionEvaluator` | `SqlAuthorizationRepository` | **PARCIAL**: falta contrato DTO/controlador específico; el servicio sí permite consulta. |
| Catálogos | `CatalogService`, `ICatalogReader` | `SqlCatalogRepository` | **LISTA** a nivel de caso de uso; falta API. |
| Usuarios | `UserManagementService`, `IUserRepository`, `IRoleRepository`, asignaciones | `SqlUserRepository`, `SqlRoleRepository`, `SqlUserBranchAssignmentRepository`, `SqlCatalogRepository` | **LISTA** a nivel de Application/Infrastructure; falta API. |
| Visitantes | `VisitorManagementService`, DTOs y `IVisitorRepository` | `SqlVisitorRepository`, `SqlVisitorTypeRepository` | **LISTA** a nivel de contratos; falta API. |
| Visitas | `VisitManagementService`, `IVisitRepository`, `IVisitReferenceReader` | `SqlVisitRepository` | **LISTA** a nivel de contratos; falta API. Reconstrucción usa métodos Domain públicos. |
| Auditoría | `AuditQueryService`, `AuditService`, `IAuditReader`/`IAuditWriter` | `SqlAuditReader`/`SqlAuditWriter` | **LISTA** a nivel de contratos; falta API de consulta. |
| Dashboard | `DashboardService`, `IDashboardReader` | `SqlDashboardRepository` | **LISTA** a nivel de contratos; falta API. |
| Reportes | `VisitReportService`, `IVisitReportReader` | `SqlVisitReportRepository` | **LISTA** a nivel de contratos; falta API. |
| Health DB | No hay contrato Application de health DB | No hay adaptador API dedicado | **PARCIAL**: Python ejecuta `SELECT 1`; .NET no debe añadirlo hasta definir contrato/health check aprobado. |

### Discrepancias relevantes

1. La superficie API de negocio no existe aún en .NET aunque los casos de uso y
   repositorios estén presentes.
2. El endpoint Python `/api/auth/permissions/{permission_code}` no tiene
   DTO/caso de uso API dedicado; `PermissionService` sí existe. Clasificar como
   parcial, no inventar una respuesta antes de revisar el contrato Python
   completo.
3. Python tiene `/api/health/db`, que ejecuta una consulta real; .NET no tiene
   contrato de health de persistencia. No debe añadirse como atajo durante esta
   auditoría.
4. Python devuelve 503 para SQLAlchemy durante login; .NET ya clasifica errores
   concretos de `SqlClient`/timeout en 503, pero los códigos reales del motor no
   se han probado contra SQL Server.
5. En usuarios, Python puede requerir una comprobación global adicional para
   asignación inicial; el servicio .NET conserva esa regla, pero la equivalencia
   HTTP aún no está probada.
6. La serialización de fechas y tipos debe verificarse con pruebas de API cuando
   se implementen controladores; la infraestructura usa `DATETIME2` como UTC por
   convención.

## 5. Auditoría de seguridad

- `PermissionService` implementa `DENY > ALLOW > RolePermission` después de
  comprobar usuario activo, vigencia y scope.
- `GLOBAL` no acepta `branch_id`; `BRANCH` exige la sucursal vigente resuelta
  por `BranchAccessService`.
- `ICurrentUser` obtiene identidad del JWT validado; no del body/query.
- Visitas filtra `v.branch_id` directamente en SQL tanto en detalle como en búsqueda.
- Visitantes no tienen `BranchId` y el repositorio no lo inventa; el permiso se
  evalúa en el contexto branch.
- Transferencia Application abre el scope antes de leer; la lectura protegida es
  fuente de conflicto, cierre, inserción y auditoría. Infrastructure usa
  `UPDLOCK,HOLDLOCK`; la semántica real sigue sin certificación SQL Server.
- Auditoría expone inserción y lectura, no update/delete. Redacta secretos,
  contraseñas, hashes, tokens y authorization.
- Riesgo pendiente: los controladores futuros deben pasar `AuditContext` desde
  HTTP sin aceptar headers como identidad ni registrar `Authorization`.
- Riesgo pendiente: los dobles no certifican índices filtrados, collation,
  bloqueos de rango, planes ni rollback real.

## 6. Funcionalidades fuera de alcance

No se encontraron rutas Python para citas/pre-registro, carnets, etiquetas,
escaneo, pisos, gerencias, departamentos, equipos, duración estimada, `PENDING`,
JCE, Entra, emails automáticos, refresh/logout/revocación, recuperación de
contraseñas, exportaciones, notificaciones funcionales ni administración de
permisos por API. No deben incorporarse.

## 7. Plan de subfases siguientes

### 5C.1 - Catálogos

1. Endpoints Python: `/branches`, `/branch-types`, `/visitor-types`,
   `/visit-reasons`, `/roles`.
2. .NET pendientes: cinco controladores GET.
3. Application: `CatalogService`, `ICatalogReader`, `BranchAccessService`, `PermissionService`.
4. Infrastructure: `SqlCatalogRepository` y mapeos.
5. Cambios: controladores API, registro de servicios, pruebas HTTP; no Domain/SQL.
6. Permisos: los definidos por `catalogs.py`.
7. Pruebas: scopes global/branch, activos/inactivos, `include_inactive`,
   snake_case y 401/403.
8. Riesgos: no añadir escritura; confirmar respuestas DTO de catálogo.
9. Aceptación: cinco rutas con filtros y permisos equivalentes, sin SQL Server real.

### 5C.2 - Usuarios, roles y asignaciones

1. Endpoints Python: diez rutas `/users`.
2. .NET pendientes: controladores de usuarios y asignaciones.
3. Application: `UserManagementService`, DTOs, roles y asignaciones.
4. Infrastructure: `SqlUserRepository`, `SqlRoleRepository`,
   `SqlUserBranchAssignmentRepository`, branch repository.
5. Cambios: controladores, mapeo HTTP y pruebas de servicio/API.
6. Permisos: `MANAGE_USERS`, `ASSIGN_USER_BRANCH`, `MOVE_USER_BRANCH`.
7. Pruebas: validaciones, auditoría, unicidad, aislamiento, transferencia y errores.
8. Riesgos: no certificar concurrencia sin SQL Server; mantener scope único.
9. Aceptación: respuestas y códigos Python equivalentes y ninguna identidad
   derivada del request.

### 5C.3 - Visitantes

1. Endpoints Python: seis rutas `/visitors`.
2. .NET pendientes: controladores.
3. Application: `VisitorManagementService`, DTOs y validadores.
4. Infrastructure: `SqlVisitorRepository`, `SqlVisitorTypeRepository`.
5. Cambios: controladores y pruebas HTTP.
6. Permisos: `VIEW_VISITORS`, `CREATE_VISITOR`, `UPDATE_VISITOR`, `VIEW_VISITOR_CONTACT`.
7. Pruebas: privacidad contacto, identificación, duplicados, tipo, activación.
8. Riesgos: no agregar BranchId; confirmar normalización histórica.
9. Aceptación: seis rutas, contacto enmascarado por defecto y sin aislamiento inventado.

### 5C.4 - Visitas

1. Endpoints Python: seis rutas `/visits`.
2. .NET pendientes: controladores.
3. Application: `VisitManagementService`, DTOs y Domain transitions.
4. Infrastructure: `SqlVisitRepository`, referencias y filtros branch.
5. Cambios: controladores, `AuditContext`, pruebas HTTP.
6. Permisos: `VIEW_VISITS`, `CREATE_VISIT`, `UPDATE_VISIT`.
7. Pruebas: branch isolation, estados, fechas, referencias, auditoría y errores.
8. Riesgos: validar DTOs/navegaciones y no certificar persistencia sin SQL Server.
9. Aceptación: seis rutas con branch resuelto por identidad y transiciones Domain.

### 5C.5 - Auditoría

1. Endpoint Python: `/audit-logs`.
2. .NET pendiente: controlador GET.
3. Application: `AuditQueryService`, `IAuditReader`, redacción.
4. Infrastructure: `SqlAuditReader`.
5. Cambios: controlador y pruebas de filtros/paginación.
6. Permiso: `VIEW_AUDIT_LOGS` global.
7. Pruebas: redacción, 401/403, fechas `[from,to)`, orden y límite.
8. Riesgos: no agregar mutation endpoints.
9. Aceptación: respuesta equivalente y append-only preservado.

### 5C.6 - Dashboard y reportes

1. Endpoints Python: cuatro dashboard y dos reports.
2. .NET pendientes: controladores GET.
3. Application: `DashboardService`, `VisitReportService`, DTOs.
4. Infrastructure: `SqlDashboardRepository`, `SqlVisitReportRepository`.
5. Cambios: controladores, binding de query y pruebas.
6. Permisos: `VIEW_GLOBAL_REPORTS`, `VIEW_REPORTS`.
7. Pruebas: scope global/branch, fechas UTC, agrupaciones, paginación, branch solicitado.
8. Riesgos: agregados y tipos CLR no certificados contra SQL Server.
9. Aceptación: seis rutas, sin exportaciones y sin datos de contacto indebidos.

Orden recomendado: 5C.1, 5C.2, 5C.3, 5C.4, 5C.5 y 5C.6. Catálogos son
referencias de usuarios/visitantes/visitas; usuarios/asignaciones establecen el
contexto branch; visitas depende de visitantes y motivos; auditoría y reportes
pueden cerrarse después de estabilizar las respuestas de negocio.

## 8. Resultado y limitaciones

**Resultado:** auditoría GO para continuar con revisión/autorización de 5C.1; no
implica que los endpoints de negocio estén implementados.

- Rutas Python: **40**.
- Rutas .NET actuales: **4**.
- Contratos Application/Infrastructure de negocio: mayoritariamente disponibles.
- Bloqueos: ausencia de controladores, health DB sin contrato, permiso
  diagnóstico parcial y falta de certificación SQL Server.
- Código funcional modificado durante esta auditoría: ninguno.
- SQL Server utilizado: no.
- Migraciones/scripts ejecutados: no.
- Cambios locales previos: conservados íntegramente.
- Fase 5C.1: no iniciada.

## 9. Actualización de cobertura posterior a Fase 5C.0

Este apartado conserva la fotografía de auditoría de §8 como estado histórico de
2026-11-11. Tras las subfases posteriores, la cobertura HTTP observada en el
código es:

- Python: **40 rutas** (39 `/api` + raíz).
- .NET: **25 rutas** (24 `/api` + raíz): autenticación 2, catálogos 5,
  usuarios/asignaciones 10, visitantes 6, health 1 y raíz 1.
- Pendientes nominales: **15 rutas**: diagnóstico auth permissions 1, health DB
  1, visitas 6, auditoría de consulta 1, dashboard 4 y reportes 2.

Fase 5C.1 implementó cinco consultas de catálogos; Fase 5C.2 implementó diez
operaciones de usuarios/asignaciones; Fase 5C.3 implementó las seis operaciones
de visitantes. La existencia de rutas no certifica compatibilidad de datos ni
persistencia real.

Fase 5C.3 recibió **GO offline condicional**. Su detalle, privacidad,
normalización, pruebas y diferencias deliberadas con Python están en
`phase-5c3-visitors.md`. SQL Server no fue utilizado; las pruebas siguen siendo
offline.

## 10. Actualización de cobertura posterior a Fase 5C.4 HTTP

Este apartado actualiza la fotografía histórica de §9 sin eliminarla. La
reanudación autorizada de Fase 5C.4 añadió exclusivamente las seis rutas de
visitas:

| Método | Ruta .NET | Permiso | Application |
| --- | --- | --- | --- |
| GET | `/api/visits` | `VIEW_VISITS` BRANCH | `VisitManagementService.SearchAsync` |
| GET | `/api/visits/{visit_id}` | `VIEW_VISITS` BRANCH | `VisitManagementService.GetAsync` |
| POST | `/api/visits` | `CREATE_VISIT` BRANCH | `VisitManagementService.CreateAsync` |
| PATCH | `/api/visits/{visit_id}` | `UPDATE_VISIT` BRANCH | `VisitManagementService.UpdateAsync` |
| POST | `/api/visits/{visit_id}/complete` | `UPDATE_VISIT` BRANCH | `VisitManagementService.CompleteAsync` |
| POST | `/api/visits/{visit_id}/cancel` | `UPDATE_VISIT` BRANCH | `VisitManagementService.CancelAsync` |

Conteo comprobado contra `EndpointDataSource`, no inferido únicamente de
archivos: Python **40**; .NET **31**; pendientes **9**: diagnóstico auth
permissions (1), health DB (1), auditoría de consulta (1), dashboard (4),
reportes (2). Los paths `visit_id` siguen el contrato Python; filtros de lista
no aceptan branch como forma de ampliar el scope.

La superficie incluye JWT/ActiveUser existente, DTO HTTP estricto snake_case,
PATCH con presencia diferenciada, Swagger, aislamiento de branch y pruebas
reales de pipeline con `WebApplicationFactory`; el informe completo está en
`phase-5c4-visits.md`. Se ejecutaron 171 pruebas finales (171 aprobadas, 0
fallidas, 0 omitidas), build correcto y auditoría NuGet sin vulnerabilidades
reportadas. No se conectó SQL Server ni se ejecutaron scripts/migraciones; la
concurrencia SQL Server sigue sin certificación. Fase 5C.5 no iniciada.

## 11. Cobertura posterior a Fase 5C.5

La API .NET añade `GET /api/audit-logs` con `VIEW_AUDIT_LOGS` GLOBAL. El
contrato, la redacción del historial y los límites de la validación offline se
detallan en [Consulta de auditoría](phase-5c5-audit-logs.md).

Cobertura HTTP de paridad: **32 de 40 rutas**. Quedan cuatro rutas de dashboard,
dos de reportes, una de health DB y una de diagnóstico de permisos.

## 12. Cobertura posterior a Fase 5C.6

La API .NET añade cuatro rutas de dashboard y dos de reportes. Los contratos y
la validación offline se documentan en
[Dashboard y reportes](phase-5c6-dashboard-reports.md).

Cobertura HTTP de paridad: **38 de 40 rutas**. Quedan health DB y diagnóstico de
permisos para la fase 5C.7.

## 13. Cobertura posterior a Fase 5C.7

La API .NET añade `GET /api/health/db` y
`GET /api/auth/permissions/{permission_code}`. El contrato y sus pruebas se
detallan en
[Salud de base de datos y consulta de permisos](phase-5c7-health-permissions.md).

Cobertura de rutas: **40 de 40**. La revisión integral de paridad de contratos
corresponde a 5C.8 y la validación contra SQL Server real a 4C.

## 14. Auditoría posterior a Fase 5C.8

Coinciden las **40 operaciones** por método, ruta y nombres de parámetros. Se
corrigieron la comprobación del `branch_id` en visitas y visitantes y
diferencias de OpenAPI. El [informe de paridad HTTP](phase-5c8-http-parity.md)
recoge la revisión por módulo y los puntos pendientes para la certificación en
4C.
