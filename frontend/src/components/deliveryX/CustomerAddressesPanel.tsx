import { useState } from 'react';
import { Pencil, Plus, Star, Trash2 } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { useApiMutation, useApiQuery } from '@/lib/hooks';
import { P } from '@/lib/permissions';
import { Badge } from '@/components/ui/Badge';
import { Button } from '@/components/ui/Button';
import { Card } from '@/components/ui/Card';
import { DataTable } from '@/components/ui/DataTable';
import { Checkbox, Field, Input, Select } from '@/components/ui/form';
import { ConfirmDialog, Modal } from '@/components/ui/Modal';

/** Address types (CustomerAddressTypes.cs / CK_CustomerAddresses_Type). */
export const CustomerAddressTypes = ['HEADQUARTERS', 'BILLING', 'SHIPPING', 'BRANCH', 'OTHER'] as const;
export type CustomerAddressType = (typeof CustomerAddressTypes)[number];

export interface CustomerAddress {
  id: number; customerId: number; addressType: CustomerAddressType; label?: string | null; line1: string; line2?: string | null; ward?: string | null;
  district?: string | null; province?: string | null; country?: string | null; postalCode?: string | null; contactName?: string | null; phone?: string | null;
  isDefault: boolean; createdAt: string; updatedAt?: string | null; fullAddress: string;
}

type Form = Omit<CustomerAddress, 'id' | 'customerId' | 'createdAt' | 'updatedAt' | 'fullAddress'>;
const empty: Form = { addressType: 'BILLING', label: '', line1: '', line2: '', ward: '', district: '', province: '', country: 'Việt Nam', postalCode: '', contactName: '', phone: '', isDefault: true };

/** Sorts addresses by type order, then the default first. */
export function sortAddresses(list: CustomerAddress[]): CustomerAddress[] {
  return [...list].sort((a, b) => CustomerAddressTypes.indexOf(a.addressType) - CustomerAddressTypes.indexOf(b.addressType)
    || Number(b.isDefault) - Number(a.isDefault) || a.id - b.id);
}

function AddressDialog({ customerId, address, onClose }: { customerId: number; address?: CustomerAddress | null; onClose: () => void }) {
  const { t } = useTranslation();
  const [v, setV] = useState<Form>(address ? { ...empty, ...address } : empty);
  const [touched, setTouched] = useState(false);
  const set = (patch: Partial<Form>) => setV((x) => ({ ...x, ...patch }));
  const save = useApiMutation({
    fn: () => {
      const trim = (s?: string | null) => (s?.trim() ? s.trim() : null);
      const body = {
        addressType: v.addressType, label: trim(v.label), line1: v.line1.trim(), line2: trim(v.line2), ward: trim(v.ward), district: trim(v.district),
        province: trim(v.province), country: trim(v.country), postalCode: trim(v.postalCode), contactName: trim(v.contactName), phone: trim(v.phone), isDefault: v.isDefault,
      };
      return address ? api.put(`customers/${customerId}/addresses/${address.id}`, body) : api.post(`customers/${customerId}/addresses`, body);
    },
    invalidate: [['customers', customerId]],
    onSuccess: onClose,
  });
  const line1Error = touched && !v.line1.trim() ? t('validation.required') : undefined;
  return (
    <Modal open onClose={onClose} size="lg" title={address ? t('deliveryX.addresses.edit') : t('deliveryX.addresses.add')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button loading={save.isPending} onClick={() => { setTouched(true); if (v.line1.trim()) save.mutate(); }}>{t('common.save')}</Button></>}>
      <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
        <Field label={t('deliveryX.addresses.type')} required htmlFor="addr-type">
          <Select id="addr-type" value={v.addressType} onChange={(e) => set({ addressType: e.target.value as CustomerAddressType })}>
            {CustomerAddressTypes.map((x) => <option key={x} value={x}>{t(`deliveryX.addresses.types.${x}`)}</option>)}
          </Select>
        </Field>
        <Field label={t('deliveryX.addresses.label')} htmlFor="addr-label"><Input id="addr-label" maxLength={200} value={v.label ?? ''} onChange={(e) => set({ label: e.target.value })} /></Field>
        <Field label={t('deliveryX.addresses.line1')} required className="sm:col-span-2" htmlFor="addr-line1" error={line1Error}>
          <Input id="addr-line1" maxLength={300} value={v.line1} onChange={(e) => set({ line1: e.target.value })} />
        </Field>
        <Field label={t('deliveryX.addresses.line2')} className="sm:col-span-2" htmlFor="addr-line2"><Input id="addr-line2" maxLength={300} value={v.line2 ?? ''} onChange={(e) => set({ line2: e.target.value })} /></Field>
        <Field label={t('deliveryX.addresses.ward')} htmlFor="addr-ward"><Input id="addr-ward" maxLength={100} value={v.ward ?? ''} onChange={(e) => set({ ward: e.target.value })} /></Field>
        <Field label={t('deliveryX.addresses.district')} htmlFor="addr-district"><Input id="addr-district" maxLength={100} value={v.district ?? ''} onChange={(e) => set({ district: e.target.value })} /></Field>
        <Field label={t('deliveryX.addresses.province')} htmlFor="addr-province"><Input id="addr-province" maxLength={100} value={v.province ?? ''} onChange={(e) => set({ province: e.target.value })} /></Field>
        <Field label={t('deliveryX.addresses.country')} htmlFor="addr-country"><Input id="addr-country" maxLength={100} value={v.country ?? ''} onChange={(e) => set({ country: e.target.value })} /></Field>
        <Field label={t('deliveryX.addresses.postalCode')} htmlFor="addr-postal"><Input id="addr-postal" maxLength={20} value={v.postalCode ?? ''} onChange={(e) => set({ postalCode: e.target.value })} /></Field>
        <Field label={t('deliveryX.addresses.contactName')} htmlFor="addr-contact"><Input id="addr-contact" maxLength={200} value={v.contactName ?? ''} onChange={(e) => set({ contactName: e.target.value })} /></Field>
        <Field label={t('common.phone')} htmlFor="addr-phone"><Input id="addr-phone" maxLength={30} value={v.phone ?? ''} onChange={(e) => set({ phone: e.target.value })} /></Field>
        <div className="flex items-end pb-2"><Checkbox label={t('deliveryX.addresses.isDefault')} checked={v.isDefault} onChange={(e) => set({ isDefault: e.target.checked })} /></div>
      </div>
      <p className="mt-3 text-xs text-slate-500">{t('deliveryX.addresses.defaultHint')}</p>
    </Modal>
  );
}

/**
 * Addresses of a customer (head office, billing, shipping, branch, other) with one default per type. The default billing address is
 * printed on quotations and contracts; the default head office is kept as the customer's main address.
 */
export function CustomerAddressesPanel({ customerId }: { customerId: number }) {
  const { t } = useTranslation();
  const { can } = useAuth();
  const manage = can(P.CustomersUpdate);
  const q = useApiQuery<CustomerAddress[]>(['customers', customerId, 'addresses'], `customers/${customerId}/addresses`);
  const [editing, setEditing] = useState<CustomerAddress | 'new' | null>(null);
  const [toDelete, setToDelete] = useState<CustomerAddress | null>(null);
  const remove = useApiMutation({
    fn: (id: number) => api.del(`customers/${customerId}/addresses/${id}`),
    invalidate: [['customers', customerId]],
    success: t('common.deleted'),
    onSuccess: () => setToDelete(null),
  });
  const makeDefault = useApiMutation({
    fn: (a: CustomerAddress) => api.put(`customers/${customerId}/addresses/${a.id}`, { ...a, isDefault: true }),
    invalidate: [['customers', customerId]],
  });
  return (
    <Card bodyClassName="p-0" title={t('deliveryX.addresses.title')}
      actions={manage && <Button size="sm" icon={<Plus className="h-4 w-4" />} onClick={() => setEditing('new')}>{t('deliveryX.addresses.add')}</Button>}>
      <DataTable<CustomerAddress> rows={q.data ? sortAddresses(q.data) : undefined} loading={q.isLoading} error={q.error} rowKey={(a) => a.id}
        empty={t('deliveryX.addresses.empty')} columns={[
          {
            key: 'addressType', header: t('deliveryX.addresses.type'), render: (a) => (
              <div className="flex flex-wrap items-center gap-1">
                <span className="font-medium">{t(`deliveryX.addresses.types.${a.addressType}`)}</span>
                {a.isDefault && <Badge tone="success">{t('deliveryX.addresses.default')}</Badge>}
              </div>
            ),
          },
          { key: 'fullAddress', header: t('common.address'), render: (a) => <div>{a.label && <div className="text-xs font-medium text-slate-500">{a.label}</div>}{a.fullAddress}</div> },
          { key: 'contactName', header: t('deliveryX.addresses.contactName'), render: (a) => [a.contactName, a.phone].filter(Boolean).join(' · ') || '—' },
          {
            key: 'x', header: '', align: 'right', render: (a) => manage && (
              <div className="flex justify-end gap-1">
                {!a.isDefault && <Button size="sm" variant="ghost" icon={<Star className="h-4 w-4" />} aria-label={t('deliveryX.addresses.makeDefault')} title={t('deliveryX.addresses.makeDefault')} loading={makeDefault.isPending} onClick={() => makeDefault.mutate(a)} />}
                <Button size="sm" variant="ghost" icon={<Pencil className="h-4 w-4" />} aria-label={t('common.edit')} onClick={() => setEditing(a)} />
                <Button size="sm" variant="ghost" icon={<Trash2 className="h-4 w-4 text-red-500" />} aria-label={t('common.delete')} onClick={() => setToDelete(a)} />
              </div>
            ),
          },
        ]} />
      {editing && <AddressDialog customerId={customerId} address={editing === 'new' ? null : editing} onClose={() => setEditing(null)} />}
      <ConfirmDialog open={!!toDelete} onClose={() => setToDelete(null)} danger loading={remove.isPending} onConfirm={() => toDelete && remove.mutate(toDelete.id)} />
    </Card>
  );
}
