import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { formatDateTime } from '@/lib/format';
import { useListParams, usePaged } from '@/lib/hooks';
import { Button } from '@/components/ui/Button';
import { Card, InfoGrid, PageHeader } from '@/components/ui/Card';
import { DataTable, Pagination } from '@/components/ui/DataTable';
import { FilterBar, FilterItem } from '@/components/ui/FilterBar';
import { Input } from '@/components/ui/form';
import { Modal } from '@/components/ui/Modal';
import { Badge } from '@/components/ui/Badge';
import { JsonView } from '@/components/shared/JsonView';
import { hasRecordPicker, RecordPicker, UserSelect } from '@/components/shared/pickers';

interface AuditLog { id: number; userId?: number; actorType: string; actorName?: string; action: string; entityType: string; entityId?: number; oldValues?: string; newValues?: string; ipAddress?: string; correlationId?: string; createdAt: string }

export default function AuditLogsPage() {
  const { t } = useTranslation();
  const lp = useListParams();
  const list = usePaged<AuditLog>('audit-logs', lp.query);
  const [sel, setSel] = useState<AuditLog | null>(null);
  const f = lp.params.filters;
  return (
    <div>
      <PageHeader title={t('audit.title')} />
      <Card bodyClassName="p-0">
        <FilterBar onReset={lp.reset}>
          <FilterItem label={t('audit.entityType')}><Input value={f.entityType ?? ''} onChange={(e) => { lp.setFilter('entityType', e.target.value.toUpperCase()); lp.setFilter('entityId', ''); }} /></FilterItem>
          <FilterItem label={t('audit.entityId')} className={hasRecordPicker(f.entityType) ? 'w-56' : 'w-28'}>
            {hasRecordPicker(f.entityType)
              ? <RecordPicker entityType={f.entityType} value={f.entityId ? Number(f.entityId) : null} onChange={(id) => lp.setFilter('entityId', id ? String(id) : '')} placeholder={t('common.all')} />
              : <Input type="number" value={f.entityId ?? ''} onChange={(e) => lp.setFilter('entityId', e.target.value)} />}
          </FilterItem>
          <FilterItem label={t('audit.action')}><Input value={f.action ?? ''} onChange={(e) => lp.setFilter('action', e.target.value)} /></FilterItem>
          <FilterItem label={t('audit.actor')}><UserSelect value={f.userId ? Number(f.userId) : null} onChange={(v) => lp.setFilter('userId', v ? String(v) : '')} placeholder={t('common.all')} /></FilterItem>
          <FilterItem label={t('common.from')} className="w-36"><Input type="date" value={f.from ?? ''} onChange={(e) => lp.setFilter('from', e.target.value)} /></FilterItem>
          <FilterItem label={t('common.to')} className="w-36"><Input type="date" value={f.to ?? ''} onChange={(e) => lp.setFilter('to', e.target.value)} /></FilterItem>
        </FilterBar>
        <DataTable<AuditLog> rows={list.data?.items} loading={list.isLoading} fetching={list.isFetching} error={list.error} onRetry={() => void list.refetch()} onRowClick={setSel} columns={[
          { key: 'createdAt', header: t('audit.at'), render: (a) => formatDateTime(a.createdAt) },
          { key: 'actor', header: t('audit.actor'), render: (a) => <span>{a.actorName ?? (a.userId ? `#${a.userId}` : '—')} <Badge>{a.actorType}</Badge></span> },
          { key: 'action', header: t('audit.action'), render: (a) => <code className="text-xs">{a.action}</code> },
          { key: 'entity', header: t('audit.entityType'), render: (a) => `${a.entityType}${a.entityId ? ` #${a.entityId}` : ''}` },
          { key: 'ipAddress', header: t('audit.ip') },
        ]} />
        {list.data && <Pagination page={lp.params.page} pageSize={lp.params.pageSize} total={list.data.total} onPage={lp.setPage} onPageSize={lp.setPageSize} />}
      </Card>
      <Modal open={!!sel} onClose={() => setSel(null)} size="xl" title={sel ? `${sel.action} · ${sel.entityType} #${sel.entityId ?? ''}` : ''} footer={<Button variant="secondary" onClick={() => setSel(null)}>{t('common.close')}</Button>}>
        {sel && (
          <div className="space-y-3">
            <InfoGrid cols={3} items={[{ label: t('audit.at'), value: formatDateTime(sel.createdAt) }, { label: t('audit.actor'), value: sel.actorName }, { label: t('audit.ip'), value: sel.ipAddress }]} />
            <div className="grid grid-cols-1 gap-3 lg:grid-cols-2">
              <div><div className="mb-1 text-xs font-medium text-slate-500">{t('audit.oldValues')}</div><JsonView value={sel.oldValues} /></div>
              <div><div className="mb-1 text-xs font-medium text-slate-500">{t('audit.newValues')}</div><JsonView value={sel.newValues} /></div>
            </div>
          </div>
        )}
      </Modal>
    </div>
  );
}
