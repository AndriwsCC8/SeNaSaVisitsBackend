# Fase 5C.8 — Paridad HTTP Python y .NET

Comparación del OpenAPI generado por FastAPI con el Swagger de .NET en
TestServer, más revisión de controladores, servicios y pruebas de ambas
implementaciones. Coinciden los métodos, rutas y nombres de parámetros de las
**40 operaciones** del contrato Python. Las pruebas conservan un inventario de
referencia generado con `main.app.openapi()`.

## Correcciones

- Visitas y visitantes validan el `branch_id` opcional de la consulta contra la
  sucursal vigente del usuario. Una discrepancia produce 403. Application usa la
  sucursal resuelta por el servidor para evaluar permisos y operarla. Una visita
  de otra sucursal solicitada por ID sigue dando 404 cuando no hay una
  discrepancia previa del parámetro.
- Los parámetros de ruta de usuarios y visitantes se publican como `user_id` y
  `visitor_id`. Una entrada que no puede convertirse al tipo del identificador
  pasa por la validación HTTP 422.
- OpenAPI refleja el requisito Bearer en las operaciones protegidas y documenta
  HTTP 201 para crear usuarios y asignaciones, tal como ya respondían sus
  controladores.

## Revisión por módulo

| Módulo | Operaciones | Comportamiento revisado |
| --- | ---: | --- |
| Raíz y salud | 3 | Distinción entre disponibilidad de API y base de datos. El diagnóstico de base de datos cubre 200 y 503 con dobles. |
| Autenticación | 3 | JWT HS256, usuario activo, respuesta de login sin hash y consulta de permiso efectivo. |
| Catálogos | 5 | Permisos globales o de sucursal, filtros de inactivos y DTOs de catálogo. |
| Usuarios y asignaciones | 10 | Paginación, PATCH parcial, roles, activación y asignación o traslado con permisos y auditoría. |
| Visitantes | 6 | Identificación enmascarada, permiso específico para contacto, PATCH y activación. |
| Visitas | 6 | Rango UTC con fin exclusivo, sucursal vigente, transiciones, 409 y auditoría en la misma transacción. |
| Auditoría | 1 | Lectura global, filtros, paginación y redacción de detalles históricos. |
| Dashboard y reportes | 6 | Alcance global o de sucursal, filtros UTC, agrupaciones, conteos y detalle sin teléfono o correo. |

## Diferencias y verificaciones pendientes

| Tema | Impacto para la integración |
| --- | --- |
| Raíz y liveness | FastAPI publica `docs: "/docs"` en la raíz. .NET devuelve `status` y ofrece Swagger en desarrollo. El nombre de servicio del liveness de .NET difiere del predeterminado de FastAPI. |
| Errores de validación y autenticación | FastAPI puede devolver una lista en `detail` para fallos de binding. .NET responde con un mensaje genérico y puede devolver 401 sin cuerpo mediante el middleware o el desafío Bearer. La integración debe validar código y cuerpo de error por flujo. |
| Reglas de dominio | .NET mapea `DomainRuleViolationException` a 422. Se mantiene este comportamiento para reglas como fecha de salida inválida. Un registro histórico incompatible al reconstruirse también puede llegar a ese manejador. La fase 4C debe validar los datos existentes y diferenciar fallos de datos de entrada inválida antes del corte. |
| PATCH y auditoría | Continúan las diferencias documentadas en visitantes para `phone: null` y `company: null`. La consulta de auditoría .NET redacta más claves sensibles y omite detalles históricos con raíces JSON ajenas al formato objeto. |
| Formatos y hosting | Se conserva el contrato de fechas ISO 8601 en UTC. La coerción de tipos de FastAPI y ASP.NET Core difiere en casos de entrada no canónica. CORS se verifica con los orígenes configurados para desarrollo. |

La paridad offline permite pasar a la fase 4C con una instancia de pruebas
autorizada. Antes de sustituir Python quedan la verificación de consultas y
tipos SQL, collation, datos históricos, concurrencia de visitas y
transferencias, rollback, índices y pruebas de extremo a extremo. La integración
con React y el plan de corte y reversión siguen después de la certificación del
backend.

## Resultado

**GO offline para 4C.** La solución compila. Pasaron **208 pruebas .NET** y
**278 pruebas Python**. Las pruebas .NET usan TestServer y dobles. Las pruebas
Python usan dobles o SQLite en memoria, con las conexiones al motor SQL Server
bloqueadas. No hubo migraciones, seeds ni cambios al backend Python.
