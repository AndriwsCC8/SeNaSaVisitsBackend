# Fase 5C.7 — Salud de base de datos y consulta de permisos

| Ruta GET | Contrato |
| --- | --- |
| `/api/health/db` | Pública. Devuelve `status`, `api`, `database` y `service`. Éxito HTTP 200 con `status=ok` y `database=ok`. Fallo HTTP 503 con `status=degraded` y `database=unavailable`. |
| `/api/auth/permissions/{permission_code}` | Requiere JWT y usuario activo. Recibe `branch_id` opcional de 64 bits. Devuelve HTTP 200 con `permission` y `allowed`. Un identificador de sucursal mal formado devuelve 422. |

La ruta pública ejecuta `SELECT 1` mediante la fábrica de conexiones existente,
con un límite de cinco segundos para la comprobación. Envía
`Cache-Control: no-store` y conserva el nombre de servicio por defecto de Python
en este contrato. La comprobación se ejecuta antes de la autenticación para
poder informar del estado aunque se envíe un token y la base de datos esté
caída.

La consulta de permisos usa la identidad autenticada y el evaluador existente.
Conserva el alcance global o por sucursal vigente y la precedencia DENY >
ALLOW > rol. Los códigos desconocidos o más largos que la columna de permisos
devuelven `allowed: false`. La consulta es informativa y no emite concesiones.

## Resultado

GO offline para pasar a la fase 5C.8. La solución compila y pasan 206 pruebas,
con cero fallidas y cero omitidas. La cobertura llega a 40 de 40 rutas Python.
El resultado de la comprobación de base de datos en un SQL Server real queda
pendiente de la fase 4C.
