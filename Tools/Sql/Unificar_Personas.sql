/*
  Unificar dos fichas de la misma persona (por ejemplo, un docente cargado dos veces desde el Excel:
  una con el nombre completo y otra solo con el apellido).

  Qué hace (todo en una transacción; si algo falla no cambia nada):
    1. Valida que KeepId y DropId existan, sean distintos y tengan nombre (Interns o Externs).
    2. Muestra los dos nombres y cuántas filas apuntan a DropId en cada columna con FK hacia People.
    3. Con Apply=1:
       - repunta a KeepId todas esas columnas (las que no son de herencia ni de cascada);
       - pasa a KeepId los alias de DropId que KeepId no tenga (sin marcarlos preferidos);
       - desactiva los roles de DropId y deja su ficha Inactiva.
       NO borra la persona: queda como historial.
    Con Apply distinto de 1 es un ensayo: muestra lo que haría y deshace todo.

  Uso (siempre primero el ensayo y con un respaldo previo de la base):
    sqlcmd -S <servidor> -d <base> -I -b -v KeepId=10 DropId=20 Apply=0 -i Unificar_Personas.sql
    sqlcmd -S <servidor> -d <base> -I -b -v KeepId=10 DropId=20 Apply=1 -i Unificar_Personas.sql

  Es idempotente: si DropId ya no tiene referencias y está inactiva, termina con «Ya estaba unificada».
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;

DECLARE @KeepId int = $(KeepId);
DECLARE @DropId int = $(DropId);
DECLARE @Apply bit = CASE WHEN '$(Apply)' = '1' THEN 1 ELSE 0 END;

IF @KeepId = @DropId THROW 50001, N'KeepId y DropId deben ser distintos.', 1;
IF NOT EXISTS (SELECT 1 FROM dbo.People WHERE Id = @KeepId) THROW 50002, N'KeepId no existe en People.', 1;
IF NOT EXISTS (SELECT 1 FROM dbo.People WHERE Id = @DropId) THROW 50003, N'DropId no existe en People.', 1;

DECLARE @KeepName nvarchar(300) = COALESCE((SELECT Name FROM dbo.Interns WHERE Id = @KeepId), (SELECT Name FROM dbo.Externs WHERE Id = @KeepId));
DECLARE @DropName nvarchar(300) = COALESCE((SELECT Name FROM dbo.Interns WHERE Id = @DropId), (SELECT Name FROM dbo.Externs WHERE Id = @DropId));
IF @KeepName IS NULL OR @DropName IS NULL THROW 50004, N'Las dos personas deben tener nombre en Interns o Externs.', 1;

PRINT N'Se conserva: ' + CAST(@KeepId AS nvarchar(20)) + N' · ' + @KeepName;
PRINT N'Se unifica:  ' + CAST(@DropId AS nvarchar(20)) + N' · ' + @DropName;

-- Columnas con FK hacia People que se repuntan (se excluyen la herencia TPT y las tablas propias de la persona).
DECLARE @Refs TABLE (SchemaName sysname, TableName sysname, ColumnName sysname, DropRows int NULL, KeepRows int NULL);
INSERT INTO @Refs (SchemaName, TableName, ColumnName)
SELECT s.name, t.name, c.name
FROM sys.foreign_keys fk
JOIN sys.foreign_key_columns fkc ON fkc.constraint_object_id = fk.object_id
JOIN sys.tables t ON t.object_id = fk.parent_object_id
JOIN sys.schemas s ON s.schema_id = t.schema_id
JOIN sys.columns c ON c.object_id = fkc.parent_object_id AND c.column_id = fkc.parent_column_id
WHERE fk.referenced_object_id = OBJECT_ID(N'dbo.People')
  AND fk.delete_referential_action <> 1   -- sin cascada
  AND t.name NOT IN (N'Interns', N'Externs', N'PersonAliases', N'PersonRoleAssignments');

DECLARE @s sysname, @t sysname, @c sysname, @sql nvarchar(max), @n int;
DECLARE refs CURSOR LOCAL FAST_FORWARD FOR SELECT SchemaName, TableName, ColumnName FROM @Refs;
OPEN refs;
FETCH NEXT FROM refs INTO @s, @t, @c;
WHILE @@FETCH_STATUS = 0
BEGIN
    SET @sql = N'SELECT @n = COUNT(*) FROM ' + QUOTENAME(@s) + N'.' + QUOTENAME(@t) + N' WHERE ' + QUOTENAME(@c) + N' = @id';
    EXEC sp_executesql @sql, N'@id int, @n int OUTPUT', @id = @DropId, @n = @n OUTPUT;
    UPDATE @Refs SET DropRows = @n WHERE SchemaName = @s AND TableName = @t AND ColumnName = @c;
    EXEC sp_executesql @sql, N'@id int, @n int OUTPUT', @id = @KeepId, @n = @n OUTPUT;
    UPDATE @Refs SET KeepRows = @n WHERE SchemaName = @s AND TableName = @t AND ColumnName = @c;
    FETCH NEXT FROM refs INTO @s, @t, @c;
END
CLOSE refs; DEALLOCATE refs;

SELECT TableName + N'.' + ColumnName AS Columna, KeepRows AS FilasQueSeConserva, DropRows AS FilasQueSeUnifica
FROM @Refs WHERE DropRows > 0 OR KeepRows > 0 ORDER BY TableName, ColumnName;

IF NOT EXISTS (SELECT 1 FROM @Refs WHERE DropRows > 0)
   AND EXISTS (SELECT 1 FROM dbo.People WHERE Id = @DropId AND Status = 1)
BEGIN
    PRINT N'Ya estaba unificada: no queda nada que apunte a la ficha unificada y está inactiva.';
    RETURN;
END

BEGIN TRANSACTION;

DECLARE upd CURSOR LOCAL FAST_FORWARD FOR SELECT SchemaName, TableName, ColumnName FROM @Refs WHERE DropRows > 0;
OPEN upd;
FETCH NEXT FROM upd INTO @s, @t, @c;
WHILE @@FETCH_STATUS = 0
BEGIN
    SET @sql = N'UPDATE ' + QUOTENAME(@s) + N'.' + QUOTENAME(@t) + N' SET ' + QUOTENAME(@c) + N' = @keep WHERE ' + QUOTENAME(@c) + N' = @drop';
    EXEC sp_executesql @sql, N'@keep int, @drop int', @keep = @KeepId, @drop = @DropId;
    PRINT N'Repuntado: ' + @t + N'.' + @c + N' (' + CAST(@@ROWCOUNT AS nvarchar(20)) + N' filas)';
    FETCH NEXT FROM upd INTO @s, @t, @c;
END
CLOSE upd; DEALLOCATE upd;

-- Alias: pasan los que la ficha que se conserva no tiene; los duplicados se quitan de la unificada.
UPDATE a SET PersonId = @KeepId, IsPreferred = 0
FROM dbo.PersonAliases a
WHERE a.PersonId = @DropId
  AND NOT EXISTS (SELECT 1 FROM dbo.PersonAliases k WHERE k.PersonId = @KeepId AND k.NormalizedAlias = a.NormalizedAlias);
DELETE FROM dbo.PersonAliases WHERE PersonId = @DropId;  -- solo quedan los duplicados exactos de la que se conserva

-- Roles y estado: la ficha unificada queda inactiva (no se borra).
UPDATE dbo.PersonRoleAssignments SET IsActive = 0 WHERE PersonId = @DropId AND IsActive = 1;
UPDATE dbo.People SET Status = 1, LastModifiedDate = SYSUTCDATETIME() WHERE Id = @DropId;
UPDATE dbo.Interns SET InternStatus = 1 WHERE Id = @DropId;

IF @Apply = 1
BEGIN
    COMMIT TRANSACTION;
    PRINT N'Aplicado: la ficha ' + CAST(@DropId AS nvarchar(20)) + N' quedó unificada en ' + CAST(@KeepId AS nvarchar(20)) + N'.';
END
ELSE
BEGIN
    ROLLBACK TRANSACTION;
    PRINT N'Ensayo: no se cambió nada. Corra de nuevo con Apply=1 para aplicar.';
END
