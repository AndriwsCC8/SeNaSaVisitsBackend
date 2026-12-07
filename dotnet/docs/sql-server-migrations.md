# Migraciones SQL Server con .NET

`SeNaSaVisits.Migrations` gestiona el esquema por separado del arranque de la
API. Usa el SDK .NET 10 y la variable `SqlServer__ConnectionString` con una base
objetivo explícita. La base debe existir y la cuenta necesita `VIEW DEFINITION`
para verificar el esquema. Para `apply` también necesita permisos para crear y
alterar los objetos e insertar el historial.

```powershell
# Configurar SqlServer__ConnectionString con la conexión del ambiente autorizado.
dotnet run --project .\dotnet\src\SeNaSaVisits.Migrations -- status
dotnet run --project .\dotnet\src\SeNaSaVisits.Migrations -- apply
dotnet run --project .\dotnet\src\SeNaSaVisits.Migrations -- status
```

## Bases admitidas

| Estado de la base | Resultado de `apply` |
| --- | --- |
| Base nueva y vacía | Aplica el esquema inicial y la corrección del valor UTC de notificaciones. |
| Alembic en `df98eb51ee34` | Verifica el esquema, registra la primera revisión como adoptada y aplica la corrección UTC pendiente. |
| Alembic en `276b94986df8` | Verifica el esquema y registra ambas revisiones como adoptadas. |
| Historial .NET válido | Verifica las huellas de los scripts ya aplicados y ejecuta únicamente los pendientes. |

`status` verifica el historial y el esquema sin persistir cambios. El migrador
comprueba tablas, tipos, valores por defecto, identidades, índices,
restricciones y relaciones. Una revisión desconocida, un historial inconsistente
o una diferencia estructural abortan la ejecución. Las migraciones y sus filas
de historial se confirman juntas. Un bloqueo de aplicación en SQL Server
serializa las ejecuciones concurrentes del migrador.

En una base adoptada, `dbo.senasa_schema_migrations` pasa a ser el historial
operativo. La tabla `dbo.alembic_version` conserva la última revisión registrada
por Alembic como referencia histórica. Coordina el cambio de herramienta en la
ventana de despliegue y ejecuta únicamente el migrador .NET a partir de la
adopción.

## Cambios de esquema posteriores

Agrega un script SQL numerado en la carpeta `Sql` y registra su versión en
`SqlMigrator`. Usa lotes `GO` en una línea propia cuando sea necesario. La lista
debe conservar el orden y el contenido de las migraciones publicadas. Los
scripts se ejecutan en la transacción del migrador.

Sobre una copia en pruebas con la revisión anterior, aplica el nuevo SQL,
revísalo y ejecuta
`dotnet run --project .\dotnet\src\SeNaSaVisits.Migrations -- fingerprint`.
Registra la huella resultante para la nueva versión. Luego verifica el proceso
completo en otra base desde cero y en otra con la revisión anterior.

Para el corte, toma un respaldo antes de `apply`. Un fallo antes del commit
revierte la operación. Tras una migración ya confirmada, la reversión de un
cambio de esquema requiere restaurar el respaldo según el procedimiento del
ambiente o aplicar una migración correctiva aprobada.

## Alcance

Después del esquema, sigue la [inicialización con .NET](initial-provisioning.md)
para cargar permisos, catálogos institucionales y el primer administrador. Las
revisiones históricas de Alembic están disponibles en el commit de referencia
indicado en la [guía de corte](backend-cutover.md).

## Verificación local

- Instalación desde cero con dos ejecuciones concurrentes. Solo una aplicó las migraciones.
- Adopción desde cada revisión de Alembic. Se conservaron los registros
  ficticios y se comprobó el valor UTC de notificaciones.
- Reejecución sin cambios, rechazo de una restricción desactivada y rollback de
  esquema e historial ante un fallo DDL inducido después de crear varias tablas.
- Compilación completa sin advertencias y 213 pruebas .NET aprobadas. Las
  pruebas de integración usaron la base que creó el migrador .NET.
- `SeNaSaVisitsDB` se verificó con `status`. Su esquema coincide con la revisión
  final de Alembic y no tiene SQL pendiente. La adopción de su historial con
  `apply` queda para el corte autorizado.
