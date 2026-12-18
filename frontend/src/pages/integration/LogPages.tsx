import { useState } from 'react';
import { RotateCw } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { IntegrationRequestStatuses, SyncLogStatuses } from '@/lib/codes';
import { formatDateTime } from '@/lib/format';
import { useApiMutation, useApiQuery, useListParams, usePaged } from '@/lib/hooks';
import { Button } from '@/components/ui/Button';
import { Card, InfoGrid, PageHeader } from '@/components/ui/Card';
import { DataTable, Pagination } from '@/components/ui/DataTable';
import { FilterBar, FilterItem } from '@/components/ui/FilterBar';
import { EnumSelect, Input, Select } from '@/components/ui/form';
import { Modal } from '@/components/ui/Modal';
import { Badge, StatusBadge } from '@/components/ui/Badge';
import { JsonView } from '@/components/shared/JsonView';
import type { IntegrationApp } from './ApplicationsPage';

function AppFilter({ value, onChange }: { value: string; onChange: (v: string) => void }) {
  const { t } = useTranslation();
  const apps = usePaged<IntegrationApp>('integration/applications', {});
  return (
    <FilterItem label={t('integration.application')}>
      <Select value={value} onChange={(e) => onChange(e.target.value)}>
        <option value="">{t('common.all')}</option>
        {(apps.data?.items ?? []).map((a) => <option key={a.id} value={a.id}>{a.name}</option>)}
      </Select>
    </FilterItem>
  );
}

interface RequestLog { id: number; applicationId: number; applicationName?: string; endpoint: string; idempotencyKey: string; status: string; resultEntityType?: string; resultEntityId?: number; isDuplicateLead?: boolean; errorMessage?: string; ipAddress?: string; receivedAt: string; processedAt?: string; payloadJson?: string; resultJson?: string }

function Detail<T extends object>({ row, onClose, title, fields }: { row: T | null; onClose: () => void; title: string; fields: (r: T) => { label: string; value: React.ReactNode; full?: boolean }[] }) {
  const { t } = useTranslation();
  return (
    <Modal open={!!row} onClose={onClose} size="lg" title={title} footer={<Button variant="secondary" onClick={onClose}>{t('common.close')}</Button>}>
      {row && <InfoGrid items={fields(row)} />}
    </Modal>
  );
}

export function RequestLogTable({ applicationId }: { applicationId?: number }) {
  const { t } = useTranslation();
  const lp = useListParams();
  const [sel, setSel] = useState<RequestLog | null>(null);
  const appFilter = applicationId ? String(applicationId) : lp.params.filters.applicationId;
  const list = usePaged<RequestLog>('integration/requests', { ...lp.query, applicationId: appFilter });
  // GET {id} returns the full payload/result JSON
  const detail = useApiQuery<RequestLog>(['integration/requests', sel?.id], sel ? `integration/requests/${sel.id}` : null);
  const full = sel ? { ...sel, ...(detail.data ?? {}) } : null;
  const f = lp.params.filters;
  return (
    <>
      <FilterBar onReset={lp.reset}>
        {!applicationId && <AppFilter value={f.applicationId ?? ''} onChange={(v) => lp.setFilter('applicationId', v)} />}
        <FilterItem label={t('common.status')}><EnumSelect group="requestStatus" codes={IntegrationRequestStatuses} placeholder={t('common.all')} value={f.status ?? ''} onChange={(e) => lp.setFilter('status', e.target.value)} /></FilterItem>
        <FilterItem label={t('common.from')} className="w-36"><Input type="date" value={f.from ?? ''} onChange={(e) => lp.setFilter('from', e.target.value)} /></FilterItem>
        <FilterItem label={t('common.to')} className="w-36"><Input type="date" value={f.to ?? ''} onChange={(e) => lp.setFilter('to', e.target.value)} /></FilterItem>
      </FilterBar>
      <DataTable<RequestLog> rows={list.data?.items} loading={list.isLoading} fetching={list.isFetching} error={list.error} onRetry={() => void list.refetch()} onRowClick={setSel} columns={[
        { key: 'receivedAt', header: t('integration.receivedAt'), render: (r) => formatDateTime(r.receivedAt) },
        ...(applicationId ? [] : [{ key: 'app', header: t('integration.application'), render: (r: RequestLog) => r.applicationName ?? `#${r.applicationId}` }]),
        { key: 'endpoint', header: t('integration.endpoint'), render: (r) => <code className="text-xs">{r.endpoint}</code> },
        { key: 'status', header: t('common.status'), render: (r) => <span className="flex gap-1"><StatusBadge group="requestStatus" code={r.status} />{r.isDuplicateLead && <Badge tone="warning">{t('integration.duplicateLead')}</Badge>}</span> },
        { key: 'result', header: t('integration.result'), render: (r) => (r.resultEntityType ? `${r.resultEntityType} #${r.resultEntityId}` : '—') },
        { key: 'ipAddress', header: t('integration.ip') },
        { key: 'errorMessage', header: t('integration.errorMessage'), render: (r) => <span className="line-clamp-1 text-red-700">{r.errorMessage}</span> },
      ]} />
      {list.data && <Pagination page={lp.params.page} pageSize={lp.params.pageSize} total={list.data.total} onPage={lp.setPage} onPageSize={lp.setPageSize} />}
      <Detail row={full} onClose={() => setSel(null)} title={t('integration.requests')} fields={(r) => [
        { label: t('integration.endpoint'), value: r.endpoint },
        { label: t('integration.idempotencyKey'), value: <code className="text-xs">{r.idempotencyKey}</code> },
        { label: t('integration.receivedAt'), value: formatDateTime(r.receivedAt) },
        { label: t('integration.processedAt'), value: formatDateTime(r.processedAt) },
        { label: t('integration.errorMessage'), value: r.errorMessage, full: true },
        { label: t('integration.payload'), value: <JsonView value={r.payloadJson} />, full: true },
        { label: t('integration.result'), value: <JsonView value={r.resultJson} />, full: true },
      ]} />
    </>
  );
}

export function RequestsPage() {
  const { t } = useTranslation();
  return (
    <div>
      <PageHeader title={t('integration.requests')} />
      <Card bodyClassName="p-0"><RequestLogTable /></Card>
    </div>
  );
}

interface SyncLog { id: number; applicationId: number; applicationName?: string; eventType: string; entityType: string; entityId: number; status: string; attempts: number; nextAttemptAt?: string; responseStatus?: number; lastError?: string; sentAt?: string; createdAt?: string; payloadJson?: string }

export function SyncLogsPage() {
  const { t } = useTranslation();
  const lp = useListParams();
  const [sel, setSel] = useState<SyncLog | null>(null);
  const list = usePaged<SyncLog>('integration/sync-logs', lp.query);
  const retry = useApiMutation({ fn: (id: number) => api.post(`integration/sync-logs/${id}/retry`), invalidate: [['integration/sync-logs']], success: t('integration.retried') });
  const f = lp.params.filters;
  return (
    <div>
      <PageHeader title={t('integration.syncLogs')} />
      <Card bodyClassName="p-0">
        <FilterBar onReset={lp.reset}>
          <AppFilter value={f.applicationId ?? ''} onChange={(v) => lp.setFilter('applicationId', v)} />
          <FilterItem label={t('common.status')}><EnumSelect group="syncStatus" codes={SyncLogStatuses} placeholder={t('common.all')} value={f.status ?? ''} onChange={(e) => lp.setFilter('status', e.target.value)} /></FilterItem>
        </FilterBar>
        <DataTable<SyncLog> rows={list.data?.items} loading={list.isLoading} fetching={list.isFetching} error={list.error} onRetry={() => void list.refetch()} onRowClick={setSel} columns={[
          { key: 'createdAt', header: t('common.createdAt'), render: (r) => formatDateTime(r.createdAt) },
          { key: 'app', header: t('integration.application'), render: (r) => r.applicationName ?? `#${r.applicationId}` },
          { key: 'eventType', header: t('integration.eventType'), render: (r) => <code className="text-xs">{r.eventType}</code> },
          { key: 'entity', header: t('integration.entity'), render: (r) => `${r.entityType} #${r.entityId}` },
          { key: 'status', header: t('common.status'), render: (r) => <StatusBadge group="syncStatus" code={r.status} /> },
          { key: 'attempts', header: t('integration.attempts'), align: 'right' },
          { key: 'responseStatus', header: t('integration.responseStatus'), align: 'right' },
          { key: 'lastError', header: t('integration.errorMessage'), render: (r) => <span className="line-clamp-1 text-red-700">{r.lastError}</span> },
          { key: 'actions', header: '', align: 'right', render: (r) => (r.status === 'FAILED' || r.status === 'DEAD') && (
            <Button size="sm" variant="secondary" icon={<RotateCw className="h-4 w-4" />} loading={retry.isPending && retry.variables === r.id} onClick={(e) => { e.stopPropagation(); retry.mutate(r.id); }}>{t('integration.retry')}</Button>
          ) },
        ]} />
        {list.data && <Pagination page={lp.params.page} pageSize={lp.params.pageSize} total={list.data.total} onPage={lp.setPage} onPageSize={lp.setPageSize} />}
      </Card>
      <Detail row={sel} onClose={() => setSel(null)} title={t('integration.syncLogs')} fields={(r) => [
        { label: t('integration.eventType'), value: r.eventType }, { label: t('integration.attempts'), value: r.attempts },
        { label: t('common.createdAt'), value: formatDateTime(r.nextAttemptAt) }, { label: t('automation.sentAt'), value: formatDateTime(r.sentAt) },
        { label: t('integration.errorMessage'), value: r.lastError, full: true }, { label: t('integration.payload'), value: <JsonView value={r.payloadJson} />, full: true },
      ]} />
    </div>
  );
}

interface WebhookEvent { id: number; applicationId: number; applicationName?: string; eventId: string; eventType: string; occurredAt?: string; status: string; leadId?: number; errorMessage?: string; receivedAt: string; payloadJson?: string }

export function WebhookEventsPage() {
  const { t } = useTranslation();
  const lp = useListParams();
  const [sel, setSel] = useState<WebhookEvent | null>(null);
  const list = usePaged<WebhookEvent>('integration/webhook-events', lp.query);
  const f = lp.params.filters;
  return (
    <div>
      <PageHeader title={t('integration.webhookEvents')} />
      <Card bodyClassName="p-0">
        <FilterBar onReset={lp.reset}><AppFilter value={f.applicationId ?? ''} onChange={(v) => lp.setFilter('applicationId', v)} /></FilterBar>
        <DataTable<WebhookEvent> rows={list.data?.items} loading={list.isLoading} error={list.error} onRetry={() => void list.refetch()} onRowClick={setSel} columns={[
          { key: 'receivedAt', header: t('integration.receivedAt'), render: (r) => formatDateTime(r.receivedAt) },
          { key: 'app', header: t('integration.application'), render: (r) => r.applicationName ?? `#${r.applicationId}` },
          { key: 'eventType', header: t('integration.eventType'), render: (r) => <code className="text-xs">{r.eventType}</code> },
          { key: 'eventId', header: t('integration.eventId'), render: (r) => <code className="text-xs">{r.eventId}</code> },
          { key: 'status', header: t('common.status'), render: (r) => <StatusBadge group="webhookStatus" code={r.status} /> },
          { key: 'leadId', header: 'Lead', render: (r) => (r.leadId ? `#${r.leadId}` : '—') },
          { key: 'errorMessage', header: t('integration.errorMessage'), render: (r) => <span className="line-clamp-1 text-red-700">{r.errorMessage}</span> },
        ]} />
        {list.data && <Pagination page={lp.params.page} pageSize={lp.params.pageSize} total={list.data.total} onPage={lp.setPage} onPageSize={lp.setPageSize} />}
      </Card>
      <Detail row={sel} onClose={() => setSel(null)} title={t('integration.webhookEvents')} fields={(r) => [
        { label: t('integration.eventType'), value: r.eventType }, { label: t('integration.eventId'), value: r.eventId },
        { label: t('integration.errorMessage'), value: r.errorMessage, full: true }, { label: t('integration.payload'), value: <JsonView value={r.payloadJson} />, full: true },
      ]} />
    </div>
  );
}
