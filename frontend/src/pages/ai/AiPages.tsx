import { useEffect, useMemo, useState } from 'react';
import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { Lightbulb, Play, Save } from 'lucide-react';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { AGENT_TYPES, AI_ACTION_STATUSES, AI_ACTION_TYPES } from '@/lib/ai';
import { formatDate, formatDateTime } from '@/lib/format';
import { useApiMutation, useApiQuery, useListParams, usePaged } from '@/lib/hooks';
import { P } from '@/lib/permissions';
import type { AgentAction, AgentPolicy, AiSettings, Insight } from '@/types/ai';
import { ActionCard } from '@/components/ai/AiParts';
import { Button } from '@/components/ui/Button';
import { Card, InfoGrid, PageHeader } from '@/components/ui/Card';
import { Pagination } from '@/components/ui/DataTable';
import { FilterBar, FilterItem } from '@/components/ui/FilterBar';
import { Checkbox, EnumSelect, Field, Input, Toggle } from '@/components/ui/form';
import { EmptyState, ErrorState, LoadingState } from '@/components/ui/states';

// ------------------------------------------------------------------ proposed actions inbox
export function AiActionsPage() {
  const { t } = useTranslation();
  const lp = useListParams({ filters: { status: 'PROPOSED' } });
  const f = lp.params.filters;
  // The API has no agent filter: the agent is applied to the loaded page.
  const { agentType, ...serverFilters } = f;
  const query = { ...lp.query, agentType: undefined, ...serverFilters, mineOnly: f.mineOnly === 'true' ? true : undefined };
  const list = usePaged<AgentAction>('ai/actions', query);
  const items = useMemo(() => (list.data?.items ?? []).filter((a) => !agentType || a.agentType === agentType), [list.data, agentType]);
  return (
    <div>
      <PageHeader title={t('ai.actionsTitle')} />
      <Card bodyClassName="p-0">
        <FilterBar onReset={lp.reset}>
          <FilterItem label={t('common.status')}><EnumSelect group="aiActionStatus" codes={AI_ACTION_STATUSES} placeholder={t('common.all')} value={f.status ?? ''} onChange={(e) => lp.setFilter('status', e.target.value)} /></FilterItem>
          <FilterItem label={t('common.type')} className="w-48"><EnumSelect group="aiActionType" codes={AI_ACTION_TYPES} placeholder={t('common.all')} value={f.actionType ?? ''} onChange={(e) => lp.setFilter('actionType', e.target.value)} /></FilterItem>
          <FilterItem label={t('nav.groups.ai')} className="w-44"><EnumSelect group="aiAgent" codes={AGENT_TYPES} placeholder={t('common.all')} value={agentType ?? ''} onChange={(e) => lp.setFilter('agentType', e.target.value)} /></FilterItem>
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
const LIMITS: Record<'dailyTokenBudgetPerUser' | 'maxToolIterations' | 'maxTokensPerResponse', [number, number]> = {
  dailyTokenBudgetPerUser: [1000, 100_000_000], maxToolIterations: [1, 25], maxTokensPerResponse: [256, 64_000],
};

export function AiSettingsPage() {
  const { t } = useTranslation();
  const q = useApiQuery<AiSettings>(['ai', 'settings'], 'ai/settings');
  const [form, setForm] = useState<AgentPolicy | null>(null);
  const [touched, setTouched] = useState(false);
  useEffect(() => { if (q.data) setForm(q.data.policy); }, [q.data]);
  const save = useApiMutation({ fn: (p: AgentPolicy) => api.put<AgentPolicy>('ai/settings', p), invalidate: [['ai', 'settings'], ['ai', 'usage']] });
  if (q.isLoading || (!form && !q.error)) return <LoadingState />;
  if (q.error || !form) return <ErrorState error={q.error} onRetry={() => void q.refetch()} />;
  const errs = Object.fromEntries((Object.keys(LIMITS) as (keyof typeof LIMITS)[]).map((k) => {
    const v = form[k]; const [min, max] = LIMITS[k];
    return [k, !Number.isInteger(v) || v < min || v > max ? t('validation.range', { min, max }) : undefined];
  })) as Record<keyof typeof LIMITS, string | undefined>;
  const invalid = Object.values(errs).some(Boolean);
  const provider = q.data?.provider ?? {};
  return (
    <div>
      <PageHeader title={t('ai.settingsTitle')} />
      <div className="grid grid-cols-1 gap-4 xl:grid-cols-2">
        <Card title={t('ai.policy')}>
          <form className="space-y-3" onSubmit={(e) => { e.preventDefault(); setTouched(true); if (!invalid) save.mutate(form); }}>
            {(Object.keys(LIMITS) as (keyof typeof LIMITS)[]).map((k) => (
              <Field key={k} label={t(`ai.${k}`)} required error={touched ? errs[k] : undefined} hint={`${LIMITS[k][0]} – ${LIMITS[k][1]}`}>
                <Input type="number" min={LIMITS[k][0]} max={LIMITS[k][1]} value={Number.isNaN(form[k]) ? '' : form[k]} invalid={touched && !!errs[k]}
                  onChange={(e) => setForm({ ...form, [k]: e.target.value === '' ? NaN : Number(e.target.value) })} />
              </Field>
            ))}
            <Toggle checked={form.digestEnabled} onChange={(v) => setForm({ ...form, digestEnabled: v })} label={t('ai.digestEnabled')} />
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
    </div>
  );
}
