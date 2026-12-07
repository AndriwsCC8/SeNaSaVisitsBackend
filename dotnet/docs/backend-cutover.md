# Corte a .NET y reversión

El repositorio contiene el backend .NET y el frontend permanece en su
repositorio. El código anterior de FastAPI, Alembic y los scripts de
aprovisionamiento Python está disponible en el commit histórico
`402ada788dfaed79f4fcee2687343a3d52eeecc3`. Ese código se conserva en Git para
reproducir el despliegue anterior si una reversión lo requiere.

## Preparación

1. Compila y prueba los artefactos .NET en el ambiente de destino con la
   configuración de SQL Server, JWT y orígenes autorizados del frontend.
2. Ejecuta `SeNaSaVisits.Migrations status` en la base objetivo. Verifica que la
   revisión y la huella correspondan al esquema esperado. Consulta la
   [guía de migraciones](sql-server-migrations.md).
3. Antes del corte, toma un respaldo verificable de la base y conserva el
   artefacto y la configuración de la versión anterior. Para una instalación
   nueva, usa la [inicialización .NET](initial-provisioning.md) con catálogos
   aprobados.

## Corte

1. En la ventana autorizada, detén las escrituras de la versión anterior y
   aplica `SeNaSaVisits.Migrations apply` contra la base objetivo. Ejecuta
   `status` de nuevo.
2. Levanta .NET con la configuración del ambiente. Comprueba `/api/health` y
   `/api/health/db`. Configura el frontend para consumir esa API.
3. Verifica login, permisos por sucursal, visitas, gestión de usuarios,
   traslados y reportes con cuentas de aceptación. Mantén a .NET como único
   backend activo cuando pase la verificación.

## Reversión

Si debes revertir, detén escrituras en .NET y restaura el enrutamiento de la
versión anterior. Cuando el corte solo registra en .NET un esquema ya
actualizado, la tabla `dbo.alembic_version` conserva la revisión anterior. Si
hubo cambios de esquema incompatibles, aplica el procedimiento de restauración
aprobado y reconcilia las operaciones posteriores al respaldo antes de reabrir
el servicio.

La retirada del código en el repositorio y el corte del servicio son cambios
distintos. La ejecución en producción y la adopción de su historial se realizan
durante la ventana autorizada.
