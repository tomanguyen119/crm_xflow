import { useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { Lightbulb, Play, Save } from 'lucide-react';
import { api, ApiError } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { AGENT_TYPES, AI_ACTION_STATUSES, AI_ACTION_TYPES, fieldErrors, GROUNDING_MODES, POLICY_LIMITS, validatePolicy, type PolicyNumberField } from '@/lib/ai';
import { formatDate, formatDateTime, formatNumber } from '@/lib/format';
import { tx } from '@/lib/i18n-helpers';
import { useApiMutation, useApiQuery, useListParams, usePaged } from '@/lib/hooks';
import { P } from '@/lib/permissions';
import type { AgentAction, AgentPolicy, AiSettings, GroundingMode, Insight } from '@/types/ai';
import { ActionCard } from '@/components/ai/AiParts';
import { KnowledgeSourcesCard } from '@/components/ai/KnowledgeSourcesCard';
import { Button } from '@/components/ui/Button';
import { Card, InfoGrid, PageHeader } from '@/components/ui/Card';
import { Pagination } from '@/components/ui/DataTable';
import { FilterBar, FilterItem } from '@/components/ui/FilterBar';
import { Checkbox, EnumSelect, Field, Input, Select, Toggle } from '@/components/ui/form';
import { EmptyState, ErrorState, LoadingState } from '@/components/ui/states';

// ------------------------------------------------------------------ proposed actions inbox
export function AiActionsPage() {
  const { t } = useTranslation();
  const lp = useListParams({ filters: { status: 'PROPOSED' } });
  const f = lp.params.filters;
  const query = { ...lp.query, mineOnly: f.mineOnly === 'true' ? true : undefined };
  const list = usePaged<AgentAction>('ai/actions', query);
  const items = list.data?.items ?? [];
  return (
    <div>
      <PageHeader title={t('ai.actionsTitle')} />
      <Card bodyClassName="p-0">
        <FilterBar onReset={lp.reset}>
          <FilterItem label={t('common.status')}><EnumSelect group="aiActionStatus" codes={AI_ACTION_STATUSES} placeholder={t('common.all')} value={f.status ?? ''} onChange={(e) => lp.setFilter('status', e.target.value)} /></FilterItem>
          <FilterItem label={t('common.type')} className="w-48"><EnumSelect group="aiActionType" codes={AI_ACTION_TYPES} placeholder={t('common.all')} value={f.actionType ?? ''} onChange={(e) => lp.setFilter('actionType', e.target.value)} /></FilterItem>
          <FilterItem label={t('nav.groups.ai')} className="w-44"><EnumSelect group="aiAgent" codes={AGENT_TYPES} placeholder={t('common.all')} value={f.agentType ?? ''} onChange={(e) => lp.setFilter('agentType', e.target.value)} /></FilterItem>
          <FilterItem label={'\u00a0'} className="w-48"><Checkbox label={t('ai.mineOnly')} checked={f.mineOnly === 'true'} onChange={(e) => lp.setFilter('mineOnly', e.target.checked ? 'true' : '')} /></FilterItem>
        </FilterBar>
      </Card>
      <div className="mt-4 space-y-3" data-testid="ai-actions">
        {list.isLoading ? <LoadingState /> : list.error ? <ErrorState error={list.error} onRetry={() => void list.refetch()} />
          : items.length === 0 ? <Card><EmptyState /></Card> : items.map((a) => <ActionCard key={a.id} action={a} showConversation />)}
      </div>
      {list.data && list.data.total > lp.params.pageSize && (
        <Card className="mt-3" bodyClassName="p-0"><Pagination page={lp.params.page} pageSize={lp.params.pageSize} total={list.data.total} onPage={lp.setPage} onPageSize={lp.setPageSize} /></Card>
      )}
    </div>
  );
}

// ------------------------------------------------------------------ insights / management digests
export function AiInsightsPage() {
  const { t } = useTranslation();
  const { can } = useAuth();
  const lp = useListParams({ pageSize: 10 });
  const list = usePaged<Insight>('ai/insights', lp.query);
  const [forDate, setForDate] = useState('');
  const run = useApiMutation({
    fn: () => api.post<{ created: number }>('ai/insights/digest/run', { forDate: forDate || null }),
    success: (r) => t('ai.digestCreated', { count: r.created }), invalidate: [['ai/insights']],
  });
  return (
    <div>
      <PageHeader title={t('ai.insightsTitle')} actions={can(P.AiSettingsManage) && (
        <div className="flex items-end gap-2">
          <Input type="date" value={forDate} onChange={(e) => setForDate(e.target.value)} aria-label={t('ai.forDate')} className="w-40" />
          <Button icon={<Play className="h-4 w-4" />} loading={run.isPending} onClick={() => run.mutate()}>{t('ai.runDigest')}</Button>
        </div>
      )} />
      {list.isLoading ? <LoadingState /> : list.error ? <ErrorState error={list.error} onRetry={() => void list.refetch()} />
        : !list.data?.items.length ? <Card><EmptyState message={t('ai.noInsights')} /></Card> : (
          <div className="space-y-3" data-testid="ai-insights">
            {list.data.items.map((i) => (
              <Card key={i.id} title={<span className="flex items-center gap-2"><Lightbulb className="h-4 w-4 text-amber-500" />{i.title}</span>}
                actions={<span className="text-xs text-slate-500">{t('ai.forDate')}: {formatDate(i.forDate)} · {formatDateTime(i.createdAt)}</span>}>
                <div className="whitespace-pre-wrap text-sm text-slate-800">{i.body}</div>
              </Card>
            ))}
            <Card bodyClassName="p-0"><Pagination page={lp.params.page} pageSize={lp.params.pageSize} total={list.data.total} onPage={lp.setPage} onPageSize={lp.setPageSize} /></Card>
          </div>
        )}
    </div>
  );
}

// ------------------------------------------------------------------ settings
const NUMBER_FIELDS: PolicyNumberField[] = ['dailyTokenBudgetPerUser', 'dailyTokenBudgetOrg', 'maxToolIterations', 'maxTokensPerResponse'];

export function AiSettingsPage() {
  const { t } = useTranslation();
  const q = useApiQuery<AiSettings>(['ai', 'settings'], 'ai/settings');
  const [form, setForm] = useState<AgentPolicy | null>(null);
  const [touched, setTouched] = useState(false);
  const [serverErrors, setServerErrors] = useState<Record<string, string>>({});
  useEffect(() => { if (q.data) setForm({ ...q.data.policy, dailyTokenBudgetOrg: q.data.policy.dailyTokenBudgetOrg ?? 0, groundingMode: q.data.policy.groundingMode ?? 'BLOCK' }); }, [q.data]);
  const save = useApiMutation({
    fn: (p: AgentPolicy) => api.put<AgentPolicy>('ai/settings', p),
    invalidate: [['ai', 'settings'], ['ai', 'usage']],
    onSuccess: () => setServerErrors({}),
    onError: (e) => { setServerErrors(e instanceof ApiError && e.status === 400 ? fieldErrors(e.errors) : {}); return false; },
  });
  if (q.isLoading || (!form && !q.error)) return <LoadingState />;
  if (q.error || !form) return <ErrorState error={q.error} onRetry={() => void q.refetch()} />;
  const errs = validatePolicy(form);
  const invalid = Object.values(errs).some(Boolean);
  const errorOf = (k: PolicyNumberField | 'groundingMode') => {
    const e = touched ? errs[k] : undefined;
    return e ? tx(e.key, e.params) : serverErrors[k];
  };
  const update = (patch: Partial<AgentPolicy>) => {
    setForm({ ...form, ...patch });
    const keys = Object.keys(patch);
    setServerErrors((cur) => Object.fromEntries(Object.entries(cur).filter(([k]) => !keys.includes(k))));
  };
  const provider = q.data?.provider ?? {};
  const [orgMin, orgMax] = POLICY_LIMITS.dailyTokenBudgetOrg;
  return (
    <div>
      <PageHeader title={t('ai.settingsTitle')} />
      <div className="grid grid-cols-1 gap-4 xl:grid-cols-2">
        <Card title={t('ai.policy')}>
          <form className="space-y-3" noValidate onSubmit={(e) => { e.preventDefault(); setTouched(true); if (!invalid) save.mutate(form); }}>
            {NUMBER_FIELDS.map((k) => {
              const [min, max] = POLICY_LIMITS[k];
              const org = k === 'dailyTokenBudgetOrg';
              return (
                <Field key={k} label={t(`ai.${k}`)} required error={errorOf(k)}
                  hint={org ? t('ai.dailyTokenBudgetOrgHint', { min: formatNumber(orgMin), max: formatNumber(orgMax) }) : `${formatNumber(min)} – ${formatNumber(max)}`}>
                  <Input type="number" min={org ? 0 : min} max={max} value={Number.isNaN(form[k]) ? '' : form[k]} invalid={!!errorOf(k)} data-testid={`policy-${k}`}
                    onChange={(e) => update({ [k]: e.target.value === '' ? NaN : Number(e.target.value) })} />
                </Field>
              );
            })}
            <Field label={t('ai.groundingMode')} required error={errorOf('groundingMode')} hint={tx(`ai.groundingModeHint.${form.groundingMode}`, { defaultValue: '' })}>
              <Select value={form.groundingMode} invalid={!!errorOf('groundingMode')} data-testid="policy-groundingMode"
                onChange={(e) => update({ groundingMode: e.target.value as GroundingMode })}>
                {GROUNDING_MODES.map((m) => <option key={m} value={m}>{t(`ai.groundingModes.${m}`)}</option>)}
              </Select>
            </Field>
            <Toggle checked={form.digestEnabled} onChange={(v) => update({ digestEnabled: v })} label={t('ai.digestEnabled')} />
            {serverErrors.digestEnabled && <p className="text-xs text-red-600">{serverErrors.digestEnabled}</p>}
            <div className="pt-2"><Button type="submit" icon={<Save className="h-4 w-4" />} loading={save.isPending}>{t('common.save')}</Button></div>
          </form>
        </Card>
        <Card title={t('ai.provider')}>
          <p className="mb-3 text-sm text-slate-600">{t('ai.providerHint')} <Link className="text-brand-700 hover:underline" to="/messaging/providers">{t('nav.providers')}</Link></p>
          {provider && Object.keys(provider).length > 0 ? (
            <InfoGrid items={Object.entries(provider).map(([k, v]) => ({ label: k, value: v === null || v === undefined || v === '' ? '—' : typeof v === 'object' ? <code className="text-xs">{JSON.stringify(v)}</code> : String(v) }))} />
          ) : <EmptyState message={t('common.notConfigured')} />}
        </Card>
      </div>
      <div className="mt-4"><KnowledgeSourcesCard /></div>
    </div>
  );
}
