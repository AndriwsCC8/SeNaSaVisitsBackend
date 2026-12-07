# Contrato y estado actual del backend SeNaSa Visits

Este documento describe el backend .NET. El frontend React/Vite está en un
repositorio separado.

## Estado verificado

- API ASP.NET Core con autenticación JWT, permisos, aislamiento por sucursal,
  administración de usuarios, visitantes, visitas, auditoría, dashboard y
  reportes.
- Persistencia SQL Server mediante ADO.NET. El migrador .NET verifica el esquema
  y adopta bases con el historial retirado.
- Los catálogos de sucursales, tipos de sucursal, tipos de visitante, motivos y
  roles tienen endpoints de solo lectura (ver "API de catálogos"); se
  inicializan con los comandos manuales descritos abajo.
- La base revisada no tenía usuarios, asignaciones de rol, sucursales ni
  catálogos operativos. Sin una inicialización aprobada no es posible completar
  login o flujos de negocio con datos reales.
- Los flujos principales de React se verificaron con una instancia SQL Server aislada.

## Organización del código

- `dotnet/src/SeNaSaVisits.API`: rutas HTTP, autenticación, middleware y serialización.
- `dotnet/src/SeNaSaVisits.Domain` y `SeNaSaVisits.Application`: entidades,
  contratos y casos de uso.
- `dotnet/src/SeNaSaVisits.Infrastructure`: persistencia SQL Server, JWT y Argon2.
- `dotnet/src/SeNaSaVisits.Migrations`: migraciones y aprovisionamiento inicial.
- `dotnet/tests`: pruebas .NET.

## Contrato de autenticación

### Login

`POST /api/auth/login` recibe JSON (no `application/x-www-form-urlencoded`):

```json
{"username":"usuario","password":"contraseña"}
```

Con credenciales válidas devuelve `access_token`, `token_type: "bearer"` y
`user` con `id`, `username`, `first_name`, `last_name`, `role` y `branch`. El
token es de acceso y actualmente dura 30 minutos. No existen endpoints de
refresh ni logout.

Errores: `401` para credenciales inválidas; `503` cuando la base de datos no
está disponible. El hash de contraseña nunca forma parte de la respuesta.

Las demás rutas protegidas usan `Authorization: Bearer <access_token>`. OpenAPI
presenta esquema HTTP Bearer y el body JSON del login. `GET /api/auth/me`
devuelve el mismo contrato de identidad. `branch` solo se devuelve cuando hay
exactamente una asignación vigente a una sucursal activa; si no existe
exactamente una, es `null`.

`GET /api/auth/permissions/{permission_code}` es un diagnóstico, no una
concesión. Para permiso `BRANCH`, enviar `branch_id` de la asignación actual;
para un permiso `GLOBAL`, omitirlo.

## Contrato de autorización y sucursal

- El evaluador de permisos globales usa la identidad autenticada. Los filtros de
  consulta se aplican después de autorizar.
- Las operaciones con permiso `BRANCH` resuelven la única asignación vigente en
  el servidor y comprueban el permiso para esa sucursal. Un `branch_id` opcional
  en estas dependencias solo verifica que coincida con la sucursal autorizada:
  nunca otorga acceso.
- Si falta una asignación vigente, la sucursal está inactiva, hay asignaciones
  actuales ambiguas o no existe permiso efectivo, se deniega la operación.
- Precedencia de reglas: `DENY` explícito > `ALLOW` explícito > permiso de rol
  (`RolePermission`) > denegar.
- Visitantes son perfiles globales sin `BranchId`, aunque sus operaciones
  requieren contexto y permisos de sucursal; sus resultados no se particionan
  por sucursal.
- Permisos `GLOBAL` (usuarios, auditoría, `VIEW_GLOBAL_REPORTS`) no usan
  sucursal. En rutas globales de usuarios y auditoría, `branch_id` es un filtro
  de búsqueda y no altera la evaluación del permiso.
- En reportes, un usuario con alcance de sucursal que envía otro `branch_id`
  recibe `403`.

## Rutas funcionales

| Área | Rutas |
| --- | --- |
| Salud | `GET /api/health`, `GET /api/health/db` |
| Autenticación | `POST /api/auth/login`, `GET /api/auth/me`, `GET /api/auth/permissions/{permission_code}` |
| Usuarios | `GET/POST /api/users`, `GET/PATCH /api/users/{user_id}`, activar/desactivar, roles, asignaciones y transferencias |
| Visitantes | `GET/POST /api/visitors`, `GET/PATCH /api/visitors/{visitor_id}`, activar/desactivar |
| Visitas | `GET/POST /api/visits`, `GET/PATCH /api/visits/{visit_id}`, completar y cancelar |
| Dashboard | `GET /api/dashboard/summary`, `visits-by-day`, `visits-by-status`, `visits-by-reason` |
| Reportes | `GET /api/reports/visits`, `GET /api/reports/visits/summary` |
| Auditoría | `GET /api/audit-logs` |

Swagger UI y el JSON de OpenAPI se publican en desarrollo en `/swagger` y `/swagger/v1/swagger.json`.

Reglas relevantes:

- Crear visita requiere `visitor_id` y `reason_id`; el backend deriva sucursal y
  usuario registrador del contexto autenticado.
- Las respuestas de visitantes y visitas enmascaran la identificación.
  `IdentificationNormalized` nunca se expone. Ver "Privacidad de visitantes"
  abajo para teléfono y correo.
- Filtros de intervalo en visitas, dashboard, reportes y auditoría: `date_from`
  inclusivo y `date_to` exclusivo; un rango vacío o invertido
  (`date_to <= date_from`) responde `422`. Ver "Fechas y timestamps".
- No hay endpoints de escritura de catálogos ni `GET /api/permissions`; los
  catálogos se leen en `/api/branches`, `/api/branch-types`,
  `/api/visitor-types`, `/api/visit-reasons` y `/api/roles`.
- Los errores funcionales y el `422` del binding usan un texto en `detail`.
  Consulta el [contrato HTTP](api-contract.md) para los códigos aplicables.

## CORS

`Cors:AllowedOrigins` es una lista con coincidencia exacta de origen. Desarrollo
incluye el frontend en `http://localhost:8443`. En otro ambiente configura los
orígenes explícitamente, por ejemplo con `Cors__AllowedOrigins__0`. La API usa
Bearer en la cabecera de autorización.

Métodos admitidos: GET, POST, PUT, PATCH, DELETE y OPTIONS. Headers admitidos:
Authorization y Content-Type.

## Tokens, 401 y 403

- El token de acceso dura `Jwt:AccessTokenExpireMinutes` (30 por defecto). Al
  expirar, el cliente debe repetir el login.
- `401` (con `WWW-Authenticate: Bearer`): token ausente, malformado, expirado,
  de usuario inexistente o inactivo.
- `403`: identidad válida sin permiso efectivo, sin sucursal vigente, o con
  `branch_id` distinto a su sucursal autorizada.
- `409`: conflicto de estado (duplicados, transiciones de visita no permitidas,
  solapamiento de asignaciones).
- La indisponibilidad de persistencia reconocida devuelve `503`. Otros fallos
  internos devuelven `500` con un mensaje genérico.
- En Swagger (`/swagger`), ejecutar `POST /api/auth/login`, copiar
  `access_token` y pegar el token en **Authorize**.

## Fechas y timestamps

- SQL Server almacena fechas UTC sin zona. Las respuestas serializan todos los
  timestamps como ISO 8601 UTC con sufijo `Z` (ej. `2026-09-01T14:30:00Z`).
- Parámetros de entrada: un valor con zona (`-04:00`, `Z`) se convierte una vez
  a UTC; un valor sin zona se interpreta como UTC.
- `date_from` es inclusivo y `date_to` exclusivo en visitas, dashboard, reportes
  y auditoría. **Cambio de compatibilidad:** `GET /api/audit-logs` antes trataba
  `date_to` como inclusivo. Para incluir todo un día local, enviar como
  `date_to` el inicio del día siguiente.
- Frontend: la zona operativa es `America/Santo_Domingo` (UTC-4, sin horario de
  verano). Parsear el `Z` como UTC y mostrar con
  `Intl.DateTimeFormat(..., { timeZone: 'America/Santo_Domingo' })`. Para
  filtrar el día local D, enviar `date_from` = medianoche local de D convertida
  a UTC (D 04:00Z) y `date_to` = medianoche local de D+1 convertida a UTC.

## Privacidad de visitantes

Campos de `VisitorResponse`: `identification` (enmascarada), `first_name`,
`last_name`, `phone`, `email`, `contact_masked`, `company`, `visitor_type`,
`is_active`, `created_at`, `updated_at`.

**Política vigente:** teléfono y correo se devuelven completos solo con el
permiso `VIEW_VISITOR_CONTACT` (ámbito BRANCH, evaluado en la sucursal vigente
del usuario). `VIEW_VISITORS`, `CREATE_VISITOR` y `UPDATE_VISITOR` no lo
implican. Sin él, el teléfono se muestra como `***` + 2 últimos dígitos, el
correo como `primera-letra***@dominio` y `contact_masked` es `true`; aplica a
listado, detalle y a las respuestas de crear, actualizar, activar y desactivar.
Visitas, reportes y auditoría no contienen estos campos. Por defecto lo reciben
solo `SUPER_ADMIN` y `ADMIN`; si `RECEPTIONIST` debe verlo es una decisión
institucional pendiente (se concede con una asignación de rol, no por código).
Contrato completo: [api-contract.md](api-contract.md).

## Inicialización segura de primera instalación

Usa
[los comandos de inicialización .NET](../dotnet/docs/initial-provisioning.md)
para aplicar el esquema, cargar el catálogo de autorización, importar los datos
institucionales y crear al primer administrador. Son operaciones manuales en la
base autorizada. Las operaciones de escritura se revierten ante cualquier error.

**Por qué no se pueden asignar permisos a roles antes del administrador:**
`RolePermission.assigned_by_user_id` es obligatorio y referencia a un usuario, y
el esquema no se modifica en esta fase. Por eso el paso 2 solo crea `Role` y
`Permission`, y el paso 4 crea los `RolePermission` (asignados por el propio
primer administrador).

### `seed-authorization`

Crea los roles y permisos faltantes del catálogo integrado. Es idempotente. Si
un rol o permiso ya existe inactivo, o un permiso con ámbito distinto, aborta
sin escribir nada.

### `load-reference-data`

Entrada: JSON con las secciones `branch_types`, `branches` (con
`branch_type_code`), `visitor_types` y `visit_reasons`; cada elemento lleva
`code` (A-Z, 0-9, `-`, `_`) y `name`, y opcionalmente `description` (en
sucursales: `region`, `address`, `phone`). No se aceptan campos desconocidos,
códigos duplicados ni referencias a tipos de sucursal inexistentes. Plantilla:
[examples/reference-data.example.json](examples/reference-data.example.json),
con códigos `EJEMPLO_*`; con `is_example` o códigos de ejemplo se rechaza
`--apply`.

- `--validate-only`: valida el archivo sin abrir la base.
- `--dry-run`: compara con la base (solo lectura) e informa qué se crearía.
- `--apply`: inserta lo que falta. Un registro existente idéntico se deja igual;
  uno existente con datos distintos o inactivo es un **conflicto**: se informa y
  se aborta toda la carga. No existe política de sobrescritura.

El archivo oficial lo debe entregar y aprobar la institución (tipos de sucursal,
sucursales, tipos de visitante y motivos). No se incluyen datos reales en este
repositorio, y el archivo oficial debe guardarse fuera del control de versiones
salvo decisión institucional.

### `bootstrap-first-admin`

Requisitos previos: catálogo de autorización completo y la sucursal indicada
existente y activa. Comportamiento:

1. exige `--confirm-initialization`; la contraseña solo se solicita por
   `getpass` (mínimo 12 caracteres, minúscula, mayúscula y número), se almacena
   con Argon2 y nunca se registra ni se imprime;
2. si no existen usuarios, crea el usuario, el rol `SUPER_ADMIN` activo, la
   asignación vigente a la sucursal y los `RolePermission` aprobados;
3. verifica con `PermissionService` (el mismo evaluador de la API) que el
   administrador obtiene **todos** los permisos del catálogo: los `GLOBAL` sin
   sucursal y los `BRANCH` en su sucursal; si falta alguno, revierte;
4. si el usuario indicado ya existe y está correctamente configurado, no cambia
   nada (idempotente);
5. aborta, sin modificar privilegios, ante usuarios existentes con otro nombre,
   configuración parcial (rol inactivo, asignación distinta o faltante, permisos
   faltantes), catálogo incompleto o sucursal inexistente/inactiva. No promueve
   usuarios existentes.

`SUPER_ADMIN` requiere permisos efectivos. Los permisos `BRANCH` también exigen
una asignación vigente a una sucursal activa. Para agregar concesiones aprobadas
tras ampliar el catálogo, ejecuta `seed-authorization` y luego
`sync-role-permissions --assigned-by-user-id <id>`. La sincronización conserva
las concesiones existentes.

## API de catálogos

Solo lectura, sin paginación (catálogos acotados), ordenados por nombre y
devueltos como listas. Por defecto solo registros activos;
`include_inactive=true` incluye inactivos y exige el permiso de administración
**propio de cada catálogo** (ningún otro lo sustituye): sucursales y tipos de
sucursal `MANAGE_BRANCHES`, tipos de visitante `MANAGE_VISITOR_TYPES`, motivos
de visita `MANAGE_VISIT_REASONS` (todos GLOBAL; sin él, 403). Roles no tiene
opción de inactivos. Las visitas históricas no se filtran por el estado del
catálogo asociado. Un `branch_id` enviado por el cliente se ignora: el alcance
siempre se resuelve en el servidor. Errores documentados: 401, 403 y 422
(parámetro inválido). Esquemas completos en [api-contract.md](api-contract.md).

| Ruta | Pantallas | Acceso | Campos |
| --- | --- | --- | --- |
| `GET /api/branches` | Asignación/traslado de usuarios, filtros de reportes y auditoría, formularios | Global: `MANAGE_BRANCHES`, `MANAGE_USERS`, `ASSIGN_USER_BRANCH`, `MOVE_USER_BRANCH`, `VIEW_GLOBAL_REPORTS` o `VIEW_AUDIT_LOGS` ven todas las activas. Sucursal: `VIEW_VISITS`, `CREATE_VISIT`, `UPDATE_VISIT`, `VIEW_VISITORS` o `VIEW_REPORTS` ven solo su sucursal vigente. `include_inactive` requiere `MANAGE_BRANCHES` | `id`, `code`, `name`, `branch_type_id`, `is_active` |
| `GET /api/branch-types` | Administración de sucursales | `MANAGE_BRANCHES` | `id`, `code`, `name`, `is_active` |
| `GET /api/visitor-types` | Formulario de visitantes | Sucursal: `VIEW_VISITORS`, `CREATE_VISITOR`, `UPDATE_VISITOR`, `VIEW_VISITS` o `CREATE_VISIT`; global: `MANAGE_VISITOR_TYPES` | `id`, `code`, `name`, `is_active` |
| `GET /api/visit-reasons` | Formulario de visitas y filtros de reportes | Sucursal: `VIEW_VISITS`, `CREATE_VISIT`, `UPDATE_VISIT` o `VIEW_REPORTS`; global: `VIEW_GLOBAL_REPORTS` o `MANAGE_VISIT_REASONS` | `id`, `code`, `name`, `is_active` |
| `GET /api/roles` | Creación de usuarios (`role_code`) | `MANAGE_USERS`; solo roles activos | `id`, `code`, `name` |

Un usuario sin permiso relevante, o con permisos de sucursal pero sin asignación
vigente, recibe 403. `GET /api/permissions` no se implementó: ningún flujo de
administración actual lo necesita (no hay gestión de permisos por la API).

## Desarrollo y comprobaciones

- Configuración de desarrollo y ejecución: [README](../README.md). Mantén los
  secretos fuera de Git.
- Pruebas: `dotnet test dotnet/SeNaSaVisits.sln`.
- Estado de esquema:
  `dotnet run --project .\dotnet\src\SeNaSaVisits.Migrations -- status`.
  Consulta la
  [guía de migraciones .NET](../dotnet/docs/sql-server-migrations.md).
- En desarrollo: Swagger UI en `/swagger` y OpenAPI JSON en `/swagger/v1/swagger.json`.
