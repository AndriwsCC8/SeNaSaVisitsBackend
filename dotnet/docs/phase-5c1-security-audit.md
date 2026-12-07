# Auditoría de seguridad Fase 5C.1

**Proyecto:** SeNaSaVisits  
**Fecha:** 2026-11-11  
**Tipo:** auditoría y corrección HTTP controlada

## Resultado

**GO offline tras corrección controlada.** La lógica de autorización en
`CatalogService` es equivalente a Python. La discrepancia HTTP detectada en el
nombre del query parameter `include_inactive` fue corregida en
`CatalogController`.

Python utiliza `include_inactive`; `CatalogController` mantiene la variable C#
`includeInactive` pero ahora declara el alias HTTP explícito `include_inactive`.
Así `true`, `false` y el valor omitido llegan correctamente al servicio.

La corrección se limitó a `CatalogController.cs`, `CatalogControllerTests.cs` y
esta documentación.

## Matriz de autorización

| Operación | Permisos Python | Permisos .NET | Asignación ausente/vencida | `include_inactive` | Alcance | Resultado |
| --- | --- | --- | --- | --- | --- | --- |
| `GET /api/branches` | Global: `MANAGE_BRANCHES`, `MANAGE_USERS`, `ASSIGN_USER_BRANCH`, `MOVE_USER_BRANCH`, `VIEW_GLOBAL_REPORTS`, `VIEW_AUDIT_LOGS`. Branch: `VIEW_VISITS`, `CREATE_VISIT`, `UPDATE_VISIT`, `VIEW_VISITORS`, `VIEW_REPORTS`. | `BranchGlobalPermissions` y `BranchLocalPermissions` contienen exactamente las mismas listas. | Sin permiso global, exige contexto único y activo; sin asignación o asignación vencida -> 403. | `include_inactive` enlaza correctamente y `true` exige `MANAGE_BRANCHES` global. | Global: todas las sucursales; local: solo la sucursal resuelta. | **EXACTO**. |
| `GET /api/branch-types` | Global `MANAGE_BRANCHES`; sin fallback branch. | `RequirePermission(..., null)` -> solo permiso GLOBAL `MANAGE_BRANCHES`. | No requiere asignación branch; usuario sin permiso -> 403. | `include_inactive` enlaza correctamente; la autorización conserva `MANAGE_BRANCHES`. | Todos los tipos; activos por defecto. | **EXACTO**. |
| `GET /api/visitor-types` | Global `MANAGE_VISITOR_TYPES`; branch: `VIEW_VISITORS`, `CREATE_VISITOR`, `UPDATE_VISITOR`, `VIEW_VISITS`, `CREATE_VISIT`. Inactivos requieren `MANAGE_VISITOR_TYPES`. | `MANAGE_VISITOR_TYPES` global y `VisitorTypeBranchPermissions` son idénticos. | Sin global, exige contexto único/activo y permiso branch; vencida/sin asignación -> 403. | `include_inactive` enlaza correctamente y `true` exige `MANAGE_VISITOR_TYPES`. | Todos los tipos autorizados; no se filtra por branch en datos. | **EXACTO**. |
| `GET /api/visit-reasons` | Global `VIEW_GLOBAL_REPORTS` o `MANAGE_VISIT_REASONS`; branch: `VIEW_VISITS`, `CREATE_VISIT`, `UPDATE_VISIT`, `VIEW_REPORTS`. Inactivos requieren `MANAGE_VISIT_REASONS`. | `VisitReasonBranchPermissions` y alternativas globales son idénticas. | Sin global, exige contexto único y activo; sin asignación o vencida -> 403. | `include_inactive` enlaza correctamente y `true` exige `MANAGE_VISIT_REASONS`. | Todos los motivos autorizados; no se filtra por branch en datos. | **EXACTO**. |
| `GET /api/roles` | Global `MANAGE_USERS`; `RoleCatalogAccess` no tiene permisos branch. | `RequirePermission(..., null)` -> solo `MANAGE_USERS` GLOBAL. | La asignación branch no concede acceso; sin permiso -> 403. | No existe este parámetro. | Roles activos globales, orden `name,id`. | **EXACTO**. |

## Precedencia y scopes

`PermissionService.HasPermissionAsync` aplica correctamente:

1. Usuario activo y permiso activo.
2. Scope GLOBAL: rechaza cualquier `branchId` no nulo.
3. Scope BRANCH: exige `branchId`, sucursal activa y contexto vigente coincidente.
4. Grants directos vigentes con scope exacto.
5. `DENY` prevalece sobre `ALLOW`.
6. `ALLOW` prevalece sobre grant de rol.
7. Grant de rol solo se consulta si no existe decisión directa aplicable.

Una llamada con `branchId = null` **no interpreta un permiso BRANCH como
GLOBAL**: el permiso BRANCH devuelve `false`. Esto coincide con Python.

`BranchAccessService` devuelve contexto solo cuando existe exactamente una
asignación efectiva, vigente y con sucursal activa. Sin asignación, con
asignación vencida o con duplicidad efectiva, el acceso branch termina en 403 en
`CatalogService`.

## Comparación de archivos

- Python autorización: `app/api/dependencies/catalogs.py`,
  `app/api/dependencies/permissions.py`,
  `app/application/services/authorization.py`,
  `app/application/services/catalogs.py`.
- .NET autorización:
  `dotnet/src/SeNaSaVisits.Application/Services/CatalogService.cs`,
  `PermissionService.cs`, `BranchAccessService.cs`.
- .NET HTTP: `dotnet/src/SeNaSaVisits.API/Controllers/CatalogController.cs`.
- Persistencia: `dotnet/src/SeNaSaVisits.Infrastructure/Persistence/SqlCatalogRepository.cs`.

La discrepancia estaba en `CatalogController.cs`: sus cuatro acciones con filtro
declaraban `includeInactive`, mientras Python exige el nombre
`include_inactive`.

## Corrección aplicada

Añadir alias HTTP explícito equivalente a:

```csharp
[FromQuery(Name = "include_inactive")] bool includeInactive = false
```

en branches, branch-types, visitor-types y visit-reasons. `GET /api/roles` no
fue modificado.

Las pruebas verifican el nombre HTTP real, el valor predeterminado `false` y la
permanencia de la ruta de roles sin parámetro.

## Estado y limitaciones

- No se conectó SQL Server.
- No se ejecutaron migraciones, scripts ni consultas reales.
- No se modificaron Python, frontend, Domain, Application, Infrastructure ni el
  esquema SQL Server.
- Se modificaron únicamente `CatalogController.cs`, `CatalogControllerTests.cs`
  y esta documentación.
- La auditoría confirma la precedencia y scopes mediante lectura estática; no
  certifica el estado de datos, collation, índices ni permisos reales de SQL
  Server.
- La Fase 5C.1 recibe **GO offline**. La validación del motor SQL Server real
  continúa pendiente.
