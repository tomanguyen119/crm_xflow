import { useEffect, useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { Plus } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { formatDate, todayInput, toDateInput } from '@/lib/format';
import { useApiMutation, useListParams, usePaged } from '@/lib/hooks';
import { P } from '@/lib/permissions';
import type { PriceList } from '@/types/models';
import { Button } from '@/components/ui/Button';
import { Card, PageHeader } from '@/components/ui/Card';
import { DataTable, Pagination } from '@/components/ui/DataTable';
import { Checkbox, Field, Input } from '@/components/ui/form';
import { Modal } from '@/components/ui/Modal';
import { BoolBadge } from '@/components/ui/Badge';

export function PriceListDialog({ open, onClose, priceList, onSaved }: { open: boolean; onClose: () => void; priceList?: PriceList | null; onSaved?: (id: number) => void }) {
  const { t } = useTranslation();
  const [v, setV] = useState({ code: '', name: '', currency: 'VND', effectiveFrom: todayInput(), effectiveTo: '', isActive: true });
  const [touched, setTouched] = useState(false);
  useEffect(() => {
    if (open) {
      setTouched(false);
      setV({ code: priceList?.code ?? '', name: priceList?.name ?? '', currency: priceList?.currency ?? 'VND', effectiveFrom: toDateInput(priceList?.effectiveFrom) || todayInput(), effectiveTo: toDateInput(priceList?.effectiveTo), isActive: priceList?.isActive ?? true });
    }
  }, [open, priceList]);
  const save = useApiMutation({
    fn: () => {
      const body = { ...v, effectiveTo: v.effectiveTo || null, rowVersion: priceList?.rowVersion };
      return priceList ? api.put<PriceList>(`price-lists/${priceList.id}`, body) : api.post<PriceList>('price-lists', body);
    },
    invalidate: [['price-lists']],
    onSuccess: (r) => { onClose(); const id = r?.id ?? priceList?.id; if (id) onSaved?.(id); },
  });
  const invalid = !v.code.trim() || !v.name.trim() || !v.effectiveFrom || v.currency.length !== 3 || (!!v.effectiveTo && v.effectiveTo < v.effectiveFrom);
  const req = (ok: boolean) => (touched && !ok ? t('validation.required') : undefined);
  return (
    <Modal open={open} onClose={onClose} title={priceList ? t('priceLists.edit') : t('priceLists.create')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button loading={save.isPending} onClick={() => { setTouched(true); if (!invalid) save.mutate(); }}>{t('common.save')}</Button></>}>
      <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
        <Field label={t('common.code')} required error={req(!!v.code.trim())}><Input value={v.code} maxLength={50} onChange={(e) => setV({ ...v, code: e.target.value })} /></Field>
        <Field label={t('common.name')} required error={req(!!v.name.trim())}><Input value={v.name} maxLength={200} onChange={(e) => setV({ ...v, name: e.target.value })} /></Field>
        <Field label={t('priceLists.currency')} required error={touched && v.currency.length !== 3 ? t('validation.invalid') : undefined}><Input value={v.currency} maxLength={3} onChange={(e) => setV({ ...v, currency: e.target.value.toUpperCase() })} /></Field>
        <div className="flex items-end pb-2"><Checkbox label={t('common.isActive')} checked={v.isActive} onChange={(e) => setV({ ...v, isActive: e.target.checked })} /></div>
        <Field label={t('priceLists.effectiveFrom')} required error={req(!!v.effectiveFrom)}><Input type="date" value={v.effectiveFrom} onChange={(e) => setV({ ...v, effectiveFrom: e.target.value })} /></Field>
        <Field label={t('priceLists.effectiveTo')} error={touched && v.effectiveTo && v.effectiveTo < v.effectiveFrom ? t('validation.invalid') : undefined}><Input type="date" value={v.effectiveTo} onChange={(e) => setV({ ...v, effectiveTo: e.target.value })} /></Field>
      </div>
    </Modal>
  );
}

export default function PriceListsPage() {
  const { t } = useTranslation();
  const { can } = useAuth();
  const nav = useNavigate();
  const lp = useListParams();
  const list = usePaged<PriceList>('price-lists', lp.query);
  const [creating, setCreating] = useState(false);
  return (
    <div>
      <PageHeader title={t('priceLists.title')} actions={can(P.ProductsManage) && <Button icon={<Plus className="h-4 w-4" />} onClick={() => setCreating(true)}>{t('priceLists.create')}</Button>} />
      <Card bodyClassName="p-0">
        <DataTable<PriceList>
          rows={list.data?.items} loading={list.isLoading} error={list.error} onRetry={() => void list.refetch()} onRowClick={(p) => nav(`/price-lists/${p.id}`)}
          columns={[
            { key: 'code', header: t('common.code'), render: (p) => <span className="font-mono text-xs">{p.code}</span> },
            { key: 'name', header: t('common.name'), render: (p) => <span className="font-medium text-slate-800">{p.name}</span> },
            { key: 'currency', header: t('priceLists.currency') },
            { key: 'effectiveFrom', header: t('priceLists.effectiveFrom'), render: (p) => formatDate(p.effectiveFrom) },
            { key: 'effectiveTo', header: t('priceLists.effectiveTo'), render: (p) => formatDate(p.effectiveTo) },
            { key: 'isActive', header: t('common.status'), render: (p) => <BoolBadge value={p.isActive} yes={t('common.active')} no={t('common.inactive')} /> },
          ]}
        />
        {list.data && <Pagination page={lp.params.page} pageSize={lp.params.pageSize} total={list.data.total} onPage={lp.setPage} onPageSize={lp.setPageSize} />}
      </Card>
      <PriceListDialog open={creating} onClose={() => setCreating(false)} onSaved={(id) => nav(`/price-lists/${id}`)} />
    </div>
  );
}
