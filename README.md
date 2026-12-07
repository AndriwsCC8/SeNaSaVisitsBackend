# SeNaSa Visits

Backend ASP.NET Core en .NET 10 y SQL Server para el registro de visitantes y
visitas, la administración de usuarios y asignaciones y la consulta de reportes.
El frontend React se mantiene en su propio repositorio.

## Ejecutar en desarrollo

Usa el SDK .NET 10. Con la configuración local guardada en los secretos de
usuario de la API, ejecuta desde la raíz del repositorio:

```powershell
dotnet run
```

En un equipo nuevo, configura primero la conexión a la base SQL Server local
autorizada y la clave JWT. Por ejemplo, para la base aislada de pruebas:

```powershell
$env:SqlServer__ConnectionString = 'Server=lpc:localhost;Initial Catalog=SeNaSaVisits_4C_20261207;Integrated Security=True;TrustServerCertificate=True'
$env:Jwt__SecretKey = [Guid]::NewGuid().ToString('N') + [Guid]::NewGuid().ToString('N')
$env:Jwt__Algorithm = 'HS256'
$env:Jwt__AccessTokenExpireMinutes = '30'
dotnet run --project .\dotnet\src\SeNaSaVisits.API --launch-profile http
```

- Swagger en desarrollo: [localhost:5045/swagger](http://localhost:5045/swagger).
- Salud SQL Server: [localhost:5045/api/health/db](http://localhost:5045/api/health/db).
- El frontend usa `http://localhost:5045/api` en desarrollo o el valor de
  `VITE_API_BASE_URL`. Inícialo con `npm run dev` desde su carpeta.
- Configura los orígenes de producción en `Cors:AllowedOrigins`. La API
  autentica con Bearer JWT.

## Esquema e inicialización

El ejecutable .NET de migraciones crea el esquema en una base vacía o adopta una
base existente con el historial anterior. Usa `status` para verificar el
objetivo antes de `apply`. Después puedes cargar roles y permisos, importar
catálogos y crear el primer administrador con el mismo ejecutable.

- [Migraciones SQL Server](dotnet/docs/sql-server-migrations.md)
- [Inicialización .NET](dotnet/docs/initial-provisioning.md)
- [Corte y reversión](dotnet/docs/backend-cutover.md)
- [Contrato HTTP](docs/api-contract.md)

## Compilar y probar

```powershell
dotnet build .\dotnet\SeNaSaVisits.sln -c Release
dotnet test .\dotnet\SeNaSaVisits.sln -c Release
```

La suite ordinaria usa pruebas en memoria. Las pruebas con SQL Server real se
habilitan con la configuración de la
[fase 4C](dotnet/docs/phase-4c-sql-server-certification.md) y requieren una base
aislada.
