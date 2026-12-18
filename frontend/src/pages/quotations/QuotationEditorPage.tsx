import { useEffect, useMemo } from 'react';
import { useNavigate, useParams, useSearchParams } from 'react-router-dom';
import { Controller, useFieldArray, useForm, useWatch } from 'react-hook-form';
import { z } from 'zod';
import { zodResolver } from '@hookform/resolvers/zod';
import { Plus, Search, Trash2 } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { ItemTypes, QuotationTypes } from '@/lib/codes';
import { applyFieldErrors, errorMessage } from '@/lib/errors';
import { formatMoney, todayInput, toDateInput } from '@/lib/format';
import { useApiMutation, useApiQuery } from '@/lib/hooks';
import { calculateQuotation } from '@/lib/quotation';
import { useToast } from '@/lib/toast';
import { requiredNumber } from '@/lib/zod';
import type { Quotation } from '@/types/models';
import { Button } from '@/components/ui/Button';
import { Card, PageHeader } from '@/components/ui/Card';
import { EnumSelect, Field, Input, Textarea } from '@/components/ui/form';
import { ErrorState, LoadingState } from '@/components/ui/states';
import { ContactSelect, CustomerSelect, ModuleSelect, OpportunitySelect, ProductSelect } from '@/components/shared/pickers';
import { PackageSelect, useActivePackages } from '@/components/products/PackageLine';
import { packageLinePrice, type ProductPackage } from '@/lib/productPackages';

const pct = z.number().min(0).max(100);
const itemSchema = z.object({
  productId: z.number().nullable(),
  moduleId: z.number().nullable(),
  packageId: z.number().nullable().optional(),
  itemType: z.string().min(1),
  description: z.string().trim().min(1).max(1000),
  phase: z.string().max(100).optional().nullable(),
  quantity: requiredNumber(z.number().gt(0)),
  unit: z.string().trim().min(1).max(50),
  unitPrice: requiredNumber(z.number().min(0)),
  discountPercent: requiredNumber(pct),
  vatPercent: requiredNumber(pct),
});
const schema = z.object({
  title: z.string().trim().min(1).max(300),
  customerId: z.number().nullable().refine((v): boolean => v !== null, { message: 'required' }),
  contactId: z.number().nullable(),
  opportunityId: z.number().nullable(),
  quotationType: z.string().min(1),
  issueDate: z.string().min(1),
  validUntil: z.string().optional(),
  currency: z.string().length(3),
  headerDiscountPercent: requiredNumber(pct),
  paymentTerms: z.string().max(4000).optional(),
  notes: z.string().max(4000).optional(),
  items: z.array(itemSchema).min(1),
});
type FormValues = z.infer<typeof schema>;
type ItemValues = FormValues['items'][number];

const emptyItem = (): ItemValues => ({ productId: null, moduleId: null, packageId: null, itemType: 'LICENSE', description: '', phase: '', quantity: 1, unit: '', unitPrice: 0, discountPercent: 0, vatPercent: 10 });

interface LookupResult { unitPrice?: number; unit?: string; price?: number }

export default function QuotationEditorPage() {
  const { id } = useParams();
  const editId = id ? Number(id) : null;
  const [sp] = useSearchParams();
  const { t } = useTranslation();
  const toast = useToast();
  const nav = useNavigate();
  const existing = useApiQuery<Quotation>(['quotations', editId], editId ? `quotations/${editId}` : null);
  const form = useForm<FormValues>({
    resolver: zodResolver(schema),
    defaultValues: {
      title: '', customerId: sp.get('customerId') ? Number(sp.get('customerId')) : null, contactId: null, opportunityId: sp.get('opportunityId') ? Number(sp.get('opportunityId')) : null,
      quotationType: 'NEW', issueDate: todayInput(), validUntil: '', currency: 'VND', headerDiscountPercent: 0, paymentTerms: '', notes: '', items: [emptyItem()],
    },
  });
  const { fields, append, remove } = useFieldArray({ control: form.control, name: 'items' });
  useEffect(() => {
    const q = existing.data;
    if (!q) return;
    form.reset({
      title: q.title, customerId: q.customerId, contactId: q.contactId ?? null, opportunityId: q.opportunityId ?? null, quotationType: q.quotationType,
      issueDate: toDateInput(q.issueDate), validUntil: toDateInput(q.validUntil), currency: q.currency, headerDiscountPercent: q.headerDiscountPercent ?? 0,
      paymentTerms: q.paymentTerms ?? '', notes: q.notes ?? '',
      items: (q.items ?? []).map((i) => ({ productId: i.productId ?? null, moduleId: i.moduleId ?? null, packageId: i.packageId ?? null, itemType: i.itemType, description: i.description, phase: i.phase ?? '', quantity: i.quantity, unit: i.unit, unitPrice: i.unitPrice, discountPercent: i.discountPercent, vatPercent: i.vatPercent })),
    });
  }, [existing.data, form]);

  const items = useWatch({ control: form.control, name: 'items' });
  const headerDiscount = useWatch({ control: form.control, name: 'headerDiscountPercent' });
  const currency = useWatch({ control: form.control, name: 'currency' });
  const customerId = useWatch({ control: form.control, name: 'customerId' });
  const totals = useMemo(
    () => calculateQuotation((items ?? []).map((i) => ({ quantity: Number(i.quantity) || 0, unitPrice: Number(i.unitPrice) || 0, discountPercent: Number(i.discountPercent) || 0, vatPercent: Number(i.vatPercent) || 0 })), Number(headerDiscount) || 0, currency || 'VND'),
    [items, headerDiscount, currency],
  );

  const { packages } = useActivePackages();
  /** Fills a package line (product, price of the licence / maintenance, unit, description); the server prices it the same way. */
  const applyPackage = (index: number, pkg: ProductPackage | null) => {
    form.setValue(`items.${index}.packageId`, pkg?.id ?? null, { shouldDirty: true });
    if (!pkg) return;
    const it = form.getValues(`items.${index}`);
    const itemType = it.itemType === 'MAINTENANCE' ? 'MAINTENANCE' : 'LICENSE';
    form.setValue(`items.${index}.productId`, pkg.productId, { shouldDirty: true });
    form.setValue(`items.${index}.moduleId`, null);
    form.setValue(`items.${index}.itemType`, itemType);
    const price = packageLinePrice(itemType, pkg);
    if (price !== null) form.setValue(`items.${index}.unitPrice`, price, { shouldDirty: true });
    if (!it.unit) form.setValue(`items.${index}.unit`, t('campaignX.packages.unit'));
    if (!it.description) form.setValue(`items.${index}.description`, `${pkg.productName ?? ''} ${pkg.edition} – ${pkg.name}`.trim(), { shouldDirty: true });
  };

  const lookup = async (index: number, silent = false) => {
    const it = form.getValues(`items.${index}`);
    if (it.packageId) { applyPackage(index, packages.find((p) => p.id === it.packageId) ?? null); return; }
    if (!it.productId) return;
    try {
      const r = await api.get<LookupResult | number | null>('price-lists/lookup', { productId: it.productId, moduleId: it.moduleId ?? undefined, itemType: it.itemType });
      const price = typeof r === 'number' ? r : r?.unitPrice ?? r?.price;
      if (price === undefined || price === null) { if (!silent) toast.info(t('quotations.priceNotFound')); return; }
      form.setValue(`items.${index}.unitPrice`, price, { shouldDirty: true });
      if (typeof r === 'object' && r?.unit && !form.getValues(`items.${index}.unit`)) form.setValue(`items.${index}.unit`, r.unit);
    } catch (e) {
      if (!silent) toast.error(errorMessage(e));
    }
  };

  const save = useApiMutation({
    fn: (v: FormValues) => {
      const body = {
        ...v, validUntil: v.validUntil || null, paymentTerms: v.paymentTerms || null, notes: v.notes || null, rowVersion: existing.data?.rowVersion,
        items: v.items.map((i, n) => ({ ...i, lineNumber: n + 1, phase: i.phase || null })),
      };
      return editId ? api.put<Quotation>(`quotations/${editId}`, body) : api.post<Quotation>('quotations', body);
    },
    invalidate: [['quotations']],
    onSuccess: (r) => nav(`/quotations/${r?.id ?? editId}`),
    onError: (e) => applyFieldErrors(e, form.setError, Object.keys(form.getValues())),
  });

  if (editId && existing.isLoading) return <LoadingState />;
  if (editId && existing.error) return <ErrorState error={existing.error} />;
  const err = form.formState.errors;
  const submit = form.handleSubmit((v) => save.mutate(v));
  const reqMsg = (m?: string) => (m === 'required' ? t('validation.required') : m);
  const num = 'text-right tabular-nums';
  return (
    <form onSubmit={submit}>
      <PageHeader backTo={editId ? `/quotations/${editId}` : '/quotations'} title={editId ? t('quotations.edit') : t('quotations.create')}
        subtitle={existing.data ? `${existing.data.code} · v${existing.data.versionNo}` : undefined}
        actions={<><Button variant="secondary" onClick={() => nav(-1)}>{t('common.cancel')}</Button><Button type="submit" loading={save.isPending}>{t('common.save')}</Button></>} />
      <Card className="mb-4">
        <div className="grid grid-cols-1 gap-3 sm:grid-cols-2 lg:grid-cols-4">
          <Field label={t('quotations.titleField')} required className="sm:col-span-2" error={err.title?.message}><Input {...form.register('title')} invalid={!!err.title} /></Field>
          <Field label={t('quotations.type')} error={err.quotationType?.message}><EnumSelect group="quotationType" codes={QuotationTypes} placeholder={false} {...form.register('quotationType')} /></Field>
          <Field label={t('quotations.currency')} error={err.currency?.message}><Input maxLength={3} {...form.register('currency')} /></Field>
          <Field label={t('quotations.customer')} required error={reqMsg(err.customerId?.message)}>
            <Controller control={form.control} name="customerId" render={({ field }) => <CustomerSelect value={field.value} onChange={(v) => { field.onChange(v); form.setValue('contactId', null); form.setValue('opportunityId', null); }} initialLabel={existing.data?.customerName} invalid={!!err.customerId} />} />
          </Field>
          <Field label={t('quotations.contact')} error={err.contactId?.message}>
            <Controller control={form.control} name="contactId" render={({ field }) => <ContactSelect value={field.value} onChange={field.onChange} customerId={customerId} disabled={!customerId} />} />
          </Field>
          <Field label={t('quotations.opportunity')} error={err.opportunityId?.message}>
            <Controller control={form.control} name="opportunityId" render={({ field }) => <OpportunitySelect value={field.value} onChange={(v) => field.onChange(v)} customerId={customerId} initialLabel={existing.data?.opportunityName} disabled={!customerId} />} />
          </Field>
          <Field label={t('quotations.headerDiscount')} error={err.headerDiscountPercent?.message}><Input type="number" step="0.01" min={0} max={100} {...form.register('headerDiscountPercent')} /></Field>
          <Field label={t('quotations.issueDate')} required error={err.issueDate?.message}><Input type="date" {...form.register('issueDate')} /></Field>
          <Field label={t('quotations.validUntil')} error={err.validUntil?.message}><Input type="date" {...form.register('validUntil')} /></Field>
        </div>
      </Card>
      <Card title={t('quotations.items')} bodyClassName="p-0" className="mb-4" actions={<Button size="sm" variant="secondary" icon={<Plus className="h-4 w-4" />} onClick={() => append(emptyItem())}>{t('quotations.addLine')}</Button>}>
        {err.items?.message && <p className="px-4 pt-2 text-xs text-red-600">{t('validation.atLeastOneLine')}</p>}
        <div className="overflow-x-auto">
          <table className="min-w-[1200px] text-sm">
            <thead className="bg-slate-50 text-left text-xs uppercase text-slate-500">
              <tr>
                <th className="w-8 px-2 py-2">{t('quotations.line')}</th>
                <th className="w-44 px-2 py-2">{t('quotations.product')} / {t('quotations.module')}</th>
                <th className="w-36 px-2 py-2">{t('quotations.itemType')}</th>
                <th className="px-2 py-2">{t('quotations.description')} / {t('quotations.phase')}</th>
                <th className="w-20 px-2 py-2 text-right">{t('quotations.quantity')}</th>
                <th className="w-20 px-2 py-2">{t('quotations.unit')}</th>
                <th className="w-40 px-2 py-2 text-right">{t('quotations.unitPrice')}</th>
                <th className="w-20 px-2 py-2 text-right">{t('quotations.discount')}</th>
                <th className="w-20 px-2 py-2 text-right">{t('quotations.vat')}</th>
                <th className="w-36 px-2 py-2 text-right">{t('quotations.lineTotal')}</th>
                <th className="w-8" />
              </tr>
            </thead>
            <tbody className="divide-y divide-slate-100 align-top">
              {fields.map((f, i) => {
                const e = err.items?.[i];
                const line = totals.lines[i];
                return (
                  <tr key={f.id}>
                    <td className="px-2 py-2 text-slate-500">{i + 1}</td>
                    <td className="space-y-1 px-2 py-1.5">
                      <Controller control={form.control} name={`items.${i}.productId`} render={({ field }) => <ProductSelect value={field.value} onChange={(v) => { field.onChange(v); form.setValue(`items.${i}.moduleId`, null); form.setValue(`items.${i}.packageId`, null); if (v) void lookup(i, true); }} />} />
                      <Controller control={form.control} name={`items.${i}.moduleId`} render={({ field }) => <ModuleSelect productId={items?.[i]?.productId} value={field.value} disabled={!!items?.[i]?.packageId} onChange={(v) => { field.onChange(v); void lookup(i, true); }} />} />
                      <Controller control={form.control} name={`items.${i}.packageId`} render={({ field }) => <PackageSelect value={field.value} packages={packages} onChange={(pkg) => applyPackage(i, pkg)} />} />
                    </td>
                    <td className="px-2 py-1.5"><EnumSelect group="itemType" codes={ItemTypes} placeholder={false} {...form.register(`items.${i}.itemType`, { onChange: () => void lookup(i, true) })} /></td>
                    <td className="space-y-1 px-2 py-1.5">
                      <Textarea rows={1} {...form.register(`items.${i}.description`)} invalid={!!e?.description} placeholder={t('quotations.description')} />
                      <Input {...form.register(`items.${i}.phase`)} placeholder={t('quotations.phase')} />
                    </td>
                    <td className="px-2 py-1.5"><Input type="number" step="0.01" min={0} className={num} {...form.register(`items.${i}.quantity`)} invalid={!!e?.quantity} /></td>
                    <td className="px-2 py-1.5"><Input {...form.register(`items.${i}.unit`)} invalid={!!e?.unit} /></td>
                    <td className="px-2 py-1.5">
                      <div className="flex gap-1">
                        <Input type="number" min={0} className={num} {...form.register(`items.${i}.unitPrice`)} invalid={!!e?.unitPrice} />
                        <Button size="sm" variant="ghost" icon={<Search className="h-4 w-4" />} title={t('quotations.lookupPrice')} aria-label={t('quotations.lookupPrice')} onClick={() => void lookup(i)} />
                      </div>
                    </td>
                    <td className="px-2 py-1.5"><Input type="number" step="0.01" min={0} max={100} className={num} {...form.register(`items.${i}.discountPercent`)} invalid={!!e?.discountPercent} /></td>
                    <td className="px-2 py-1.5"><Input type="number" step="0.01" min={0} max={100} className={num} {...form.register(`items.${i}.vatPercent`)} invalid={!!e?.vatPercent} /></td>
                    <td className={`px-2 py-2 font-medium ${num}`} data-testid={`line-total-${i}`}>{line ? formatMoney(line.total, currency) : '—'}</td>
                    <td className="px-1 py-1.5"><Button size="sm" variant="ghost" icon={<Trash2 className="h-4 w-4 text-red-500" />} disabled={fields.length === 1} onClick={() => remove(i)} aria-label={t('quotations.removeLine')} /></td>
                  </tr>
                );
              })}
            </tbody>
          </table>
        </div>
        <div className="flex justify-end border-t border-slate-100 p-4">
          <dl className="w-full max-w-sm space-y-1 text-sm" data-testid="quotation-totals">
            <div className="flex justify-between"><dt className="text-slate-500">{t('quotations.subTotal')}</dt><dd className="tabular-nums">{formatMoney(totals.subTotal, currency)}</dd></div>
            <div className="flex justify-between"><dt className="text-slate-500">{t('quotations.discountAmount')}</dt><dd className="tabular-nums">− {formatMoney(totals.discountAmount, currency)}</dd></div>
            <div className="flex justify-between"><dt className="text-slate-500">{t('quotations.vatAmount')}</dt><dd className="tabular-nums">{formatMoney(totals.vatAmount, currency)}</dd></div>
            <div className="flex justify-between border-t border-slate-200 pt-1 text-base font-semibold"><dt>{t('quotations.totalAmount')}</dt><dd className="tabular-nums text-brand-800">{formatMoney(totals.totalAmount, currency)}</dd></div>
          </dl>
        </div>
      </Card>
      <Card>
        <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
          <Field label={t('quotations.paymentTerms')} error={err.paymentTerms?.message}><Textarea rows={4} {...form.register('paymentTerms')} /></Field>
          <Field label={t('quotations.notes')} error={err.notes?.message}><Textarea rows={4} {...form.register('notes')} /></Field>
        </div>
      </Card>
    </form>
  );
}
