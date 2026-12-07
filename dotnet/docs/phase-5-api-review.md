# Fase 5 - Revisión de API REST .NET 10

**Proyecto:** SeNaSaVisits  
**Estado:** Fase 5B.1 implementada offline; módulos de negocio y SQL Server aún
pendientes\
**Fecha:** 2026-11-11

## 1. Resultado ejecutivo

La API .NET existente contiene únicamente `GET /`, `GET /api/health` y Swagger.
La implementación HTTP completa de Fase 5 no se inició; primero se resolvieron
los contratos mínimos de autenticación en Application.

La referencia Python implementa login con usuario, contraseña Argon2 y JWT
HS256, además de `/api/auth/me` y `/api/auth/permissions/{permission_code}`.
Antes de Fase 5A, Application no contenía contratos para:

- buscar usuarios por username;
- verificar contraseñas o hashes Argon2;
- emitir tokens;
- validar tokens, issuer, audience o expiración;
- representar la respuesta de login o del usuario autenticado;
- registrar el contexto HTTP de auditoría en un caso de autenticación.

Los contratos actuales solo exponen `IPasswordHasher.Hash(string)`,
`ICurrentUser.UserId` y `IUserRepository.GetByIdAsync(long, ...)`. Implementar
login en un controlador implicaría acceder directamente a Infrastructure,
duplicar reglas de persistencia/seguridad o modificar Application. Las tres
alternativas contradicen las restricciones de Clean Architecture y de esta fase.

**Decisión:** se añadieron únicamente puertos, DTOs y el caso de uso de
autenticación en Application. No se crearon endpoints, middleware, JWT real ni
adaptadores SQL. La API permanece pendiente de Fase 5B.

## 1A. Fase 5A — contratos de autenticación en Application

### Contratos agregados

- `IAuthenticationUserReader.GetByUsernameAsync`: puerto de lectura por
  username; no conoce SQL Server.
- `IPasswordVerifier.Verify`: verifica hashes existentes, separado de
  `IPasswordHasher.Hash`; el adaptador futuro deberá ser compatible con los
  hashes Argon2 generados por Python.
- `IAccessTokenIssuer.IssueAccessToken`: frontera para emitir una credencial;
  Application no conoce JWT, algoritmo, secreto, issuer ni audience.
- `ApplicationAuthenticationException`: error no revelador para credenciales
  inválidas o identidad no validable.

### DTOs y caso de uso

Se añadieron `LoginRequest`, `AuthenticatedUserDto`, `BranchSummaryDto` y
`LoginResponse`. Sus campos corresponden al contrato Python: username/password,
access token, bearer token, usuario, rol activo y sucursal vigente. La futura
API deberá aplicar la convención JSON `snake_case` para producir `access_token`,
`token_type`, `first_name`, `last_name` y demás nombres del contrato Python.

`AuthenticationService` implementa:

- Validación de username de 1 a 80 caracteres y password de 1 a 256.
- Rechazo uniforme de usuario inexistente, inactivo, hash inválido o verificador
  fallido.
- Auditoría `LOGIN` sin contraseña ni hash.
- Emisión de access token mediante `IAccessTokenIssuer`.
- Resolución de `/me` mediante `ICurrentUser.UserId`, nunca mediante datos
  enviados por el cliente.
- Carga del usuario actual mediante `IUserRepository.GetByIdAsync` y rechazo si
  quedó inactivo.
- Selección del primer rol activo y sucursal vigente únicamente cuando hay
  exactamente una asignación activa con sucursal activa, igual que el mapeo
  existente.

### Integración posterior

Infrastructure deberá implementar `IAuthenticationUserReader` con lectura
parametrizada por `users.username`, `IPasswordVerifier` compatible con el
formato Argon2 de Python y `IAccessTokenIssuer` con HS256/configuración segura.
API deberá validar Bearer, claims `sub`, `type=access`, `iat` y `exp`, y adaptar
la identidad validada a `ICurrentUser`. Ninguno de esos adaptadores se
implementó en Fase 5A.

## 2. Estado inicial

- Rama: `main`.
- Commit: `f3516fe`.
- Árbol local: ya contenía cambios autorizados de Fases 4A, 4B y 4B.1 bajo
  `dotnet`, Infrastructure, pruebas y documentación.
- No se descartó, sobrescribió ni confirmó ningún cambio local.
- No se detectaron cambios fuera de los alcances autorizados.

## 3. Inventario Python

Se verificaron los decoradores de las rutas actuales y el registro en `main.py`.
El backend Python mantiene prefijo `/api` para los routers y una ruta raíz fuera
del prefijo.

### Autenticación: 3 rutas

| Método | Ruta | Comportamiento |
| --- | --- | --- |
| POST | `/api/auth/login` | Valida usuario activo y contraseña Argon2; registra `LOGIN`; devuelve JWT y usuario. |
| GET | `/api/auth/me` | Requiere Bearer; devuelve usuario, rol activo y sucursal vigente. |
| GET | `/api/auth/permissions/{permission_code}` | Requiere Bearer; diagnostica permiso opcionalmente por `branch_id`. |

### Usuarios y asignaciones: 10 rutas

| Método | Ruta |
| --- | --- |
| GET | `/api/users` |
| GET | `/api/users/{user_id}` |
| POST | `/api/users` |
| PATCH | `/api/users/{user_id}` |
| POST | `/api/users/{user_id}/activate` |
| POST | `/api/users/{user_id}/deactivate` |
| GET | `/api/users/{user_id}/assignments` |
| POST | `/api/users/{user_id}/assignments` |
| POST | `/api/users/{user_id}/transfer` |
| GET | `/api/users/{user_id}/roles` |

### Visitantes: 6 rutas

| Método | Ruta |
| --- | --- |
| GET | `/api/visitors` |
| GET | `/api/visitors/{visitor_id}` |
| POST | `/api/visitors` |
| PATCH | `/api/visitors/{visitor_id}` |
| POST | `/api/visitors/{visitor_id}/activate` |
| POST | `/api/visitors/{visitor_id}/deactivate` |

### Visitas: 6 rutas

| Método | Ruta |
| --- | --- |
| GET | `/api/visits` |
| GET | `/api/visits/{visit_id}` |
| POST | `/api/visits` |
| PATCH | `/api/visits/{visit_id}` |
| POST | `/api/visits/{visit_id}/complete` |
| POST | `/api/visits/{visit_id}/cancel` |

### Catálogos: 5 rutas

| Método | Ruta |
| --- | --- |
| GET | `/api/branches` |
| GET | `/api/branch-types` |
| GET | `/api/visitor-types` |
| GET | `/api/visit-reasons` |
| GET | `/api/roles` |

### Auditoría, dashboard y reportes: 7 rutas

| Método | Ruta |
| --- | --- |
| GET | `/api/audit-logs` |
| GET | `/api/dashboard/summary` |
| GET | `/api/dashboard/visits-by-day` |
| GET | `/api/dashboard/visits-by-status` |
| GET | `/api/dashboard/visits-by-reason` |
| GET | `/api/reports/visits` |
| GET | `/api/reports/visits/summary` |

### Health y raíz: 3 rutas

| Método | Ruta |
| --- | --- |
| GET | `/api/health` |
| GET | `/api/health/db` |
| GET | `/` |

**Total verificado:** 40 rutas: 39 bajo `/api` y 1 raíz `/`.

## 4. Correspondencia con Application

Los servicios Application ya exponen casos de uso para usuarios, asignaciones,
visitantes, visitas, auditoría, catálogos, dashboard y reportes. La
correspondencia funcional prevista es:

- `UserManagementService` -> `/api/users` y operaciones de asignación/roles.
- `VisitorManagementService` -> `/api/visitors`.
- `VisitManagementService` -> `/api/visits`.
- `AuditQueryService` -> `/api/audit-logs`.
- `CatalogService` -> catálogos.
- `DashboardService` -> `/api/dashboard/*`.
- `VisitReportService` -> `/api/reports/*`.

Sin embargo, todos esos servicios requieren `ICurrentUser` y autorización
efectiva. No existe aún un adaptador API aprobado que convierta una identidad
autenticada en `ICurrentUser`.

## 5. Componentes revisados

- `dotnet/src/SeNaSaVisits.API/Program.cs`.
- `dotnet/src/SeNaSaVisits.API/Controllers/StatusController.cs`.
- Configuración `appsettings.json` y `appsettings.Development.json`.
- Proyectos API, Application e Infrastructure.
- Interfaces `TimeAndIdentity`, `Users`, `Authorization` y DTOs de usuarios,
  visitantes, visitas y reportes.
- Servicios Application de autorización, usuarios, visitantes, visitas,
  auditoría, catálogos, dashboard y reportes.
- Rutas Python y `main.py`.

## 6. Autenticación y autorización

### No implementado

No se implementó JWT, Argon2, login HTTP, `/auth/me` ni diagnóstico de permisos
en API. Fase 5A dejó los puertos y el caso de uso necesarios; los adaptadores
concretos y endpoints quedan para Fase 5B, previa autorización. No se añadieron
secretos, claves, claims inventados, refresh tokens ni mecanismos de revocación.

### Reglas existentes preservadas

La lógica de precedencia y alcance permanece en Application:

- `DENY > ALLOW > RolePermission`.
- Permisos GLOBAL y BRANCH.
- Asignación vigente y sucursal activa.
- Usuario activo.
- Aislamiento por sucursal en servicios y repositorios.

No se duplicaron estas reglas en API.

## 7. Implementación .NET

### Implementado en esta fase

- Auditoría documental de rutas y contratos.
- Identificación del bloqueo objetivo de autenticación.
- Conservación de la API existente de raíz, health y Swagger.

### Componentes pendientes de la fase 5

- Controladores de usuarios, visitantes, visitas, auditoría, catálogos,
  dashboard y reportes.
- Middleware global de errores.
- JWT y Argon2.
- CORS productivo y health check de base de datos.
- Pruebas de API HTTP.

No se crearon endpoints que pudieran ejecutarse sin autenticación confiable.

## 8. Validación y límites

No se ejecutaron conexiones, consultas, migraciones, seeds ni scripts SQL
Server. La integración con SQL Server continúa bloqueada.

La implementación no puede declararse lista para producción ni Fase 5
completada. Las pruebas offline de Infrastructure existentes no prueban login,
JWT, HTTP, autorización de request ni integración SQL Server.

## 9. Cambio mínimo requerido antes de continuar

Se necesita autorización explícita para definir contratos Application mínimos,
sin cambiar Domain ni esquema:

1. Lectura de usuario por username con datos mínimos de autenticación.
2. Verificación de contraseña compatible con Argon2id de Python, probablemente
   mediante `IPasswordVerifier` separado de `IPasswordHasher`.
3. Servicio de autenticación Application que valide usuario activo, registre
   auditoría y produzca un resultado de identidad sin conocer ASP.NET.
4. Puerto de emisión/configuración de token o una frontera clara para el
   adaptador API.
5. Contrato/adapter para poblar `ICurrentUser` desde la identidad HTTP validada.

Hasta aprobar esos contratos, cualquier implementación sería una simulación o
una violación de las capas.

## 10. Resultado de esta ejecución

- No se modificaron Python, frontend, Domain, Infrastructure existente, Alembic
  ni esquema SQL Server.
- Application sí fue modificado exclusivamente para los contratos, DTOs,
  excepción y caso de uso autorizados de Fase 5A.
- No se agregaron paquetes.
- No se ejecutó SQL Server.
- No se realizaron cambios de rama ni commits.
- Fase 5A: **completada**; contratos de autenticación offline aprobados por
  compilación y pruebas.
- Fase 5B.0: completada; verificación Argon2id y adaptador Infrastructure implementados.
- Fase 5B: autenticación JWT y API de auth implementadas offline.

## 11. Bloqueo histórico de Fase 5B — resuelto en Fase 5B.0

La implementación de Fase 5B se había detenido porque la verificación
criptográfica real no podía comprobarse con las dependencias disponibles
offline. Fase 5B.0 resolvió ese bloqueo mediante la restauración controlada
autorizada del paquete core.

La referencia Python usa `pwdlib[argon2]==0.3.1`, que delega en `argon2-cffi`, y
crea el hasher mediante `PasswordHash.recommended()`. El verificador .NET debe
aceptar los hashes Argon2id existentes, incluidos sus parámetros codificados en
el formato PHC, y tratar hashes corruptos como credenciales inválidas.

La caché local de NuGet fue inspeccionada inicialmente y no contenía paquetes
Argon2 compatibles. No se implementó Argon2 manualmente, mediante una
simulación, ni mediante una comparación insegura.

En ese momento no se implementaron parcialmente `IPasswordVerifier`,
`IAuthenticationUserReader`, `IAccessTokenIssuer`, JWT Bearer ni los endpoints
de login/me. Fase 5B.0 y Fase 5B.1 resolvieron posteriormente esos bloqueos de
forma controlada.

El adaptador y los vectores reales se documentan en §12. JWT y los endpoints
siguen pendientes de autorización separada.

## 13. Fase 5B.1 — autenticación JWT

### Compatibilidad Python

La inspección de `app/core/security.py` confirmó:

- Algoritmo: `HS256`.
- Claims: `sub` como string decimal del ID, `type: access`, `iat` y `exp`.
- Expiración: 30 minutos (`ACCESS_TOKEN_EXPIRE_MINUTES`), expresada como
  timestamp Unix UTC.
- Issuer: no se emite ni se valida.
- Audience: no se emite ni se valida.
- `nbf`: no se emite.
- Refresh tokens: no se implementan.

`JwtAccessTokenIssuer` reproduce esos claims con
`System.IdentityModel.Tokens.Jwt`. API configura `MapInboundClaims=false`, firma
HS256 únicamente, lifetime obligatorio y `ClockSkew=TimeSpan.Zero`. Un evento de
validación exige `type=access` y un `sub` entero positivo.

### Configuración

La configuración se lee desde la sección `Jwt`:

- `Jwt:SecretKey`, o variable de entorno `Jwt__SecretKey`, mínimo 32 caracteres.
- `Jwt:Algorithm`, valor obligatorio `HS256`.
- `Jwt:AccessTokenExpireMinutes`, entero mayor que cero, por defecto 30.

No se incluyó ninguna clave en archivos versionados. La API falla de forma
explícita si falta o es inválida. No se inicia el host con una clave ficticia ni
se deshabilita la validación para pruebas.

### Identidad y usuario activo

`HttpCurrentUser` implementa `ICurrentUser` usando exclusivamente el principal
autenticado y el claim validado `sub`. No lee `user_id` de query, body ni
headers personalizados.

`ActiveUserMiddleware` consulta `IUserRepository.GetByIdAsync` en cada petición
autenticada, después de JWT y antes de autorización. Un usuario inexistente o
desactivado recibe 401 aunque el token siga siendo criptográficamente válido. No
se usa caché ni estado singleton de identidad.

### Endpoints implementados

- `POST /api/auth/login`: recibe el DTO Application, verifica Argon2, emite JWT
  y registra `LOGIN` con IP, User-Agent y correlation ID. No registra
  contraseña, hash ni token.
- `GET /api/auth/me`: requiere Bearer y resuelve el usuario mediante
  `ICurrentUser`; no acepta ID del cliente.

Se configuró serialización `snake_case` y errores de validación 422 para
conservar el contrato Python. El middleware global evita exponer stack traces,
SQL, secretos o credenciales.

### Pruebas

Las pruebas offline cubren emisión, claims, HS256, firma manipulada, algoritmo
alternativo, expiración, configuración inválida, principal anónimo, identidad
desde `sub`, usuario activo y usuario desactivado. Las pruebas de Application
existentes cubren login, contraseña incorrecta, usuario inexistente, usuario
inactivo y auditoría sin datos sensibles.

Resultado final de la suite: **93/93 aprobadas**. Son pruebas criptográficas,
cruzadas y de pipeline con dobles; no certifican consultas, transacciones ni
persistencia SQL Server.

### Dependencia nueva

Se añadió `Microsoft.AspNetCore.Authentication.JwtBearer` `10.0.11`, compatible
con el runtime ASP.NET Core `10.0.11`. `System.IdentityModel.Tokens.Jwt` ya
estaba disponible transitivamente en la solución y se reutilizó. La auditoría
NuGet no reportó vulnerabilidades con los orígenes configurados.

### Limitaciones

No se ejecutó el host con una cadena de conexión ni se probó una petición contra
SQL Server. La validación del usuario activo se verificó con dobles. No se
implementaron módulos de negocio, permisos HTTP adicionales, refresh tokens,
logout, revocación ni Fase 5C. La compatibilidad real con tokens Python queda
demostrada a nivel de claims/algoritmo; la operación completa requiere una
instancia SQL Server autorizada.

## 14. Auditoría de cierre de Fase 5B.1

### Compatibilidad cruzada

Se añadieron pruebas offline independientes que ejecutan el Python del entorno
`.venv` y `PyJWT`:

- Python emite HS256 y .NET valida firma, `sub`, `type`, `iat` y `exp`.
- .NET emite HS256 y Python valida firma, `sub`, `type`, `iat` y `exp`.
- Se confirmó la misma ventana de 30 minutos y timestamps Unix.
- Se rechazaron firma manipulada, expiración y algoritmo HS384.

La prueba usa exclusivamente la clave ficticia
`offline-cross-language-test-secret-32` y no utiliza red, SQL Server ni datos
reales.

### Middleware y seguridad

El orden revisado es `UseAuthentication` -> `ActiveUserMiddleware` ->
`UseAuthorization`. El JWT se valida antes de consultar el usuario activo. La
consulta se realiza en cada petición autenticada, sin caché; usuarios
inexistentes o inactivos reciben 401. Un error de repositorio se propaga y no
llama al siguiente delegado, por lo que nunca concede acceso.

No se confía en `is_active` del token, no se aceptan IDs desde cliente y no se
mantiene identidad en singleton. El middleware global transforma excepciones de
autenticación en 401 sin exponer detalles internos.

### Auditoría y HTTP

El login exitoso registra `LOGIN` con usuario, IP, User-Agent y correlation ID
truncados por `AuditService`; no incluye contraseña, hash, JWT, secreto ni
cabecera Authorization. Los datos de cabecera se tratan como valores de
auditoría y no se interpolan en SQL. Un fallo de auditoría aborta la respuesta
de login y no se convierte en autenticación exitosa. Python no registra intentos
fallidos y .NET conserva ese comportamiento.

Las respuestas usan `snake_case`, login devuelve `access_token`, `token_type` y
`user`, `/me` requiere Bearer, y errores de validación devuelven 422. Diferencia
documentada: Python convierte un error SQLAlchemy durante login en 503; .NET
deja un error de infraestructura no clasificado en el middleware global
como 500. No se modifica esa política sin un contrato de errores de
Infrastructure aprobado.

### Resultado de cierre

**Fase 5B.1:** GO condicional para autenticación offline. La compatibilidad
criptográfica y HTTP está comprobada, pero la operación con usuarios reales y la
invalidación por cambios persistidos requieren integración SQL Server
autorizada. **Fase 5C no iniciada.**

## 12. Fase 5B.0 — desbloqueo controlado de Argon2id

### Biblioteca seleccionada

Se evaluó el paquete autorizado `Argon2id.PasswordHasher.AspNetCore` `1.0.0`.
Sus metadatos indican licencia MIT, targets `net8.0`, `net9.0` y `net10.0`,
soporte Argon2id versión 19, formato PHC auto-descriptivo, parámetros contenidos
en el hash y comparación final mediante
`CryptographicOperations.FixedTimeEquals`.

Para este proyecto no se incorporó el paquete ASP.NET Core completo porque su
adaptador `IPasswordHasher<TUser>` e Identity no son necesarios para el contrato
Application actual. Se incorporó únicamente su dependencia core mínima:

- `Argon2id.PasswordHasher` `1.0.0` (MIT).
- Transitiva: `Konscious.Security.Cryptography.Argon2` `1.3.1`.
- Transitiva: `Konscious.Security.Cryptography.Blake2` `1.1.1`.

El proyecto Infrastructure mantiene además sus dependencias previas sin
actualización ajena a esta tarea. La API y las pruebas reciben el paquete
transitivamente mediante referencias de proyecto.

### Adaptador implementado

`Argon2PasswordVerifier` implementa `IPasswordVerifier` en Infrastructure. Usa
la API real `Argon2idPasswordHasher.VerifyPassword`, verifica el hash almacenado
y no genera hashes. Entradas vacías, PHC malformado, formato no Argon2id,
versión no soportada y errores criptográficos controlados producen `false`. No
se registran contraseñas, hashes ni resultados sensibles.

`SqlUserRepository` se reutiliza como `IAuthenticationUserReader` mediante
`GetByUsernameAsync`, con consulta parametrizada y el mismo mapeo de
usuario/roles/asignaciones. No se creó un segundo repositorio de usuarios.

El adaptador Argon2 se registra como singleton porque la biblioteca documenta el
hasher como stateless y thread-safe. No se registran JWT, middleware ni
endpoints en esta subfase.

### Interoperabilidad Python -> .NET

El fixture de prueba se generó ejecutando el entorno Python existente con
`pwdlib==0.3.1` y `PasswordHash.recommended()`, usando exclusivamente la
contraseña de prueba `offline-test-password-5B0`. El hash PHC generado contiene:

```text
$argon2id$v=19$m=65536,t=3,p=4$<salt>$<tag>
```

La prueba C# verifica el fixture real generado por Python, rechaza la contraseña
incorrecta, hashes vacíos/malformados, versión `v=18` y variante `argon2i`. Por
tanto, quedaron comprobados offline el algoritmo Argon2id, versión 19, memoria
65536 KiB, 3 iteraciones, paralelismo 4 y lectura de los parámetros desde PHC.
La comparación constante es responsabilidad de la biblioteca seleccionada y está
documentada por su API/README; no se reimplementó criptografía propia.

### Seguridad y limitaciones

La auditoría NuGet no reportó vulnerabilidades para la solución con los orígenes
configurados. La licencia declarada del paquete y sus metadatos es MIT. Esto no
sustituye una revisión organizacional de licencia, cadena de suministro o
advisories futuros.

No se conectó SQL Server, no se modificaron hashes o datos, no se ejecutaron
migraciones y no se implementaron módulos REST de negocio. La autenticación JWT
y sus endpoints se validaron offline; la lectura real del usuario queda
pendiente de integración contra SQL Server.

**Fase 5B.0:** GO. Argon2id está desbloqueado y probado offline.  
**Fase 5B.1:** implementada offline; JWT, middleware, identidad y
`/api/auth/login`/`/api/auth/me` agregados.\
**Fase 5C:** no iniciada.

- Fase 4C: continúa pendiente y no se inició.

## 15. Fase 5B.2 — compatibilidad HTTP de errores de persistencia

### Causa y corrección

Python convierte los errores de disponibilidad de base de datos durante login en
`503 Service Unavailable` con `Retry-After: 5`. El middleware .NET anterior
capturaba cualquier excepción no clasificada como `500`, por lo que existía una
discrepancia.

`ExceptionHandlingMiddleware` ahora clasifica como 503 únicamente:

- `TimeoutException`.
- `Microsoft.Data.SqlClient.SqlException` con códigos `-2` (timeout), `53`
  (servidor no encontrado), `4060` (base de datos no disponible), `10053`,
  `10054`, `10060` o `11001` (fallos de transporte/resolución).
- Una excepción envolvente solo se clasifica si su cadena interna contiene una
  excepción de esos tipos.

Los errores de programación, `InvalidOperationException` y excepciones no
clasificadas permanecen en `500`. `ApplicationAuthenticationException` continúa
en `401`, sin revelar si el usuario existe ni detalles internos. La respuesta
503 es genérica, añade `Retry-After: 5` y conserva `X-Correlation-ID` cuando fue
enviado.

La excepción original se registra con `ILogger` y correlation ID, sin enviar al
cliente SQL, stack trace, cadena de conexión ni credenciales. No se añadieron
reintentos ni cambios de auditoría.

### Pruebas de disponibilidad

Se añadieron pruebas offline para timeout/503, error inesperado/500,
autenticación/401, ausencia de detalles internos, `Retry-After` y propagación de
correlation ID. La suite completa queda en **96/96 aprobadas**.

La clasificación de códigos `SqlException` está implementada contra la API real
de `Microsoft.Data.SqlClient`, pero no se creó una conexión ni se provocó una
excepción del motor SQL Server. La cobertura de motor, red real y códigos
producidos por una instancia concreta queda pendiente de integración autorizada.

### Estado

**Fase 5B.2:** GO offline. La discrepancia HTTP está corregida sin modificar
Application, Domain, Python, frontend, Alembic o esquema. Fase 5C continúa sin
iniciar.
