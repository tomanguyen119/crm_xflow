SET NOCOUNT ON;
SELECT s.name, t.name, c.name,
  CASE WHEN ty.name IN ('nvarchar','varchar','char','nchar','varbinary') THEN ty.name+'('+CASE WHEN c.max_length=-1 THEN 'max' WHEN ty.name IN ('nvarchar','nchar') THEN CAST(c.max_length/2 AS varchar) ELSE CAST(c.max_length AS varchar) END+')'
       WHEN ty.name IN ('decimal','numeric') THEN ty.name+'('+CAST(c.precision AS varchar)+','+CAST(c.scale AS varchar)+')' ELSE ty.name END,
  CASE WHEN c.is_nullable=1 THEN 'NULL' ELSE 'NOT NULL' END,
  CASE WHEN EXISTS (SELECT 1 FROM sys.index_columns ic JOIN sys.indexes i ON i.object_id=ic.object_id AND i.index_id=ic.index_id WHERE i.is_primary_key=1 AND ic.object_id=c.object_id AND ic.column_id=c.column_id) THEN 'PK' ELSE '' END,
  ISNULL((SELECT TOP 1 schema_name(rt.schema_id)+'.'+rt.name FROM sys.foreign_key_columns fk JOIN sys.tables rt ON rt.object_id=fk.referenced_object_id WHERE fk.parent_object_id=c.object_id AND fk.parent_column_id=c.column_id),''),
  CASE WHEN c.is_computed=1 THEN 'computed' WHEN c.is_identity=1 THEN 'identity' ELSE '' END
FROM sys.columns c JOIN sys.tables t ON t.object_id=c.object_id JOIN sys.schemas s ON s.schema_id=t.schema_id JOIN sys.types ty ON ty.user_type_id=c.user_type_id
WHERE s.name<>'dbo' ORDER BY s.name, t.name, c.column_id;
