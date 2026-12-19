import { useEffect, useRef, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Link, useNavigate, useSearchParams } from 'react-router-dom';
import { ExternalLink, Link2, Play, RefreshCw, Unplug } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { formatDateTime, formatMoney, formatNumber } from '@/lib/format';
import { useApiMutation, useListParams, usePaged } from '@/lib/hooks';
import { errorMessage } from '@/lib/errors';
import {
  budgetTone, CRM_VARIABLES, mappingBody, parseNumberList, tokenState, unmappedRequired,
  type CustomerReminderSettings, type InboundMessage, type SettingsEnvelope, type SmsBudgetSettings, type SmsDashboard, type ZaloOaStatus, type ZnsTemplate,
} from '@/lib/zaloSms';
import { Button } from '@/components/ui/Button';
import { Card, InfoGrid, PageHeader } from '@/components/ui/Card';
import { DataTable, Pagination } from '@/components/ui/DataTable';
import { FilterBar } from '@/components/ui/FilterBar';
import { Checkbox, Field, Input, Select } from '@/components/ui/form';
import { ConfirmDialog, Modal } from '@/components/ui/Modal';
import { Badge, type Tone } from '@/components/ui/Badge';
import { Tabs } from '@/components/ui/Tabs';
import { ZaloNoticeWorkflowsCard } from './ZaloNoticeWorkflowsCard';
import { ErrorState, LoadingState } from '@/components/ui/states';

const statusTone: Record<string, Tone> = { CONNECTED: 'success', REFRESH_FAILED: 'warning', EXPIRED: 'danger', DISCONNECTED: 'neutral' };
const znsTone: Record<string, Tone> = { ENABLE: 'success', PENDING_REVIEW: 'warning', REJECT: 'danger', DISABLE: 'neutral', DELETE: 'neutral' };
const qualityTone: Record<string, Tone> = { HIGH: 'success', MEDIUM: 'warning', LOW: 'danger', UNDEFINED: 'neutral' };

// ------------------------------------------------------------------ Zalo OA
function ConnectionCard() {
  const { t } = useTranslation();
  const q = useQuery({ queryKey: ['messaging/zalo/status'], queryFn: () => api.get<ZaloOaStatus>('messaging/zalo/status') });
  const [confirmDisconnect, setConfirmDisconnect] = useState(false);
  const connect = useApiMutation({
    fn: () => api.post<{ url: string }>('messaging/zalo/connect', { redirectUri: `${window.location.origin}/messaging/zalo/callback` }),
    success: false,
    onSuccess: (r) => { window.location.assign(r.url); },
  });
  const refresh = useApiMutation({ fn: () => api.post('messaging/zalo/refresh', {}), invalidate: [['messaging/zalo/status']], success: t('zaloSms.oa.refreshed') });
  const disconnect = useApiMutation({
    fn: () => api.post('messaging/zalo/disconnect', {}), invalidate: [['messaging/zalo/status']], success: t('zaloSms.oa.disconnected'),
    onSuccess: () => setConfirmDisconnect(false),
  });
  if (q.isLoading) return <Card><LoadingState /></Card>;
  if (q.error || !q.data) return <Card><ErrorState error={q.error} onRetry={() => void q.refetch()} /></Card>;
  const s = q.data;
  const access = tokenState(s.accessTokenExpiresAt);
  const connected = s.status !== 'DISCONNECTED';
  return (
    <Card title={<span className="flex items-center gap-2">{t('zaloSms.oa.title')}<Badge tone={statusTone[s.status] ?? 'neutral'}>{t(`zaloSms.oa.status.${s.status}`)}</Badge></span>}
      actions={
        <div className="flex gap-2">
          {connected && <Button size="sm" variant="secondary" icon={<RefreshCw className="h-4 w-4" />} loading={refresh.isPending} onClick={() => refresh.mutate()}>{t('zaloSms.oa.refresh')}</Button>}
          {connected && <Button size="sm" variant="ghost" icon={<Unplug className="h-4 w-4" />} onClick={() => setConfirmDisconnect(true)}>{t('zaloSms.oa.disconnect')}</Button>}
          <Button size="sm" icon={<Link2 className="h-4 w-4" />} disabled={!s.appConfigured} loading={connect.isPending} onClick={() => connect.mutate()}>
            {connected ? t('zaloSms.oa.reconnect') : t('zaloSms.oa.connect')}
          </Button>
        </div>
      }>
      {!s.appConfigured && (
        <p className="mb-3 rounded bg-amber-50 p-2 text-xs text-amber-800">
          {t('zaloSms.oa.appMissing')} <Link className="font-medium underline" to="/messaging/providers">{t('nav.providers')}</Link>
        </p>
      )}
      {s.status === 'REFRESH_FAILED' || s.status === 'EXPIRED' ? (
        <p className="mb-3 rounded bg-red-50 p-2 text-xs text-red-700">{t('zaloSms.oa.failedHint')} {s.lastRefreshError}</p>
      ) : null}
      <InfoGrid items={[
        { label: t('zaloSms.oa.oaId'), value: s.oaId ?? '—' },
        { label: t('zaloSms.oa.oaName'), value: s.oaName ?? '—' },
        {
          label: t('zaloSms.oa.accessExpires'),
          value: s.accessTokenExpiresAt
            ? <span className="flex items-center gap-2">{formatDateTime(s.accessTokenExpiresAt)}{access !== 'ok' && <Badge tone={access === 'expired' ? 'danger' : 'warning'}>{t(`zaloSms.oa.token.${access}`)}</Badge>}</span>
            : '—',
        },
        { label: t('zaloSms.oa.refreshExpires'), value: formatDateTime(s.refreshTokenExpiresAt) },
        { label: t('zaloSms.oa.lastRefreshed'), value: formatDateTime(s.lastRefreshedAt) },
        { label: t('zaloSms.oa.failures'), value: s.consecutiveFailures },
        { label: t('zaloSms.oa.connectedAt'), value: formatDateTime(s.connectedAt) },
        { label: t('zaloSms.oa.manualToken'), value: s.manualToken ? t('common.yes') : t('common.no') },
        { label: t('zaloSms.oa.webhookUrl'), value: s.webhookUrl ? <code className="break-all text-xs">{s.webhookUrl}</code> : t('zaloSms.oa.webhookUrlMissing'), full: true },
        { label: t('zaloSms.oa.webhookSecret'), value: s.webhookSecretConfigured ? t('common.configured') : t('zaloSms.oa.webhookSecretMissing'), full: true },
      ]} />
      <p className="mt-3 text-xs text-slate-500">{t('zaloSms.oa.callbackHint', { url: `${window.location.origin}/messaging/zalo/callback` })}</p>
      <ConfirmDialog open={confirmDisconnect} onClose={() => setConfirmDisconnect(false)} danger loading={disconnect.isPending}
        title={t('zaloSms.oa.disconnect')} message={t('zaloSms.oa.disconnectConfirm')} onConfirm={() => disconnect.mutate()} />
    </Card>
  );
}

function MappingDialog({ tpl, onClose }: { tpl: ZnsTemplate | null; onClose: () => void }) {
  const { t } = useTranslation();
  const [code, setCode] = useState('');
  const [language, setLanguage] = useState('vi');
  const [values, setValues] = useState<Record<string, string>>({});
  const [touched, setTouched] = useState(false);
  useEffect(() => {
    if (tpl) { setCode(''); setLanguage('vi'); setTouched(false); setValues({}); }
  }, [tpl]);
  const mappings = useQuery({
    queryKey: ['messaging/zalo/templates', tpl?.id, 'mappings'], enabled: !!tpl,
    queryFn: () => api.get<{ id: number; code: string; language: string; body: string }[]>(`messaging/zalo/templates/${tpl!.id}/mappings`),
  });
  const save = useApiMutation({
    fn: () => api.post(`messaging/zalo/templates/${tpl!.id}/mappings`, { code, language, params: mappingBody(tpl!.params, values) }),
    invalidate: [['messaging/zalo/templates'], ['message-templates']],
    onSuccess: onClose,
  });
  const load = (m: { code: string; language: string; body: string }) => {
    setCode(m.code); setLanguage(m.language);
    try { setValues(JSON.parse(m.body) as Record<string, string>); } catch { setValues({}); }
  };
  if (!tpl) return null;
  const missing = unmappedRequired(tpl.params, values);
  const codeOk = /^[A-Z][A-Z0-9_]{2,79}$/.test(code);
  return (
    <Modal open onClose={onClose} size="lg" title={t('zaloSms.zns.mapTitle', { name: tpl.name })}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button>
        <Button loading={save.isPending} disabled={tpl.status !== 'ENABLE'} onClick={() => { setTouched(true); if (codeOk && missing.length === 0) save.mutate(); }}>{t('common.save')}</Button></>}>
      {tpl.status !== 'ENABLE' && <p className="mb-3 rounded bg-amber-50 p-2 text-xs text-amber-800">{t('zaloSms.zns.notEnabled')}</p>}
      {(mappings.data ?? []).length > 0 && (
        <div className="mb-3 flex flex-wrap items-center gap-2 text-xs text-slate-600">
          {t('zaloSms.zns.existing')}:
          {mappings.data!.map((m) => <Button key={m.id} size="sm" variant="ghost" onClick={() => load(m)}>{m.code} ({m.language})</Button>)}
        </div>
      )}
      <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
        <Field label={t('zaloSms.zns.crmCode')} required hint={t('zaloSms.zns.crmCodeHint')} error={touched && !codeOk ? t('validation.invalid') : undefined}>
          <Input value={code} maxLength={80} onChange={(e) => setCode(e.target.value.toUpperCase())} />
        </Field>
        <Field label={t('automation.language')}>
          <Select value={language} onChange={(e) => setLanguage(e.target.value)}><option value="vi">Tiếng Việt</option><option value="en">English</option></Select>
        </Field>
      </div>
      <datalist id="zns-crm-variables">{CRM_VARIABLES.map((v) => <option key={v} value={`{{${v}}}`} />)}</datalist>
      <div className="mt-4 space-y-2">
        <p className="text-xs text-slate-500">{t('zaloSms.zns.paramsHint', { example: '{{contactName}}' })}</p>
        {tpl.params.map((p) => (
          <Field key={p.name} required={p.require && !p.acceptNull}
            label={<span>{p.name} <span className="text-[10px] font-normal text-slate-400">{p.type ?? ''}{p.maxLength ? ` · ≤ ${p.maxLength}` : ''}</span></span>}
            error={touched && missing.includes(p.name) ? t('validation.required') : undefined}>
            <Input list="zns-crm-variables" value={values[p.name] ?? ''} placeholder="{{contactName}}" onChange={(e) => setValues({ ...values, [p.name]: e.target.value })} />
          </Field>
        ))}
        {tpl.params.length === 0 && <p className="text-sm text-slate-500">{t('zaloSms.zns.noParams')}</p>}
      </div>
    </Modal>
  );
}

function ZnsTemplatesCard() {
  const { t } = useTranslation();
  const lp = useListParams();
  const list = usePaged<ZnsTemplate>('messaging/zalo/templates', lp.query);
  const [mapping, setMapping] = useState<ZnsTemplate | null>(null);
  const sync = useApiMutation({
    fn: () => api.post<{ total: number; created: number; updated: number; unavailable: number }>('messaging/zalo/templates/sync', {}),
    invalidate: [['messaging/zalo/templates']],
    success: (r) => t('zaloSms.zns.synced', { total: r.total, created: r.created, updated: r.updated, unavailable: r.unavailable }),
  });
  return (
    <Card title={t('zaloSms.zns.title')} bodyClassName="p-0"
      actions={<Button size="sm" icon={<RefreshCw className="h-4 w-4" />} loading={sync.isPending} onClick={() => sync.mutate()}>{t('zaloSms.zns.sync')}</Button>}>
      <FilterBar search={lp.params.search} onSearch={lp.setSearch} onReset={lp.reset} />
      <DataTable<ZnsTemplate> rows={list.data?.items} loading={list.isLoading} error={list.error} empty={t('zaloSms.zns.empty')} columns={[
        { key: 'zaloTemplateId', header: 'ID', render: (x) => <span className="font-mono text-xs">{x.zaloTemplateId}</span> },
        { key: 'name', header: t('common.name'), render: (x) => <span className={x.isAvailable ? '' : 'text-slate-400 line-through'}>{x.name}</span> },
        { key: 'status', header: t('common.status'), render: (x) => <Badge tone={znsTone[x.status] ?? 'neutral'}>{t(`zaloSms.zns.status.${x.status}`, { defaultValue: x.status })}</Badge> },
        { key: 'quality', header: t('zaloSms.zns.quality'), render: (x) => x.quality ? <Badge tone={qualityTone[x.quality] ?? 'neutral'}>{t(`zaloSms.zns.qualityValue.${x.quality}`, { defaultValue: x.quality })}</Badge> : '—' },
        { key: 'tag', header: t('zaloSms.zns.tag'), render: (x) => x.tag ?? '—' },
        { key: 'params', header: t('zaloSms.zns.params'), render: (x) => <span className="text-xs text-slate-600">{x.params.map((p) => p.name).join(', ') || '—'}</span> },
        { key: 'price', header: t('zaloSms.zns.price'), align: 'right', render: (x) => (x.price === null || x.price === undefined ? '—' : formatMoney(x.price)) },
        { key: 'mappedCount', header: t('zaloSms.zns.mapped'), align: 'right' },
        {
          key: 'actions', header: '', align: 'right', render: (x) => (
            <div className="flex justify-end gap-1">
              {x.previewUrl && <a href={x.previewUrl} target="_blank" rel="noreferrer noopener" aria-label={t('zaloSms.zns.preview')}><Button size="sm" variant="ghost" icon={<ExternalLink className="h-4 w-4" />} /></a>}
              <Button size="sm" variant="secondary" disabled={!x.isAvailable} onClick={() => setMapping(x)}>{t('zaloSms.zns.map')}</Button>
            </div>
          ),
        },
      ]} />
      {list.data && <Pagination page={lp.params.page} pageSize={lp.params.pageSize} total={list.data.total} onPage={lp.setPage} onPageSize={lp.setPageSize} />}
      <MappingDialog tpl={mapping} onClose={() => setMapping(null)} />
    </Card>
  );
}

function InboundCard() {
  const { t } = useTranslation();
  const lp = useListParams();
  const [matched, setMatched] = useState('');
  const list = usePaged<InboundMessage>('messaging/zalo/inbound', { ...lp.query, matched: matched || undefined });
  const link = (x: InboundMessage) => {
    if (!x.entityId) return <span className="text-slate-400">{t('zaloSms.inbound.unmatched')}</span>;
    const to = x.entityType === 'LEAD' ? `/leads/${x.entityId}` : x.customerId ? `/customers/${x.customerId}` : '/contacts';
    return <Link className="text-brand-700 hover:underline" to={to}>{x.entityName ?? `#${x.entityId}`}</Link>;
  };
  return (
    <Card title={t('zaloSms.inbound.title')} bodyClassName="p-0">
      <FilterBar search={lp.params.search} onSearch={lp.setSearch} onReset={() => { lp.reset(); setMatched(''); }}>
        <Select value={matched} onChange={(e) => setMatched(e.target.value)} aria-label={t('zaloSms.inbound.filter')}>
          <option value="">{t('common.all')}</option><option value="true">{t('zaloSms.inbound.matched')}</option><option value="false">{t('zaloSms.inbound.unmatched')}</option>
        </Select>
      </FilterBar>
      <DataTable<InboundMessage> rows={list.data?.items} loading={list.isLoading} error={list.error} empty={t('zaloSms.inbound.empty')} columns={[
        { key: 'receivedAt', header: t('zaloSms.inbound.receivedAt'), render: (x) => formatDateTime(x.receivedAt) },
        { key: 'phone', header: t('common.phone'), render: (x) => (x.phone ? `0${x.phone.slice(2)}` : '—') },
        { key: 'entity', header: t('zaloSms.inbound.person'), render: link },
        { key: 'text', header: t('zaloSms.inbound.text'), render: (x) => <span className="whitespace-pre-wrap text-sm">{x.text ?? `[${x.messageType.replace('user_send_', '')}]`}</span> },
        { key: 'campaignId', header: t('zaloSms.inbound.campaign'), render: (x) => (x.campaignId ? <Link className="text-brand-700 hover:underline" to={`/marketing/campaigns/${x.campaignId}`}>#{x.campaignId}</Link> : '—') },
      ]} />
      {list.data && <Pagination page={lp.params.page} pageSize={lp.params.pageSize} total={list.data.total} onPage={lp.setPage} onPageSize={lp.setPageSize} />}
    </Card>
  );
}

export function ZaloOaPage() {
  const { t } = useTranslation();
  const [tab, setTab] = useState('connection');
  return (
    <div className="space-y-4">
      <PageHeader title={t('zaloSms.oa.pageTitle')} subtitle={t('zaloSms.oa.pageSubtitle')} />
      <Tabs active={tab} onChange={setTab} tabs={[
        { key: 'connection', label: t('zaloSms.oa.tabConnection') }, { key: 'templates', label: t('zaloSms.zns.title') }, { key: 'inbound', label: t('zaloSms.inbound.title') }, { key: 'notices', label: t('messagingX.zalo.tab') },
      ]} />
      {tab === 'connection' && <ConnectionCard />}
      {tab === 'templates' && <ZnsTemplatesCard />}
      {tab === 'inbound' && <InboundCard />}
      {tab === 'notices' && <ZaloNoticeWorkflowsCard />}
    </div>
  );
}

/** Zalo redirects here with ?code=&state=&oa_id= after the administrator granted the permissions. */
export function ZaloCallbackPage() {
  const { t } = useTranslation();
  const [params] = useSearchParams();
  const navigate = useNavigate();
  const [error, setError] = useState<string | null>(null);
  const started = useRef(false);
  useEffect(() => {
    if (started.current) return;
    started.current = true;
    const code = params.get('code');
    const state = params.get('state');
    if (!code || !state) { setError(t('zaloSms.oa.callbackMissing')); return; }
    api.post('messaging/zalo/oauth-callback', { code, state, oaId: params.get('oa_id') })
      .then(() => navigate('/messaging/zalo', { replace: true }))
      .catch((e: unknown) => setError(errorMessage(e)));
  }, [params, navigate, t]);
  return (
    <div className="mx-auto max-w-lg">
      <Card title={t('zaloSms.oa.callbackTitle')}>
        {error ? (
          <div className="space-y-3"><p className="text-sm text-red-700">{error}</p><Link to="/messaging/zalo"><Button variant="secondary">{t('zaloSms.oa.back')}</Button></Link></div>
        ) : <LoadingState />}
      </Card>
    </div>
  );
}

// ------------------------------------------------------------------ SMS budget & reminders
function Stat({ label, value, tone }: { label: string; value: React.ReactNode; tone?: Tone }) {
  return (
    <div className="rounded-lg border border-slate-200 bg-white p-3">
      <div className="text-xs text-slate-500">{label}</div>
      <div className={`mt-1 text-lg font-semibold ${tone === 'danger' ? 'text-red-600' : tone === 'warning' ? 'text-amber-600' : 'text-slate-800'}`}>{value}</div>
    </div>
  );
}

const numOrNull = (s: string) => (s.trim() === '' ? null : Number(s));

function BudgetForm({ value }: { value: SmsBudgetSettings }) {
  const { t } = useTranslation();
  const [v, setV] = useState({
    monthlyBudget: value.monthlyBudget?.toString() ?? '', monthlyMessageLimit: value.monthlyMessageLimit?.toString() ?? '',
    costPerSegment: value.costPerSegment?.toString() ?? '', alertPercent: value.alertPercent.toString(),
  });
  const bad = (s: string, max: number, allowEmpty = true) => (s.trim() === '' ? !allowEmpty : !(Number(s) >= 0 && Number(s) <= max));
  const errs = {
    monthlyBudget: bad(v.monthlyBudget, 100_000_000_000), monthlyMessageLimit: bad(v.monthlyMessageLimit, 10_000_000) || (v.monthlyMessageLimit !== '' && !Number.isInteger(Number(v.monthlyMessageLimit))),
    costPerSegment: bad(v.costPerSegment, 100_000), alertPercent: bad(v.alertPercent, 100, false) || Number(v.alertPercent) < 1,
  };
  const invalid = Object.values(errs).some(Boolean);
  const save = useApiMutation({
    fn: () => api.put('messaging/sms/budget', {
      monthlyBudget: numOrNull(v.monthlyBudget), monthlyMessageLimit: numOrNull(v.monthlyMessageLimit), costPerSegment: numOrNull(v.costPerSegment), alertPercent: Number(v.alertPercent),
    }),
    invalidate: [['messaging/sms/budget'], ['messaging/sms/dashboard']],
  });
  const field = (k: keyof typeof v, label: string, hint?: string) => (
    <Field label={label} hint={hint} error={errs[k] ? t('validation.invalid') : undefined}>
      <Input inputMode="numeric" value={v[k]} invalid={errs[k]} onChange={(e) => setV({ ...v, [k]: e.target.value.replace(/[^\d.]/g, '') })} />
    </Field>
  );
  return (
    <Card title={t('zaloSms.sms.budgetTitle')} actions={<Button size="sm" disabled={invalid} loading={save.isPending} onClick={() => save.mutate()}>{t('common.save')}</Button>}>
      <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
        {field('monthlyBudget', t('zaloSms.sms.monthlyBudget'), t('zaloSms.sms.emptyUnlimited'))}
        {field('monthlyMessageLimit', t('zaloSms.sms.monthlyLimit'), t('zaloSms.sms.emptyUnlimited'))}
        {field('costPerSegment', t('zaloSms.sms.costPerSegment'), t('zaloSms.sms.costHint'))}
        {field('alertPercent', t('zaloSms.sms.alertPercent'))}
      </div>
      <p className="mt-3 rounded bg-slate-50 p-2 text-xs text-slate-600">{t('zaloSms.sms.policy')}</p>
    </Card>
  );
}

function RemindersForm({ value }: { value: CustomerReminderSettings }) {
  const { t } = useTranslation();
  const [enabled, setEnabled] = useState(value.enabled);
  const [hours, setHours] = useState(value.appointmentHoursBefore.join(', '));
  const [days, setDays] = useState(value.paymentDueDays.join(', '));
  const [language, setLanguage] = useState(value.language);
  const h = parseNumberList(hours, 1, 168);
  const d = parseNumberList(days, 0, 60);
  const save = useApiMutation({
    fn: () => api.put('messaging/customer-reminders', { enabled, appointmentHoursBefore: h, paymentDueDays: d, language }),
    invalidate: [['messaging/customer-reminders']],
  });
  const run = useApiMutation({
    fn: () => api.post<{ appointmentMessages: number; paymentMessages: number }>('messaging/customer-reminders/run', {}),
    success: (r) => t('messagingX.reminders.queued', { appointments: r.appointmentMessages, payments: r.paymentMessages }),
  });
  return (
    <Card title={t('zaloSms.reminders.title')}
      actions={<div className="flex gap-2">
        <Button size="sm" variant="secondary" icon={<Play className="h-4 w-4" />} loading={run.isPending} onClick={() => run.mutate()}>{t('zaloSms.reminders.runNow')}</Button>
        <Button size="sm" disabled={!h || !d} loading={save.isPending} onClick={() => save.mutate()}>{t('common.save')}</Button>
      </div>}>
      <p className="mb-3 text-xs text-slate-500">{t('zaloSms.reminders.hint')}</p>
      <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
        <div className="sm:col-span-2"><Checkbox label={t('zaloSms.reminders.enabled')} checked={enabled} onChange={(e) => setEnabled(e.target.checked)} /></div>
        <Field label={t('zaloSms.reminders.hoursBefore')} hint={t('zaloSms.reminders.hoursHint')} error={h ? undefined : t('zaloSms.reminders.listInvalid', { min: 1, max: 168 })}>
          <Input value={hours} invalid={!h} onChange={(e) => setHours(e.target.value)} />
        </Field>
        <Field label={t('zaloSms.reminders.daysBefore')} hint={t('zaloSms.reminders.daysHint')} error={d ? undefined : t('zaloSms.reminders.listInvalid', { min: 0, max: 60 })}>
          <Input value={days} invalid={!d} onChange={(e) => setDays(e.target.value)} />
        </Field>
        <Field label={t('automation.language')}>
          <Select value={language} onChange={(e) => setLanguage(e.target.value)}><option value="vi">Tiếng Việt</option><option value="en">English</option></Select>
        </Field>
      </div>
    </Card>
  );
}

function SpendTable({ rows, keyLabel, empty }: { rows: SmsDashboard['byDay']; keyLabel: string; empty: string }) {
  const { t } = useTranslation();
  return (
    <DataTable rows={rows} empty={empty} columns={[
      { key: 'key', header: keyLabel },
      { key: 'messages', header: t('zaloSms.sms.messages'), align: 'right', render: (x) => formatNumber(x.messages) },
      { key: 'cost', header: t('zaloSms.sms.cost'), align: 'right', render: (x) => formatMoney(x.cost) },
    ]} />
  );
}

export function SmsPage() {
  const { t } = useTranslation();
  const [month, setMonth] = useState('');
  const dash = useQuery({ queryKey: ['messaging/sms/dashboard', month], queryFn: () => api.get<SmsDashboard>('messaging/sms/dashboard', month ? { month } : undefined) });
  const budget = useQuery({ queryKey: ['messaging/sms/budget'], queryFn: () => api.get<SettingsEnvelope<SmsBudgetSettings>>('messaging/sms/budget') });
  const reminders = useQuery({ queryKey: ['messaging/customer-reminders'], queryFn: () => api.get<SettingsEnvelope<CustomerReminderSettings>>('messaging/customer-reminders') });
  const d = dash.data;
  const tone = budgetTone(d?.budgetUsedPercent, d?.settings.alertPercent);
  const maxDay = Math.max(1, ...(d?.byDay ?? []).map((x) => x.cost));
  return (
    <div className="space-y-4">
      <PageHeader title={t('zaloSms.sms.pageTitle')} subtitle={t('zaloSms.sms.pageSubtitle')}
        actions={<Input type="month" aria-label={t('zaloSms.sms.month')} value={month} onChange={(e) => setMonth(e.target.value)} />} />
      {dash.isLoading ? <LoadingState /> : dash.error || !d ? <ErrorState error={dash.error} onRetry={() => void dash.refetch()} /> : (
        <>
          <div className="grid grid-cols-2 gap-3 md:grid-cols-4 xl:grid-cols-7">
            <Stat label={t('zaloSms.sms.spent')} value={formatMoney(d.spent)} tone={tone === 'success' ? undefined : tone as Tone} />
            <Stat label={t('zaloSms.sms.budget')} value={d.settings.monthlyBudget ? formatMoney(d.settings.monthlyBudget) : t('zaloSms.sms.unlimited')} />
            <Stat label={t('zaloSms.sms.used')} value={d.budgetUsedPercent === null || d.budgetUsedPercent === undefined ? '—' : `${d.budgetUsedPercent}%`} tone={tone === 'success' ? undefined : tone as Tone} />
            <Stat label={t('zaloSms.sms.messages')} value={`${formatNumber(d.messages)}${d.settings.monthlyMessageLimit ? ` / ${formatNumber(d.settings.monthlyMessageLimit)}` : ''}`} />
            <Stat label={t('zaloSms.sms.delivered')} value={formatNumber(d.delivered)} />
            <Stat label={t('zaloSms.sms.failed')} value={formatNumber(d.failed)} />
            <Stat label={t('zaloSms.sms.blockedBudget')} value={formatNumber(d.blockedByBudget)} tone={d.blockedByBudget > 0 ? 'warning' : undefined} />
          </div>
          {d.settings.monthlyBudget ? (
            <div className="h-2 w-full overflow-hidden rounded bg-slate-100" role="progressbar" aria-valuenow={d.budgetUsedPercent ?? 0} aria-valuemin={0} aria-valuemax={100}>
              <div className={`h-full ${tone === 'danger' ? 'bg-red-500' : tone === 'warning' ? 'bg-amber-500' : 'bg-emerald-500'}`} style={{ width: `${Math.min(100, d.budgetUsedPercent ?? 0)}%` }} />
            </div>
          ) : null}
          <p className="text-xs text-slate-500">{t('zaloSms.sms.brandnames', { cskh: d.brandname ?? '—', qc: d.marketingBrandname ?? '—' })} <Link className="text-brand-700 hover:underline" to="/messaging/providers">{t('nav.providers')}</Link></p>
          <div className="grid grid-cols-1 gap-4 xl:grid-cols-3">
            <Card title={t('zaloSms.sms.byDay')} bodyClassName="p-3">
              {d.byDay.length === 0 ? <p className="text-sm text-slate-500">{t('zaloSms.sms.noData')}</p> : (
                <ul className="space-y-1">
                  {d.byDay.map((x) => (
                    <li key={x.key} className="flex items-center gap-2 text-xs">
                      <span className="w-20 shrink-0 text-slate-500">{x.key.slice(5)}</span>
                      <span className="h-3 rounded bg-brand-500" style={{ width: `${Math.max(2, (x.cost / maxDay) * 100)}%` }} />
                      <span className="shrink-0 text-slate-700">{formatMoney(x.cost)} · {x.messages}</span>
                    </li>
                  ))}
                </ul>
              )}
            </Card>
            <Card title={t('zaloSms.sms.byTemplate')} bodyClassName="p-0"><SpendTable rows={d.byTemplate} keyLabel={t('automation.template')} empty={t('zaloSms.sms.noData')} /></Card>
            <Card title={t('zaloSms.sms.byPurpose')} bodyClassName="p-0">
              <SpendTable rows={d.byPurpose.map((x) => ({ ...x, key: t(`enums.purpose.${x.key}`, { defaultValue: x.key }) }))} keyLabel={t('automation.purpose')} empty={t('zaloSms.sms.noData')} />
              <div className="border-t border-slate-100 p-3 text-xs font-medium text-slate-600">{t('zaloSms.sms.lastMonths')}</div>
              <SpendTable rows={d.lastMonths} keyLabel={t('zaloSms.sms.month')} empty={t('zaloSms.sms.noData')} />
            </Card>
          </div>
        </>
      )}
      <div className="grid grid-cols-1 gap-4 xl:grid-cols-2">
        {budget.data ? <BudgetForm key={`budget-${budget.dataUpdatedAt}`} value={budget.data.value} /> : budget.error ? <ErrorState error={budget.error} /> : <LoadingState />}
        {reminders.data ? <RemindersForm key={`reminders-${reminders.dataUpdatedAt}`} value={reminders.data.value} /> : reminders.error ? <ErrorState error={reminders.error} /> : <LoadingState />}
      </div>
    </div>
  );
}
