import { useState } from 'react';
import { useSearchParams } from 'react-router-dom';
import { Undo2 } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { RefundStatuses } from '@/lib/codes';
import { usePaged } from '@/lib/hooks';
import { enumLabel } from '@/lib/i18n-helpers';
import { REFUND_STATUS_ALL, refundFilters } from '@/lib/refunds';
import type { Refund } from '@/types/models';
import { Card, PageHeader } from '@/components/ui/Card';
import { Pagination } from '@/components/ui/DataTable';
import { FilterBar, FilterItem } from '@/components/ui/FilterBar';
import { Select } from '@/components/ui/form';
import { ContractPicker } from '@/components/shared/pickers';
import { PaymentsNav } from './PaymentsNav';
import { RefundsTable } from './RefundsTable';

/** Refund requests (`GET payments/refunds`); the approval queue by default. */
export default function RefundsPage() {
  const { t } = useTranslation();
  const [sp, setSp] = useSearchParams();
  const { status, contractId } = refundFilters(sp);
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(20);
  const list = usePaged<Refund>('payments/refunds', { status: status || undefined, contractId: contractId ?? undefined, page, pageSize });
  const update = (patch: Record<string, string | null>) => {
    const next = new URLSearchParams(sp);
    for (const [k, v] of Object.entries(patch)) if (v === null) next.delete(k); else next.set(k, v);
    setSp(next, { replace: true });
    setPage(1);
  };
  return (
    <div>
      <PageHeader title={t('refunds.title')} subtitle={t('refunds.subtitle')} />
      <PaymentsNav />
      <Card bodyClassName="p-0">
        <FilterBar onReset={() => update({ status: null, contractId: null })}>
          <FilterItem label={t('common.status')} className="w-48">
            <Select aria-label={t('common.status')} value={status || REFUND_STATUS_ALL} onChange={(e) => update({ status: e.target.value })}>
              <option value={REFUND_STATUS_ALL}>{t('common.all')}</option>
              {RefundStatuses.map((s) => <option key={s} value={s}>{enumLabel('refundStatus', s)}</option>)}
            </Select>
          </FilterItem>
          <FilterItem label={t('payments.contract')} className="w-72">
            <ContractPicker value={contractId} onChange={(id) => update({ contractId: id ? String(id) : null })} />
          </FilterItem>
        </FilterBar>
        <RefundsTable showPayment rows={list.data?.items} loading={list.isLoading} fetching={list.isFetching} error={list.error} onRetry={() => void list.refetch()}
          empty={<div className="flex flex-col items-center gap-2 py-6 text-sm text-slate-500"><Undo2 className="h-6 w-6" />{status === 'PENDING_APPROVAL' ? t('refunds.emptyPending') : t('refunds.empty')}</div>} />
        {list.data && <Pagination page={page} pageSize={pageSize} total={list.data.total} onPage={setPage} onPageSize={(s) => { setPageSize(s); setPage(1); }} />}
      </Card>
    </div>
  );
}
