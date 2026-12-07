# Fase 5C.1 - Endpoints de catálogos

**Proyecto:** SeNaSaVisits  
**Estado:** implementada offline  
**Fecha:** 2026-11-11

## Alcance

Se implementó exclusivamente la superficie de lectura de catálogos confirmada en
Python. No se añadieron CRUD, escritura, health DB, diagnóstico de permisos ni
módulos de negocio.

## Endpoints implementados

| Método | Ruta | Servicio Application | Repositorio | Permisos |
| --- | --- | --- | --- | --- |
| GET | `/api/branches?include_inactive=false` | `CatalogService.ListBranchesAsync` | `SqlCatalogRepository.ListBranchesAsync` | Acceso global por `MANAGE_BRANCHES`, `MANAGE_USERS`, `ASSIGN_USER_BRANCH`, `MOVE_USER_BRANCH`, `VIEW_GLOBAL_REPORTS` o `VIEW_AUDIT_LOGS`; o acceso branch por permisos de visitas/visitantes/reportes. Inactivos requieren `MANAGE_BRANCHES`. |
| GET | `/api/branch-types?include_inactive=false` | `CatalogService.ListBranchTypesAsync` | `SqlCatalogRepository.ListBranchTypesAsync` | `MANAGE_BRANCHES`; el servicio conserva la regla global. |
| GET | `/api/visitor-types?include_inactive=false` | `CatalogService.ListVisitorTypesAsync` | `SqlCatalogRepository.ListVisitorTypesAsync` | Global `MANAGE_VISITOR_TYPES` o permisos branch de visitantes/visitas; inactivos requieren `MANAGE_VISITOR_TYPES`. |
| GET | `/api/visit-reasons?include_inactive=false` | `CatalogService.ListVisitReasonsAsync` | `SqlCatalogRepository.ListVisitReasonsAsync` | Global `VIEW_GLOBAL_REPORTS`/`MANAGE_VISIT_REASONS` o permisos branch de visitas/reportes; inactivos requieren `MANAGE_VISIT_REASONS`. |
| GET | `/api/roles` | `CatalogService.ListRolesAsync` | `SqlCatalogRepository.ListRolesAsync` | `MANAGE_USERS`; solo activos. |

Todos los endpoints requieren autenticación Bearer mediante `[Authorize]`. La
sucursal local se obtiene de `ICurrentUser`, `BranchAccessService` y
asignaciones vigentes; ningún `branch_id` enviado por el cliente se usa como
autoridad.

## DTOs y compatibilidad

Python expone cuatro formas de respuesta:

- Branches: `id`, `code`, `name`, `branch_type_id`, `is_active`.
- Branch types, visitor types y visit reasons: `id`, `code`, `name`, `is_active`.
- Roles: `id`, `code`, `name`.

API usa `BranchCatalogResponse`, `SimpleCatalogResponse` y `RoleDto`, con
serialización global `snake_case`. No se expone `description`, región, teléfono
u otros campos no presentes en los DTOs Python.

`include_inactive` conserva el nombre, valor por defecto y semántica Python. No
hay paginación en estas rutas Python.

## Implementación

- `CatalogController` coordina únicamente HTTP y llama a `CatalogService`.
- `CatalogService` ya existente conserva autorización, scopes GLOBAL/BRANCH y
  filtros de activos.
- `SqlCatalogRepository` ya existente conserva SQL explícito, parámetros,
  ordenamiento `name,id`, manejo nullable y mapeo de BIGINT/UTC.
- Se registraron `BranchAccessService`, `PermissionService` y `CatalogService`
  en DI como scoped.

No se añadieron consultas SQL a controladores ni se modificaron contratos
Application, Domain o Infrastructure de persistencia.

## Pruebas añadidas

- Reglas Application para acceso local a branches, permisos de inactivos y `MANAGE_BRANCHES`.
- Rutas exactas y autenticación requerida en el controlador.
- Serialización de `branch_type_id` e `is_active` en snake_case.
- Resolución DI de `CatalogService` sin abrir conexiones.

Las pruebas usan dobles y no certifican ejecución del motor SQL Server.

## Operaciones omitidas

No se implementaron:

- Escritura de ningún catálogo.
- CRUD adicional no existente en Python.
- `/api/health/db`.
- `/api/auth/permissions/{permission_code}`.
- Usuarios, visitantes, visitas, auditoría, dashboard o reportes.

## Limitaciones

No se conectó SQL Server, no se ejecutaron migraciones, seeds ni scripts. Quedan
pendientes las pruebas de integración real de tipos SQL, collation, estado de
índices y comportamiento de disponibilidad de la base.

Python, frontend, Domain, Application, Alembic y el esquema SQL Server
permanecieron intactos. Todos los cambios locales previos fueron conservados.
