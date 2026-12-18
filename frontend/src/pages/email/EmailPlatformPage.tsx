import { useEffect, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { CheckCircle2, Copy, Pencil, Plus, RefreshCw, Search, Send, ShieldOff, Star, Trash2, Undo2 } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { useSearchParams } from 'react-router-dom';
import { api } from '@/lib/api';
import { formatDateTime } from '@/lib/format';
import { useApiMutation, useApiQuery, useListParams, usePaged } from '@/lib/hooks';
import { tx } from '@/lib/i18n-helpers';
import { useToast } from '@/lib/toast';
import {
  domainFormBody, domainTone, EmailEventTypes, EmailProviderCodes, providerChannel, SuppressionReasons, validateDomainForm, webhookUrl,
  type BouncePolicy, type EmailEvent, type EmailProviderCode, type SendingDomain, type SendingDomainForm, type SoftBounce, type Suppression, type TestResult,
} from '@/lib/emailX';
import { Badge } from '@/components/ui/Badge';
import { Button } from '@/components/ui/Button';
import { Card, PageHeader } from '@/components/ui/Card';
import { DataTable, Pagination } from '@/components/ui/DataTable';
import { FilterBar, FilterItem } from '@/components/ui/FilterBar';
import { Checkbox, Field, Input, Select, Textarea } from '@/components/ui/form';
import { ConfirmDialog, Modal, PromptDialog } from '@/components/ui/Modal';
import { Tabs } from '@/components/ui/Tabs';
import { EmptyState, ErrorState, LoadingState } from '@/components/ui/states';
import { ProviderCard, type ProviderConfig } from '@/pages/automation/MessagingPages';

const TABS = ['domains', 'providers', 'suppressions', 'events'] as const;
type TabKey = (typeof TABS)[number];

function useCopy() {
  const toast = useToast();
  const { t } = useTranslation();
  return (value: string) => void navigator.clipboard?.writeText(value).then(() => toast.success(t('common.copied')));
}

const statusLabel = (code: string) => tx(`emailX.status.${code}`, { defaultValue: code });
const StatusPill = ({ code }: { code: string }) => <Badge tone={domainTone(code)}>{statusLabel(code)}</Badge>;
const providerLabel = (code: string) => tx(`emailX.providerName.${code}`, { defaultValue: code });

// ------------------------------------------------------------------ sending domains
const emptyForm: SendingDomainForm = { domain: '', provider: 'SMTP', fromEmail: '', fromName: '', replyTo: '', spfInclude: '', dkimSelector: '', isDefault: false };

function DomainDialog({ open, onClose, domain, onSaved }: { open: boolean; onClose: () => void; domain: SendingDomain | null; onSaved: (d: SendingDomain) => void }) {
  const { t } = useTranslation();
  const [f, setF] = useState<SendingDomainForm>(emptyForm);
  const [touched, setTouched] = useState(false);
  useEffect(() => {
    if (!open) return;
    setTouched(false);
    setF(domain ? {
      domain: domain.domain, provider: domain.provider, fromEmail: domain.fromEmail, fromName: domain.fromName ?? '', replyTo: domain.replyTo ?? '',
      spfInclude: domain.spfInclude ?? '', dkimSelector: domain.dkimSelector ?? '', isDefault: domain.isDefault,
    } : emptyForm);
  }, [open, domain]);
  const errors = validateDomainForm(f);
  const err = (k: string) => (touched && errors[k] ? tx(errors[k]) : undefined);
  const save = useApiMutation({
    fn: () => (domain ? api.put<SendingDomain>(`email/domains/${domain.id}`, domainFormBody(f)) : api.post<SendingDomain>('email/domains', domainFormBody(f))),
    invalidate: [['email/domains']],
    onSuccess: (d) => { onSaved(d); onClose(); },
  });
  return (
    <Modal open={open} onClose={onClose} size="lg" title={domain ? t('emailX.domains.edit') : t('emailX.domains.add')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button>
        <Button loading={save.isPending} onClick={() => { setTouched(true); if (!Object.keys(errors).length) save.mutate(); }}>{t('common.save')}</Button></>}>
      <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
        <Field label={t('emailX.domains.domain')} required error={err('domain')} hint={t('emailX.domains.domainHint')}>
          <Input value={f.domain} disabled={!!domain} placeholder="mail.example.vn" onChange={(e) => setF({ ...f, domain: e.target.value })} />
        </Field>
        <Field label={t('emailX.domains.provider')} required hint={domain ? t('emailX.domains.providerChangeHint') : undefined}>
          <Select value={f.provider} onChange={(e) => setF({ ...f, provider: e.target.value as EmailProviderCode })}>
            {EmailProviderCodes.map((p) => <option key={p} value={p}>{providerLabel(p)}</option>)}
          </Select>
        </Field>
        <Field label={t('emailX.domains.fromEmail')} required error={err('fromEmail')}>
          <Input value={f.fromEmail} placeholder={f.domain ? `sales@${f.domain}` : ''} onChange={(e) => setF({ ...f, fromEmail: e.target.value })} />
        </Field>
        <Field label={t('emailX.domains.fromName')}><Input value={f.fromName} maxLength={200} onChange={(e) => setF({ ...f, fromName: e.target.value })} /></Field>
        <Field label={t('emailX.domains.replyTo')} error={err('replyTo')}><Input value={f.replyTo} onChange={(e) => setF({ ...f, replyTo: e.target.value })} /></Field>
        <div className="flex items-end pb-2"><Checkbox label={t('emailX.domains.isDefault')} checked={f.isDefault} onChange={(e) => setF({ ...f, isDefault: e.target.checked })} /></div>
        {f.provider === 'SMTP' && <>
          <Field label={t('emailX.domains.spfInclude')} hint={t('emailX.domains.spfIncludeHint')}>
            <Input value={f.spfInclude} placeholder="_spf.google.com" onChange={(e) => setF({ ...f, spfInclude: e.target.value })} />
          </Field>
          <Field label={t('emailX.domains.dkimSelector')} hint={t('emailX.domains.dkimSelectorHint')}>
            <Input value={f.dkimSelector} placeholder="google" onChange={(e) => setF({ ...f, dkimSelector: e.target.value })} />
          </Field>
        </>}
      </div>
      {f.provider !== 'SMTP' && <p className="mt-3 rounded bg-slate-50 p-2 text-xs text-slate-600">{t('emailX.domains.apiProviderHint')}</p>}
    </Modal>
  );
}

function DomainDetail({ domain, onEdit, onDeleted }: { domain: SendingDomain; onEdit: () => void; onDeleted: () => void }) {
  const { t } = useTranslation();
  const copy = useCopy();
  const [recipient, setRecipient] = useState('');
  const [result, setResult] = useState<TestResult | null>(null);
  const [confirmDelete, setConfirmDelete] = useState(false);
  const inv = [['email/domains']];
  const sync = useApiMutation({ fn: () => api.post<SendingDomain>(`email/domains/${domain.id}/sync`, {}), invalidate: inv, success: t('emailX.domains.synced') });
  const check = useApiMutation({
    fn: () => api.post<SendingDomain>(`email/domains/${domain.id}/check`, {}), invalidate: inv,
    success: (d) => (d.status === 'VERIFIED' ? t('emailX.domains.verifiedOk') : t('emailX.domains.checkedNotYet')),
  });
  const makeDefault = useApiMutation({ fn: () => api.post<SendingDomain>(`email/domains/${domain.id}/default`, {}), invalidate: inv });
  const remove = useApiMutation({ fn: () => api.del(`email/domains/${domain.id}`), invalidate: inv, success: t('common.deleted'), onSuccess: () => { setConfirmDelete(false); onDeleted(); } });
  const test = useApiMutation({ fn: () => api.post<TestResult>(`email/domains/${domain.id}/test-send`, { recipient }), success: false, onSuccess: setResult });
  const isApi = domain.provider !== 'SMTP';
  return (
    <Card title={<span className="flex flex-wrap items-center gap-2"><span className="font-mono">{domain.domain}</span><StatusPill code={domain.status} />
      {domain.isDefault && <Badge tone="brand">{t('emailX.domains.default')}</Badge>}</span>}
      actions={<div className="flex flex-wrap gap-1">
        <Button size="sm" variant="ghost" icon={<Pencil className="h-4 w-4" />} onClick={onEdit}>{t('common.edit')}</Button>
        {!domain.isDefault && <Button size="sm" variant="ghost" icon={<Star className="h-4 w-4" />} loading={makeDefault.isPending} onClick={() => makeDefault.mutate()}>{t('emailX.domains.makeDefault')}</Button>}
        <Button size="sm" variant="ghost" icon={<Trash2 className="h-4 w-4 text-red-500" />} onClick={() => setConfirmDelete(true)} aria-label={t('common.delete')} />
      </div>}>
      <div className="mb-3 grid grid-cols-1 gap-2 text-sm sm:grid-cols-2">
        <div><span className="text-slate-500">{t('emailX.domains.provider')}:</span> <span className="font-medium">{providerLabel(domain.provider)}</span>
          {!domain.providerConfigured && <Badge tone="warning" className="ml-2">{t('common.notConfigured')}</Badge>}</div>
        <div><span className="text-slate-500">{t('emailX.domains.sender')}:</span> {domain.fromName ? `${domain.fromName} <${domain.fromEmail}>` : domain.fromEmail}</div>
        <div><span className="text-slate-500">{t('emailX.domains.lastChecked')}:</span> {formatDateTime(domain.lastCheckedAt)}</div>
        <div><span className="text-slate-500">{t('emailX.domains.verifiedAt')}:</span> {formatDateTime(domain.verifiedAt)}</div>
        {isApi && <div className="sm:col-span-2"><span className="text-slate-500">{t('emailX.domains.providerSync')}:</span> {domain.providerSyncedAt ? formatDateTime(domain.providerSyncedAt) : t('emailX.domains.notSynced')}</div>}
      </div>
      {domain.lastError && <p className="mb-3 rounded bg-red-50 p-2 text-xs text-red-700">{domain.lastError}</p>}
      {isApi && !domain.providerSyncedAt && <p className="mb-3 rounded bg-amber-50 p-2 text-xs text-amber-800">{t('emailX.domains.syncFirst')}</p>}
      <div className="mb-2 flex flex-wrap gap-2">
        {isApi && <Button size="sm" variant="secondary" icon={<RefreshCw className="h-4 w-4" />} loading={sync.isPending} disabled={!domain.providerConfigured} onClick={() => sync.mutate()}>{t('emailX.domains.sync')}</Button>}
        <Button size="sm" icon={<Search className="h-4 w-4" />} loading={check.isPending} onClick={() => check.mutate()}>{t('emailX.domains.check')}</Button>
      </div>
      <p className="mb-2 text-xs text-slate-500">{t('emailX.domains.dnsHint')}</p>
      <DataTable rows={domain.records} rowKey={(r) => r.id} empty={t('emailX.domains.noRecords')} columns={[
        { key: 'purpose', header: t('emailX.domains.purpose'), render: (r) => <span className="text-xs font-medium">{r.purpose}{!r.isRequired && <span className="ml-1 text-slate-400">({t('emailX.domains.optional')})</span>}</span> },
        { key: 'recordType', header: t('common.type'), render: (r) => <span className="font-mono text-xs">{r.recordType}</span> },
        { key: 'host', header: t('emailX.domains.host'), render: (r) => (
          <span className="flex items-center gap-1"><span className="break-all font-mono text-xs">{r.host}</span>
            <button type="button" className="text-slate-400 hover:text-slate-700" onClick={() => copy(r.host)} aria-label={t('common.copy')}><Copy className="h-3.5 w-3.5" /></button></span>
        ) },
        { key: 'value', header: t('emailX.domains.value'), render: (r) => (
          <span className="flex items-start gap-1"><span className="max-w-md break-all font-mono text-xs">{r.value}</span>
            <button type="button" className="text-slate-400 hover:text-slate-700" onClick={() => copy(r.value)} aria-label={t('common.copy')}><Copy className="h-3.5 w-3.5" /></button></span>
        ) },
        { key: 'status', header: t('common.status'), render: (r) => (
          <div><StatusPill code={r.status} />{r.foundValue && r.status !== 'VERIFIED' && <div className="mt-1 max-w-xs break-all text-[11px] text-slate-500">{t('emailX.domains.found')}: {r.foundValue}</div>}</div>
        ) },
      ]} />
      <div className="mt-4 border-t border-slate-100 pt-3">
        <div className="flex items-end gap-2">
          <Field label={t('emailX.domains.testRecipient')} className="flex-1"><Input value={recipient} onChange={(e) => setRecipient(e.target.value)} placeholder="you@example.vn" /></Field>
          <Button variant="secondary" icon={<Send className="h-4 w-4" />} disabled={!recipient.trim()} loading={test.isPending} onClick={() => { setResult(null); test.mutate(); }}>{t('emailX.domains.testSend')}</Button>
        </div>
        {result && <p className={`mt-2 rounded p-2 text-xs ${result.status === 'SENT' ? 'bg-emerald-50 text-emerald-800' : 'bg-red-50 text-red-700'}`}>
          {result.status === 'SENT' ? t('emailX.domains.testSent', { id: result.providerMessageId ?? '' }) : result.error ?? result.status}</p>}
      </div>
      <ConfirmDialog open={confirmDelete} onClose={() => setConfirmDelete(false)} danger loading={remove.isPending} onConfirm={() => remove.mutate()}
        message={t('emailX.domains.confirmDelete', { domain: domain.domain })} />
    </Card>
  );
}

export function DomainsTab() {
  const { t } = useTranslation();
  const q = useApiQuery<SendingDomain[]>(['email/domains'], 'email/domains');
  const [selected, setSelected] = useState<number | null>(null);
  const [editing, setEditing] = useState<SendingDomain | null | 'new'>(null);
  const list = q.data ?? [];
  const current = list.find((d) => d.id === selected) ?? list[0];
  return (
    <div className="grid grid-cols-1 gap-4 xl:grid-cols-3">
      <Card title={t('emailX.domains.title')} bodyClassName="p-0"
        actions={<Button size="sm" icon={<Plus className="h-4 w-4" />} onClick={() => setEditing('new')}>{t('emailX.domains.add')}</Button>}>
        {q.isLoading ? <LoadingState /> : q.error ? <ErrorState error={q.error} onRetry={() => void q.refetch()} /> : list.length === 0 ? (
          <EmptyState message={t('emailX.domains.empty')} />
        ) : (
          <ul className="divide-y divide-slate-100">
            {list.map((d) => (
              <li key={d.id}>
                <button type="button" onClick={() => setSelected(d.id)}
                  className={`flex w-full items-center justify-between gap-2 px-4 py-3 text-left text-sm hover:bg-slate-50 ${current?.id === d.id ? 'bg-brand-50' : ''}`}>
                  <span><span className="font-mono font-medium">{d.domain}</span>{d.isDefault && <Star className="ml-1 inline h-3.5 w-3.5 text-amber-500" />}
                    <span className="block text-xs text-slate-500">{providerLabel(d.provider)} · {d.fromEmail}</span></span>
                  <StatusPill code={d.status} />
                </button>
              </li>
            ))}
          </ul>
        )}
        <p className="border-t border-slate-100 p-3 text-xs text-slate-500">{t('emailX.domains.marketingRule')}</p>
      </Card>
      <div className="xl:col-span-2">
        {current ? <DomainDetail key={current.id} domain={current} onEdit={() => setEditing(current)} onDeleted={() => setSelected(null)} />
          : !q.isLoading && <Card><p className="text-sm text-slate-500">{t('emailX.domains.intro')}</p></Card>}
      </div>
      <DomainDialog open={editing !== null} onClose={() => setEditing(null)} domain={editing === 'new' ? null : editing} onSaved={(d) => setSelected(d.id)} />
    </div>
  );
}

// ------------------------------------------------------------------ providers
export function ProvidersTab() {
  const { t } = useTranslation();
  const copy = useCopy();
  const q = useQuery({ queryKey: ['messaging/providers', 'email'], queryFn: () => api.get<ProviderConfig[]>('email/providers') });
  const fieldLabel = (name: string) => tx(`emailX.providers.field.${name}`, { defaultValue: tx(`automation.providerField.${name}`, { defaultValue: name }) });
  const hooks = (['sendgrid', 'ses', 'mailgun'] as const).map((p) => ({ p, url: webhookUrl(p, window.location.origin) }));
  return (
    <div className="space-y-4">
      <Card title={t('emailX.providers.webhooks')}>
        <p className="mb-3 text-xs text-slate-500">{t('emailX.providers.webhooksHint')}</p>
        <div className="space-y-2">
          {hooks.map(({ p, url }) => (
            <div key={p} className="flex flex-wrap items-center gap-2 text-sm">
              <span className="w-24 font-medium">{providerLabel(p.toUpperCase())}</span>
              <code className="flex-1 break-all rounded bg-slate-50 px-2 py-1 text-xs">{url}</code>
              <Button size="sm" variant="ghost" icon={<Copy className="h-4 w-4" />} onClick={() => copy(url)}>{t('common.copy')}</Button>
              <p className="w-full pl-0 text-xs text-slate-500 sm:pl-24">{t(`emailX.providers.webhookHow.${p}`)}</p>
            </div>
          ))}
        </div>
      </Card>
      {q.isLoading ? <LoadingState /> : q.error ? <ErrorState error={q.error} onRetry={() => void q.refetch()} /> : (
        <div className="grid grid-cols-1 gap-4 xl:grid-cols-2">
          {(q.data ?? []).map((p) => (
            <ProviderCard key={`${p.channel}-${q.dataUpdatedAt}`} data={p} fieldLabel={fieldLabel}
              title={providerLabel(Object.entries(providerChannel).find(([, c]) => c === p.channel)?.[0] ?? p.provider)} />
          ))}
        </div>
      )}
    </div>
  );
}

// ------------------------------------------------------------------ suppressions & bounces
function BouncePolicyCard() {
  const { t } = useTranslation();
  const q = useApiQuery<BouncePolicy>(['email/bounce-policy'], 'email/bounce-policy');
  const [limit, setLimit] = useState('');
  useEffect(() => { if (q.data) setLimit(String(q.data.softBounceLimit)); }, [q.data]);
  const n = Number(limit);
  const valid = Number.isInteger(n) && n >= 1 && n <= 20;
  const save = useApiMutation({ fn: () => api.put<BouncePolicy>('email/bounce-policy', { softBounceLimit: n }), invalidate: [['email/bounce-policy']] });
  return (
    <Card title={t('emailX.suppressions.policy')}>
      <p className="mb-3 text-xs text-slate-500">{t('emailX.suppressions.policyHint')}</p>
      <div className="flex items-end gap-2">
        <Field label={t('emailX.suppressions.softBounceLimit')} error={limit && !valid ? t('validation.range', { min: 1, max: 20 }) : undefined} className="w-48">
          <Input type="number" min={1} max={20} value={limit} onChange={(e) => setLimit(e.target.value)} />
        </Field>
        <Button disabled={!valid || n === q.data?.softBounceLimit} loading={save.isPending} onClick={() => save.mutate()}>{t('common.save')}</Button>
      </div>
    </Card>
  );
}

export function SuppressionsTab() {
  const { t } = useTranslation();
  const lp = useListParams();
  const list = usePaged<Suppression>('email/suppressions', lp.query);
  const soft = useApiQuery<SoftBounce[]>(['email/soft-bounces'], 'email/soft-bounces');
  const [adding, setAdding] = useState(false);
  const [v, setV] = useState({ email: '', detail: '' });
  const [toRemove, setToRemove] = useState<Suppression | null>(null);
  const inv = [['email/suppressions'], ['email/soft-bounces']];
  const add = useApiMutation({
    fn: () => api.post('email/suppressions', { email: v.email.trim(), detail: v.detail.trim() || null }), invalidate: inv,
    onSuccess: () => { setAdding(false); setV({ email: '', detail: '' }); },
  });
  const remove = useApiMutation({
    fn: (reason: string) => api.post(`email/suppressions/${toRemove!.id}/remove`, { reason }), invalidate: inv,
    success: t('emailX.suppressions.removed'), onSuccess: () => setToRemove(null),
  });
  const emailOk = /^[^@\s]+@[^@\s]+\.[^@\s]+$/.test(v.email.trim());
  return (
    <div className="space-y-4">
      <Card title={t('emailX.suppressions.title')} bodyClassName="p-0"
        actions={<Button size="sm" icon={<ShieldOff className="h-4 w-4" />} onClick={() => setAdding(true)}>{t('emailX.suppressions.add')}</Button>}>
        <p className="px-4 pt-3 text-xs text-slate-500">{t('emailX.suppressions.hint')}</p>
        <FilterBar search={lp.params.search} onSearch={lp.setSearch} onReset={lp.reset}>
          <FilterItem label={t('emailX.suppressions.reason')} className="w-52">
            <Select value={lp.params.filters.reason ?? ''} onChange={(e) => lp.setFilter('reason', e.target.value)}>
              <option value="">{t('common.all')}</option>
              {SuppressionReasons.map((r) => <option key={r} value={r}>{tx(`emailX.reason.${r}`)}</option>)}
            </Select>
          </FilterItem>
        </FilterBar>
        <DataTable<Suppression> rows={list.data?.items} loading={list.isLoading} error={list.error} onRetry={() => void list.refetch()} columns={[
          { key: 'email', header: t('common.email'), render: (x) => <span className="font-mono text-xs">{x.email}</span> },
          { key: 'reason', header: t('emailX.suppressions.reason'), render: (x) => <Badge tone={x.reason === 'MANUAL' ? 'neutral' : 'danger'}>{tx(`emailX.reason.${x.reason}`, { defaultValue: x.reason })}</Badge> },
          { key: 'detail', header: t('emailX.suppressions.detail'), render: (x) => <span className="text-xs text-slate-600">{x.detail ?? '—'}</span> },
          { key: 'source', header: t('emailX.suppressions.source'), render: (x) => x.createdByName ? `${x.source} · ${x.createdByName}` : x.source },
          { key: 'createdAt', header: t('common.createdAt'), render: (x) => formatDateTime(x.createdAt) },
          { key: 'actions', header: '', align: 'right', render: (x) => (
            <Button size="sm" variant="ghost" icon={<Undo2 className="h-4 w-4" />} onClick={() => setToRemove(x)}>{t('emailX.suppressions.remove')}</Button>
          ) },
        ]} />
        {list.data && <Pagination page={lp.params.page} pageSize={lp.params.pageSize} total={list.data.total} onPage={lp.setPage} onPageSize={lp.setPageSize} />}
      </Card>
      <div className="grid grid-cols-1 gap-4 xl:grid-cols-3">
        <BouncePolicyCard />
        <div className="xl:col-span-2">
          <Card title={t('emailX.suppressions.softBounces')} bodyClassName="p-0">
            <DataTable<SoftBounce> rows={soft.data} loading={soft.isLoading} error={soft.error} rowKey={(x) => x.email} empty={t('emailX.suppressions.noSoftBounces')} columns={[
              { key: 'email', header: t('common.email'), render: (x) => <span className="font-mono text-xs">{x.email}</span> },
              { key: 'bounceCount', header: t('emailX.suppressions.count'), align: 'right' },
              { key: 'lastBounceAt', header: t('emailX.suppressions.lastBounce'), render: (x) => formatDateTime(x.lastBounceAt) },
              { key: 'lastDetail', header: t('emailX.suppressions.detail'), render: (x) => <span className="text-xs text-slate-600">{x.lastDetail ?? '—'}</span> },
            ]} />
          </Card>
        </div>
      </div>
      <Modal open={adding} onClose={() => setAdding(false)} size="sm" title={t('emailX.suppressions.add')}
        footer={<><Button variant="secondary" onClick={() => setAdding(false)}>{t('common.cancel')}</Button>
          <Button disabled={!emailOk} loading={add.isPending} onClick={() => add.mutate()}>{t('common.save')}</Button></>}>
        <div className="space-y-3">
          <Field label={t('common.email')} required error={v.email && !emailOk ? t('validation.email') : undefined}><Input value={v.email} onChange={(e) => setV({ ...v, email: e.target.value })} /></Field>
          <Field label={t('emailX.suppressions.detail')}><Textarea rows={3} value={v.detail} onChange={(e) => setV({ ...v, detail: e.target.value })} /></Field>
        </div>
      </Modal>
      <PromptDialog open={!!toRemove} onClose={() => setToRemove(null)} required loading={remove.isPending} onSubmit={(r) => remove.mutate(r)}
        title={t('emailX.suppressions.removeTitle', { email: toRemove?.email ?? '' })} label={t('emailX.suppressions.removeReason')}>
        <p className="mb-3 text-sm text-slate-600">{t('emailX.suppressions.removeWarning')}</p>
      </PromptDialog>
    </div>
  );
}

// ------------------------------------------------------------------ delivery events
export function EventsTab() {
  const { t } = useTranslation();
  const lp = useListParams();
  const list = usePaged<EmailEvent>('email/events', lp.query);
  return (
    <Card bodyClassName="p-0">
      <FilterBar onReset={lp.reset}>
        <FilterItem label={t('emailX.domains.provider')}>
          <Select value={lp.params.filters.provider ?? ''} onChange={(e) => lp.setFilter('provider', e.target.value)}>
            <option value="">{t('common.all')}</option>
            {EmailProviderCodes.filter((p) => p !== 'SMTP').map((p) => <option key={p} value={p}>{providerLabel(p)}</option>)}
          </Select>
        </FilterItem>
        <FilterItem label={t('emailX.events.type')} className="w-48">
          <Select value={lp.params.filters.eventType ?? ''} onChange={(e) => lp.setFilter('eventType', e.target.value)}>
            <option value="">{t('common.all')}</option>
            {EmailEventTypes.map((x) => <option key={x} value={x}>{tx(`emailX.eventType.${x}`)}</option>)}
          </Select>
        </FilterItem>
      </FilterBar>
      <DataTable<EmailEvent> rows={list.data?.items} loading={list.isLoading} error={list.error} onRetry={() => void list.refetch()} empty={t('emailX.events.empty')} columns={[
        { key: 'receivedAt', header: t('emailX.events.receivedAt'), render: (x) => formatDateTime(x.occurredAt ?? x.receivedAt) },
        { key: 'provider', header: t('emailX.domains.provider'), render: (x) => providerLabel(x.provider) },
        { key: 'eventType', header: t('emailX.events.type'), render: (x) => <span>{tx(`emailX.eventType.${x.eventType}`, { defaultValue: x.eventType })}{x.rawType && <span className="ml-1 text-xs text-slate-400">({x.rawType})</span>}</span> },
        { key: 'recipient', header: t('emailX.events.recipient'), render: (x) => <span className="font-mono text-xs">{x.recipient ?? '—'}</span> },
        { key: 'outcome', header: t('emailX.events.outcome'), render: (x) => (
          <Badge tone={x.outcome === 'SUPPRESSED' ? 'danger' : x.outcome === 'APPLIED' ? 'success' : 'neutral'}>{tx(`emailX.outcome.${x.outcome}`, { defaultValue: x.outcome })}</Badge>
        ) },
        { key: 'detail', header: t('emailX.suppressions.detail'), render: (x) => <span className="text-xs text-slate-600">{x.detail ?? (x.deliveryLogId ? `#${x.deliveryLogId}` : '—')}</span> },
      ]} />
      {list.data && <Pagination page={lp.params.page} pageSize={lp.params.pageSize} total={list.data.total} onPage={lp.setPage} onPageSize={lp.setPageSize} />}
    </Card>
  );
}

export default function EmailPlatformPage() {
  const { t } = useTranslation();
  const [sp, setSp] = useSearchParams();
  const tab: TabKey = (TABS as readonly string[]).includes(sp.get('tab') ?? '') ? (sp.get('tab') as TabKey) : 'domains';
  return (
    <div>
      <PageHeader title={t('emailX.title')} subtitle={<span className="inline-flex items-center gap-1"><CheckCircle2 className="h-4 w-4 text-emerald-600" />{t('emailX.subtitle')}</span>} />
      <Tabs active={tab} onChange={(k) => setSp({ tab: k }, { replace: true })} tabs={TABS.map((k) => ({ key: k, label: t(`emailX.tabs.${k}`) }))} />
      {tab === 'domains' && <DomainsTab />}
      {tab === 'providers' && <ProvidersTab />}
      {tab === 'suppressions' && <SuppressionsTab />}
      {tab === 'events' && <EventsTab />}
    </div>
  );
}
