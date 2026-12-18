import { useEffect, useState } from 'react';
import { History, KeyRound, Pencil, Plus, RotateCw, Send } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { SyncLogStatuses } from '@/lib/codes';
import { formatDateTime } from '@/lib/format';
import { useApiMutation, useApiQuery, useListParams, usePaged } from '@/lib/hooks';
import { tx } from '@/lib/i18n-helpers';
import { OutboundEventCodes, codeKey, validateSubscriptionForm, type SubscriptionForm, type WebhookSubscription } from '@/lib/integrationX';
import { Badge, BoolBadge, StatusBadge } from '@/components/ui/Badge';
import { Button } from '@/components/ui/Button';
import { Card, InfoGrid } from '@/components/ui/Card';
import { DataTable, Pagination } from '@/components/ui/DataTable';
import { FilterBar, FilterItem } from '@/components/ui/FilterBar';
import { EnumSelect, Field, Input, Toggle } from '@/components/ui/form';
import { ConfirmDialog, Modal } from '@/components/ui/Modal';
import { JsonView } from '@/components/shared/JsonView';
import { SecretRevealDialog } from '@/components/shared/SecretReveal';
import { CodeChecklist } from './CodeChecklist';

export interface Delivery {
  id: number; applicationId: number; applicationCode?: string; subscriptionId?: number | null; subscriptionName?: string | null; redeliveryOfId?: number | null;
  eventType: string; entityType: string; entityId: number; status: string; attempts: number; nextAttemptAt?: string; responseStatus?: number | null;
  lastError?: string | null; createdAt: string; sentAt?: string | null; payloadJson?: string;
}

/** Outbound delivery log of an application (optionally one subscription) with redelivery. */
export function DeliveriesTable({ applicationId, subscriptionId }: { applicationId: number; subscriptionId?: number }) {
  const { t } = useTranslation();
  const lp = useListParams();
  const [sel, setSel] = useState<Delivery | null>(null);
  const list = usePaged<Delivery>('integration/sync-logs', { ...lp.query, applicationId, subscriptionId });
  const redeliver = useApiMutation({
    fn: (id: number) => api.post<Delivery>(`integration/sync-logs/${id}/redeliver`),
    invalidate: [['integration/sync-logs'], ['integration/applications', applicationId, 'subscriptions']],
    success: (r) => (r.status === 'SENT' ? t('integrationX.deliveries.redelivered') : t('integrationX.deliveries.queued')),
  });
  const f = lp.params.filters;
  return (
    <>
      <FilterBar onReset={lp.reset}>
        <FilterItem label={t('common.status')}><EnumSelect group="syncStatus" codes={SyncLogStatuses} placeholder={t('common.all')} value={f.status ?? ''} onChange={(e) => lp.setFilter('status', e.target.value)} /></FilterItem>
      </FilterBar>
      <DataTable<Delivery> rows={list.data?.items} loading={list.isLoading} fetching={list.isFetching} error={list.error} onRetry={() => void list.refetch()} onRowClick={setSel}
        empty={t('integrationX.deliveries.empty')}
        columns={[
          { key: 'createdAt', header: t('common.createdAt'), render: (r) => formatDateTime(r.createdAt) },
          { key: 'eventType', header: t('integration.eventType'), render: (r) => <code className="text-xs">{r.eventType}</code> },
          ...(subscriptionId ? [] : [{ key: 'subscription', header: t('integrationX.subscriptions.one'), render: (r: Delivery) => r.subscriptionName ?? <span className="text-slate-500">{t('integrationX.deliveries.legacyCallback')}</span> }]),
          { key: 'entity', header: t('integration.entity'), render: (r) => `${r.entityType} #${r.entityId}` },
          { key: 'status', header: t('common.status'), render: (r) => <span className="flex gap-1"><StatusBadge group="syncStatus" code={r.status} />{r.redeliveryOfId && <Badge tone="info">{t('integrationX.deliveries.redelivery')}</Badge>}</span> },
          { key: 'attempts', header: t('integration.attempts'), align: 'right' },
          { key: 'responseStatus', header: t('integration.responseStatus'), align: 'right' },
          { key: 'lastError', header: t('integration.errorMessage'), render: (r) => <span className="line-clamp-1 text-red-700">{r.lastError}</span> },
          { key: 'actions', header: '', align: 'right', render: (r) => r.status !== 'PENDING' && (
            <Button size="sm" variant="secondary" icon={<RotateCw className="h-4 w-4" />} loading={redeliver.isPending && redeliver.variables === r.id}
              onClick={(e) => { e.stopPropagation(); redeliver.mutate(r.id); }}>{t('integrationX.deliveries.redeliver')}</Button>
          ) },
        ]} />
      {list.data && <Pagination page={lp.params.page} pageSize={lp.params.pageSize} total={list.data.total} onPage={lp.setPage} onPageSize={lp.setPageSize} />}
      <Modal open={!!sel} onClose={() => setSel(null)} size="lg" title={t('integrationX.deliveries.title')} footer={<Button variant="secondary" onClick={() => setSel(null)}>{t('common.close')}</Button>}>
        {sel && <InfoGrid items={[
          { label: t('integration.eventType'), value: sel.eventType }, { label: t('integration.attempts'), value: sel.attempts },
          { label: t('integrationX.deliveries.nextAttempt'), value: formatDateTime(sel.nextAttemptAt) }, { label: t('automation.sentAt'), value: formatDateTime(sel.sentAt) },
          ...(sel.redeliveryOfId ? [{ label: t('integrationX.deliveries.redeliveryOf'), value: `#${sel.redeliveryOfId}` }] : []),
          { label: t('integration.errorMessage'), value: sel.lastError, full: true },
          { label: t('integration.payload'), value: <JsonView value={sel.payloadJson} />, full: true },
        ]} />}
      </Modal>
    </>
  );
}

function SubscriptionFormModal({ applicationId, sub, open, onClose, onCreated }: {
  applicationId: number; sub: WebhookSubscription | null; open: boolean; onClose: () => void; onCreated: (secret: string) => void;
}) {
  const { t } = useTranslation();
  const [f, setF] = useState<SubscriptionForm>({ name: '', url: '', eventTypes: [], isActive: true });
  const [touched, setTouched] = useState(false);
  useEffect(() => {
    if (!open) return;
    setTouched(false);
    setF(sub ? { name: sub.name, url: sub.url, eventTypes: sub.eventTypes, isActive: sub.isActive } : { name: '', url: '', eventTypes: [], isActive: true });
  }, [open, sub]);
  const errors = validateSubscriptionForm(f);
  const err = (k: keyof SubscriptionForm) => (touched && errors[k] ? (errors[k] === 'invalid' ? t('validation.https') : t('validation.required')) : undefined);
  const base = `integration/applications/${applicationId}/subscriptions`;
  const save = useApiMutation<void, { secret?: string }>({
    fn: () => {
      const body = { name: f.name.trim(), url: f.url.trim(), eventTypes: f.eventTypes, isActive: f.isActive };
      return sub ? api.put<{ secret?: string }>(`${base}/${sub.id}`, { ...body, rowVersion: sub.rowVersion }) : api.post<{ secret?: string }>(base, body);
    },
    invalidate: [['integration/applications', applicationId, 'subscriptions']],
    success: t('integrationX.subscriptions.saved'),
    onSuccess: (r) => { onClose(); if (!sub && r?.secret) onCreated(r.secret); },
  });
  return (
    <Modal open={open} onClose={onClose} size="lg" title={sub ? t('integrationX.subscriptions.edit') : t('integrationX.subscriptions.add')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button>
        <Button loading={save.isPending} onClick={() => { setTouched(true); if (Object.keys(errors).length === 0) save.mutate(); }}>{t('common.save')}</Button></>}>
      <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
        <Field label={t('common.name')} required error={err('name')}><Input aria-label={t('common.name')} value={f.name} maxLength={200} onChange={(e) => setF({ ...f, name: e.target.value })} /></Field>
        <Field label={t('integrationX.subscriptions.url')} required error={err('url')}><Input aria-label={t('integrationX.subscriptions.url')} value={f.url} placeholder="https://" onChange={(e) => setF({ ...f, url: e.target.value })} /></Field>
        <Field label={t('integrationX.subscriptions.events')} required className="sm:col-span-2" error={err('eventTypes')}>
          <CodeChecklist kind="events" codes={OutboundEventCodes} value={f.eventTypes} onChange={(eventTypes) => setF({ ...f, eventTypes })} />
        </Field>
        <div className="sm:col-span-2"><Toggle checked={f.isActive} onChange={(isActive) => setF({ ...f, isActive })} label={t('common.isActive')} /></div>
      </div>
    </Modal>
  );
}

/** Outbound webhook subscriptions of an application: event types, URL, signing secret, test ping and delivery log. */
export function SubscriptionsPanel({ applicationId }: { applicationId: number }) {
  const { t } = useTranslation();
  const key = ['integration/applications', applicationId, 'subscriptions'];
  const q = useApiQuery<WebhookSubscription[]>(key, `integration/applications/${applicationId}/subscriptions`);
  const [edit, setEdit] = useState<WebhookSubscription | null | undefined>(undefined);
  const [secret, setSecret] = useState<string | null>(null);
  const [rotate, setRotate] = useState<WebhookSubscription | null>(null);
  const [log, setLog] = useState<WebhookSubscription | null>(null);
  const base = `integration/applications/${applicationId}/subscriptions`;
  const rotateM = useApiMutation({
    fn: (id: number) => api.post<{ callbackSecret: string }>(`${base}/${id}/rotate-secret`),
    invalidate: [key], success: false, onSuccess: (r) => { setRotate(null); setSecret(r.callbackSecret); },
  });
  const test = useApiMutation({
    fn: (id: number) => api.post<Delivery>(`${base}/${id}/test`),
    invalidate: [key, ['integration/sync-logs']],
    success: (r) => (r.status === 'SENT' ? t('integrationX.subscriptions.testOk') : t('integrationX.subscriptions.testFailed', { error: r.lastError ?? r.status })),
  });
  return (
    <Card title={t('integrationX.subscriptions.title')} bodyClassName="p-0"
      actions={<Button size="sm" icon={<Plus className="h-4 w-4" />} onClick={() => setEdit(null)}>{t('integrationX.subscriptions.add')}</Button>}>
      <DataTable<WebhookSubscription> rows={q.data} loading={q.isLoading} error={q.error} onRetry={() => void q.refetch()} empty={t('integrationX.subscriptions.empty')}
        columns={[
          { key: 'name', header: t('common.name'), render: (r) => <div><div className="font-medium">{r.name}</div><code className="text-xs text-slate-500">{r.url}</code></div> },
          { key: 'events', header: t('integrationX.subscriptions.events'), render: (r) => (
            <div className="flex max-w-md flex-wrap gap-1">{r.eventTypes.map((e) => <Badge key={e} tone="neutral">{tx(`integrationX.events.${codeKey(e)}`, { defaultValue: e })}</Badge>)}</div>
          ) },
          { key: 'isActive', header: t('common.status'), render: (r) => <BoolBadge value={r.isActive} yes={t('common.active')} no={t('common.inactive')} /> },
          { key: 'queue', header: t('integrationX.subscriptions.queue'), render: (r) => (
            <span className="text-xs">{t('integrationX.subscriptions.pending', { count: r.pendingCount })}{r.failedCount > 0 && <span className="block text-red-700">{t('integrationX.subscriptions.failed', { count: r.failedCount })}</span>}</span>
          ) },
          { key: 'lastDeliveryAt', header: t('integrationX.subscriptions.lastDelivery'), render: (r) => formatDateTime(r.lastDeliveryAt) },
          { key: 'actions', header: '', align: 'right', render: (r) => (
            <div className="flex justify-end gap-1">
              <Button size="sm" variant="ghost" icon={<Send className="h-4 w-4" />} disabled={!r.isActive} loading={test.isPending && test.variables === r.id} onClick={() => test.mutate(r.id)}>{t('integrationX.subscriptions.test')}</Button>
              <Button size="sm" variant="ghost" aria-label={t('integrationX.deliveries.title')} icon={<History className="h-4 w-4" />} onClick={() => setLog(r)} />
              <Button size="sm" variant="ghost" aria-label={t('integrationX.subscriptions.rotateSecret')} icon={<KeyRound className="h-4 w-4" />} onClick={() => setRotate(r)} />
              <Button size="sm" variant="ghost" aria-label={t('common.edit')} icon={<Pencil className="h-4 w-4" />} onClick={() => setEdit(r)} />
            </div>
          ) },
        ]} />
      <SubscriptionFormModal applicationId={applicationId} sub={edit ?? null} open={edit !== undefined} onClose={() => setEdit(undefined)} onCreated={setSecret} />
      <SecretRevealDialog open={!!secret} onClose={() => setSecret(null)} title={t('integrationX.subscriptions.secret')}
        secrets={secret ? [{ label: t('integrationX.subscriptions.secret'), value: secret }] : []} />
      <ConfirmDialog open={!!rotate} onClose={() => setRotate(null)} danger loading={rotateM.isPending} title={t('integrationX.subscriptions.rotateSecret')}
        message={t('integrationX.subscriptions.rotateWarning')} onConfirm={() => rotate && rotateM.mutate(rotate.id)} />
      <Modal open={!!log} onClose={() => setLog(null)} size="xl" title={`${t('integrationX.deliveries.title')} · ${log?.name ?? ''}`}
        footer={<Button variant="secondary" onClick={() => setLog(null)}>{t('common.close')}</Button>}>
        {log && <DeliveriesTable applicationId={applicationId} subscriptionId={log.id} />}
      </Modal>
    </Card>
  );
}
