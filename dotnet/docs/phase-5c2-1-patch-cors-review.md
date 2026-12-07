# Fase 5C.2.1 — revisión PATCH y CORS

**Proyecto:** SeNaSaVisits  
**Estado:** corrección implementada y validada offline  
**Fecha:** 2026-12-03

## 1. Resumen ejecutivo

Se resolvió el binding del `PATCH /api/users/{user_id}` mediante un DTO
específico de API que acepta el JSON plano Python y lo convierte a
`FieldUpdate<T>` sin modificar Application. También se configuró CORS en ASP.NET
Core con orígenes externos, política cerrada por defecto, sin credenciales y con
los métodos/headers de la referencia Python.

Las pruebas pasan por el pipeline HTTP real de ASP.NET Core con
`WebApplicationFactory`/TestServer. Los repositorios de usuario y demás
dependencias persistentes se sustituyen con fakes; no hay conexiones a SQL
Server.

## 2. Línea base e inventario

- Rama: `main`.
- Commit base: `f27bcc3`.
- Antes de la subfase el árbol estaba limpio.
- Las modificaciones de esta subfase se limitaron a API, pruebas de API/proyecto
  de pruebas y documentación.
- No se modificaron Python, frontend, Domain, Application, Infrastructure,
  Alembic ni esquema SQL Server.

## 3. Contrato Python verificado

Python `UserUpdate` acepta propiedades planas opcionales:

- `email`: string o null, máximo 254.
- `first_name`: string o null, longitud 1–100 si es string.
- `last_name`: string o null, longitud 1–100 si es string.
- `employee_code`: string o null, máximo 50.
- `role_code`: string o null, máximo 50.

El handler ignora campos extra por configuración por defecto de Pydantic. El
servicio solo aplica una propiedad cuando su valor no es `None`; por ello,
omisión y null producen el mismo efecto de negocio (no modificar), aunque el DTO
de API conserva la distinción y mapea null como `FieldUpdate.Specified(null)`.

Las cadenas vacías son válidas para campos que solo tienen `max_length`, pero
`first_name` y `last_name` exigen longitud mínima 1. Los tipos JSON
incompatibles y payloads inválidos producen 422.

## 4. Causa y solución PATCH

La firma anterior exponía `UserUpdateRequest` con `FieldUpdate<T>` al model
binder. El contrato Python envía propiedades planas; no hay conversor JSON en
Application y no se debía eliminar `FieldUpdate<T>`.

Se creó `UserUpdateHttpRequest` en API:

- Cada propiedad se representa como `JsonElement` y lleva su nombre snake_case explícito.
- `Undefined` se convierte en `FieldUpdate.Omitted`.
- `Null` se convierte en `FieldUpdate.Specified(null)`.
- String válido se convierte en `FieldUpdate.Specified(value)`.
- Tipos/longitudes inválidos lanzan error de validación que retorna 422.
- Los campos desconocidos se ignoran, como en Pydantic.
- El controlador transforma el DTO HTTP al DTO Application y reutiliza `UserManagementService`.

Ejemplo compatible:

```json
{"first_name":"Carlos","email":"carlos@example.com"}
```

La acción preserva los campos omitidos. La propiedad null conserva la presencia
en el mapeo, mientras que Application no cambia el valor porque el servicio
Python también ignora valores null.

## 5. CORS

Se habilitó la política con nombre `FrontendOrigins`:

- `Cors:AllowedOrigins` configurable por IConfiguration/ambiente.
- `appsettings.json` contiene lista vacía: producción queda cerrada hasta que se
  configuren orígenes aprobados.
- `appsettings.Development.json` replica exactamente los orígenes de desarrollo
  definidos en Python: `http://localhost:5173`, `http://localhost:8443`,
  `https://localhost:8443`, `http://127.0.0.1:8443`, `https://127.0.0.1:8443`.
- Se rechazan wildcard, esquemas no HTTP(S), rutas, query y fragmentos.
- No se habilitan credenciales.
- Métodos permitidos: GET, POST, PUT, PATCH, DELETE, OPTIONS, iguales a Python.
- Headers permitidos: Authorization y Content-Type, iguales a Python.
- `UseCors` se coloca después de routing y antes de autenticación/autorización
  para que preflight no requiera JWT.
- CORS envuelve el middleware de errores, por lo que las respuestas de error a
  orígenes permitidos conservan los headers CORS.

No se añadieron dominios institucionales. El único origen de Vite usado es el
`localhost:5173` que Python ya declara.

## 6. Pruebas HTTP

Se incorporó `Microsoft.AspNetCore.Mvc.Testing` 10.0.13 (MIT) para
WebApplicationFactory/TestServer; dependencias de testing, no de producción. Las
pruebas atraviesan el pipeline real y reemplazan persistencia/autenticación solo
dentro del fixture.

Cobertura añadida:

- PATCH plano de un campo y varios campos.
- Preservación de campos omitidos.
- Null explícito preserva la semántica Python y sigue marcado como especificado.
- Cadena vacía, tipo JSON incorrecto y JSON malformado devuelven 422 y no guardan.
- Objeto vacío y propiedad desconocida se aceptan sin alterar campos existentes.
- 401 sin autenticación y 403 por permiso insuficiente.
- CORS preflight autorizado para PATCH, Authorization y Content-Type.
- Origen no aprobado y configuración sin orígenes no emiten `Access-Control-Allow-Origin`.
- Sin Origin, la solicitud HTTP sigue siendo utilizable.
- Errores HTTP a origen autorizado conservan CORS.
- No se emiten credenciales CORS.

La clave JWT, conexión de configuración y usuario del fixture son ficticios; el
connection string nunca se usa para abrir conexión. El middleware consulta
únicamente un fake.

## 7. Diferencias y limitaciones

- No se cambió Application ni la lógica de negocio. Null se mapea a
  `Specified(null)` pero el servicio actual, como Python, no modifica el dato
  con valor null.
- Los orígenes de desarrollo provienen de la configuración Python vigente.
  Producción no recibe orígenes por defecto y requiere configuración explícita.
- Las pruebas no certifican despliegue en navegador real, proxy inverso, DNS, ni
  comportamiento de cualquier hosting externo.
- No se conectó SQL Server y no se validó persistencia real.

## 8. Resultado de esta subfase

- `dotnet build`: correcto, sin advertencias.
- `dotnet test`: **118 aprobadas, 0 fallidas**; baseline 105 y 13 pruebas nuevas.
- `git diff --check`: correcto.
- Diagnósticos: sin errores.
- Auditoría NuGet: ningún paquete vulnerable reportado.
- Dependencia añadida solo al proyecto de pruebas:
  `Microsoft.AspNetCore.Mvc.Testing` 10.0.13 (MIT); transitivas de
  TestHost/hosting para pruebas en memoria.
- SQL Server: no utilizado; no hubo queries, migraciones, seeds ni scripts.
- Cambios locales previos: conservados.
- Rutas HTTP de negocio: sin cambios (sigue el total actual de 19).
- Fase 5C.3: no iniciada.
