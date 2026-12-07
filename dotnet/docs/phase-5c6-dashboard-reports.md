# Fase 5C.6 — Dashboard y reportes

| Ruta GET | Respuesta |
| --- | --- |
| `/api/dashboard/summary` | Alcance, fechas, total de visitas, totales por estado y visitantes únicos. |
| `/api/dashboard/visits-by-day` | Alcance y conteos por día UTC, en orden cronológico. |
| `/api/dashboard/visits-by-status` | Alcance y distribución por estado. |
| `/api/dashboard/visits-by-reason` | Alcance y distribución por motivo. |
| `/api/reports/visits` | Detalle paginado, conteo total y `total_pages`. |
| `/api/reports/visits/summary` | Conteos por `status`, `reason`, `registered_by` o `branch`. |

Los controladores reutilizan los servicios de Application y los lectores ADO.NET. Ambos módulos permiten alcance global con `VIEW_GLOBAL_REPORTS` y alcance de sucursal vigente con `VIEW_REPORTS`. El dashboard deriva el alcance de la identidad autenticada. En reportes, un usuario global puede restringir la consulta a una sucursal activa. Una sucursal inexistente o inactiva da 404 en ese contexto. Un usuario de sucursal que solicite otra recibe 403. Agrupar por sucursal requiere alcance global.

Las seis rutas admiten límites temporales en UTC, con inicio inclusivo y fin exclusivo. Los reportes admiten estado, motivo, visitante, registrador, sucursal y búsqueda. El listado usa página 1 y tamaño 25 por defecto, con máximo 100. El conteo y la página comparten filtros. El orden del listado es entrada e identificador descendentes y su desplazamiento usa 64 bits.

La identificación del visitante se devuelve enmascarada. El detalle omite correo y teléfono incluso para usuarios con permiso de contacto. Las pruebas HTTP verifican los seis contratos con JWT, permisos reales de Application y dobles de persistencia. La ejecución de las consultas y la verificación de los agregados con SQL Server se mantienen en la fase 4C.

## Resultado

GO offline para pasar a la fase 5C.7. La solución compila y pasan 201 pruebas, con cero fallidas y cero omitidas. La cobertura HTTP llega a 38 de las 40 rutas de Python.
