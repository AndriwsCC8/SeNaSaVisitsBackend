# Inicialización de una instalación con .NET

Ejecuta los comandos manualmente desde la raíz del repositorio. Configura
`SqlServer__ConnectionString` para la base autorizada y revisa su nombre antes
de aplicar cambios. La API no inicializa datos al arrancar.

```powershell
$project = '.\dotnet\src\SeNaSaVisits.Migrations'
dotnet run --project $project -- status
dotnet run --project $project -- apply
dotnet run --project $project -- seed-authorization

dotnet run --project $project -- load-reference-data --file 'C:\ruta\catalogos-oficiales.json' --validate-only
dotnet run --project $project -- load-reference-data --file 'C:\ruta\catalogos-oficiales.json' --dry-run
dotnet run --project $project -- load-reference-data --file 'C:\ruta\catalogos-oficiales.json' --apply

dotnet run --project $project -- bootstrap-first-admin --confirm-initialization `
  --username '<usuario-autorizado>' --first-name '<nombre>' --last-name '<apellido>' --branch-code '<sucursal-activa>'
```

1. **Autorización.** El catálogo integrado contiene los 4 roles y 17 permisos
   aprobados. El sembrado agrega los que falten. Las concesiones a roles se
   crean al existir el primer administrador porque deben identificar al usuario
   que las asigna.
2. **Catálogos institucionales.** El JSON admite `branch_types`, `branches`,
   `visitor_types` y `visit_reasons`. Usa la
   [plantilla](../../docs/examples/reference-data.example.json) para validar el
   formato. La vista previa compara el archivo con SQL Server. La carga rechaza
   plantillas de ejemplo y revierte toda la operación ante un conflicto. Usa
   datos oficiales aprobados y guárdalos fuera del repositorio.
3. **Primer administrador.** El comando pide y confirma la contraseña sin eco en
   una terminal interactiva. Exige entre 12 y 256 caracteres e incluye
   validación de minúscula, mayúscula y número. Crea el usuario, su rol
   `SUPER_ADMIN`, su asignación a una sucursal activa y las concesiones
   aprobadas en una transacción. Antes del commit verifica los 17 permisos
   usando el evaluador de la API. Volver a ejecutar el comando para la misma
   cuenta con la configuración correcta comprueba el estado sin cambiar su
   contraseña. Si ya existen usuarios y el administrador indicado no está
   configurado, la operación se rechaza.

Para resincronizar concesiones aprobadas tras una ampliación del catálogo,
primero ejecuta `seed-authorization` y luego:

```powershell
dotnet run --project $project -- sync-role-permissions --assigned-by-user-id <id-del-usuario-activo>
```

La sincronización agrega las concesiones activas que falten y conserva las
existentes. Los comandos que acceden a SQL Server adquieren el mismo bloqueo
exclusivo que el migrador para evitar ejecuciones administrativas simultáneas.
La creación del primer usuario también mantiene el bloqueo de la tabla de
usuarios hasta confirmar la transacción.

## Verificación

Se probó un esquema nuevo en `SeNaSaVisits_Provisioning_20261207` con catálogos
ficticios. Pasaron la validación sin conexión, la vista previa, el rechazo de
una plantilla, la carga idempotente y el rollback tras un conflicto. El
bootstrap interactivo creó un administrador con 41 concesiones de roles. La
reejecución conservó la cuenta, se rechazó crear otro administrador y la
sincronización no añadió duplicados. El login con Argon2 y JWT confirmó los 17
permisos efectivos mediante la API real.
