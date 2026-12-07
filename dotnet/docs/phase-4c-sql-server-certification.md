# Fase 4C — Certificación con SQL Server local

**Resultado.** GO para iniciar la integración con React en un entorno de pruebas. La suite .NET pasó **213 pruebas**, incluidas **5 de integración con SQL Server real**, con cero fallidas y cero omitidas.

## Entornos verificados

`SeNaSaVisitsDB` se consultó en solo lectura. Tenía la revisión Alembic `276b94986df8` y los índices esperados para asignaciones activas, identificación normalizada y consultas de visitas. Las tablas de usuarios, sucursales, asignaciones, visitantes, visitas y auditoría estaban vacías al inspeccionarlas. La prueba de conectividad y consulta de dashboard, reportes y auditoría pasó también en esa base.

Las escrituras se ejecutaron en `SeNaSaVisits_4C_20261207`, que se conserva para repetir las pruebas. Se aplicaron las dos migraciones Alembic del repositorio y se cargaron filas ficticias. Ambas bases compartían la instancia local versión `15.0.2000.5`, compatibilidad `150`, collation `Modern_Spanish_CI_AS`, `READ_COMMITTED_SNAPSHOT` desactivado y aislamiento snapshot desactivado.

## Escenarios aprobados

| Escenario | Evidencia |
| --- | --- |
| Consultas SQL | `SELECT 1`, dashboard, filtros y agrupaciones de reportes, consulta de auditoría y desplazamiento paginado superior al rango de 32 bits. |
| Visita protegida y rollback | Dos conexiones SQL independientes. La segunda lectura protegida encontró el bloqueo esperado. Una escritura con estado previo incorrecto fue rechazada. El rollback quitó tanto la actualización como su evento de auditoría. Un fallo de integridad al insertar un evento también revirtió el cambio por medio del runner real. |
| Historial vacío de asignaciones | Una segunda conexión no pudo insertar mientras la primera mantenía el bloqueo de rango. La inserción fue posible al liberar el bloqueo. El rollback dejó al usuario sin asignación. |
| Cierre y cancelación simultáneos | Dos solicitudes HTTP para la misma visita produjeron un 200 y un 409. El estado persistido correspondió al ganador y se registró un único evento de transición. El mismo flujo verificó 403 por sucursal solicitada distinta, 404 para una visita ajena, serie diaria y reportes con identificación enmascarada. |
| Transferencias simultáneas y login | El login verificó Argon2, emitió JWT y permitió consultar `/api/auth/me`. Dos traslados al mismo destino produjeron un 200 y un 409. Quedó un solo cierre, una sola asignación activa en destino y un evento de traslado. |

La prueba HTTP de creación de visitas inicialmente devolvió 500 con SQL Server. Las consultas individuales de motivo y sucursal usaban nombres de columna diferentes de los esperados por sus lectores. Se alinearon los alias en ambas consultas y la regresión con el motor real pasó.

## Repetición

La prueba se habilita al establecer `SENASA_4C_TEST_SQLSERVER` con la conexión de una base de pruebas autorizada. Para una base aislada nueva, aplicar las migraciones y cargar [los datos ficticios](../tests/SeNaSaVisits.UnitTests/Infrastructure/phase-4c-fixture.sql) con `sqlcmd -b -d <base-aislada> -v TestDatabase=<base-aislada> -i <archivo>`. El archivo imprime los identificadores para estas variables.

| Variable de pruebas | Columna de la preparación |
| --- | --- |
| `SENASA_4C_BRANCH_ID` | `branch_id` |
| `SENASA_4C_OTHER_BRANCH_ID` | `other_branch_id` |
| `SENASA_4C_ACTOR_ID` | `actor_id` |
| `SENASA_4C_UNASSIGNED_USER_ID` | `unassigned_user_id` |
| `SENASA_4C_VISIT_ID` | `visit_id` |
| `SENASA_4C_OTHER_VISIT_ID` | `other_visit_id` |

Ejecutar `dotnet test dotnet/SeNaSaVisits.sln -m:1 --filter FullyQualifiedName~SqlServerPhase4CIntegrationTests`. Los casos HTTP crean registros de prueba nuevos en cada ejecución. La suite ordinaria omite estas pruebas si la conexión de pruebas no está configurada.

## Alcance de la certificación

La validación cubre los escenarios anteriores en SQL Server local con datos ficticios. La compatibilidad con datos históricos de producción sigue pendiente porque la base inspeccionada está vacía. La integración de React, configuración de ambientes, aceptación de usuarios y el plan de corte y reversión se validan en sus etapas correspondientes.
