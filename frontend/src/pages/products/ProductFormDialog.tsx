import { useEffect } from 'react';
import { useForm } from 'react-hook-form';
import { z } from 'zod';
import { zodResolver } from '@hookform/resolvers/zod';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { LicenseModels, ProductCategories, ProductLines } from '@/lib/codes';
import { applyFieldErrors } from '@/lib/errors';
import { useApiMutation } from '@/lib/hooks';
import { emptyToNull, optionalNumber } from '@/lib/zod';
import type { Product } from '@/types/models';
import { Button } from '@/components/ui/Button';
import { Checkbox, EnumSelect, Field, Input, Textarea } from '@/components/ui/form';
import { Modal } from '@/components/ui/Modal';

const schema = z.object({
  code: z.string().trim().min(1).max(50),
  name: z.string().trim().min(1).max(200),
  productLine: z.string().min(1),
  category: z.string().min(1),
  description: z.string().optional(),
  version: z.string().max(50).optional(),
  targetSegment: z.string().max(500).optional(),
  features: z.string().optional(),
  licenseModel: z.string().min(1),
  deploymentPolicy: z.string().max(2000).optional(),
  maintenancePolicy: z.string().max(2000).optional(),
  upgradePolicy: z.string().max(2000).optional(),
  defaultMaintenanceRatePercent: optionalNumber(z.number().min(0).max(100)),
  isActive: z.boolean(),
});
type FormValues = z.infer<typeof schema>;

function featuresToText(json?: string | null): string {
  if (!json) return '';
  try {
    const v = JSON.parse(json) as unknown;
    return Array.isArray(v) ? v.map(String).join('\n') : json;
  } catch {
    return json;
  }
}

export function ProductFormDialog({ open, onClose, product, onSaved }: { open: boolean; onClose: () => void; product?: Product | null; onSaved?: (id: number) => void }) {
  const { t } = useTranslation();
  const form = useForm<FormValues>({ resolver: zodResolver(schema) });
  useEffect(() => {
    if (open)
      form.reset({
        code: product?.code ?? '', name: product?.name ?? '', productLine: product?.productLine ?? 'XFLOW', category: product?.category ?? 'SOFTWARE', description: product?.description ?? '',
        version: product?.version ?? '', targetSegment: product?.targetSegment ?? '', features: featuresToText(product?.featuresJson), licenseModel: product?.licenseModel ?? 'PERPETUAL',
        deploymentPolicy: product?.deploymentPolicy ?? '', maintenancePolicy: product?.maintenancePolicy ?? '', upgradePolicy: product?.upgradePolicy ?? '',
        defaultMaintenanceRatePercent: product?.defaultMaintenanceRatePercent ?? null, isActive: product?.isActive ?? true,
      });
  }, [open, product, form]);
  const save = useApiMutation({
    fn: ({ features, ...v }: FormValues) => {
      const lines = (features ?? '').split('\n').map((s) => s.trim()).filter(Boolean);
      const body = { ...emptyToNull(v), featuresJson: lines.length ? JSON.stringify(lines) : null, rowVersion: product?.rowVersion };
      return product ? api.put<Product>(`products/${product.id}`, body) : api.post<Product>('products', body);
    },
    invalidate: [['products']],
    onSuccess: (r) => { onClose(); const id = r?.id ?? product?.id; if (id) onSaved?.(id); },
    onError: (e) => applyFieldErrors(e, form.setError, Object.keys(form.getValues())),
  });
  const err = form.formState.errors;
  const submit = form.handleSubmit((v) => save.mutate(v));
  return (
    <Modal open={open} onClose={onClose} size="lg" title={product ? t('products.edit') : t('products.create')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button loading={save.isPending} onClick={submit}>{t('common.save')}</Button></>}>
      <form onSubmit={submit} className="grid grid-cols-1 gap-3 sm:grid-cols-3">
        <Field label={t('common.code')} required error={err.code?.message}><Input {...form.register('code')} invalid={!!err.code} /></Field>
        <Field label={t('common.name')} required className="sm:col-span-2" error={err.name?.message}><Input {...form.register('name')} invalid={!!err.name} /></Field>
        <Field label={t('products.productLine')} required error={err.productLine?.message}><EnumSelect group="productLine" codes={ProductLines} placeholder={false} {...form.register('productLine')} /></Field>
        <Field label={t('products.category')} required error={err.category?.message}><EnumSelect group="productCategory" codes={ProductCategories} placeholder={false} {...form.register('category')} /></Field>
        <Field label={t('products.licenseModel')} required error={err.licenseModel?.message}><EnumSelect group="licenseModel" codes={LicenseModels} placeholder={false} {...form.register('licenseModel')} /></Field>
        <Field label={t('products.version')} error={err.version?.message}><Input {...form.register('version')} /></Field>
        <Field label={t('products.maintenanceRate')} error={err.defaultMaintenanceRatePercent?.message}><Input type="number" step="0.01" {...form.register('defaultMaintenanceRatePercent')} /></Field>
        <div className="flex items-end pb-2"><Checkbox label={t('common.isActive')} {...form.register('isActive')} /></div>
        <Field label={t('products.targetSegment')} className="sm:col-span-3" error={err.targetSegment?.message}><Input {...form.register('targetSegment')} /></Field>
        <Field label={t('common.description')} className="sm:col-span-3" error={err.description?.message}><Textarea {...form.register('description')} /></Field>
        <Field label={t('products.features')} className="sm:col-span-3" error={err.features?.message}><Textarea rows={4} {...form.register('features')} /></Field>
        <Field label={t('products.deploymentPolicy')} error={err.deploymentPolicy?.message}><Textarea {...form.register('deploymentPolicy')} /></Field>
        <Field label={t('products.maintenancePolicy')} error={err.maintenancePolicy?.message}><Textarea {...form.register('maintenancePolicy')} /></Field>
        <Field label={t('products.upgradePolicy')} error={err.upgradePolicy?.message}><Textarea {...form.register('upgradePolicy')} /></Field>
      </form>
    </Modal>
  );
}
