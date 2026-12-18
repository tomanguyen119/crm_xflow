import { useEffect, useState } from 'react';
import { Link, useNavigate } from 'react-router-dom';
import { RefreshCw } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { ProductLines } from '@/lib/codes';
import { formatDateTime, formatMoney, formatNumber, todayInput } from '@/lib/format';
import { useApiMutation, useApiQuery, useListParams, usePaged } from '@/lib/hooks';
import { P } from '@/lib/permissions';
import {
  HEALTH_THRESHOLD_KEYS, HEALTH_WEIGHT_KEYS, totalWeight,
  type CustomerHealth, type HealthBand, type HealthSettings, type UpsellKind, type UpsellSuggestion,
} from '@/types/customerSuccess';
import { Badge, StatusBadge } from '@/components/ui/Badge';
import { Button } from '@/components/ui/Button';
import { Card, PageHeader } from '@/components/ui/Card';
import { DataTable, Pagination } from '@/components/ui/DataTable';
import { FilterBar, FilterItem } from '@/components/ui/FilterBar';
import { Modal } from '@/components/ui/Modal';
import { MoneyInput } from '@/components/ui/MoneyInput';
import { Tabs } from '@/components/ui/Tabs';
import { EnumSelect, Field, Input, Select } from '@/components/ui/form';
import { QueryView } from '@/components/ui/states';
import { HealthBadge, bandTone } from '@/components/customerSuccess/HealthParts';

const BANDS: HealthBand[] = ['CRITICAL', 'AT_RISK', 'HEALTHY'];
const KINDS: UpsellKind[] = ['NEAR_LICENCE_LIMIT', 'MISSING_MODULE', 'MISSING_PRODUCT'];

/** Churn-risk list: health snapshots in the caller's data scope, worst first. */
function RiskTab() {
  const { t } = useTranslation();
  const { can } = useAuth();
  const lp = useListParams({ sortDesc: false });
  const band = lp.params.filters.band ?? '';
  const q = usePaged<CustomerHealth>('customer-success/health', { ...lp.query, riskOnly: band === 'ALL' ? false : undefined, band: band && band !== 'ALL' ? band : undefined });
  const summary = useApiQuery<Record<string, number>>(['customerSuccess', 'summary'], 'customer-success/health/summary');
  const scan = useApiMutation<void, { customers: number; bandChanges: number }>({
    fn: () => api.post('customer-success/health/recompute'),
    success: (r) => t('customerSuccess.scanDone', { customers: r.customers, changes: r.bandChanges }),
    invalidate: [['customer-success/health'], ['customerSuccess']],
  });
  return (
    <div className="space-y-4">
      <div className="grid grid-cols-1 gap-3 sm:grid-cols-3">
        {BANDS.map((b) => (
          <button key={b} type="button" onClick={() => lp.setFilter('band', b)} data-testid={`band-${b}`}
            className="rounded-lg border border-slate-200 bg-white p-4 text-left shadow-sm hover:border-brand-300">
            <Badge tone={bandTone(b)}>{t(`customerSuccess.band.${b}`)}</Badge>
            <div className="mt-2 text-2xl font-semibold tabular-nums text-slate-900">{formatNumber(summary.data?.[b] ?? 0)}</div>
          </button>
        ))}
      </div>
      <Card bodyClassName="p-0">
        <FilterBar search={lp.params.search} onSearch={lp.setSearch} onReset={lp.reset}>
          <FilterItem label={t('customerSuccess.bandLabel')}>
            <Select value={band} onChange={(e) => lp.setFilter('band', e.target.value)}>
              <option value="">{t('customerSuccess.riskOnly')}</option>
              <option value="ALL">{t('customerSuccess.allBands')}</option>
              {BANDS.map((b) => <option key={b} value={b}>{t(`customerSuccess.band.${b}`)}</option>)}
            </Select>
          </FilterItem>
          {can(P.CustomerSuccessManage) && (
            <Button size="sm" variant="secondary" icon={<RefreshCw className="h-3.5 w-3.5" />} loading={scan.isPending} onClick={() => scan.mutate()}>
              {t('customerSuccess.recomputeAll')}
            </Button>
          )}
        </FilterBar>
        <DataTable<CustomerHealth> rows={q.data?.items} loading={q.isLoading} fetching={q.isFetching} error={q.error} onRetry={() => void q.refetch()}
          rowKey={(r) => r.customerId} empty={t('customerSuccess.noRisk')} sortBy={lp.params.sortBy} sortDesc={lp.params.sortDesc} onSort={lp.toggleSort} columns={[
            { key: 'customer', header: t('customerSuccess.customer'), render: (r) => (
              <Link className="text-brand-700 hover:underline" to={`/customers/${r.customerId}`}>
                <span className="font-mono text-xs">{r.customerCode}</span> <span className="font-medium">{r.customerName}</span>
              </Link>
            ) },
            { key: 'score', header: t('customerSuccess.score'), sortable: true, render: (r) => <HealthBadge band={r.band} score={r.score} /> },
            { key: 'factors', header: t('customerSuccess.factors'), render: (r) => (
              <span className="flex flex-wrap gap-1">
                {r.factors.filter((f) => f.penalty > 0).slice(0, 3).map((f) => (
                  <span key={f.code} className="rounded bg-slate-100 px-1.5 py-0.5 text-xs text-slate-700">{t(`customerSuccess.factor.${f.code}`)} −{formatNumber(f.penalty)}</span>
                ))}
              </span>
            ) },
            { key: 'overdueAmount', header: t('customerSuccess.overdueAmount'), align: 'right', sortable: true, render: (r) => (r.overdueAmount > 0 ? formatMoney(r.overdueAmount) : '—') },
            { key: 'daysSinceLastContact', header: t('customerSuccess.daysSinceContact'), align: 'right', sortable: true, render: (r) => formatNumber(r.daysSinceLastContact) },
            { key: 'owner', header: t('common.owner'), render: (r) => r.ownerName ?? '—' },
            { key: 'computedAt', header: t('customerSuccess.computedAt'), sortable: true, render: (r) => <span className="text-xs">{formatDateTime(r.computedAt)}</span> },
          ]} />
        <Pagination page={lp.params.page} pageSize={lp.params.pageSize} total={q.data?.total ?? 0} onPage={lp.setPage} onPageSize={lp.setPageSize} />
      </Card>
    </div>
  );
}

/** Creates an opportunity (stage NEW) from an upsell suggestion. */
function CreateOpportunityDialog({ item, onClose }: { item: UpsellSuggestion | null; onClose: () => void }) {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const [value, setValue] = useState<number | null>(null);
  const [closeDate, setCloseDate] = useState('');
  const [error, setError] = useState<string>();
  useEffect(() => { setValue(null); setCloseDate(''); setError(undefined); }, [item]);
  const create = useApiMutation<void, { id: number }>({
    fn: () => api.post('customer-success/upsell/opportunities', {
      customerId: item!.customerId, kind: item!.kind, productId: item!.productId, moduleId: item!.moduleId,
      estimatedValue: value, expectedCloseDate: closeDate || null,
    }),
    success: t('customerSuccess.opportunityCreated'),
    invalidate: [['customer-success/upsell'], ['customer360', item?.customerId]],
    onSuccess: (o) => { onClose(); navigate(`/opportunities/${o.id}`); },
  });
  const submit = () => {
    if (closeDate && closeDate < todayInput()) { setError(t('validation.dateOrder')); return; }
    create.mutate();
  };
  return (
    <Modal open={!!item} onClose={onClose} title={t('customerSuccess.createOpportunity')} footer={<>
      <Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button>
      <Button loading={create.isPending} onClick={submit}>{t('customerSuccess.createOpportunity')}</Button>
    </>}>
      {item && (
        <div className="space-y-3">
          <p className="text-sm text-slate-700">
            <b>{item.customerName}</b> · {item.productName}{item.moduleName ? ` – ${item.moduleName}` : ''} · {t(`customerSuccess.upsellKind.${item.kind}`)}
          </p>
          <p className="text-xs text-slate-500">{t('customerSuccess.createOpportunityHint')}</p>
          <Field label={t('customerSuccess.estimatedValue')}><MoneyInput value={value} onChange={setValue} aria-label={t('customerSuccess.estimatedValue')} /></Field>
          <Field label={t('customerSuccess.expectedCloseDate')} error={error}>
            <Input type="date" value={closeDate} min={todayInput()} invalid={!!error} onChange={(e) => { setCloseDate(e.target.value); setError(undefined); }} />
          </Field>
        </div>
      )}
    </Modal>
  );
}

/** Upsell suggestions computed from the installed base (missing products / modules, licence near its limit). */
function UpsellTab() {
  const { t } = useTranslation();
  const { can } = useAuth();
  const lp = useListParams();
  const q = usePaged<UpsellSuggestion>('customer-success/upsell', lp.query);
  const [creating, setCreating] = useState<UpsellSuggestion | null>(null);
  return (
    <Card bodyClassName="p-0">
      <FilterBar search={lp.params.search} onSearch={lp.setSearch} onReset={lp.reset}>
        <FilterItem label={t('customerSuccess.kind')} className="w-56">
          <Select value={lp.params.filters.kind ?? ''} onChange={(e) => lp.setFilter('kind', e.target.value)}>
            <option value="">{t('common.all')}</option>
            {KINDS.map((k) => <option key={k} value={k}>{t(`customerSuccess.upsellKind.${k}`)}</option>)}
          </Select>
        </FilterItem>
        <FilterItem label={t('projects.productLine')}>
          <EnumSelect group="productLine" codes={ProductLines} placeholder={t('common.all')} value={lp.params.filters.productLine ?? ''} onChange={(e) => lp.setFilter('productLine', e.target.value)} />
        </FilterItem>
      </FilterBar>
      <DataTable<UpsellSuggestion> rows={q.data?.items} loading={q.isLoading} fetching={q.isFetching} error={q.error} onRetry={() => void q.refetch()}
        rowKey={(r) => `${r.kind}-${r.customerId}-${r.productId}-${r.moduleId ?? 0}-${r.installedProductId ?? 0}`} empty={t('customerSuccess.noUpsell')} columns={[
          { key: 'customer', header: t('customerSuccess.customer'), render: (r) => (
            <span className="flex flex-col">
              <Link className="font-medium text-brand-700 hover:underline" to={`/customers/${r.customerId}`}>{r.customerName}</Link>
              <span className="text-xs text-slate-500">{r.ownerName ?? '—'}</span>
            </span>
          ) },
          { key: 'kind', header: t('customerSuccess.kind'), render: (r) => <Badge tone={r.kind === 'NEAR_LICENCE_LIMIT' ? 'warning' : 'info'}>{t(`customerSuccess.upsellKind.${r.kind}`)}</Badge> },
          { key: 'product', header: t('customerSuccess.product'), render: (r) => (
            <span className="flex flex-col"><span>{r.productName}</span><span className="text-xs text-slate-500">{r.moduleName ?? t('customerSuccess.wholeProduct')}</span></span>
          ) },
          { key: 'line', header: t('projects.productLine'), render: (r) => <StatusBadge group="productLine" code={r.productLine} /> },
          { key: 'usage', header: t('customerSuccess.usage'), render: (r) => (r.usagePercent !== null
            ? t('customerSuccess.usageValue', { used: r.activeUsers, total: r.quantity, unit: r.unit ?? '', percent: formatNumber(r.usagePercent) })
            : '—') },
          { key: 'health', header: t('customerSuccess.health'), render: (r) => <HealthBadge band={r.healthBand} /> },
          { key: 'actions', header: '', align: 'right', render: (r) => can(P.OpportunitiesCreate) && (
            <Button size="sm" variant="secondary" onClick={() => setCreating(r)}>{t('customerSuccess.createOpportunity')}</Button>
          ) },
        ]} />
      <Pagination page={lp.params.page} pageSize={lp.params.pageSize} total={q.data?.total ?? 0} onPage={lp.setPage} onPageSize={lp.setPageSize} />
      <CreateOpportunityDialog item={creating} onClose={() => setCreating(null)} />
    </Card>
  );
}

/** Weights and thresholds of the health score (core.Settings "customerSuccess.health"). */
function SettingsForm({ initial }: { initial: HealthSettings }) {
  const { t } = useTranslation();
  const { can } = useAuth();
  const editable = can(P.CustomerSuccessManage);
  const [v, setV] = useState<HealthSettings>(initial);
  const total = totalWeight(v);
  const save = useApiMutation<HealthSettings, HealthSettings>({
    fn: (s) => api.put('customer-success/settings', s),
    success: t('customerSuccess.settingsSaved'),
    invalidate: [['customerSuccess', 'settings']],
  });
  const field = (k: keyof HealthSettings) => (
    <Field key={k} label={t(`customerSuccess.setting.${k}`)}>
      <Input type="number" min={0} step={k === 'csatTarget' ? 0.1 : 1} value={v[k]} disabled={!editable} aria-label={k}
        onChange={(e) => setV({ ...v, [k]: e.target.value === '' ? 0 : Number(e.target.value) })} />
    </Field>
  );
  return (
    <form className="space-y-4" onSubmit={(e) => { e.preventDefault(); save.mutate(v); }}>
      <p className="text-sm text-slate-600">{t('customerSuccess.settingsHint')}</p>
      <Card title={t('customerSuccess.weights')} actions={<span data-testid="total-weight" className={total === 100 ? 'text-sm text-emerald-700' : 'text-sm font-medium text-red-600'}>{t('customerSuccess.totalWeight', { total })}</span>}>
        <div className="grid grid-cols-1 gap-3 md:grid-cols-3 xl:grid-cols-4">{HEALTH_WEIGHT_KEYS.map(field)}</div>
      </Card>
      <Card title={t('customerSuccess.thresholds')}>
        <div className="grid grid-cols-1 gap-3 md:grid-cols-3 xl:grid-cols-4">{HEALTH_THRESHOLD_KEYS.map(field)}</div>
      </Card>
      {editable && <div className="flex justify-end"><Button type="submit" loading={save.isPending} disabled={total !== 100}>{t('common.save')}</Button></div>}
    </form>
  );
}

function SettingsTab() {
  const q = useApiQuery<HealthSettings>(['customerSuccess', 'settings'], 'customer-success/settings');
  return <QueryView query={q}>{(s) => <SettingsForm initial={s} />}</QueryView>;
}

/** /customer-success: churn risk, upsell opportunities and health-score settings. */
export function CustomerSuccessPage() {
  const { t } = useTranslation();
  const [tab, setTab] = useState('risk');
  return (
    <div>
      <PageHeader title={t('customerSuccess.title')} subtitle={t('customerSuccess.subtitle')} />
      <Tabs active={tab} onChange={setTab} tabs={[
        { key: 'risk', label: t('customerSuccess.tabs.risk') },
        { key: 'upsell', label: t('customerSuccess.tabs.upsell') },
        { key: 'settings', label: t('customerSuccess.tabs.settings') },
      ]} />
      {tab === 'risk' && <RiskTab />}
      {tab === 'upsell' && <UpsellTab />}
      {tab === 'settings' && <SettingsTab />}
    </div>
  );
}
