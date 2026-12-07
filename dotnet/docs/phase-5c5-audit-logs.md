# Fase 5C.5 — Consulta de auditoría

`GET /api/audit-logs` reutiliza `AuditQueryService` y `SqlAuditReader`. El pipeline autentica con JWT y verifica que el usuario esté activo. Application exige `VIEW_AUDIT_LOGS` GLOBAL y conserva la precedencia DENY > ALLOW > permiso del rol. El filtro `branch_id` acota la consulta de un usuario autorizado. Una concesión BRANCH sola produce 403 incluso si se solicita esa sucursal. Sin filtro de sucursal se incluyen los registros con `branch_id` nulo.

| Parámetros | Contrato |
| --- | --- |
| `page`, `page_size` | Por defecto 1 y 50. Página desde 1 y tamaño entre 1 y 100. |
| `actor_user_id`, `entity_id`, `branch_id` | Filtros opcionales por identificadores de 64 bits. |
| `action`, `entity_type` | Coincidencia según la comparación de SQL Server. Longitudes máximas 60 y 80. |
| `date_from`, `date_to` | Rango UTC con inicio inclusivo y fin exclusivo. Una fecha sin zona se interpreta como UTC. |

La respuesta usa `items`, `total`, `page` y `page_size`. El lector aplica los mismos predicados parametrizados al conteo y al listado. Ordena por `created_at DESC, id DESC` y calcula el desplazamiento paginado con 64 bits.

Se mantiene el formato de Python para `old_values` y `new_values`, cadenas con JSON o `null`. La lectura redacta recursivamente credenciales y campos identificados de contacto e identificación. JSON malformado y raíces históricas que no son objetos se devuelven como `null`. El sistema de escritura conserva su comportamiento. La redacción por nombre de campo no inspecciona texto libre en campos permitidos.

La ruta es de solo lectura y no genera eventos. El middleware existente maneja los errores de autenticación, autorización, validación y persistencia. La autenticación, el permiso y el flujo HTTP se verifican con dobles de persistencia. La validación de datos históricos, consultas y concurrencia en SQL Server corresponde a la fase 4C.

## Resultado

GO offline para revisar el paso a 5C.6. La solución compila y la suite completa aprueba 181 pruebas, con cero fallidas y cero omitidas. La API .NET expone 32 de las 40 rutas del contrato Python.
