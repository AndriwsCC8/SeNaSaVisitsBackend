# Solución SeNaSa Visits

| Proyecto | Responsabilidad |
| --- | --- |
| `SeNaSaVisits.Domain` | Entidades y reglas de dominio. |
| `SeNaSaVisits.Application` | Casos de uso, permisos, contratos y puertos de persistencia. |
| `SeNaSaVisits.Infrastructure` | Persistencia ADO.NET, JWT y Argon2. |
| `SeNaSaVisits.API` | API ASP.NET Core, middleware, configuración y OpenAPI. |
| `SeNaSaVisits.Migrations` | Esquema SQL Server y aprovisionamiento inicial. |
| `SeNaSaVisits.UnitTests` | Pruebas unitarias, HTTP y de integración SQL Server. |

La solución usa `net10.0`. Consulta el [README principal](../README.md) para
ejecutar la API y las pruebas y la [guía de corte](docs/backend-cutover.md) para
sustituir la instancia anterior.
