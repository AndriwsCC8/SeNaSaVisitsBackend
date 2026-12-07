WITH application_tables AS
(
    SELECT t.*, s.name AS schema_name
    FROM sys.tables t JOIN sys.schemas s ON s.schema_id = t.schema_id
    WHERE t.is_ms_shipped = 0
      AND NOT (s.name = N'dbo' AND t.name IN (N'alembic_version', N'senasa_schema_migrations'))
)
SELECT
    JSON_QUERY((SELECT schema_name, name, temporal_type, is_memory_optimized
        FROM application_tables ORDER BY schema_name, name FOR JSON PATH)) AS tables,
    JSON_QUERY((SELECT t.schema_name, t.name AS table_name, c.column_id, c.name, ty.name AS type_name,
            c.max_length, c.precision, c.scale, c.is_nullable, c.is_computed, dc.definition AS default_definition,
            cc.definition AS computed_definition, cc.is_persisted,
            CONVERT(nvarchar(128), ic.seed_value) AS identity_seed,
            CONVERT(nvarchar(128), ic.increment_value) AS identity_increment,
            CASE WHEN c.collation_name <> CONVERT(sysname, DATABASEPROPERTYEX(DB_NAME(), 'Collation'))
                 THEN c.collation_name END AS column_collation
        FROM application_tables t JOIN sys.columns c ON c.object_id = t.object_id
        JOIN sys.types ty ON ty.user_type_id = c.user_type_id
        LEFT JOIN sys.default_constraints dc ON dc.object_id = c.default_object_id
        LEFT JOIN sys.computed_columns cc ON cc.object_id = c.object_id AND cc.column_id = c.column_id
        LEFT JOIN sys.identity_columns ic ON ic.object_id = c.object_id AND ic.column_id = c.column_id
        ORDER BY t.schema_name, t.name, c.column_id FOR JSON PATH)) AS columns,
    JSON_QUERY((SELECT t.schema_name, t.name AS table_name,
            CASE WHEN kc.is_system_named = 1 THEN NULL ELSE i.name END AS name,
            i.type, i.is_unique, i.is_primary_key, i.is_unique_constraint, i.is_disabled, i.filter_definition,
            JSON_QUERY((SELECT col.name, ix.key_ordinal, ix.is_descending_key, ix.is_included_column
                FROM sys.index_columns ix
                JOIN sys.columns col ON col.object_id = ix.object_id AND col.column_id = ix.column_id
                WHERE ix.object_id = i.object_id AND ix.index_id = i.index_id
                ORDER BY ix.index_column_id FOR JSON PATH)) AS columns
        FROM application_tables t JOIN sys.indexes i ON i.object_id = t.object_id AND i.index_id > 0 AND i.is_hypothetical = 0
        LEFT JOIN sys.key_constraints kc ON kc.parent_object_id = i.object_id AND kc.unique_index_id = i.index_id
        ORDER BY t.schema_name, t.name, i.is_primary_key DESC, i.is_unique_constraint DESC,
            CASE WHEN kc.is_system_named = 1 THEN INDEX_COL(QUOTENAME(t.schema_name) + N'.' + QUOTENAME(t.name), i.index_id, 1)
                ELSE i.name END
        FOR JSON PATH)) AS indexes,
    JSON_QUERY((SELECT t.schema_name, t.name AS table_name, ck.name, ck.definition, ck.is_disabled, ck.is_not_trusted
        FROM application_tables t JOIN sys.check_constraints ck ON ck.parent_object_id = t.object_id
        ORDER BY t.schema_name, t.name, ck.name FOR JSON PATH)) AS checks,
    JSON_QUERY((SELECT t.schema_name, t.name AS table_name, c.name AS column_name,
            fkc.constraint_column_id, SCHEMA_NAME(rt.schema_id) AS referenced_schema,
            rt.name AS referenced_table, rc.name AS referenced_column,
            fk.delete_referential_action, fk.update_referential_action, fk.is_disabled, fk.is_not_trusted
        FROM application_tables t JOIN sys.foreign_keys fk ON fk.parent_object_id = t.object_id
        JOIN sys.foreign_key_columns fkc ON fkc.constraint_object_id = fk.object_id
        JOIN sys.columns c ON c.object_id = fkc.parent_object_id AND c.column_id = fkc.parent_column_id
        JOIN sys.tables rt ON rt.object_id = fkc.referenced_object_id
        JOIN sys.columns rc ON rc.object_id = fkc.referenced_object_id AND rc.column_id = fkc.referenced_column_id
        ORDER BY t.schema_name, t.name, c.name, rt.name, rc.name, fkc.constraint_column_id FOR JSON PATH)) AS foreign_keys,
    JSON_QUERY((SELECT t.schema_name, t.name AS table_name, tr.name, tr.is_disabled, sm.definition
        FROM application_tables t JOIN sys.triggers tr ON tr.parent_id = t.object_id
        LEFT JOIN sys.sql_modules sm ON sm.object_id = tr.object_id
        ORDER BY t.schema_name, t.name, tr.name FOR JSON PATH)) AS triggers
FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;
