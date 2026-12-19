import { useEffect, useState, type ReactNode } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Eye, LayoutTemplate, Pencil, Plus, Send, Trash2 } from 'lucide-react';
import { useNavigate } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { useCan } from '@/lib/auth';
import { P } from '@/lib/permissions';
import { Languages, MessageChannels, MessagePurposes, MessageStatuses, ProductLines } from '@/lib/codes';
import { formatDateTime, formatMoney } from '@/lib/format';
import { useApiMutation, useApiQuery, useListParams, usePaged } from '@/lib/hooks';
import { sampleContext, usedFields, type MergeField } from '@/lib/emailX';
import { tx, useEnumLabel } from '@/lib/i18n-helpers';
import { Button } from '@/components/ui/Button';
import { Card, InfoGrid, PageHeader } from '@/components/ui/Card';
import { DataTable, Pagination } from '@/components/ui/DataTable';
import { FilterBar, FilterItem } from '@/components/ui/FilterBar';
import { Checkbox, EnumSelect, Field, Input, Textarea } from '@/components/ui/form';
import { ConfirmDialog, Modal } from '@/components/ui/Modal';
import { BoolBadge, Badge, StatusBadge } from '@/components/ui/Badge';
import { ErrorState, LoadingState } from '@/components/ui/states';
import { smsProviderTitle, speedSmsFieldLabel } from '@/lib/messagingX';
import { SmsRoutingCard } from '@/pages/messaging/SmsRoutingCard';

interface Template {
  id: number; code: string; channel: string; purpose: string; language: string; name: string; subject?: string | null; body: string;
  providerTemplateId?: string | null; productLine?: string | null; isActive: boolean; rowVersion?: string; designJson?: string | null;
}

function TemplateDialog({ open, onClose, tpl }: { open: boolean; onClose: () => void; tpl: Template | null }) {
  const { t } = useTranslation();
  const empty = { code: '', channel: 'EMAIL', purpose: 'TRANSACTIONAL', language: 'vi', name: '', subject: '', body: '', providerTemplateId: '', productLine: '', isActive: true };
  const [v, setV] = useState(empty);
  const [touched, setTouched] = useState(false);
  const can = useCan();
  // merge-field catalogue: the preview context is built from the fields the template uses, each filled with its own label
  const catalogue = useApiQuery<MergeField[]>(['email/merge-fields'], 'email/merge-fields', undefined, open && can(P.MessagingManage));
  const [ctx, setCtx] = useState('{}');
  const [preview, setPreview] = useState<{ subject?: string; body?: string } | null>(null);
  useEffect(() => {
    if (open) {
      setTouched(false); setPreview(null);
      setV(tpl ? { code: tpl.code, channel: tpl.channel, purpose: tpl.purpose, language: tpl.language, name: tpl.name, subject: tpl.subject ?? '', body: tpl.body, providerTemplateId: tpl.providerTemplateId ?? '', productLine: tpl.productLine ?? '', isActive: tpl.isActive } : empty);
    }
  }, [open, tpl]); // eslint-disable-line react-hooks/exhaustive-deps
  useEffect(() => {
    if (open) setCtx(JSON.stringify(sampleContext(usedFields(`${tpl?.subject ?? ''}\n${tpl?.body ?? ''}`), catalogue.data ?? [], tpl?.language ?? 'vi'), null, 2));
  }, [open, tpl, catalogue.data]);
  const save = useApiMutation({
    fn: () => {
      const body = { ...v, subject: v.subject || null, providerTemplateId: v.providerTemplateId || null, productLine: v.productLine || null, rowVersion: tpl?.rowVersion };
      return tpl ? api.put(`message-templates/${tpl.id}`, body) : api.post('message-templates', body);
    },
    invalidate: [['message-templates']],
    onSuccess: onClose,
  });
  let ctxObj: unknown = null;
  try { ctxObj = JSON.parse(ctx); } catch { ctxObj = null; }
  const doPreview = useApiMutation({ fn: () => api.post<{ subject?: string; body?: string }>(`message-templates/${tpl!.id}/preview`, { context: ctxObj }), success: false, onSuccess: setPreview });
  const invalid = !v.code.trim() || !v.name.trim() || !v.body.trim();
  const req = (ok: boolean) => (touched && !ok ? t('validation.required') : undefined);
  return (
    <Modal open={open} onClose={onClose} size="xl" title={tpl ? `${t('automation.template')} ${tpl.code}` : t('common.create')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button loading={save.isPending} onClick={() => { setTouched(true); if (!invalid) save.mutate(); }}>{t('common.save')}</Button></>}>
      <div className="grid grid-cols-1 gap-4 lg:grid-cols-3">
        <div className="grid grid-cols-1 gap-3 sm:grid-cols-2 lg:col-span-2">
          <Field label={t('common.code')} required error={req(!!v.code.trim())}><Input value={v.code} maxLength={80} onChange={(e) => setV({ ...v, code: e.target.value.toUpperCase() })} /></Field>
          <Field label={t('common.name')} required error={req(!!v.name.trim())}><Input value={v.name} onChange={(e) => setV({ ...v, name: e.target.value })} /></Field>
          <Field label={t('automation.channel')}><EnumSelect group="channel" codes={MessageChannels} placeholder={false} value={v.channel} onChange={(e) => setV({ ...v, channel: e.target.value })} /></Field>
          <Field label={t('automation.purpose')}><EnumSelect group="purpose" codes={MessagePurposes} placeholder={false} value={v.purpose} onChange={(e) => setV({ ...v, purpose: e.target.value })} /></Field>
          <Field label={t('automation.language')}><EnumSelect group="language" codes={Languages} placeholder={false} value={v.language} onChange={(e) => setV({ ...v, language: e.target.value })} /></Field>
          <Field label={t('automation.productLine')}><EnumSelect group="productLine" codes={ProductLines} value={v.productLine} onChange={(e) => setV({ ...v, productLine: e.target.value })} /></Field>
          {v.channel === 'EMAIL' && <Field label={t('automation.subject')} className="sm:col-span-2"><Input value={v.subject} onChange={(e) => setV({ ...v, subject: e.target.value })} /></Field>}
          {v.channel !== 'EMAIL' && <Field label={t('automation.providerTemplateId')} className="sm:col-span-2"><Input value={v.providerTemplateId} onChange={(e) => setV({ ...v, providerTemplateId: e.target.value })} /></Field>}
          <Field label={t('automation.body')} required className="sm:col-span-2" error={req(!!v.body.trim())} hint={t('automation.placeholdersHint', { example: '{{fullName}}' })}>
            <Textarea rows={10} className="font-mono text-xs" value={v.body} onChange={(e) => setV({ ...v, body: e.target.value })} />
          </Field>
          <Checkbox label={t('common.isActive')} checked={v.isActive} onChange={(e) => setV({ ...v, isActive: e.target.checked })} />
        </div>
        <div className="space-y-3">
          <Field label={t('automation.previewContext')} error={ctxObj === null ? t('common.invalidJson') : undefined}><Textarea rows={6} className="font-mono text-xs" value={ctx} onChange={(e) => setCtx(e.target.value)} /></Field>
          <Button size="sm" variant="secondary" icon={<Eye className="h-4 w-4" />} disabled={!tpl || ctxObj === null} loading={doPreview.isPending} onClick={() => doPreview.mutate()}>{t('common.preview')}</Button>
          {preview && (
            <div className="rounded-md border border-slate-200 p-3">
              <div className="mb-1 text-xs font-semibold uppercase text-slate-500">{t('automation.previewResult')}</div>
              {preview.subject && <div className="mb-2 text-sm font-medium">{preview.subject}</div>}
              {/* Rendered in a sandboxed iframe: template HTML is never injected into the app DOM. */}
              <iframe title="preview" sandbox="" className="h-64 w-full rounded border border-slate-100" srcDoc={preview.body ?? ''} />
            </div>
          )}
        </div>
      </div>
    </Modal>
  );
}

export function TemplatesPage() {
  const { t } = useTranslation();
  const label = useEnumLabel();
  const lp = useListParams();
  const list = usePaged<Template>('message-templates', lp.query);
  const [editing, setEditing] = useState<Template | null | 'new'>(null);
  const [toDelete, setToDelete] = useState<Template | null>(null);
  const remove = useApiMutation({ fn: (id: number) => api.del(`message-templates/${id}`), invalidate: [['message-templates']], success: t('common.deleted'), onSuccess: () => setToDelete(null) });
  const navigate = useNavigate();
  // Designed email templates are edited in the block designer (the HTML dialog would drop the design).
  const open = (x: Template) => (x.channel === 'EMAIL' && x.designJson ? navigate(`/email/templates/${x.id}`) : setEditing(x));
  return (
    <div>
      <PageHeader title={t('automation.templates')} actions={<>
        <Button variant="secondary" icon={<LayoutTemplate className="h-4 w-4" />} onClick={() => navigate('/email/templates/new')}>{t('emailX.designer.newDesigned')}</Button>
        <Button icon={<Plus className="h-4 w-4" />} onClick={() => setEditing('new')}>{t('common.create')}</Button>
      </>} />
      <Card bodyClassName="p-0">
        <FilterBar onReset={lp.reset}>
          <FilterItem label={t('automation.channel')}><EnumSelect group="channel" codes={MessageChannels} placeholder={t('common.all')} value={lp.params.filters.channel ?? ''} onChange={(e) => lp.setFilter('channel', e.target.value)} /></FilterItem>
        </FilterBar>
        <DataTable<Template> rows={list.data?.items} loading={list.isLoading} error={list.error} onRetry={() => void list.refetch()} onRowClick={open} columns={[
          { key: 'code', header: t('common.code'), render: (x) => <span className="font-mono text-xs">{x.code}</span> },
          { key: 'name', header: t('common.name') },
          { key: 'channel', header: t('automation.channel'), render: (x) => label('channel', x.channel) },
          { key: 'purpose', header: t('automation.purpose'), render: (x) => <Badge tone={x.purpose === 'MARKETING' ? 'warning' : 'neutral'}>{label('purpose', x.purpose)}</Badge> },
          { key: 'language', header: t('automation.language'), render: (x) => x.language.toUpperCase() },
          { key: 'isActive', header: t('common.status'), render: (x) => <BoolBadge value={x.isActive} yes={t('common.active')} no={t('common.inactive')} /> },
          { key: 'actions', header: '', align: 'right', render: (x) => (
            <div className="flex justify-end gap-1" onClick={(e) => e.stopPropagation()}>
              {x.channel === 'EMAIL' && <Button size="sm" variant="ghost" icon={<LayoutTemplate className="h-4 w-4" />} onClick={() => navigate(`/email/templates/${x.id}`)} aria-label={t('emailX.designer.open')} title={t('emailX.designer.open')} />}
              <Button size="sm" variant="ghost" icon={<Pencil className="h-4 w-4" />} onClick={() => open(x)} aria-label={t('common.edit')} />
              <Button size="sm" variant="ghost" icon={<Trash2 className="h-4 w-4 text-red-500" />} onClick={() => setToDelete(x)} aria-label={t('common.delete')} />
            </div>
          ) },
        ]} />
        {list.data && <Pagination page={lp.params.page} pageSize={lp.params.pageSize} total={list.data.total} onPage={lp.setPage} onPageSize={lp.setPageSize} />}
      </Card>
      <TemplateDialog open={editing !== null} onClose={() => setEditing(null)} tpl={editing === 'new' ? null : editing} />
      <ConfirmDialog open={!!toDelete} onClose={() => setToDelete(null)} danger loading={remove.isPending} onConfirm={() => toDelete && remove.mutate(toDelete.id)} />
    </div>
  );
}

interface MessageLog { id: number; channel: string; purpose: string; provider?: string; recipient: string; templateCode?: string; subject?: string; body?: string; entityType?: string; entityId?: number; status: string; blockReason?: string; error?: string; cost?: number; sentAt?: string; createdAt: string }

export function MessageLogsPage() {
  const { t } = useTranslation();
  const label = useEnumLabel();
  const lp = useListParams();
  const list = usePaged<MessageLog>('message-logs', lp.query);
  const [sel, setSel] = useState<MessageLog | null>(null);
  const f = lp.params.filters;
  return (
    <div>
      <PageHeader title={t('automation.messageLogs')} />
      <Card bodyClassName="p-0">
        <FilterBar onReset={lp.reset}>
          <FilterItem label={t('automation.channel')}><EnumSelect group="channel" codes={MessageChannels} placeholder={t('common.all')} value={f.channel ?? ''} onChange={(e) => lp.setFilter('channel', e.target.value)} /></FilterItem>
          <FilterItem label={t('common.status')}><EnumSelect group="messageStatus" codes={MessageStatuses} placeholder={t('common.all')} value={f.status ?? ''} onChange={(e) => lp.setFilter('status', e.target.value)} /></FilterItem>
          <FilterItem label={t('automation.recipient')} className="w-48"><Input value={f.recipient ?? ''} onChange={(e) => lp.setFilter('recipient', e.target.value)} /></FilterItem>
        </FilterBar>
        <DataTable<MessageLog> rows={list.data?.items} loading={list.isLoading} fetching={list.isFetching} error={list.error} onRetry={() => void list.refetch()} onRowClick={setSel} columns={[
          { key: 'createdAt', header: t('common.createdAt'), render: (x) => formatDateTime(x.createdAt) },
          { key: 'channel', header: t('automation.channel'), render: (x) => label('channel', x.channel) },
          { key: 'recipient', header: t('automation.recipient') },
          { key: 'templateCode', header: t('automation.template'), render: (x) => <code className="text-xs">{x.templateCode}</code> },
          { key: 'purpose', header: t('automation.purpose'), render: (x) => label('purpose', x.purpose) },
          { key: 'status', header: t('common.status'), render: (x) => <span title={x.blockReason ?? x.error ?? undefined}><StatusBadge group="messageStatus" code={x.status} /></span> },
          { key: 'blockReason', header: t('automation.blockReason') },
          { key: 'provider', header: t('automation.provider') },
          { key: 'sentAt', header: t('automation.sentAt'), render: (x) => formatDateTime(x.sentAt) },
        ]} />
        {list.data && <Pagination page={lp.params.page} pageSize={lp.params.pageSize} total={list.data.total} onPage={lp.setPage} onPageSize={lp.setPageSize} />}
      </Card>
      <Modal open={!!sel} onClose={() => setSel(null)} size="lg" title={t('automation.messageLogs')} footer={<Button variant="secondary" onClick={() => setSel(null)}>{t('common.close')}</Button>}>
        {sel && (
          <div className="space-y-3">
            <InfoGrid items={[
              { label: t('automation.recipient'), value: sel.recipient }, { label: t('common.status'), value: <StatusBadge group="messageStatus" code={sel.status} /> },
              { label: t('automation.provider'), value: sel.provider }, { label: t('automation.cost'), value: sel.cost !== undefined && sel.cost !== null ? formatMoney(sel.cost) : null },
              { label: t('common.entity'), value: sel.entityType ? `${sel.entityType} #${sel.entityId}` : null }, { label: t('integration.errorMessage'), value: sel.error ?? sel.blockReason },
              { label: t('automation.subject'), value: sel.subject, full: true },
            ]} />
            {sel.body && <iframe title="body" sandbox="" className="h-64 w-full rounded border border-slate-200" srcDoc={sel.body} />}
          </div>
        )}
      </Modal>
    </div>
  );
}

/** GET messaging/providers: one entry per provider schema (email, zalo, sms, ai, webhook); secrets come back masked. */
export interface ProviderField { name: string; secret: boolean; required: boolean; default?: string | null; endpoint?: boolean }
export interface ProviderConfig { channel: string; provider: string; configured: boolean; settings: Record<string, string | null>; fields: ProviderField[]; rowVersion?: string | null }
interface ProviderTestResult { status: string; provider?: string | null; providerMessageId?: string | null; error?: string | null; output?: string | null }

/** Channels whose settings also require settings.manage (as in MessagingProvidersController). */
const ADMIN_ONLY_CHANNELS = ['ai', 'webhook'];

/**
 * Builds the flat PUT body the API expects: only fields whose value changed; secrets are sent only when re-entered
 * (left blank = keep the stored value). Returns null when nothing changed.
 */
export function providerChanges(fields: ProviderField[], stored: Record<string, string | null>, values: Record<string, string>): Record<string, string | null> | null {
  const body: Record<string, string | null> = {};
  for (const f of fields) {
    const v = (values[f.name] ?? '').trim();
    if (f.secret) { if (v) body[f.name] = v; continue; }
    const before = stored[f.name] ?? '';
    if (v !== before) body[f.name] = v === '' ? null : v;
  }
  return Object.keys(body).length ? body : null;
}

/** True when the edit changes an endpoint field, which clears stored secrets that are not re-entered. */
export function changesEndpoint(fields: ProviderField[], body: Record<string, string | null> | null): boolean {
  return !!body && fields.some((f) => f.endpoint && f.name in body);
}

/** One provider's settings form + test send. Also used by the Email platform page (custom title / field labels). */
export function ProviderCard({ data, title: titleOverride, fieldLabel }: { data: ProviderConfig; title?: ReactNode; fieldLabel?: (name: string) => string }) {
  const { t } = useTranslation();
  const can = useCan();
  const channel = data.channel;
  const adminOnly = ADMIN_ONLY_CHANNELS.includes(channel);
  const canEdit = !adminOnly || can(P.SettingsManage);
  const canEditEndpoints = can(P.SettingsManage);
  const initial = () => Object.fromEntries(data.fields.map((f) => [f.name, f.secret ? '' : (data.settings[f.name] ?? '')]));
  const [vals, setVals] = useState<Record<string, string>>(initial);
  const [recipient, setRecipient] = useState('');
  const [result, setResult] = useState<ProviderTestResult | null>(null);
  const body = providerChanges(data.fields, data.settings, vals);
  const endpointChange = changesEndpoint(data.fields, body);
  const save = useApiMutation({
    fn: () => api.put<ProviderConfig>(`messaging/providers/${channel}`, body ?? {}, { ifMatch: data.rowVersion }),
    invalidate: [['messaging/providers']],
    success: t('common.saved'),
  });
  const test = useApiMutation({
    fn: () => api.post<ProviderTestResult>(`messaging/providers/${channel}/test`, channel === 'ai' ? { message: recipient || null } : { recipient }),
    onSuccess: (r) => setResult(r),
  });
  const title = titleOverride ?? t(`automation.providerTitle.${channel}` as 'automation.providerTitle.email');
  return (
    <Card title={<span className="flex items-center gap-2">{title}<BoolBadge value={data.configured} yes={t('common.configured')} no={t('common.notConfigured')} /></span>}
      actions={canEdit ? <Button size="sm" disabled={!body} loading={save.isPending} onClick={() => save.mutate()}>{t('common.save')}</Button> : undefined}>
      <p className="mb-3 text-xs text-slate-500">{t('automation.providerName')}: <span className="font-medium text-slate-700">{data.provider}</span></p>
      {!canEdit && <p className="mb-3 rounded bg-slate-50 p-2 text-xs text-slate-600">{t('automation.providerAdminOnly')}</p>}
      <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
        {data.fields.map((f) => {
          const locked = !canEdit || (f.endpoint && !canEditEndpoints);
          const hint = f.secret
            ? `${data.settings[f.name] ? String(data.settings[f.name]) + ' · ' : ''}${t('common.keepSecret')}`
            : f.endpoint ? t(canEditEndpoints ? 'automation.endpointHint' : 'automation.endpointLocked')
            : f.default ? `${t('automation.defaultValue')}: ${f.default}` : undefined;
          return (
            <Field key={f.name} label={<span>{fieldLabel ? fieldLabel(f.name) : tx(`automation.providerField.${f.name}`, { defaultValue: f.name })} <span className="font-mono text-[10px] font-normal text-slate-400">{f.name}</span></span>} required={f.required} hint={hint}>
              <Input type={f.secret ? 'password' : 'text'} autoComplete="new-password" disabled={locked} placeholder={f.default ?? undefined}
                value={vals[f.name] ?? ''} onChange={(e) => setVals({ ...vals, [f.name]: e.target.value })} />
            </Field>
          );
        })}
      </div>
      {endpointChange && <p className="mt-3 rounded bg-amber-50 p-2 text-xs text-amber-800">{t('automation.endpointClearsSecrets')}</p>}
      {channel !== 'webhook' && (
        <div className="mt-4 border-t border-slate-100 pt-3">
          <div className="flex items-end gap-2">
            <Field label={channel === 'ai' ? t('automation.testPrompt') : t('automation.testRecipient')} className="flex-1">
              <Input value={recipient} onChange={(e) => setRecipient(e.target.value)} />
            </Field>
            <Button variant="secondary" icon={<Send className="h-4 w-4" />} disabled={channel !== 'ai' && !recipient.trim()} loading={test.isPending}
              onClick={() => { setResult(null); test.mutate(); }}>{t('automation.testSend')}</Button>
          </div>
          {result && (
            <div className={`mt-2 rounded p-2 text-xs ${result.status === 'OK' || result.status === 'SENT' ? 'bg-emerald-50 text-emerald-800' : 'bg-red-50 text-red-700'}`}>
              <StatusBadge group="messageStatus" code={result.status} /> {result.error ?? result.output ?? result.providerMessageId ?? ''}
            </div>
          )}
        </div>
      )}
    </Card>
  );
}

export function ProvidersPage() {
  const { t } = useTranslation();
  const q = useQuery({ queryKey: ['messaging/providers'], queryFn: () => api.get<ProviderConfig[]>('messaging/providers') });
  return (
    <div>
      <PageHeader title={t('automation.providers')} />
      {q.isLoading ? <LoadingState /> : q.error ? <ErrorState error={q.error} onRetry={() => void q.refetch()} /> : (
        <div className="grid grid-cols-1 gap-4 xl:grid-cols-2">
          <SmsRoutingCard />
          {(q.data ?? []).map((p) => <ProviderCard key={`${p.channel}-${q.dataUpdatedAt}`} data={p} title={smsProviderTitle(p.channel)} fieldLabel={p.channel === 'sms_speedsms' ? speedSmsFieldLabel : undefined} />)}
        </div>
      )}
    </div>
  );
}

interface Unsub { id: number; channel: string; recipient: string; reason?: string; source?: string; createdAt: string }

export function UnsubscribesPage() {
  const { t } = useTranslation();
  const label = useEnumLabel();
  const lp = useListParams();
  const list = usePaged<Unsub>('unsubscribes', lp.query);
  const [adding, setAdding] = useState(false);
  const [v, setV] = useState({ channel: 'EMAIL', recipient: '', reason: '' });
  const [toDelete, setToDelete] = useState<Unsub | null>(null);
  const add = useApiMutation({ fn: () => api.post('unsubscribes', { ...v, reason: v.reason || null, source: 'ADMIN' }), invalidate: [['unsubscribes']], onSuccess: () => { setAdding(false); setV({ channel: 'EMAIL', recipient: '', reason: '' }); } });
  const remove = useApiMutation({ fn: (id: number) => api.del(`unsubscribes/${id}`), invalidate: [['unsubscribes']], success: t('common.deleted'), onSuccess: () => setToDelete(null) });
  return (
    <div>
      <PageHeader title={t('automation.unsubscribes')} actions={<Button icon={<Plus className="h-4 w-4" />} onClick={() => setAdding(true)}>{t('automation.addUnsubscribe')}</Button>} />
      <Card bodyClassName="p-0">
        <FilterBar search={lp.params.search} onSearch={lp.setSearch} onReset={lp.reset} />
        <DataTable<Unsub> rows={list.data?.items} loading={list.isLoading} error={list.error} columns={[
          { key: 'channel', header: t('automation.channel'), render: (x) => label('channel', x.channel) },
          { key: 'recipient', header: t('automation.recipient') },
          { key: 'reason', header: t('common.reason') },
          { key: 'source', header: t('automation.source') },
          { key: 'createdAt', header: t('common.createdAt'), render: (x) => formatDateTime(x.createdAt) },
          { key: 'actions', header: '', align: 'right', render: (x) => <Button size="sm" variant="ghost" icon={<Trash2 className="h-4 w-4 text-red-500" />} onClick={() => setToDelete(x)} aria-label={t('common.delete')} /> },
        ]} />
        {list.data && <Pagination page={lp.params.page} pageSize={lp.params.pageSize} total={list.data.total} onPage={lp.setPage} onPageSize={lp.setPageSize} />}
      </Card>
      <Modal open={adding} onClose={() => setAdding(false)} size="sm" title={t('automation.addUnsubscribe')}
        footer={<><Button variant="secondary" onClick={() => setAdding(false)}>{t('common.cancel')}</Button><Button disabled={!v.recipient.trim()} loading={add.isPending} onClick={() => add.mutate()}>{t('common.save')}</Button></>}>
        <div className="space-y-3">
          <Field label={t('automation.channel')}><EnumSelect group="channel" codes={MessageChannels} placeholder={false} value={v.channel} onChange={(e) => setV({ ...v, channel: e.target.value })} /></Field>
          <Field label={t('automation.recipient')} required><Input value={v.recipient} onChange={(e) => setV({ ...v, recipient: e.target.value })} /></Field>
          <Field label={t('common.reason')}><Input value={v.reason} onChange={(e) => setV({ ...v, reason: e.target.value })} /></Field>
        </div>
      </Modal>
      <ConfirmDialog open={!!toDelete} onClose={() => setToDelete(null)} danger loading={remove.isPending} onConfirm={() => toDelete && remove.mutate(toDelete.id)} />
    </div>
  );
}
