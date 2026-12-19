import { useState, type ReactNode } from 'react';
import { Link } from 'react-router-dom';
import { Pencil } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { formatDate, formatMoney, formatNumber } from '@/lib/format';
import { useApiMutation, useApiQuery } from '@/lib/hooks';
import { P } from '@/lib/permissions';
import type { Customer360, InstalledProduct } from '@/types/customerSuccess';
import { Badge, StatusBadge, type Tone } from '@/components/ui/Badge';
import { Button } from '@/components/ui/Button';
import { Card } from '@/components/ui/Card';
import { DataTable } from '@/components/ui/DataTable';
import { Modal } from '@/components/ui/Modal';
import { Field, Input } from '@/components/ui/form';
import { QueryView } from '@/components/ui/states';
import { ProgressBar } from '@/pages/projects/ProjectsPage';
import { HealthCard } from './HealthParts';

const serviceTone: Record<string, Tone> = { ACTIVE: 'success', EXPIRING: 'warning', EXPIRED: 'danger', UPCOMING: 'info' };
const slaTone: Record<string, Tone> = { BREACHED: 'danger', PAUSED: 'warning', ON_TRACK: 'info', MET: 'success', NONE: 'neutral' };

function Stat({ label, value, alert, hint }: { label: string; value: ReactNode; alert?: boolean; hint?: ReactNode }) {
  return (
    <div className="rounded-lg border border-slate-200 p-3">
      <div className="text-xs text-slate-500">{label}</div>
      <div className={alert ? 'text-lg font-semibold tabular-nums text-red-600' : 'text-lg font-semibold tabular-nums text-slate-900'}>{value}</div>
      {hint && <div className="text-xs text-slate-500">{hint}</div>}
    </div>
  );
}

const Empty = ({ text }: { text: string }) => <p className="py-4 text-center text-sm text-slate-500">{text}</p>;

/** Records active users of an installed product (customer_success.manage). */
function UsageDialog({ item, onClose }: { item: InstalledProduct | null; onClose: () => void }) {
  const { t } = useTranslation();
  const [value, setValue] = useState('');
  const [error, setError] = useState<string>();
  const save = useApiMutation({
    fn: (users: number | null) => api.put<InstalledProduct>(`customer-success/installed-products/${item!.id}/usage`, { activeUsers: users }),
    success: t('customerSuccess.usageSaved'),
    invalidate: [['customer360', item?.customerId], ['customerSuccess']],
    onSuccess: onClose,
  });
  const submit = () => {
    const v = value.trim();
    if (v !== '' && (!/^\d+$/.test(v) || Number(v) > 1_000_000)) { setError(t('validation.range', { min: 0, max: 1_000_000 })); return; }
    save.mutate(v === '' ? null : Number(v));
  };
  return (
    <Modal open={!!item} onClose={onClose} size="sm" title={t('customerSuccess.editUsage')} footer={<>
      <Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button>
      <Button loading={save.isPending} onClick={submit}>{t('common.save')}</Button>
    </>}>
      {item && (
        <div key={item.id} className="space-y-3">
          <div className="text-sm text-slate-700">{item.productName}{item.moduleName ? ` – ${item.moduleName}` : ''} · {formatNumber(item.quantity)} {item.unit}</div>
          <Field label={t('customerSuccess.activeUsers')} hint={t('customerSuccess.usageHint')} error={error}>
            <Input type="number" min={0} defaultValue={item.activeUsers ?? ''} onChange={(e) => { setValue(e.target.value); setError(undefined); }} invalid={!!error} />
          </Field>
        </div>
      )}
    </Modal>
  );
}

/** Customer 360 tab of the customer page: one aggregated request (GET customer-success/customers/{id}/360). */
export function Customer360Panel({ customerId }: { customerId: number }) {
  const { t } = useTranslation();
  const { can } = useAuth();
  const q = useApiQuery<Customer360>(['customer360', customerId], `customer-success/customers/${customerId}/360`);
  const [usageFor, setUsageFor] = useState<InstalledProduct | null>(null);
  return (
    <QueryView query={q}>
      {(d) => (
        <div className="space-y-4" data-testid="customer-360">
          <div className="grid grid-cols-1 gap-4 xl:grid-cols-3">
            {can(P.CustomerSuccessView) && <HealthCard customerId={customerId} health={d.health} />}
            <Card title={t('customerSuccess.sections.finance')} className={can(P.CustomerSuccessView) ? 'xl:col-span-2' : 'xl:col-span-3'}>
              {!d.finance ? <Empty text={t('customerSuccess.noAccess')} /> : (
                <div className="space-y-3">
                  <div className="grid grid-cols-2 gap-2 md:grid-cols-4">
                    <Stat label={t('customerSuccess.totalReceivable')} value={formatMoney(d.finance.totalReceivable)} />
                    <Stat label={t('customerSuccess.paid')} value={formatMoney(d.finance.paid)} />
                    <Stat label={t('customerSuccess.remaining')} value={formatMoney(d.finance.remaining)} />
                    <Stat label={t('customerSuccess.overdue')} value={formatMoney(d.finance.overdueAmount)} alert={d.finance.overdueAmount > 0}
                      hint={t('customerSuccess.overdueCount', { count: d.finance.overdueCount })} />
                  </div>
                  <DataTable rows={d.finance.openInstallments} rowKey={(r) => r.id} empty={<Empty text={t('common.empty')} />} columns={[
                    { key: 'contract', header: t('customerSuccess.contract'), render: (r) => <Link className="font-mono text-xs text-brand-700 hover:underline" to={`/contracts/${r.contractId}`}>{r.contractCode}</Link> },
                    { key: 'name', header: t('customerSuccess.installment'), render: (r) => `${r.installmentNo}. ${r.name}` },
                    { key: 'dueDate', header: t('customerSuccess.dueDate'), render: (r) => (
                      <span className={r.isOverdue ? 'text-red-600' : undefined}>{formatDate(r.dueDate)}{r.isOverdue && r.daysOverdue !== null ? ` · ${t('customerSuccess.daysOverdue', { count: r.daysOverdue })}` : ''}</span>
                    ) },
                    { key: 'remaining', header: t('customerSuccess.remaining'), align: 'right', render: (r) => formatMoney(r.remainingAmount) },
                    { key: 'status', header: t('common.status'), render: (r) => <StatusBadge group="scheduleStatus" code={r.status} /> },
                  ]} />
                  {d.finance.recentPayments.length > 0 && (
                    <div>
                      <div className="mb-1 text-xs font-medium text-slate-500">{t('customerSuccess.recentPayments')}</div>
                      <ul className="divide-y divide-slate-100 text-sm">
                        {d.finance.recentPayments.slice(0, 5).map((p) => (
                          <li key={p.id} className="flex items-center justify-between gap-2 py-1">
                            <span><Link className="font-mono text-xs text-brand-700 hover:underline" to={`/payments/${p.id}`}>{p.code}</Link> · {formatDate(p.paidAt)} · {p.contractCode}</span>
                            <span className="flex items-center gap-2 tabular-nums">{formatMoney(p.amount - p.refundedAmount, p.currency)}<StatusBadge group="paymentStatus" code={p.status} /></span>
                          </li>
                        ))}
                      </ul>
                    </div>
                  )}
                </div>
              )}
            </Card>
          </div>

          <Card title={t('customerSuccess.sections.installed')} bodyClassName="p-0">
            <DataTable<InstalledProduct> rows={d.installedProducts} rowKey={(r) => r.id} empty={<Empty text={t('customerSuccess.noInstalled')} />} columns={[
              { key: 'product', header: t('customerSuccess.product'), render: (r) => (
                <div><div className="font-medium text-slate-900">{r.productName}</div><div className="text-xs text-slate-500">{r.moduleName ?? t('customerSuccess.wholeProduct')}</div></div>
              ) },
              { key: 'line', header: t('projects.productLine'), render: (r) => <StatusBadge group="productLine" code={r.productLine} /> },
              { key: 'licenseType', header: t('customerSuccess.licenseType'), render: (r) => <StatusBadge group="licenseModel" code={r.licenseType} /> },
              { key: 'quantity', header: t('customerSuccess.quantity'), align: 'right', render: (r) => `${formatNumber(r.quantity)} ${r.unit}` },
              { key: 'activeUsers', header: t('customerSuccess.activeUsers'), align: 'right', render: (r) => (
                <span className="inline-flex items-center gap-1">
                  {r.activeUsers ?? '—'}
                  {r.activeUsersSource === 'API' && <Badge tone="info">{t('supportX.usageFromApi')}</Badge>}
                  {can(P.CustomerSuccessManage) && r.status === 'ACTIVE' && (
                    <button type="button" className="rounded p-0.5 text-slate-400 hover:bg-slate-100 hover:text-brand-700" aria-label={t('customerSuccess.editUsage')} onClick={() => setUsageFor(r)}>
                      <Pencil className="h-3.5 w-3.5" />
                    </button>
                  )}
                </span>
              ) },
              { key: 'goLive', header: t('customerSuccess.goLive'), render: (r) => formatDate(r.goLiveDate) },
              { key: 'contract', header: t('customerSuccess.contract'), render: (r) => (can(P.ContractsView)
                ? <Link className="font-mono text-xs text-brand-700 hover:underline" to={`/contracts/${r.contractId}`}>{r.contractCode}</Link>
                : <span className="font-mono text-xs">{r.contractCode}</span>) },
              { key: 'status', header: t('common.status'), render: (r) => <Badge tone={r.status === 'ACTIVE' ? 'success' : 'neutral'}>{t(`customerSuccess.installedStatus.${r.status}`)}</Badge> },
            ]} />
          </Card>

          <div className="grid grid-cols-1 gap-4 xl:grid-cols-2">
            <Card title={t('customerSuccess.sections.services')} bodyClassName="p-0">
              {!d.services ? <Empty text={t('customerSuccess.noAccess')} /> : (
                <DataTable rows={d.services} rowKey={(s) => `${s.contractId}-${s.kind}`} empty={<Empty text={t('customerSuccess.noServices')} />} columns={[
                  { key: 'kind', header: t('common.type'), render: (s) => t(`customerSuccess.serviceKind.${s.kind}`) },
                  { key: 'contract', header: t('customerSuccess.contract'), render: (s) => <Link className="font-mono text-xs text-brand-700 hover:underline" to={`/contracts/${s.contractId}`}>{s.contractCode}</Link> },
                  { key: 'period', header: t('common.date'), render: (s) => <span className="text-xs">{formatDate(s.startDate)} → {formatDate(s.endDate)}</span> },
                  { key: 'state', header: t('common.status'), render: (s) => (
                    <span className="flex flex-col items-start gap-0.5">
                      <Badge tone={serviceTone[s.state]}>{t(`customerSuccess.serviceState.${s.state}`)}</Badge>
                      <span className="text-xs text-slate-500">{s.daysRemaining >= 0 ? t('customerSuccess.daysRemaining', { count: s.daysRemaining }) : t('customerSuccess.expiredAgo', { count: -s.daysRemaining })}</span>
                    </span>
                  ) },
                ]} />
              )}
            </Card>
            <Card title={t('customerSuccess.sections.purchases')}>
              {!d.sales ? <Empty text={t('customerSuccess.noAccess')} /> : (
                <div className="space-y-3">
                  <div className="grid grid-cols-2 gap-2">
                    <Stat label={t('customerSuccess.quotations')} value={d.sales.quotationCount} hint={`${t('customerSuccess.openQuotationValue')}: ${formatMoney(d.sales.openQuotationValue)}`} />
                    <Stat label={t('customerSuccess.contracts')} value={d.sales.contractCount} hint={`${t('customerSuccess.signedContractValue')}: ${formatMoney(d.sales.signedContractValue)}`} />
                  </div>
                  <ul className="divide-y divide-slate-100 text-sm">
                    {d.sales.contracts.slice(0, 5).map((c) => (
                      <li key={`c${c.id}`} className="flex items-center justify-between gap-2 py-1">
                        <span className="min-w-0 truncate"><Link className="font-mono text-xs text-brand-700 hover:underline" to={`/contracts/${c.id}`}>{c.code}</Link> {c.title}</span>
                        <span className="flex shrink-0 items-center gap-2 tabular-nums">{formatMoney(c.totalAmount, c.currency)}<StatusBadge group="contractStatus" code={c.status} /></span>
                      </li>
                    ))}
                    {d.sales.quotations.slice(0, 5).map((x) => (
                      <li key={`q${x.id}`} className="flex items-center justify-between gap-2 py-1">
                        <span className="min-w-0 truncate"><Link className="font-mono text-xs text-brand-700 hover:underline" to={`/quotations/${x.id}`}>{x.code} v{x.versionNo}</Link> {x.title}</span>
                        <span className="flex shrink-0 items-center gap-2 tabular-nums">{formatMoney(x.totalAmount, x.currency)}<StatusBadge group="quotationStatus" code={x.status} /></span>
                      </li>
                    ))}
                  </ul>
                </div>
              )}
            </Card>
          </div>

          <div className="grid grid-cols-1 gap-4 xl:grid-cols-2">
            <Card title={t('customerSuccess.sections.projects')} bodyClassName="p-0"
              actions={d.projects && <span className="text-xs text-slate-500">{t('customerSuccess.projectsSummary', { active: d.projects.active, late: d.projects.late })}</span>}>
              {!d.projects ? <Empty text={t('customerSuccess.noAccess')} /> : (
                <DataTable rows={d.projects.items} rowKey={(p) => p.id} empty={<Empty text={t('customerSuccess.noProjects')} />} columns={[
                  { key: 'code', header: t('common.code'), render: (p) => <Link className="font-mono text-xs text-brand-700 hover:underline" to={`/projects/${p.id}`}>{p.code}</Link> },
                  { key: 'name', header: t('projects.name'), render: (p) => <span className="flex items-center gap-1">{p.name}{p.isLate && <Badge tone="danger">{t('customerSuccess.late')}</Badge>}</span> },
                  { key: 'status', header: t('common.status'), render: (p) => <StatusBadge group="projectStatus" code={p.status} /> },
                  { key: 'health', header: t('projects.health'), render: (p) => <StatusBadge group="health" code={p.healthStatus} /> },
                  { key: 'progress', header: t('projects.progress'), render: (p) => <ProgressBar value={p.progressPercent} /> },
                ]} />
              )}
            </Card>
            <Card title={t('customerSuccess.sections.tickets')} bodyClassName="p-0"
              actions={d.tickets && <span className="text-xs text-slate-500">{t('customerSuccess.ticketsSummary', { open: d.tickets.open, breached: d.tickets.slaBreached })}
                {d.tickets.csatAverage !== null && ` · CSAT ${formatNumber(d.tickets.csatAverage)}/5 (${t('customerSuccess.csatResponses', { count: d.tickets.csatResponses })})`}</span>}>
              {!d.tickets ? <Empty text={t('customerSuccess.noAccess')} /> : (
                <DataTable rows={d.tickets.items} rowKey={(x) => x.id} empty={<Empty text={t('customerSuccess.noTickets')} />} columns={[
                  { key: 'code', header: t('common.code'), render: (x) => <Link className="font-mono text-xs text-brand-700 hover:underline" to={`/tickets/${x.id}`}>{x.code}</Link> },
                  { key: 'title', header: t('common.name'), render: (x) => <span className="line-clamp-1">{x.title}</span> },
                  { key: 'status', header: t('common.status'), render: (x) => <StatusBadge group="ticketStatus" code={x.status} /> },
                  { key: 'sla', header: 'SLA', render: (x) => <Badge tone={slaTone[x.slaState]}>{t(`customerSuccess.slaState.${x.slaState}`)}</Badge> },
                  { key: 'csat', header: 'CSAT', align: 'right', render: (x) => x.satisfactionScore ?? '—' },
                ]} />
              )}
            </Card>
          </div>
          <UsageDialog item={usageFor} onClose={() => setUsageFor(null)} />
        </div>
      )}
    </QueryView>
  );
}
