#!/usr/bin/env bash
# Regenerates docs/DATABASE_DESIGN.md from a database on which all migrations have run.
# Usage: SQLCMD_CONTAINER=crmsql DB=crm_live SA_PASSWORD=... tools/gen-db-doc.sh
set -euo pipefail
# Also emits a Mermaid erDiagram per schema from the live foreign keys and the spec -> implementation mapping (MAPPING in db-doc/gendb.py).
cd "$(dirname "$0")/db-doc"
: "${SQLCMD_CONTAINER:=crmsql}" "${DB:?set DB}" "${SA_PASSWORD:?set SA_PASSWORD}"
Q() { docker exec "$SQLCMD_CONTAINER" /opt/mssql-tools18/bin/sqlcmd -C -I -S localhost -U sa -P "$SA_PASSWORD" -d "$DB" -h -1 -W -s $'\t' "$@"; }
docker cp cols.sql "$SQLCMD_CONTAINER":/tmp/cols.sql
Q -i /tmp/cols.sql > cols.tsv
Q -Q "SET NOCOUNT ON; SELECT schema_name(t.schema_id), t.name, i.name, i.is_unique, ISNULL(i.filter_definition,''), STRING_AGG(c.name, ', ') WITHIN GROUP (ORDER BY ic.key_ordinal) FROM sys.indexes i JOIN sys.tables t ON t.object_id=i.object_id JOIN sys.index_columns ic ON ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.is_included_column=0 JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id WHERE i.is_primary_key=0 AND i.type>0 AND schema_name(t.schema_id)<>'dbo' GROUP BY t.schema_id, t.name, i.name, i.is_unique, i.filter_definition ORDER BY 1,2,3" > idx.tsv
Q -Q "SET NOCOUNT ON; SELECT schema_name(schema_id), name FROM sys.views WHERE schema_name(schema_id)<>'dbo'" > views.tsv
Q -Q "SET NOCOUNT ON; SELECT schema_name(pt.schema_id), pt.name, STRING_AGG(pc.name, ', ') WITHIN GROUP (ORDER BY fkc.constraint_column_id), schema_name(rt.schema_id), rt.name, MAX(CAST(pc.is_nullable AS int)) FROM sys.foreign_keys fk JOIN sys.tables pt ON pt.object_id=fk.parent_object_id JOIN sys.tables rt ON rt.object_id=fk.referenced_object_id JOIN sys.foreign_key_columns fkc ON fkc.constraint_object_id=fk.object_id JOIN sys.columns pc ON pc.object_id=fkc.parent_object_id AND pc.column_id=fkc.parent_column_id WHERE schema_name(pt.schema_id)<>'dbo' GROUP BY pt.schema_id, pt.name, rt.schema_id, rt.name, fk.name ORDER BY 1,2,3" > fks.tsv
python3 -I gendb.py ../../docs/DATABASE_DESIGN.md
rm -f cols.tsv idx.tsv views.tsv fks.tsv
