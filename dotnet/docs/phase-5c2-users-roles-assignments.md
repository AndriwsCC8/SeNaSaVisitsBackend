# Fase 5C.2 - Usuarios, roles y asignaciones

**Proyecto:** SeNaSaVisits  
**Estado:** implementada offline  
**Fecha:** 2026-11-11

## Alcance auditado

Python contiene diez rutas bajo `/api/users`. `GET /api/roles` ya pertenecía a
Fase 5C.1 y no fue duplicado ni alterado.

## Matriz de correspondencia

| Método | Ruta | Servicio .NET | Permiso | Estado |
| --- | --- | --- | --- | --- |
| GET | `/api/users` | `UserManagementService.SearchAsync` | `MANAGE_USERS` GLOBAL | EXACTO |
| GET | `/api/users/{user_id}` | `UserManagementService.GetAsync` | `MANAGE_USERS` GLOBAL | EXACTO |
| POST | `/api/users` | `UserManagementService.CreateAsync` | `MANAGE_USERS` GLOBAL; si hay `branch_id`, también `ASSIGN_USER_BRANCH` GLOBAL | EXACTO |
| PATCH | `/api/users/{user_id}` | `UserManagementService.UpdateAsync` | `MANAGE_USERS` GLOBAL | EXACTO |
| POST | `/api/users/{user_id}/activate` | `UserManagementService.SetActiveAsync` | `MANAGE_USERS` GLOBAL | EXACTO |
| POST | `/api/users/{user_id}/deactivate` | `UserManagementService.SetActiveAsync` | `MANAGE_USERS` GLOBAL | EXACTO |
| GET | `/api/users/{user_id}/assignments` | `UserManagementService.ListAssignmentsAsync` | `MANAGE_USERS` GLOBAL | EXACTO |
| POST | `/api/users/{user_id}/assignments` | `UserManagementService.AssignBranchAsync` | `ASSIGN_USER_BRANCH` GLOBAL | EXACTO |
| POST | `/api/users/{user_id}/transfer` | `UserManagementService.TransferAsync` | `MOVE_USER_BRANCH` GLOBAL | EXACTO |
| GET | `/api/users/{user_id}/roles` | `UserManagementService.ListRolesAsync` | `MANAGE_USERS` GLOBAL | EXACTO |

Todas requieren Bearer mediante `[Authorize]`. La identidad del actor procede de
`ICurrentUser.UserId`; los IDs de ruta identifican el recurso y no sustituyen al
actor autenticado.

## DTOs y parámetros

Se reutilizaron los DTOs Application existentes:

- `UserSearchRequest` con aliases HTTP `page`, `page_size`, `search`,
  `is_active`, `branch_id`, `role_code`.
- `UserCreateRequest` con `username`, `email`, `first_name`, `last_name`,
  `employee_code`, `password`, `role_code`, `branch_id`,
  `assignment_valid_from`.
- `UserUpdateRequest` con semántica `FieldUpdate` para conservar campos omitidos.
- `UserAssignmentRequest` con `branch_id`, `valid_from`, `valid_until`, `reason`.
- `UserTransferRequest` con `new_branch_id`, `effective_at`, `reason`.
- Respuestas `UserDto`, `AssignmentDto` y `RoleDto` serializadas en snake_case.

Los códigos HTTP coinciden con Python: listado/detalle/actualizaciones 200,
creación de usuario/asignación 201, y errores centralizados 401/403/404/409/422.

## Autorización y consistencia

`UserManagementService` conserva:

- `PermissionService` y precedencia `DENY > ALLOW > RolePermission`.
- Rechazo de usuario inactivo para asignación y transferencia.
- Validación de sucursal existente y activa.
- Fechas UTC, intervalos válidos y prevención de solapamientos.
- Unicidad de username, email y employee code.
- Reemplazo de roles activos sin exponer administración de permisos.

La transferencia mantiene el scope transaccional existente:

1. El runner inicia la transacción.
2. `GetHistoryForTransferAsync` lee dentro del scope con `UPDLOCK,HOLDLOCK`.
3. El historial protegido es la fuente de conflictos y `old_branch_id`.
4. Se cierra la asignación vigente.
5. Se valida solapamiento.
6. Se inserta la asignación nueva.
7. Se registra `MOVE_USER_BRANCH` con el mismo scope.
8. El runner confirma o revierte la operación completa.

La semántica de locks y concurrencia no está certificada contra SQL Server real.

## Persistencia y adaptador adicional

Se reutilizan:

- `SqlUserRepository`.
- `SqlRoleRepository`.
- `SqlUserBranchAssignmentRepository`.
- `SqlCatalogRepository` para branches.
- `SqlAuthorizationRepository` para permisos y asignaciones vigentes.
- `SqlServerTransactionRunner` y `SqlAuditWriter`.

Se detectó una incompatibilidad objetiva para `POST /api/users`: Application
requiere `IPasswordHasher`, pero Infrastructure solo tenía verificación Argon2.
Se añadió únicamente `Argon2PasswordHasher` en Infrastructure, usando la
biblioteca ya aprobada y parámetros compatibles con Python (`m=65536,t=3,p=4`).
No se modificó Application, Domain ni el esquema.

## Pruebas añadidas o reutilizadas

- Rutas exactas y `[Authorize]` del controlador.
- Aliases de query Python (`page_size`, `is_active`, `branch_id`, `role_code`).
- Compatibilidad del hasher de creación con `Argon2PasswordVerifier`.
- Pruebas Application existentes de permisos, asignaciones, transferencias,
  rollback y auditoría.
- Suite completa: **105/105 aprobadas**.

Las pruebas son offline con dobles; no certifican SQL Server, locks, índices
filtrados, collation ni rollback del motor.

## Archivos funcionales nuevos

- `dotnet/src/SeNaSaVisits.API/Controllers/UsersController.cs`.
- `dotnet/src/SeNaSaVisits.Infrastructure/Authentication/Argon2PasswordHasher.cs`.
- Pruebas de rutas de usuarios y hashing.

No se implementó ningún endpoint fuera de las diez rutas autorizadas.
`GET /api/roles` de Fase 5C.1 permaneció intacto.

## Limitaciones

No se conectó SQL Server, no se ejecutaron migraciones, seeds ni scripts. No se
modificaron Python, frontend, Domain, Application, Alembic ni el esquema SQL
Server. La equivalencia de datos reales y concurrencia queda pendiente de una
instancia de pruebas autorizada.

**Fase 5C.2:** GO offline.  
**Fase 5C.3:** no iniciada.
