# Fase 5C.4.0 — Corrección controlada de concurrencia en visitas

**Fecha:** 2026-12-03  
**Resultado:** GO offline para retirar el bloqueo transaccional; no certifica
SQL Server ni implementa endpoints.

## 1. Resumen ejecutivo

Se corrigieron exclusivamente contratos/servicio de Application, el repositorio
de Infrastructure, pruebas unitarias y documentación. `UpdateAsync`,
`CompleteAsync` y `CancelAsync` ahora inician el runner transaccional antes de
leer la visita, leen la fila branch-scoped con bloqueo, comprueban ACTIVE desde
esa lectura, hacen un update condicional con scope explícito y solo después
añaden auditoría al mismo scope. La transacción existente confirma al concluir
todo el delegado o revierte cuando cualquiera de esos pasos falla.

La corrección se apoya en `ITransactionRunner.ExecuteWithTransactionAsync` y en
el scope opaco ya usado por la transferencia de sucursal. No se creó otro
sistema transaccional. No hubo cambios en Domain, Python, frontend, modelo
SQLAlchemy, Alembic o esquema, y no se añadió ningún endpoint. El build y las
148 pruebas pasan; el escaneo NuGet no reporta vulnerabilidades.

**GO** significa que el bloqueo de diseño/contratos se puede retirar para esta
fase con las pruebas offline disponibles. No significa que la concurrencia de
SQL Server esté certificada. No significa que el módulo HTTP de visitas esté
terminado. Se requiere autorización separada para reanudar los seis endpoints de
Fase 5C.4.

## 2. Problema original

La auditoría inicial de [phase-5c4-visits.md](phase-5c4-visits.md) encontró que
`VisitManagementService.UpdateAsync`, `CompleteAsync` y `CancelAsync` cargaban
la visita y comprobaban `ACTIVE` antes de abrir la transacción.
`SqlVisitRepository.SaveChangesAsync` actualizaba por `id` solamente y
descartaba el resultado de `ExecuteNonQueryAsync`.

## 3. Causa técnica y escenario de carrera

Dos solicitudes podían cargar copias distintas de una visita `ACTIVE`. Una podía
completar mientras la otra cancelaba, o ambas podían completar. Ambas decisiones
se tomaban fuera de la transacción y ambos updates por ID podían guardarse;
ambas auditorías podían persistirse y el último update sobrescribir el estado
escrito primero.

La transacción original hacía atómico el update y su auditoría individual, pero
no la lectura/decisión con la transición. Los métodos Domain protegen una
instancia en memoria, no copias concurrentes.

## 4. Alternativas evaluadas

1. **Solo agregar `UPDLOCK, HOLDLOCK` a una lectura fuera del scope:**
   descartado; no coordinaría la lectura con la escritura si se usa una
   conexión/transacción distinta.
2. **Solo actualizar condicionalmente:** protege transiciones de estado, pero
   una actualización ordinaria de todas las columnas todavía podría sobrescribir
   valores omitidos leídos de una copia obsoleta.
3. **Agregar RowVersion/columna/índice/restricción:** descartado; expresamente
   prohibido y no necesario para el ajuste mínimo.
4. **Usar `ExecuteNonQueryAsync() == 1`:** descartado como detector universal.
   El conteo ADO.NET puede ser `-1` con `SET NOCOUNT ON`, puede incluir
   operaciones de triggers y no constituye una señal fiable del rowcount lógico
   en todos los entornos.
5. **Scope transaccional existente + lectura bloqueada + update condicional:**
   elegido. Serializa la decisión basada en la fila de visitas y agrega una
   condición defensiva de ID/branch/status en la escritura.

La migración versionada consultada no declara triggers en `visits`; no se
inspeccionó una base viva y no se afirma que no haya triggers fuera del
repositorio.

## 5. Solución elegida y cambios en Application

`VisitManagementService` mantiene intactas las validaciones de identidad,
contexto activo de sucursal y permisos `UPDATE_VISIT`. Antes de abrir
transacción realiza solo las comprobaciones preliminares independientes de los
valores mutables de la visita; la cancelación valida además la longitud de
entrada.

Dentro de `ExecuteWithTransactionAsync` cada operación:

1. obtiene el registro usando
   `GetForUpdateInBranchAsync(visitId, branchId, transaction, ct)`;
2. mantiene la semántica de recurso no visible: inexistente o de otra sucursal
   se devuelve como NotFound, no se revela su branch;
3. revalida `UPDATE_VISIT` con `visit.BranchId` obtenido de esa lectura
   protegida y el mismo `ICurrentUser`; la evaluación de permisos/sucursal
   vigente ocurre mientras el runner mantiene su scope;
4. comprueba `ACTIVE` usando esa entidad protegida;
5. aplica las reglas existentes (validación de motivo activo para PATCH,
   fechas/Domain para completar, razón normalizada/Domain para cancelar);
6. guarda con status anterior y el mismo scope;
7. si el guardado devuelve conflicto, lanza `ApplicationConflictException` antes
   de registrar auditoría;
8. registra el evento existente con
   `AuditService.RecordAsync(... transaction: transaction)` y devuelve la
   entidad modificada tras commit.

No se añadió SQL ni dependencia SqlClient a Application. No se duplicaron
transiciones Domain. El actor sigue derivándose de `ICurrentUser`; la sucursal
procede de `BranchAccessService` y el registro protegido debe coincidir con
ella.

## 6. Cambios en Infrastructure

`SqlVisitRepository.GetForUpdateInBranchAsync` rechaza scopes nulos, de otro
proveedor o ya completados antes de intentar conseguir conexión. Pasa el scope
validado explícitamente a `SqlExecution.WithConnectionAsync`; ese método usa la
conexión y `SqlTransaction` propiedad del scope, no crea una conexión adicional.

`SaveChangesAsync` valida de igual modo el scope. El predicado utiliza el
`visit.Id`, `visit.BranchId` derivado del registro leído bajo protección y
`expectedStatus` de la entidad antes de la transición. Los valores siguen siendo
parámetros con tipos SQL.

Las lecturas de listado/detalle sin modificación permanecen sin hints. No se usa
`NOLOCK`.

## 7. Contratos modificados y consumidores

- `IVisitRepository.GetForUpdateInBranchAsync`: agrega lectura para mutación con
  `IApplicationTransaction` obligatorio. Consumidores/implementaciones:
  `VisitManagementService`, `SqlVisitRepository`, dobles `FakeVisitRepository` y
  `RecordingVisitRepository`.
- `IVisitRepository.SaveChangesAsync`: sustituye la firma sin scope por
  `(Visit, VisitStatus expectedStatus, IApplicationTransaction, CancellationToken)`
  y devuelve `bool`; `false` representa la condición no satisfecha. Mismos
  consumidores listados arriba.
- `ITransactionRunner`, `IApplicationTransaction` e `IAuditWriter` no se
  modificaron. Se reutiliza `ExecuteWithTransactionAsync`; `AuditService` ya
  permite pasar scope y el servicio ahora lo hace explícitamente.
- `SqlExecution`, scope/runner, factoría SQL, transferencia de asignación,
  `PermissionService`, `BranchAccessService`, `ICurrentUser` y Domain no fueron
  modificados.

Se buscó todo consumidor de `IVisitRepository`/`SaveChangesAsync(Visit...)` bajo
`dotnet/`; no quedaron implementaciones antiguas en el código C# de
Application/Infrastructure/tests.

## 8. Nuevo flujo transaccional

```text
validar identidad/contexto/permisos preliminares
  → begin(scope)
  → locked branch-scoped read
  → revalidar permiso con el branch de la visita
  → validar estado y reglas
  → Domain mutation
  → conditional update en el mismo scope
  → append audit en el mismo scope
  → commit
```

Cualquier excepción o resultado condicional negativo sale del delegado y el
runner hace rollback.

Las cargas auxiliares `GetReasonAsync`/`GetUserAsync`, cuando una operación las
necesita, ocurren dentro del delegado. El adaptador SQL usa el scope ambient ya
abierto por el runner. El read protegido y el update también reciben el scope
explícito, para no depender silenciosamente del ambient.

## 9. SQL de lectura protegida

Consulta generada a partir de la proyección existente, que incluye los joins
necesarios para las referencias de respuesta:

```sql
SELECT ...
FROM visits v WITH (UPDLOCK, HOLDLOCK)
INNER JOIN visitors vi ON vi.id=v.visitor_id
INNER JOIN branches b ON b.id=v.branch_id
INNER JOIN visit_reasons r ON r.id=v.reason_id
INNER JOIN users reg ON reg.id=v.registered_by_user_id
LEFT JOIN users cb ON cb.id=v.completed_by_user_id
LEFT JOIN users xb ON xb.id=v.cancelled_by_user_id
WHERE v.id=@id AND v.branch_id=@branch_id;
```

Parámetros: `@id BIGINT` y `@branch_id BIGINT`, ambos desde argumentos de
Application; branch se toma del contexto confiable, nunca del cliente. El scope
SQL Server es requerido y no se abre conexión nueva. `UPDLOCK` pide lock de
actualización y `HOLDLOCK` retiene semántica serializable hasta el final de la
transacción. El lock/range/plan real depende del motor y requiere certificación
Fase 4C.

## 10. SQL de actualización condicional

```sql
DECLARE @updated TABLE (id BIGINT NOT NULL);
UPDATE visits
SET entry_at=@entry_at, exit_at=@exit_at, reason_id=@reason_id,
    destination=@destination, visited_person=@visited_person, status=@status,
    notes=@notes, completed_by_user_id=@completed_by,
    cancelled_by_user_id=@cancelled_by, cancelled_at=@cancelled_at,
    cancellation_reason=@cancellation_reason, updated_at=@updated_at
OUTPUT INSERTED.id INTO @updated(id)
WHERE id=@id AND branch_id=@branch_id AND status=@expected_status;
IF NOT EXISTS (SELECT 1 FROM @updated WHERE id=@id)
    THROW 51001, 'Visit conditional update conflict.', 1;
```

`@id`, `@branch_id` son `BIGINT`; `@expected_status` es `NVARCHAR(30)` y se
convierte al código persistido uppercase (`ACTIVE`). Los demás parámetros se
declaran con los tipos/tamaños de las columnas existentes. No se agregó columna.

## 11. Verificación de filas afectadas

No se interpreta el entero de `ExecuteNonQueryAsync`. La cláusula
`OUTPUT INSERTED.id INTO @updated` captura explícitamente la fila visit
actualizada. Al no emitirse `OUTPUT` directamente al cliente, la forma es
compatible con triggers habilitados; la variable de tabla es independiente de
`SET NOCOUNT` y de conteos adicionales. Si no se capturó el `id` esperado, el
batch lanza el error SQL de aplicación 51001.

El repositorio captura únicamente ese número de error y devuelve `false`; los
demás errores SQL se propagan para que el runner revierta. Este mecanismo y el
comportamiento de triggers no se han ejecutado contra SQL Server. La migración
del repositorio no contiene trigger de `visits`; los triggers/despliegue reales
siguen sin inspeccionar.

## 12. Conflictos y HTTP

- La segunda mutación que obtiene la fila ya terminal falla la validación
  existente con `ApplicationConflictException`.
- Una condición inesperada de ID/branch/status da `false`, y Application la
  convierte a `ApplicationConflictException` genérica, sin revelar datos de otra
  sucursal.
- El middleware actual mapea `ApplicationConflictException` a HTTP **409**. La
  visita inexistente/fuera de sucursal conserva NotFound (**404**); autorización
  sigue siendo Forbidden (**403**).
- Un fallo de base distinto al marcador 51001 se propaga; no se transforma en
  conflicto artificial.

## 13. Aislamiento por sucursal y reglas conservadas

La identidad y permiso siguen siendo los existentes;
`RequireCurrentContextAsync` exige una asignación vigente única y branch activo,
y `RequirePermissionAsync` mantiene el evaluador existente
(`DENY > ALLOW > RolePermission`, alcance GLOBAL/BRANCH). Las operaciones de
visita requieren `UPDATE_VISIT` en branch actual. El repositorio lee con `id` y
`branch_id`, Application verifica que el registro corresponde al contexto y el
UPDATE repite ambos en su condición.

No se permiten cambios de branch desde PATCH; `branch_id` no está en el DTO de
actualización. No se aceptan IDs/branch del cliente para ampliar alcance ni
excepciones por rol.

## 14. Auditoría transaccional

- Los `oldValues` de PATCH provienen de la entidad obtenida dentro de la lectura
  protegida.
- Los valores posteriores reflejan los campos realmente aplicados y
  normalizados. Complete/cancel auditan sus estados/datos terminales reales.
- Actor: `ICurrentUser.UserId`; branch: `visit.BranchId` de la entidad protegida.
- Los eventos existentes se mantienen: `UPDATE_VISIT`, `CHECKOUT_VISIT`,
  `CANCEL_VISIT`; no se añaden duplicados.
- El servicio de auditoría conserva redacción de claves sensibles. No se agregan
  identificación, teléfono, correo ni hash a estos eventos.
- Save/conflicto fallido ocurre antes del audit; si append falla, la excepción
  sale del delegado y el runner hace rollback de la escritura.

## 15. Commit y rollback

No se modificó el transaction runner. `ExecuteWithTransactionAsync` crea un
scope único, activa el ambient para el adaptador, confirma si el delegado
retorna y revierte ante excepción/cancelación. Los read/update reciben
explícitamente el mismo scope; auditoría también lo recibe explícitamente. No
hay transacción anidada ni llamada a `ExecuteAsync` dentro de la mutación.

## 16. Pruebas nuevas

### Application (`VisitMutationTransactionTests`)

- Orden begin → locked read → save → audit → commit para PATCH, completar y
  cancelar; aserciones de misma instancia de scope y ausencia de lectura no
  protegida.
- Revalidación de `UPDATE_VISIT` después de la lectura protegida, en transacción
  y con el branch obtenido de la visita.
- Fallo inyectado de lectura, escritura, conflicto condicional y auditoría:
  rollback, sin commit y sin auditoría persistida; save/conflicto no alcanzan
  audit.
- Rechazo de completar/cancelar visitas terminales y PATCH genérico posterior,
  conservando el estado terminal.
- Visita de otra sucursal: NotFound y sin escritura/auditoría.
- Proveniencia de oldValues de PATCH desde el registro protegido.
- Dos PATCH simulados serialmente por el doble del runner, actualizando campos
  distintos: la segunda lectura ve el estado almacenado por la primera y no
  borra el campo omitido.

### Infrastructure (`VisitConcurrencySqlContractTests`)

- Hints `UPDLOCK, HOLDLOCK`; branch/id en lectura; ausencia de `NOLOCK`.
- SQL condicional ID/branch/expected status; `OUTPUT ... INTO` y marcador de
  conflicto en ausencia de fila.
- Construcción de comando sin ejecutar consulta y comprobación de parámetros `BIGINT`/`NVARCHAR`.
- Scope de proveedor inválido es rechazado antes de pedir una conexión.

No se implementó conexión ADO fake ni SQL Server de prueba; las pruebas
inspectan generación SQL y contratos, no el resultado del proveedor con
triggers.

## 17. Escenarios lógicos de concurrencia

- A: segundo Complete cuando ya está COMPLETED → conflicto, estado terminal
  intacto, sin auditoría adicional.
- B: Cancel cuando ya está COMPLETED → conflicto sin sobrescritura/auditoría.
- C: Complete cuando ya está CANCELLED → conflicto sin sobrescritura.
- D: PATCH ordinario cuando está COMPLETED o CANCELLED → conflicto y sin save/auditoría.
- E: el doble hace devolver false al guardado condicional → ApplicationConflict,
  rollback, sin audit.
- F: append audit falla tras save → rollback esperado del runner, sin commit parcial.
- G: dos PATCH sobre ACTIVE en campos distintos se ordenan con el doble
  transaccional; se conservan ambos campos omitidos correctamente.

Política para dos solicitudes que modifican deliberadamente **el mismo campo**
mientras la visita sigue ACTIVE: la lectura bloqueada serializa; ambas pueden
tener éxito en orden y el valor de la última operación serializada prevalece
(last writer wins). Cada evento registra el old/new correspondiente a la lectura
protegida. No existe versionado de campo y no se agregó.

Estos escenarios con dobles no certifican resultado real de SQL Server.

## 18. Diferencias intencionales respecto a Python

El servicio Python revisado en `app/application/services/visits.py` también hace
`get_visit` y verifica `ACTIVE` antes de commit, sin hint/CAS explícito. No se
cambió Python ni se reproduce esa carrera en el nuevo flujo .NET. La política de
estados/validaciones de negocio permanece; la diferencia es coordinación
transaccional defensiva en .NET. Esta fase no declara que Python garantice
transición única.

## 19. Línea base y resultados de validación

- Línea base antes de esta subfase: commit `f27bcc3`, rama `main`, SDK reportado
  `10.0.400`; 128 tests aprobados en Fase 5C.3.
- Build final: `dotnet build SeNaSaVisits.sln` — **correcto, 0 errores**.
- Tests final: `dotnet test SeNaSaVisits.sln` — **148 total, 148 aprobados, 0
  fallidos, 0 omitidos** (20 casos añadidos respecto a la línea base de 128).
- Vulnerabilidades:
  `dotnet list SeNaSaVisits.sln package --vulnerable --include-transitive` —
  ningún paquete vulnerable informado para los cinco proyectos.
- Diagnósticos de archivos editados: sin errores de editor al validar los
  archivos funcionales y tests.
- `git diff --check`: correcto, sin errores de whitespace.
- Rutas .NET: se mantienen **25** (conteo de atributos/definiciones HTTP; no se
  añadió controller ni mapping).

## 20. Archivos modificados/creados en 5C.4.0

Modificados:

- `dotnet/src/SeNaSaVisits.Application/Interfaces/Visits.cs`
- `dotnet/src/SeNaSaVisits.Application/Services/VisitManagementService.cs`
- `dotnet/src/SeNaSaVisits.Infrastructure/Persistence/SqlVisitRepository.cs`
- `dotnet/tests/SeNaSaVisits.UnitTests/Application/VisitApplicationTests.cs`
- `dotnet/docs/phase-5c4-visits.md`

Creados:

- `dotnet/tests/SeNaSaVisits.UnitTests/Application/VisitMutationTransactionTests.cs`
- `dotnet/tests/SeNaSaVisits.UnitTests/Infrastructure/VisitConcurrencySqlContractTests.cs`
- `dotnet/docs/phase-5c4-0-visit-concurrency-review.md`

El estado Git completo incluye además cambios locales previos de otras fases; se
listará en la entrega sin atribuirlos a este trabajo.

## 21. Riesgos pendientes

- Certificar hints, bloqueo/range-lock, interacción con plan/índices,
  aislamiento, deadlocks, carga, y dos sesiones concurrentes reales en SQL
  Server autorizado (Fase 4C).
- Confirmar triggers existentes en la instancia objetivo. La revisión de
  archivos versionados no detecta DDL externo.
- Verificar que todas las escrituras relevantes de visitas usan este flujo
  condicional; escrituras directas por otras aplicaciones no están bajo este
  lock protocol.
- Política de conflicto para la misma columna es last-writer-wins, no optimistic
  concurrency.
- No se ejecutó prueba integrada contra proveedor ni rollback real del servidor.

## 22. Limitaciones de pruebas offline

Las pruebas unitarias prueban orden del servicio, propagación del scope,
rollback contractual, composición SQL y parámetros. No demuestran que SqlClient
envíe exactamente los locks efectivos en la versión/compatibilidad/aislamiento
de la base, que un plan cubra el rango esperado, que un trigger no cambie
posteriormente la fila, ni que SQL Server revierta físicamente el update/audit
juntos.

## 23. Conexiones y consultas

No se conectó a SQL Server. No se ejecutaron consultas, batches SQL, scripts ni
migraciones. Los tests solo construyen comandos y usan fakes; no invocan
`OpenAsync` ni `Execute*` sobre un servidor.

## 24. Esquema

No se modificaron Alembic, modelos SQLAlchemy, migraciones, tablas, columnas,
índices ni restricciones. La condición usa las columnas existentes `id`,
`branch_id`, `status`; la variable de tabla `@updated` es local al batch y no es
una tabla persistente.

## 25. Evaluación GO/NO-GO

**GO offline para la corrección del bloqueo de concurrencia**: contratos,
Application, Infrastructure y pruebas quedaron alineados; build y suite pasan.
**No se certifica concurrencia real de SQL Server.** Los seis endpoints siguen
ausentes y la Fase 5C.4 HTTP no se considera terminada. Detenerse aquí y esperar
autorización antes de retomar el controlador.
