import { useEffect, useState } from 'react';
import { useParams } from 'react-router-dom';
import { Pencil, Plus, Save, Trash2 } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { ItemTypes } from '@/lib/codes';
import { formatDate, formatMoney } from '@/lib/format';
import { useApiMutation, useApiQuery } from '@/lib/hooks';
import { useEnumLabel } from '@/lib/i18n-helpers';
import { P } from '@/lib/permissions';
import type { PriceList, PriceListItem } from '@/types/models';
import { Button } from '@/components/ui/Button';
import { Card, InfoGrid, PageHeader } from '@/components/ui/Card';
import { BoolBadge } from '@/components/ui/Badge';
import { EnumSelect, Input } from '@/components/ui/form';
import { EmptyState, QueryView } from '@/components/ui/states';
import { ModuleSelect, ProductSelect, useProducts } from '@/components/shared/pickers';
import { PriceListDialog } from './PriceListsPage';

type Row = PriceListItem & { key: number };
let keySeq = 0;

export default function PriceListDetailPage() {
  const { id } = useParams();
  const plId = Number(id);
  const { t } = useTranslation();
  const label = useEnumLabel();
  const { can } = useAuth();
  const products = useProducts();
  const q = useApiQuery<PriceList>(['price-lists', plId], `price-lists/${plId}`);
  const [rows, setRows] = useState<Row[]>([]);
  const [editing, setEditing] = useState(false);
  const [touched, setTouched] = useState(false);
  const manage = can(P.ProductsManage);
  useEffect(() => {
    if (q.data) setRows((q.data.items ?? []).map((i) => ({ ...i, key: ++keySeq })));
  }, [q.data]);
  const saveItems = useApiMutation({
    fn: () => api.put(`price-lists/${plId}/items`, rows.map(({ key: _k, productName: _p, moduleName: _m, ...r }) => ({ ...r, unitPrice: Number(r.unitPrice), note: r.note || null }))),
    invalidate: [['price-lists']],
  });
  const update = (key: number, patch: Partial<PriceListItem>) => setRows((rs) => rs.map((r) => (r.key === key ? { ...r, ...patch } : r)));
  const invalid = rows.some((r) => !r.productId || !r.itemType || !r.unit?.trim() || !(Number(r.unitPrice) >= 0) || String(r.unitPrice) === '');
  const productName = (pid: number) => products.data?.find((p) => p.id === pid)?.name ?? `#${pid}`;
  return (
    <QueryView query={q}>
      {(pl) => (
        <div>
          <PageHeader backTo="/price-lists" title={pl.name} subtitle={pl.code} actions={manage && <Button variant="secondary" icon={<Pencil className="h-4 w-4" />} onClick={() => setEditing(true)}>{t('common.edit')}</Button>} />
          <Card className="mb-4">
            <InfoGrid cols={3} items={[
              { label: t('priceLists.currency'), value: pl.currency },
              { label: t('priceLists.effectiveFrom'), value: formatDate(pl.effectiveFrom) },
              { label: t('priceLists.effectiveTo'), value: formatDate(pl.effectiveTo) },
              { label: t('common.status'), value: <BoolBadge value={pl.isActive} yes={t('common.active')} no={t('common.inactive')} /> },
            ]} />
          </Card>
          <Card title={t('priceLists.items')} bodyClassName="p-0" actions={manage && <>
            <Button size="sm" variant="secondary" icon={<Plus className="h-4 w-4" />} onClick={() => setRows((rs) => [...rs, { key: ++keySeq, productId: 0, moduleId: null, itemType: 'LICENSE', unit: '', unitPrice: 0, note: '' }])}>{t('priceLists.addItem')}</Button>
            <Button size="sm" icon={<Save className="h-4 w-4" />} loading={saveItems.isPending} onClick={() => { setTouched(true); if (!invalid) saveItems.mutate(); }}>{t('priceLists.saveItems')}</Button>
          </>}>
            {rows.length === 0 ? <EmptyState message={t('priceLists.noItems')} /> : (
              <div className="overflow-x-auto">
                <table className="min-w-full text-sm">
                  <thead className="bg-slate-50 text-left text-xs uppercase text-slate-500">
                    <tr>
                      <th className="px-3 py-2">{t('products.product')}</th><th className="px-3 py-2">{t('products.module')}</th><th className="px-3 py-2">{t('priceLists.itemType')}</th>
                      <th className="px-3 py-2">{t('priceLists.unit')}</th><th className="px-3 py-2 text-right">{t('priceLists.unitPrice')}</th><th className="px-3 py-2">{t('common.note')}</th><th />
                    </tr>
                  </thead>
                  <tbody className="divide-y divide-slate-100">
                    {rows.map((r) => manage ? (
                      <tr key={r.key}>
                        <td className="min-w-[180px] px-2 py-1.5"><ProductSelect value={r.productId || null} onChange={(v) => update(r.key, { productId: v ?? 0, moduleId: null })} /></td>
                        <td className="min-w-[160px] px-2 py-1.5"><ModuleSelect productId={r.productId || null} value={r.moduleId} onChange={(v) => update(r.key, { moduleId: v })} /></td>
                        <td className="min-w-[150px] px-2 py-1.5"><EnumSelect group="itemType" codes={ItemTypes} placeholder={false} value={r.itemType} onChange={(e) => update(r.key, { itemType: e.target.value })} /></td>
                        <td className="w-28 px-2 py-1.5"><Input value={r.unit} invalid={touched && !r.unit?.trim()} onChange={(e) => update(r.key, { unit: e.target.value })} /></td>
                        <td className="w-40 px-2 py-1.5"><Input type="number" min={0} className="text-right" value={r.unitPrice} invalid={touched && String(r.unitPrice) === ''} onChange={(e) => update(r.key, { unitPrice: e.target.value === '' ? ('' as unknown as number) : Number(e.target.value) })} /></td>
                        <td className="min-w-[140px] px-2 py-1.5"><Input value={r.note ?? ''} onChange={(e) => update(r.key, { note: e.target.value })} /></td>
                        <td className="px-2"><Button size="sm" variant="ghost" icon={<Trash2 className="h-4 w-4 text-red-500" />} onClick={() => setRows((rs) => rs.filter((x) => x.key !== r.key))} aria-label={t('common.delete')} /></td>
                      </tr>
                    ) : (
                      <tr key={r.key}>
                        <td className="px-3 py-2">{r.productName ?? productName(r.productId)}</td><td className="px-3 py-2">{r.moduleName ?? (r.moduleId ? `#${r.moduleId}` : '—')}</td>
                        <td className="px-3 py-2">{label('itemType', r.itemType)}</td><td className="px-3 py-2">{r.unit}</td>
                        <td className="px-3 py-2 text-right tabular-nums">{formatMoney(r.unitPrice, pl.currency)}</td><td className="px-3 py-2">{r.note}</td><td />
                      </tr>
                    ))}
                  </tbody>
                </table>
                {touched && invalid && <p className="px-3 py-2 text-xs text-red-600">{t('validation.required')}</p>}
              </div>
            )}
          </Card>
          <PriceListDialog open={editing} onClose={() => setEditing(false)} priceList={pl} />
        </div>
      )}
    </QueryView>
  );
}
