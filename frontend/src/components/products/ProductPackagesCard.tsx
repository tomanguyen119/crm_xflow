import { useEffect, useState } from 'react';
import { History, Pencil, Plus, Power, Trash2 } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api, type Paged } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { formatDateTime, formatMoney } from '@/lib/format';
import { normalizePaged, useApiMutation, useApiQuery } from '@/lib/hooks';
import { P } from '@/lib/permissions';
import {
  contentChanged, emptyPackageForm, packageBody, packageToForm, tierText, validatePackageForm, type PackageForm, type ProductPackage,
} from '@/lib/productPackages';
import type { ProductModule } from '@/types/models';
import { Badge, BoolBadge } from '@/components/ui/Badge';
import { Button } from '@/components/ui/Button';
import { Card } from '@/components/ui/Card';
import { DataTable } from '@/components/ui/DataTable';
import { Checkbox, Field, Input, Textarea } from '@/components/ui/form';
import { ConfirmDialog, Modal } from '@/components/ui/Modal';

/** "1–50 người dùng" / "from 51 users" … in the UI language. */
export function TierLabel({ min, max }: { min?: number | null; max?: number | null }) {
  const { t } = useTranslation();
  const tier = tierText(min, max);
  return <>{t(`campaignX.packages.tier.${tier.key}`, { min: tier.min, max: tier.max })}</>;
}

function PackageDialog({ open, onClose, productId, modules, pkg }: { open: boolean; onClose: () => void; productId: number; modules: ProductModule[]; pkg: ProductPackage | null }) {
  const { t } = useTranslation();
  const [f, setF] = useState<PackageForm>(emptyPackageForm());
  const [touched, setTouched] = useState(false);
  useEffect(() => { if (open) { setF(pkg ? packageToForm(pkg) : emptyPackageForm()); setTouched(false); } }, [open, pkg]);
  const errors = validatePackageForm(f);
  const err = (k: keyof PackageForm) => (touched && errors[k] ? t(errors[k] as 'validation.required') : undefined);
  const save = useApiMutation({
    fn: () => (pkg ? api.put<ProductPackage>(`product-packages/${pkg.id}`, packageBody(productId, f, pkg.rowVersion)) : api.post<ProductPackage>('product-packages', packageBody(productId, f))),
    invalidate: [['product-packages']],
    onSuccess: onClose,
  });
  const set = (patch: Partial<PackageForm>) => setF((v) => ({ ...v, ...patch }));
  const toggleModule = (id: number, on: boolean) => set({ moduleIds: on ? [...f.moduleIds, id] : f.moduleIds.filter((m) => m !== id) });
  const selectable = modules.filter((m) => m.isActive || f.moduleIds.includes(m.id));
  const newVersion = pkg ? contentChanged(pkg, f) : false;
  return (
    <Modal open={open} onClose={onClose} size="lg" title={pkg ? t('campaignX.packages.edit') : t('campaignX.packages.add')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button>
        <Button loading={save.isPending} onClick={() => { setTouched(true); if (Object.keys(errors).length === 0) save.mutate(); }}>{t('common.save')}</Button></>}>
      <div className="grid grid-cols-1 gap-3 sm:grid-cols-3" data-testid="package-form">
        <Field label={t('common.code')} required error={err('code')}><Input name="code" value={f.code} maxLength={50} onChange={(e) => set({ code: e.target.value })} /></Field>
        <Field label={t('common.name')} required error={err('name')}><Input name="name" value={f.name} maxLength={200} onChange={(e) => set({ name: e.target.value })} /></Field>
        <Field label={t('campaignX.packages.edition')} required error={err('edition')} hint={t('campaignX.packages.editionHint')}><Input name="edition" value={f.edition} maxLength={50} onChange={(e) => set({ edition: e.target.value })} /></Field>
        <Field label={t('campaignX.packages.minUsers')} error={err('minUsers')}><Input name="minUsers" type="number" min={1} value={f.minUsers} onChange={(e) => set({ minUsers: e.target.value })} /></Field>
        <Field label={t('campaignX.packages.maxUsers')} error={err('maxUsers')} hint={t('campaignX.packages.maxUsersHint')}><Input name="maxUsers" type="number" min={1} value={f.maxUsers} onChange={(e) => set({ maxUsers: e.target.value })} /></Field>
        <Field label={t('campaignX.packages.currency')} error={err('currency')}><Input name="currency" value={f.currency} maxLength={3} onChange={(e) => set({ currency: e.target.value })} /></Field>
        <Field label={t('campaignX.packages.listPrice')} required error={err('listPrice')}><Input name="listPrice" type="number" min={0} value={f.listPrice} onChange={(e) => set({ listPrice: e.target.value })} /></Field>
        <Field label={t('campaignX.packages.maintenancePercent')} error={err('maintenancePercent')} hint={t('campaignX.packages.maintenanceHint')}>
          <Input name="maintenancePercent" type="number" min={0} max={100} step="0.01" value={f.maintenancePercent} onChange={(e) => set({ maintenancePercent: e.target.value })} />
        </Field>
        <div className="flex items-end pb-2"><Checkbox label={t('common.isActive')} checked={f.isActive} onChange={(e) => set({ isActive: e.target.checked })} /></div>
        <Field label={t('common.description')} className="sm:col-span-3"><Textarea rows={2} value={f.description} maxLength={2000} onChange={(e) => set({ description: e.target.value })} /></Field>
        <Field label={t('campaignX.packages.modules')} required error={err('moduleIds')} className="sm:col-span-3">
          {selectable.length === 0 ? <p className="text-sm text-slate-500">{t('campaignX.packages.noModules')}</p> : (
            <div className="grid grid-cols-1 gap-1 sm:grid-cols-2" data-testid="package-modules">
              {selectable.map((m) => (
                <Checkbox key={m.id} label={<span>{m.name} <span className="font-mono text-[11px] text-slate-400">{m.code}</span></span>}
                  checked={f.moduleIds.includes(m.id)} onChange={(e) => toggleModule(m.id, e.target.checked)} />
              ))}
            </div>
          )}
        </Field>
        {pkg && (
          <Field label={t('campaignX.packages.changeNote')} className="sm:col-span-3" hint={newVersion ? t('campaignX.packages.newVersionHint', { version: pkg.currentVersionNo + 1 }) : t('campaignX.packages.sameVersionHint')}>
            <Input name="changeNote" value={f.changeNote} maxLength={500} onChange={(e) => set({ changeNote: e.target.value })} />
          </Field>
        )}
      </div>
    </Modal>
  );
}

function VersionsDialog({ pkg, onClose }: { pkg: ProductPackage | null; onClose: () => void }) {
  const { t } = useTranslation();
  const q = useApiQuery<ProductPackage>(['product-packages', pkg?.id, 'detail'], pkg ? `product-packages/${pkg.id}` : null);
  return (
    <Modal open={!!pkg} onClose={onClose} size="lg" title={t('campaignX.packages.versionsTitle', { code: pkg?.code ?? '' })}>
      <DataTable rows={q.data?.versions ?? undefined} loading={q.isLoading} error={q.error} rowKey={(v) => v.id} columns={[
        { key: 'versionNo', header: t('campaignX.packages.version'), render: (v) => <span className="flex items-center gap-1 font-medium">v{v.versionNo}{v.isCurrent && <Badge tone="brand">{t('campaignX.packages.current')}</Badge>}</span> },
        { key: 'tier', header: t('campaignX.packages.tierCol'), render: (v) => <TierLabel min={v.minUsers} max={v.maxUsers} /> },
        { key: 'listPrice', header: t('campaignX.packages.listPrice'), align: 'right', render: (v) => formatMoney(v.listPrice, v.currency) },
        { key: 'maintenancePercent', header: t('campaignX.packages.maintenanceShort'), align: 'right', render: (v) => (v.maintenancePercent === null || v.maintenancePercent === undefined ? '—' : `${v.maintenancePercent}%`) },
        { key: 'modules', header: t('campaignX.packages.modules'), render: (v) => <span className="text-xs">{(v.modules ?? []).map((m) => m.name).join(', ')}</span> },
        { key: 'createdAt', header: t('campaignX.packages.savedAt'), render: (v) => <span>{formatDateTime(v.createdAt)}<span className="block text-[11px] text-slate-500">{v.createdByName}{v.changeNote ? ` · ${v.changeNote}` : ''}</span></span> },
      ]} />
    </Modal>
  );
}

/** Packages / editions of a product (Products → product detail). Read: products.view; changes: products.manage. */
export function ProductPackagesCard({ productId, modules }: { productId: number; modules: ProductModule[] }) {
  const { t } = useTranslation();
  const { can } = useAuth();
  const manage = can(P.ProductsManage);
  const q = useApiQuery<Paged<ProductPackage>>(['product-packages', 'product', productId], 'product-packages', { productId, pageSize: 100 });
  const rows = q.data ? normalizePaged(q.data).items : undefined;
  const [editing, setEditing] = useState<ProductPackage | 'new' | null>(null);
  const [history, setHistory] = useState<ProductPackage | null>(null);
  const [toDelete, setToDelete] = useState<ProductPackage | null>(null);
  const detail = useApiQuery<ProductPackage>(['product-packages', editing !== 'new' ? editing?.id : null, 'detail'], editing && editing !== 'new' ? `product-packages/${editing.id}` : null);
  const toggle = useApiMutation({
    fn: (p: ProductPackage) => api.post(`product-packages/${p.id}/active`, { isActive: !p.isActive, rowVersion: p.rowVersion }),
    invalidate: [['product-packages']],
  });
  const remove = useApiMutation({
    fn: (p: ProductPackage) => api.del(`product-packages/${p.id}`),
    invalidate: [['product-packages']], success: t('common.deleted'), onSuccess: () => setToDelete(null),
  });
  const editPkg = editing === 'new' ? null : detail.data ?? null;
  return (
    <Card className="mt-4" title={t('campaignX.packages.title')} bodyClassName="p-0"
      actions={manage && <Button size="sm" icon={<Plus className="h-4 w-4" />} onClick={() => setEditing('new')}>{t('campaignX.packages.add')}</Button>}>
      <p className="px-4 pt-3 text-xs text-slate-500">{t('campaignX.packages.hint')}</p>
      <DataTable<ProductPackage> rows={rows} loading={q.isLoading} error={q.error} onRetry={() => void q.refetch()} rowKey={(p) => p.id}
        empty={<div className="py-6 text-center text-sm text-slate-500">{t('campaignX.packages.empty')}</div>} columns={[
          { key: 'code', header: t('common.code'), render: (p) => <span className="font-mono text-xs">{p.code}</span> },
          { key: 'name', header: t('common.name'), render: (p) => <span><span className="font-medium">{p.name}</span><span className="block text-xs text-slate-500">{p.edition} · v{p.currentVersionNo}</span></span> },
          { key: 'tier', header: t('campaignX.packages.tierCol'), render: (p) => <TierLabel min={p.minUsers} max={p.maxUsers} /> },
          { key: 'listPrice', header: t('campaignX.packages.listPrice'), align: 'right', render: (p) => formatMoney(p.listPrice, p.currency) },
          { key: 'maintenancePercent', header: t('campaignX.packages.maintenanceShort'), align: 'right', render: (p) => (p.maintenancePercent === null || p.maintenancePercent === undefined ? '—' : `${p.maintenancePercent}%`) },
          { key: 'moduleCount', header: t('campaignX.packages.modules'), align: 'right' },
          { key: 'isActive', header: t('common.status'), render: (p) => <span className="flex items-center gap-1"><BoolBadge value={p.isActive} yes={t('common.active')} no={t('common.inactive')} />{p.inUse && <Badge tone="info">{t('campaignX.packages.inUse')}</Badge>}</span> },
          { key: 'actions', header: '', align: 'right', render: (p) => (
            <div className="flex justify-end gap-1">
              <Button size="sm" variant="ghost" icon={<History className="h-4 w-4" />} onClick={() => setHistory(p)} aria-label={t('campaignX.packages.versions')} title={t('campaignX.packages.versions')} />
              {manage && <>
                <Button size="sm" variant="ghost" icon={<Pencil className="h-4 w-4" />} onClick={() => setEditing(p)} aria-label={t('common.edit')} />
                <Button size="sm" variant="ghost" icon={<Power className="h-4 w-4" />} loading={toggle.isPending && toggle.variables?.id === p.id} onClick={() => toggle.mutate(p)}
                  aria-label={p.isActive ? t('campaignX.packages.deactivate') : t('campaignX.packages.activate')} title={p.isActive ? t('campaignX.packages.deactivate') : t('campaignX.packages.activate')} />
                {!p.inUse && <Button size="sm" variant="ghost" icon={<Trash2 className="h-4 w-4 text-red-500" />} onClick={() => setToDelete(p)} aria-label={t('common.delete')} />}
              </>}
            </div>
          ) },
        ]} />
      <PackageDialog open={editing === 'new' || (!!editing && !!detail.data)} onClose={() => setEditing(null)} productId={productId} modules={modules} pkg={editPkg} />
      <VersionsDialog pkg={history} onClose={() => setHistory(null)} />
      <ConfirmDialog open={!!toDelete} onClose={() => setToDelete(null)} danger loading={remove.isPending} onConfirm={() => toDelete && remove.mutate(toDelete)}
        message={t('campaignX.packages.deleteConfirm', { code: toDelete?.code ?? '' })} />
    </Card>
  );
}
