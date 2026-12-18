import { useEffect, useState } from 'react';
import { useParams } from 'react-router-dom';
import { Pencil, Plus, Trash2 } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { useApiMutation, useApiQuery } from '@/lib/hooks';
import { useEnumLabel } from '@/lib/i18n-helpers';
import { P } from '@/lib/permissions';
import type { Product, ProductModule } from '@/types/models';
import { Button } from '@/components/ui/Button';
import { Card, InfoGrid, PageHeader } from '@/components/ui/Card';
import { BoolBadge } from '@/components/ui/Badge';
import { DataTable } from '@/components/ui/DataTable';
import { Checkbox, Field, Input, Textarea } from '@/components/ui/form';
import { ConfirmDialog, Modal } from '@/components/ui/Modal';
import { QueryView } from '@/components/ui/states';
import { ProductFormDialog } from './ProductFormDialog';
import { ProductPackagesCard } from '@/components/products/ProductPackagesCard';

function ModuleDialog({ open, onClose, productId, module }: { open: boolean; onClose: () => void; productId: number; module: ProductModule | null }) {
  const { t } = useTranslation();
  const [v, setV] = useState({ code: '', name: '', description: '', isActive: true });
  const [touched, setTouched] = useState(false);
  useEffect(() => {
    if (open) { setV({ code: module?.code ?? '', name: module?.name ?? '', description: module?.description ?? '', isActive: module?.isActive ?? true }); setTouched(false); }
  }, [open, module]);
  const save = useApiMutation({
    fn: () => {
      const body = { ...v, description: v.description || null, rowVersion: module?.rowVersion };
      return module ? api.put(`product-modules/${module.id}`, body) : api.post(`products/${productId}/modules`, body);
    },
    invalidate: [['products']],
    onSuccess: onClose,
  });
  const invalid = !v.code.trim() || !v.name.trim();
  return (
    <Modal open={open} onClose={onClose} title={module ? t('products.editModule') : t('products.addModule')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button loading={save.isPending} onClick={() => { setTouched(true); if (!invalid) save.mutate(); }}>{t('common.save')}</Button></>}>
      <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
        <Field label={t('common.code')} required error={touched && !v.code.trim() ? t('validation.required') : undefined}><Input value={v.code} maxLength={50} onChange={(e) => setV({ ...v, code: e.target.value })} /></Field>
        <Field label={t('common.name')} required error={touched && !v.name.trim() ? t('validation.required') : undefined}><Input value={v.name} maxLength={200} onChange={(e) => setV({ ...v, name: e.target.value })} /></Field>
        <Field label={t('common.description')} className="sm:col-span-2"><Textarea value={v.description} onChange={(e) => setV({ ...v, description: e.target.value })} /></Field>
        <Checkbox label={t('common.isActive')} checked={v.isActive} onChange={(e) => setV({ ...v, isActive: e.target.checked })} />
      </div>
    </Modal>
  );
}

export default function ProductDetailPage() {
  const { id } = useParams();
  const productId = Number(id);
  const { t } = useTranslation();
  const label = useEnumLabel();
  const { can } = useAuth();
  const q = useApiQuery<Product>(['products', productId, 'detail'], `products/${productId}`);
  const [editing, setEditing] = useState(false);
  const [mod, setMod] = useState<ProductModule | null | 'new'>(null);
  const [toDelete, setToDelete] = useState<ProductModule | null>(null);
  const remove = useApiMutation({ fn: (mid: number) => api.del(`product-modules/${mid}`), invalidate: [['products']], success: t('common.deleted'), onSuccess: () => setToDelete(null) });
  const manage = can(P.ProductsManage);
  return (
    <QueryView query={q}>
      {(p) => {
        let features: string[] = [];
        try { const parsed = p.featuresJson ? (JSON.parse(p.featuresJson) as unknown) : []; features = Array.isArray(parsed) ? parsed.map(String) : []; } catch { features = []; }
        return (
          <div>
            <PageHeader backTo="/products" title={p.name} subtitle={`${p.code} · ${label('productLine', p.productLine)}`}
              actions={manage && <Button variant="secondary" icon={<Pencil className="h-4 w-4" />} onClick={() => setEditing(true)}>{t('common.edit')}</Button>} />
            <div className="grid grid-cols-1 gap-4 xl:grid-cols-3">
              <Card title={t('common.details')} className="xl:col-span-2">
                <InfoGrid cols={3} items={[
                  { label: t('products.productLine'), value: label('productLine', p.productLine) },
                  { label: t('products.category'), value: label('productCategory', p.category) },
                  { label: t('products.licenseModel'), value: label('licenseModel', p.licenseModel) },
                  { label: t('products.version'), value: p.version },
                  { label: t('products.maintenanceRate'), value: p.defaultMaintenanceRatePercent !== null && p.defaultMaintenanceRatePercent !== undefined ? `${p.defaultMaintenanceRatePercent}%` : null },
                  { label: t('common.status'), value: <BoolBadge value={p.isActive} yes={t('common.active')} no={t('common.inactive')} /> },
                  { label: t('products.targetSegment'), value: p.targetSegment, full: true },
                  { label: t('common.description'), value: p.description && <span className="whitespace-pre-wrap">{p.description}</span>, full: true },
                  { label: t('products.deploymentPolicy'), value: p.deploymentPolicy, full: true },
                  { label: t('products.maintenancePolicy'), value: p.maintenancePolicy, full: true },
                  { label: t('products.upgradePolicy'), value: p.upgradePolicy, full: true },
                ]} />
              </Card>
              <Card title={t('products.features')}>
                {features.length === 0 ? <p className="text-sm text-slate-500">—</p> : <ul className="list-disc space-y-1 pl-5 text-sm text-slate-700">{features.map((f, i) => <li key={i}>{f}</li>)}</ul>}
              </Card>
            </div>
            <Card className="mt-4" title={t('products.modules')} bodyClassName="p-0" actions={manage && <Button size="sm" icon={<Plus className="h-4 w-4" />} onClick={() => setMod('new')}>{t('products.addModule')}</Button>}>
              <DataTable<ProductModule> rows={p.modules} empty={<div className="py-6 text-center text-sm text-slate-500">{t('products.noModules')}</div>} columns={[
                { key: 'code', header: t('common.code'), render: (m) => <span className="font-mono text-xs">{m.code}</span> },
                { key: 'name', header: t('common.name') },
                { key: 'description', header: t('common.description') },
                { key: 'isActive', header: t('common.status'), render: (m) => <BoolBadge value={m.isActive} yes={t('common.active')} no={t('common.inactive')} /> },
                { key: 'actions', header: '', align: 'right', render: (m) => manage && (
                  <div className="flex justify-end gap-1">
                    <Button size="sm" variant="ghost" icon={<Pencil className="h-4 w-4" />} onClick={() => setMod(m)} aria-label={t('common.edit')} />
                    <Button size="sm" variant="ghost" icon={<Trash2 className="h-4 w-4 text-red-500" />} onClick={() => setToDelete(m)} aria-label={t('common.delete')} />
                  </div>
                ) },
              ]} />
            </Card>
            <ProductPackagesCard productId={p.id} modules={p.modules ?? []} />
            <ProductFormDialog open={editing} onClose={() => setEditing(false)} product={p} />
            <ModuleDialog open={mod !== null} onClose={() => setMod(null)} productId={p.id} module={mod === 'new' ? null : mod} />
            <ConfirmDialog open={!!toDelete} onClose={() => setToDelete(null)} danger loading={remove.isPending} onConfirm={() => toDelete && remove.mutate(toDelete.id)} />
          </div>
        );
      }}
    </QueryView>
  );
}
