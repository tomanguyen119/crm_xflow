import { useState, type ReactNode } from 'react';
import { Link, useNavigate } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { ExternalLink } from 'lucide-react';
import { ProductLines } from '@/lib/codes';
import { formatDate, formatDateTime, formatMoney, formatNumber } from '@/lib/format';
import { useApiQuery, useListParams, usePaged } from '@/lib/hooks';
import { tx } from '@/lib/i18n-helpers';
import { triggerLabel } from '@/lib/workflow';
import type {
  AppendixListItem, AutomationSettingsOverview, PaymentSettingsOverview, ProductModuleListItem, WebhookSubscriptionListItem,
} from '@/types/menuPages';
import { Badge, BoolBadge, StatusBadge } from '@/components/ui/Badge';
import { Card, PageHeader } from '@/components/ui/Card';
import { DataTable, Pagination } from '@/components/ui/DataTable';
import { FilterBar, FilterItem } from '@/components/ui/FilterBar';
import { EnumSelect, Input, Select } from '@/components/ui/form';
import { Modal } from '@/components/ui/Modal';
import { ErrorState, LoadingState } from '@/components/ui/states';
import { ProductSelect } from '@/components/shared/pickers';
import { DocBadge } from '@/components/salesDocs/DocBadge';
import { RemindersCard } from '@/pages/workspace/WorkspaceSettingsPage';

export const APPENDIX_STATUSES = ['DRAFT', 'PENDING_APPROVAL', 'APPROVED', 'REJECTED', 'CANCELLED'] as const;

function ActiveSelect({ value, onChange }: { value: string; onChange: (v: string) => void }) {
  const { t } = useTranslation();
  return (
    <Select value={value} onChange={(e) => onChange(e.target.value)} aria-label={t('common.status')}>
      <option value="">{t('common.all')}</option>
      <option value="true">{t('common.active')}</option>
      <option value="false">{t('common.inactive')}</option>
    </Select>
  );
}

/** Menu "Danh mục module": the module catalogue of every product, with the number of signed contracts that include each module. */
export function ModulesPage() {
  const { t } = useTranslation();
  const nav = useNavigate();
  const lp = useListParams({ sortDesc: false });
  const list = usePaged<ProductModuleListItem>('product-modules', lp.query);
  const f = lp.params.filters;
  return (
    <div>
      <PageHeader title={t('reportsMenuX.modules.title')} subtitle={t('reportsMenuX.modules.subtitle')} />
      <Card bodyClassName="p-0">
        <FilterBar search={lp.params.search} onSearch={lp.setSearch} onReset={lp.reset}>
          <FilterItem label={t('reportsMenuX.product')} className="w-60"><ProductSelect value={f.productId ? Number(f.productId) : null} onChange={(v) => lp.setFilter('productId', v ? String(v) : '')} /></FilterItem>
          <FilterItem label={t('reportsMenuX.productLine')} className="w-40"><EnumSelect group="productLine" codes={ProductLines} placeholder={t('common.all')} value={f.productLine ?? ''} onChange={(e) => lp.setFilter('productLine', e.target.value)} /></FilterItem>
          <FilterItem label={t('common.status')}><ActiveSelect value={f.isActive ?? ''} onChange={(v) => lp.setFilter('isActive', v)} /></FilterItem>
        </FilterBar>
        <DataTable<ProductModuleListItem>
          rows={list.data?.items} loading={list.isLoading} fetching={list.isFetching} error={list.error} onRetry={() => void list.refetch()}
          sortBy={lp.params.sortBy} sortDesc={lp.params.sortDesc} onSort={lp.toggleSort} onRowClick={(m) => nav(`/products/${m.productId}`)}
          columns={[
            { key: 'code', header: t('common.code'), sortable: true, render: (m) => <span className="font-mono text-xs">{m.code}</span> },
            { key: 'name', header: t('common.name'), sortable: true, render: (m) => <div><div className="font-medium text-slate-800">{m.name}</div>{m.description && <div className="line-clamp-1 text-xs text-slate-500">{m.description}</div>}</div> },
            { key: 'product', header: t('reportsMenuX.product'), render: (m) => <div>{m.productName}<div className="font-mono text-xs text-slate-500">{m.productCode}</div></div> },
            { key: 'productLine', header: t('reportsMenuX.productLine'), render: (m) => m.productLine ? <StatusBadge group="productLine" code={m.productLine} /> : '—' },
            { key: 'contracts', header: t('reportsMenuX.modules.contracts'), sortable: true, align: 'right', render: (m) => formatNumber(m.contractCount) },
            { key: 'isActive', header: t('common.status'), render: (m) => <BoolBadge value={m.isActive && m.productIsActive} yes={t('common.active')} no={t('common.inactive')} /> },
          ]}
        />
        {list.data && <Pagination page={lp.params.page} pageSize={lp.params.pageSize} total={list.data.total} onPage={lp.setPage} onPageSize={lp.setPageSize} />}
      </Card>
    </div>
  );
}

/** Menu "Phụ lục HĐ": appendices of every contract in the user's data scope; a row opens the contract (Appendices tab). */
export function ContractAppendicesPage() {
  const { t } = useTranslation();
  const nav = useNavigate();
  const lp = useListParams({ sortBy: 'createdAt' });
  const list = usePaged<AppendixListItem>('contract-appendices', lp.query);
  const f = lp.params.filters;
  return (
    <div>
      <PageHeader title={t('reportsMenuX.appendices.title')} subtitle={t('reportsMenuX.appendices.subtitle')} />
      <Card bodyClassName="p-0">
        <FilterBar search={lp.params.search} onSearch={lp.setSearch} onReset={lp.reset}>
          <FilterItem label={t('common.status')}>
            <Select value={f.status ?? ''} onChange={(e) => lp.setFilter('status', e.target.value)} aria-label={t('common.status')}>
              <option value="">{t('common.all')}</option>
              {APPENDIX_STATUSES.map((s) => <option key={s} value={s}>{tx(`salesDocs.status.appendix.${s}`)}</option>)}
            </Select>
          </FilterItem>
          <FilterItem label={t('reportsMenuX.appendices.effectiveFrom')}><Input type="date" value={f.from ?? ''} onChange={(e) => lp.setFilter('from', e.target.value)} /></FilterItem>
          <FilterItem label={t('reportsMenuX.appendices.effectiveTo')}><Input type="date" value={f.to ?? ''} onChange={(e) => lp.setFilter('to', e.target.value)} /></FilterItem>
        </FilterBar>
        <DataTable<AppendixListItem>
          rows={list.data?.items} loading={list.isLoading} fetching={list.isFetching} error={list.error} onRetry={() => void list.refetch()}
          sortBy={lp.params.sortBy} sortDesc={lp.params.sortDesc} onSort={lp.toggleSort} onRowClick={(a) => nav(`/contracts/${a.contractId}`)}
          columns={[
            { key: 'number', header: t('salesDocs.appendix.number'), render: (a) => <span className="font-mono text-xs">{a.appendixNumber}</span> },
            { key: 'title', header: t('salesDocs.appendix.title'), render: (a) => <span className="font-medium text-slate-800">{a.title}</span> },
            { key: 'contract', header: t('reportsMenuX.appendices.contract'), sortable: true, render: (a) => <div><Link to={`/contracts/${a.contractId}`} onClick={(e) => e.stopPropagation()} className="font-mono text-xs text-brand-700 hover:underline">{a.contractCode}</Link><div className="line-clamp-1 text-xs text-slate-500">{a.contractTitle}</div></div> },
            { key: 'customer', header: t('reportsMenuX.appendices.customer'), render: (a) => <Link to={`/customers/${a.customerId}`} onClick={(e) => e.stopPropagation()} className="hover:underline">{a.customerName}</Link> },
            { key: 'effectiveDate', header: t('salesDocs.appendix.effectiveDate'), sortable: true, render: (a) => formatDate(a.effectiveDate) },
            { key: 'valueDelta', header: t('salesDocs.appendix.valueDelta'), sortable: true, align: 'right', render: (a) => formatMoney(a.valueDelta, a.currency) },
            { key: 'status', header: t('common.status'), sortable: true, render: (a) => <DocBadge kind="appendix" code={a.status} /> },
            { key: 'owner', header: t('common.owner'), render: (a) => a.ownerName ?? '—' },
          ]}
        />
        {list.data && <Pagination page={lp.params.page} pageSize={lp.params.pageSize} total={list.data.total} onPage={lp.setPage} onPageSize={lp.setPageSize} />}
      </Card>
    </div>
  );
}

interface DeliveryLog { id: number; eventType: string; entityType: string; entityId: number; status: string; attempts: number; responseStatus?: number | null; lastError?: string | null; createdAt?: string | null }

/** Menu "Webhook Management": outbound webhook subscriptions of every integration application with their delivery health. */
export function WebhookManagementPage() {
  const { t } = useTranslation();
  const [search, setSearch] = useState('');
  const [active, setActive] = useState('');
  const [sel, setSel] = useState<WebhookSubscriptionListItem | null>(null);
  const q = useApiQuery<WebhookSubscriptionListItem[]>(['integration/webhook-subscriptions', search, active], 'integration/webhook-subscriptions', { search: search || undefined, isActive: active || undefined });
  const deliveries = usePaged<DeliveryLog>('integration/sync-logs', { subscriptionId: sel?.id, pageSize: 20 }, !!sel);
  return (
    <div>
      <PageHeader title={t('reportsMenuX.webhooks.title')} subtitle={t('reportsMenuX.webhooks.subtitle')} />
      <Card bodyClassName="p-0">
        <FilterBar search={search} onSearch={setSearch} onReset={() => { setSearch(''); setActive(''); }}>
          <FilterItem label={t('common.status')}><ActiveSelect value={active} onChange={setActive} /></FilterItem>
        </FilterBar>
        <DataTable<WebhookSubscriptionListItem>
          rows={q.data} loading={q.isLoading} fetching={q.isFetching} error={q.error} onRetry={() => void q.refetch()} onRowClick={setSel}
          columns={[
            { key: 'name', header: t('common.name'), render: (s) => <div><div className="font-medium text-slate-800">{s.name}</div><div className="line-clamp-1 font-mono text-xs text-slate-500">{s.url}</div></div> },
            { key: 'application', header: t('integration.application'), render: (s) => <Link to={`/integration/applications/${s.applicationId}`} onClick={(e) => e.stopPropagation()} className="text-brand-700 hover:underline">{s.applicationName}</Link> },
            { key: 'events', header: t('reportsMenuX.webhooks.events'), render: (s) => <div className="flex flex-wrap gap-1">{s.eventTypes.map((e) => <code key={e} className="rounded bg-slate-100 px-1 text-[11px]">{e}</code>)}</div> },
            { key: 'last', header: t('reportsMenuX.webhooks.lastDelivery'), render: (s) => s.lastDeliveryAt ? <div className="text-xs">{formatDateTime(s.lastDeliveryAt)}<div><StatusBadge group="syncStatus" code={s.lastDeliveryStatus} /></div></div> : '—' },
            { key: 'sent', header: t('reportsMenuX.webhooks.sent7d'), align: 'right', render: (s) => formatNumber(s.sentLast7Days) },
            { key: 'pending', header: t('reportsMenuX.webhooks.pending'), align: 'right', render: (s) => formatNumber(s.pendingCount) },
            { key: 'failed', header: t('reportsMenuX.webhooks.failed'), align: 'right', render: (s) => s.failedCount > 0 ? <Badge tone="danger">{formatNumber(s.failedCount)}</Badge> : '0' },
            { key: 'isActive', header: t('common.status'), render: (s) => <BoolBadge value={s.isActive && s.applicationIsActive} yes={t('common.active')} no={t('common.inactive')} /> },
          ]}
        />
      </Card>
      <Modal open={!!sel} onClose={() => setSel(null)} size="lg" title={sel ? t('reportsMenuX.webhooks.deliveriesOf', { name: sel.name }) : ''}
        footer={sel && <Link to="/integration/sync-logs" className="inline-flex items-center gap-1 text-sm text-brand-700 hover:underline"><ExternalLink className="h-4 w-4" />{t('integration.syncLogs')}</Link>}>
        <DataTable<DeliveryLog> rows={deliveries.data?.items} loading={deliveries.isLoading} error={deliveries.error} onRetry={() => void deliveries.refetch()}
          empty={t('reportsMenuX.webhooks.noDeliveries')}
          columns={[
            { key: 'createdAt', header: t('common.createdAt'), render: (r) => formatDateTime(r.createdAt) },
            { key: 'eventType', header: t('integration.eventType'), render: (r) => <code className="text-xs">{r.eventType}</code> },
            { key: 'entity', header: t('integration.entity'), render: (r) => `${r.entityType} #${r.entityId}` },
            { key: 'status', header: t('common.status'), render: (r) => <StatusBadge group="syncStatus" code={r.status} /> },
            { key: 'attempts', header: t('integration.attempts'), align: 'right' },
            { key: 'responseStatus', header: t('integration.responseStatus'), align: 'right' },
            { key: 'lastError', header: t('integration.errorMessage'), render: (r) => <span className="line-clamp-1 text-red-700">{r.lastError}</span> },
          ]}
        />
      </Modal>
    </div>
  );
}

function Row({ label, children }: { label: ReactNode; children: ReactNode }) {
  return (
    <div className="flex items-start justify-between gap-3 border-b border-slate-100 py-2 text-sm last:border-0">
      <span className="text-slate-500">{label}</span>
      <span className="text-right font-medium text-slate-800">{children}</span>
    </div>
  );
}

const configured = (ok: boolean) => <Badge tone={ok ? 'success' : 'warning'}>{tx(ok ? 'common.configured' : 'common.notConfigured')}</Badge>;
const queueLink = (to: string, n: number) => <Link to={to} className={n > 0 ? 'text-amber-700 hover:underline' : 'hover:underline'}>{formatNumber(n)}</Link>;

/** Menu "Cấu hình thanh toán": what the payment integrations have configured (never secrets), the work queues, and the editable payment reminders. */
export function PaymentSettingsPage() {
  const { t } = useTranslation();
  const q = useApiQuery<PaymentSettingsOverview>(['settings', 'payments'], 'settings/payments');
  const d = q.data;
  return (
    <div>
      <PageHeader title={t('reportsMenuX.payments.title')} subtitle={t('reportsMenuX.payments.subtitle')} />
      {q.isLoading ? <LoadingState /> : q.error ? <ErrorState error={q.error} onRetry={() => void q.refetch()} /> : d && (
        <div className="grid grid-cols-1 gap-4 xl:grid-cols-2">
          <Card title={t('reportsMenuX.payments.bank')}>
            <Row label={t('reportsMenuX.payments.bankWebhook')}>{configured(d.bankWebhookConfigured)}</Row>
            <Row label={t('reportsMenuX.payments.endpoint')}><code className="text-xs">POST {d.bankWebhookPath}</code></Row>
            <Row label={t('reportsMenuX.payments.headers')}><code className="text-xs">{d.timestampHeader}, {d.signatureHeader}</code></Row>
            <Row label={t('reportsMenuX.payments.unmatched')}>{queueLink('/payments/bank-transactions', d.unmatchedBankTransactions)}</Row>
            <Row label={t('reportsMenuX.payments.pendingConfirmation')}>{queueLink('/payments', d.paymentsPendingConfirmation)}</Row>
            <Row label={t('reportsMenuX.payments.proofsPending')}>{formatNumber(d.paymentProofsPending)}</Row>
            <p className="mt-2 text-xs text-slate-500">{t('reportsMenuX.payments.configHint')}</p>
          </Card>
          <Card title={t('reportsMenuX.payments.documents')}>
            <Row label={t('reportsMenuX.payments.eSign')}>{configured(d.eSignConfigured)}{d.eSignProvider && <span className="ml-2 text-xs text-slate-500">{d.eSignProvider}</span>}</Row>
            <Row label={t('reportsMenuX.payments.eSignCallback')}>{configured(d.eSignCallbackConfigured)}</Row>
            <Row label={t('reportsMenuX.payments.endpoint')}><code className="text-xs">POST {d.eSignCallbackPath}</code></Row>
            <Row label={t('reportsMenuX.payments.autoApprove')}>{d.quotationAutoApproveBelow > 0 ? formatMoney(d.quotationAutoApproveBelow) : t('reportsMenuX.payments.autoApproveOff')}</Row>
            <Row label={t('reportsMenuX.payments.seller')}>
              {d.sellerDetailsComplete ? configured(true) : <span className="text-amber-700">{t('reportsMenuX.payments.sellerMissing', { fields: d.missingSellerFields.join(', ') })}</span>}
            </Row>
          </Card>
          <RemindersCard />
        </div>
      )}
    </div>
  );
}

/** Menu "Cấu hình Automation": engine limits, background workers, log retention and the per-workflow run limit with its effect in the last 24 hours. */
export function AutomationSettingsPage() {
  const { t } = useTranslation();
  const nav = useNavigate();
  const q = useApiQuery<AutomationSettingsOverview>(['automation', 'settings'], 'automation/settings');
  const d = q.data;
  const days = (n: number | null | undefined) => (n ? t('reportsMenuX.automation.days', { count: n }) : t('common.notConfigured'));
  return (
    <div>
      <PageHeader title={t('reportsMenuX.automation.title')} subtitle={t('reportsMenuX.automation.subtitle')} />
      {q.isLoading ? <LoadingState /> : q.error ? <ErrorState error={q.error} onRetry={() => void q.refetch()} /> : d && (
        <div className="space-y-4">
          <div className="grid grid-cols-1 gap-4 xl:grid-cols-2">
            <Card title={t('reportsMenuX.automation.limits')}>
              <Row label={t('reportsMenuX.automation.maxDepth')}>{d.maxCausationDepth}</Row>
              <Row label={t('reportsMenuX.automation.maxSteps')}>{d.maxStepsPerExecution}</Row>
              <Row label={t('reportsMenuX.automation.maxDelay')}>{days(d.maxDelayDays)}</Row>
              <Row label={t('reportsMenuX.automation.defaultRuns')}>{d.defaultMaxRunsPerEntityPerDay}</Row>
              <Row label={t('reportsMenuX.automation.staleOpportunity')}>{days(d.staleOpportunityDays)}</Row>
            </Card>
            <Card title={t('reportsMenuX.automation.workers')}>
              <Row label={t('reportsMenuX.automation.workersEnabled')}><BoolBadge value={d.workersEnabled} yes={t('common.enabled')} no={t('common.disabled')} /></Row>
              <Row label={t('reportsMenuX.automation.dispatchInterval')}>{t('reportsMenuX.automation.seconds', { count: d.dispatchIntervalSeconds })}</Row>
              <Row label={t('reportsMenuX.automation.scanInterval')}>{t('reportsMenuX.automation.minutes', { count: d.scanIntervalMinutes })}</Row>
              <Row label={t('reportsMenuX.automation.integrationRetention')}>{days(d.integrationLogRetentionDays)}</Row>
              <Row label={t('reportsMenuX.automation.messageRetention')}>{days(d.messageLogRetentionDays)}</Row>
              <Row label={t('reportsMenuX.automation.autoPurge')}><BoolBadge value={d.autoPurgeEnabled} yes={t('common.enabled')} no={t('common.disabled')} /></Row>
              <p className="mt-2 text-xs text-slate-500">{t('reportsMenuX.automation.configHint')} <Link to="/system/workspace" className="text-brand-700 hover:underline">{t('nav.workspaceSettings')}</Link></p>
            </Card>
          </div>
          <Card title={t('reportsMenuX.automation.workflows')} bodyClassName="p-0">
            <DataTable rows={d.workflows} onRowClick={(w) => nav(`/automation/workflows/${w.id}`)} empty={t('reportsMenuX.automation.noWorkflows')}
              columns={[
                { key: 'name', header: t('common.name'), render: (w) => <div><div className="font-medium text-slate-800">{w.name}</div><div className="font-mono text-xs text-slate-500">{w.code}</div></div> },
                { key: 'trigger', header: t('automation.triggerEvent'), render: (w) => <span className="text-xs">{triggerLabel({ code: w.triggerEvent, label: w.triggerEvent })}</span> },
                { key: 'status', header: t('common.status'), render: (w) => <StatusBadge group="workflowStatus" code={w.status} /> },
                { key: 'max', header: t('reportsMenuX.automation.maxRuns'), align: 'right', render: (w) => w.maxRunsPerEntityPerDay },
                { key: 'runs', header: t('reportsMenuX.automation.runs24h'), align: 'right', render: (w) => formatNumber(w.runsLast24h) },
                { key: 'skipLimit', header: t('reportsMenuX.automation.skippedLimit'), align: 'right', render: (w) => w.skippedByLimitLast24h > 0 ? <Badge tone="warning">{w.skippedByLimitLast24h}</Badge> : '0' },
                { key: 'skipDepth', header: t('reportsMenuX.automation.skippedDepth'), align: 'right', render: (w) => w.skippedByDepthLast24h > 0 ? <Badge tone="warning">{w.skippedByDepthLast24h}</Badge> : '0' },
              ]}
            />
          </Card>
        </div>
      )}
    </div>
  );
}
