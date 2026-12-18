import { useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Link } from 'react-router-dom';
import clsx from 'clsx';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { formatDate, formatMoney } from '@/lib/format';
import { Card, PageHeader } from '@/components/ui/Card';
import { DataTable } from '@/components/ui/DataTable';
import { FilterBar, FilterItem } from '@/components/ui/FilterBar';
import { Checkbox } from '@/components/ui/form';
import { Badge, StatusBadge } from '@/components/ui/Badge';
import { CustomerSelect } from '@/components/shared/pickers';

export interface ReceivableRow {
  paymentScheduleId: number; contractId: number; contractCode: string; contractTitle: string; customerId: number; customerName: string; installmentNo: number; contractStatus?: string | null;
  installmentName: string; amount: number; paidAmount: number; remainingAmount: number; dueDate?: string | null; status: string; isOverdue: boolean | number;
}
interface Totals { amount?: number; paidAmount?: number; remainingAmount?: number; overdueAmount?: number; totalAmount?: number; totalPaid?: number; totalRemaining?: number; totalOverdue?: number }
interface ReceivablesResponse { items?: ReceivableRow[]; rows?: ReceivableRow[]; totals?: Totals }

export default function ReceivablesPage() {
  const { t } = useTranslation();
  const [customerId, setCustomerId] = useState<number | null>(null);
  const [overdueOnly, setOverdueOnly] = useState(false);
  const q = useQuery({
    queryKey: ['receivables', customerId, overdueOnly],
    queryFn: () => api.get<ReceivablesResponse | ReceivableRow[]>('receivables', { customerId: customerId ?? undefined, overdueOnly: overdueOnly || undefined, pageSize: 500 }),
  });
  const rows: ReceivableRow[] = Array.isArray(q.data) ? q.data : q.data?.items ?? q.data?.rows ?? [];
  const tt = (!Array.isArray(q.data) && q.data?.totals) || {};
  const overdue = (r: ReceivableRow) => r.isOverdue === true || r.isOverdue === 1;
  const sum = (f: (r: ReceivableRow) => number) => rows.reduce((a, r) => a + (f(r) || 0), 0);
  const totals = {
    amount: tt.totalAmount ?? tt.amount ?? sum((r) => r.amount),
    paid: tt.totalPaid ?? tt.paidAmount ?? sum((r) => r.paidAmount),
    remaining: tt.totalRemaining ?? tt.remainingAmount ?? sum((r) => r.remainingAmount),
    overdue: tt.totalOverdue ?? tt.overdueAmount ?? sum((r) => (overdue(r) ? r.remainingAmount : 0)),
  };
  return (
    <div>
      <PageHeader title={t('receivables.title')} />
      <div className="mb-4 grid grid-cols-2 gap-3 lg:grid-cols-4">
        {[
          [t('receivables.totalAmount'), totals.amount, ''],
          [t('receivables.totalPaid'), totals.paid, 'text-accent-700'],
          [t('receivables.totalRemaining'), totals.remaining, 'text-brand-800'],
          [t('receivables.totalOverdue'), totals.overdue, totals.overdue > 0 ? 'text-red-600' : ''],
        ].map(([l, v, c]) => (
          <div key={l as string} className="rounded-xl border border-slate-200 bg-white p-4 shadow-sm">
            <div className="text-xs font-medium uppercase text-slate-500">{l}</div>
            <div className={clsx('mt-1 text-xl font-semibold tabular-nums', c as string)}>{formatMoney(v as number)}</div>
          </div>
        ))}
      </div>
      <p className="-mt-2 mb-4 text-xs text-slate-500">{t('receivables.netNote')}</p>
      <Card bodyClassName="p-0">
        <FilterBar onReset={() => { setCustomerId(null); setOverdueOnly(false); }}>
          <FilterItem label={t('receivables.customer')} className="w-64"><CustomerSelect value={customerId} onChange={(id) => setCustomerId(id)} /></FilterItem>
          <div className="pb-1.5"><Checkbox label={t('receivables.overdueOnly')} checked={overdueOnly} onChange={(e) => setOverdueOnly(e.target.checked)} /></div>
        </FilterBar>
        <DataTable<ReceivableRow>
          rows={rows} loading={q.isLoading} error={q.error} onRetry={() => void q.refetch()} rowKey={(r) => r.paymentScheduleId}
          rowClassName={(r) => (overdue(r) ? 'bg-red-50/60' : undefined)}
          columns={[
            { key: 'contract', header: t('receivables.contract'), render: (r) => (
              <div className="flex flex-col items-start gap-0.5">
                <Link className="text-brand-700 hover:underline" to={`/contracts/${r.contractId}`}>{r.contractCode}</Link>
                {r.contractStatus && <StatusBadge group="contractStatus" code={r.contractStatus} />}
              </div>
            ) },
            { key: 'customerName', header: t('receivables.customer'), render: (r) => <Link className="hover:underline" to={`/customers/${r.customerId}`}>{r.customerName}</Link> },
            { key: 'installment', header: t('receivables.installment'), render: (r) => `${r.installmentNo}. ${r.installmentName}` },
            { key: 'amount', header: t('receivables.amount'), align: 'right', render: (r) => formatMoney(r.amount) },
            { key: 'paidAmount', header: t('receivables.paid'), align: 'right', render: (r) => formatMoney(r.paidAmount) },
            { key: 'remainingAmount', header: t('receivables.remaining'), align: 'right', render: (r) => <span className="font-medium">{formatMoney(r.remainingAmount)}</span> },
            { key: 'dueDate', header: t('receivables.dueDate'), render: (r) => <span className={clsx(overdue(r) && 'font-medium text-red-600')}>{formatDate(r.dueDate)}</span> },
            { key: 'status', header: t('common.status'), render: (r) => <span className="flex gap-1"><StatusBadge group="scheduleStatus" code={r.status} />{overdue(r) && <Badge tone="danger">{t('receivables.overdue')}</Badge>}</span> },
          ]}
          footer={rows.length > 0 ? (
            <tfoot className="bg-slate-50 font-semibold">
              <tr>
                <td className="px-3 py-2" colSpan={3}>{t('receivables.totals')}</td>
                <td className="px-3 py-2 text-right tabular-nums">{formatMoney(totals.amount)}</td>
                <td className="px-3 py-2 text-right tabular-nums">{formatMoney(totals.paid)}</td>
                <td className="px-3 py-2 text-right tabular-nums">{formatMoney(totals.remaining)}</td>
                <td colSpan={2} />
              </tr>
            </tfoot>
          ) : undefined}
        />
      </Card>
    </div>
  );
}
