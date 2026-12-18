import { useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { api, type Paged } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { normalizePaged } from '@/lib/hooks';
import { P } from '@/lib/permissions';
import { Select } from '@/components/ui/form';
import { formatMoney } from '@/lib/format';
import { enumLabel } from '@/lib/i18n-helpers';
import type { Customer, Opportunity, Product, ProductModule, UserLite, Contact, Contract, Quotation, Lead, Payment, Task } from '@/types/models';
import type { ProjectDetail, ProjectListItem } from '@/types/delivery';
import { EntityPicker } from './EntityPicker';
import { RemoteSelect } from './RemoteSelect';

/** Active staff users, customer portal accounts excluded (needs users.view). Users without that permission can only pick themselves. */
export function useUsers() {
  const { can } = useAuth();
  return useQuery({
    queryKey: ['users', 'all-active', 'STAFF'],
    // userType=STAFF: customer portal accounts are never owners/assignees.
    queryFn: () => api.get<Paged<UserLite> | UserLite[]>('users', { page: 1, pageSize: 200, isActive: true, userType: 'STAFF' }).then((d) => normalizePaged(d).items),
    enabled: can(P.UsersView),
    staleTime: 5 * 60_000,
  });
}

export function UserSelect({ value, onChange, placeholder, disabled, allowEmpty = true, invalid, id }: { value: number | null | undefined; onChange: (v: number | null) => void; placeholder?: string; disabled?: boolean; allowEmpty?: boolean; invalid?: boolean; id?: string }) {
  const { t } = useTranslation();
  const { user } = useAuth();
  const users = useUsers();
  const options: UserLite[] = users.data ?? (user ? [{ id: user.id, fullName: user.fullName }] : []);
  const hasValue = value && !options.some((o) => o.id === value);
  return (
    <Select id={id} value={value ?? ''} disabled={disabled} invalid={invalid} onChange={(e) => onChange(e.target.value ? Number(e.target.value) : null)}>
      {allowEmpty && <option value="">{placeholder ?? t('common.unassigned')}</option>}
      {hasValue && <option value={value!}>#{value}</option>}
      {options.map((u) => (
        <option key={u.id} value={u.id}>{u.fullName}</option>
      ))}
    </Select>
  );
}

/** Label of a user id using the cached user list. */
export function useUserName() {
  const users = useUsers();
  return (id: number | null | undefined, fallback?: string | null) => {
    if (fallback) return fallback;
    if (!id) return '—';
    return users.data?.find((u) => u.id === id)?.fullName ?? `#${id}`;
  };
}

export function CustomerSelect(props: { value: number | null | undefined; onChange: (id: number | null, c: Customer | null) => void; initialLabel?: string | null; disabled?: boolean; invalid?: boolean; id?: string }) {
  return <RemoteSelect<Customer> path="customers" getLabel={(c) => (c.code ? `${c.code} · ${c.name}` : c.name)} {...props} />;
}

export function OpportunitySelect(props: { value: number | null | undefined; onChange: (id: number | null, o: Opportunity | null) => void; customerId?: number | null; initialLabel?: string | null; disabled?: boolean; id?: string }) {
  const { customerId, ...rest } = props;
  return <RemoteSelect<Opportunity> path="opportunities" extraQuery={customerId ? { customerId } : undefined} getLabel={(o) => (o.code ? `${o.code} · ${o.name}` : o.name)} {...rest} />;
}

export function ContactSelect(props: { value: number | null | undefined; onChange: (id: number | null) => void; customerId?: number | null; disabled?: boolean; id?: string }) {
  const { customerId, onChange, ...rest } = props;
  return <RemoteSelect<Contact> path="contacts" lookupById={false} extraQuery={customerId ? { customerId } : undefined} getLabel={(c) => c.fullName} onChange={(id) => onChange(id)} {...rest} />;
}

export function useProducts() {
  return useQuery({
    queryKey: ['products', 'all'],
    queryFn: () => api.get<Paged<Product> | Product[]>('products', { page: 1, pageSize: 200 }).then((d) => normalizePaged(d).items),
    staleTime: 5 * 60_000,
  });
}

export function ProductSelect({ value, onChange, disabled, id, productLine }: { value: number | null | undefined; onChange: (id: number | null) => void; disabled?: boolean; id?: string; productLine?: string | null }) {
  const { t } = useTranslation();
  const products = useProducts();
  const items = (products.data ?? []).filter((p) => !productLine || p.productLine === productLine);
  return (
    <Select id={id} value={value ?? ''} disabled={disabled} onChange={(e) => onChange(e.target.value ? Number(e.target.value) : null)}>
      <option value="">{t('common.select')}</option>
      {items.map((p) => (
        <option key={p.id} value={p.id}>{p.name}</option>
      ))}
    </Select>
  );
}

export function useProductModules(productId: number | null | undefined) {
  return useQuery({
    queryKey: ['products', productId, 'detail'],
    queryFn: () => api.get<Product>(`products/${productId}`),
    enabled: !!productId,
    staleTime: 5 * 60_000,
    select: (p): ProductModule[] => p.modules ?? [],
  });
}

export function ModuleSelect({ productId, value, onChange, disabled }: { productId: number | null | undefined; value: number | null | undefined; onChange: (id: number | null) => void; disabled?: boolean }) {
  const { t } = useTranslation();
  const mods = useProductModules(productId);
  return (
    <Select value={value ?? ''} disabled={disabled || !productId} onChange={(e) => onChange(e.target.value ? Number(e.target.value) : null)}>
      <option value="">{t('common.select')}</option>
      {(mods.data ?? []).map((m) => (
        <option key={m.id} value={m.id}>{m.name}</option>
      ))}
    </Select>
  );
}

interface PickerBase { value: number | null | undefined; initialLabel?: string | null; disabled?: boolean; invalid?: boolean; id?: string; placeholder?: string }

const join = (...parts: (string | null | undefined)[]) => parts.filter(Boolean).join(' · ');

export const contractLabel = (c: Pick<Contract, 'code' | 'contractNumber' | 'title'>) => join(c.code ?? c.contractNumber, c.title);
export const quotationLabel = (q: Pick<Quotation, 'code' | 'versionNo' | 'title'>) => join(q.code ? `${q.code} v${q.versionNo}` : null, q.title);
export const projectLabel = (p: Pick<ProjectListItem, 'code' | 'name'>) => join(p.code, p.name);

/** Contract search (code, title, customer). */
export function ContractPicker({ onChange, customerId, ...rest }: PickerBase & { onChange: (id: number | null, c: Contract | null) => void; customerId?: number | null }) {
  return <EntityPicker<Contract> path="contracts" onChange={onChange} extraQuery={customerId ? { customerId } : undefined} getLabel={contractLabel}
    getDescription={(c) => join(c.customerName, c.status ? enumLabel('contractStatus', c.status) : null)} {...rest} />;
}

/** Quotation search, optionally limited to one customer and/or status. */
export function QuotationPicker({ onChange, customerId, status, ...rest }: PickerBase & { onChange: (id: number | null, q: Quotation | null) => void; customerId?: number | null; status?: string }) {
  const extra = { ...(customerId ? { customerId } : {}), ...(status ? { status } : {}) };
  return <EntityPicker<Quotation> path="quotations" onChange={onChange} extraQuery={Object.keys(extra).length ? extra : undefined} getLabel={quotationLabel}
    getDescription={(q) => join(q.customerName, formatMoney(q.totalAmount, q.currency), q.status)} {...rest} />;
}

/** Project search; an existing id is resolved through GET projects/{id} (which returns the project detail envelope). */
export function ProjectPicker({ onChange, customerId, ...rest }: PickerBase & { onChange: (id: number | null, p: ProjectListItem | null) => void; customerId?: number | null }) {
  return <EntityPicker<ProjectListItem> path="projects" onChange={onChange} extraQuery={customerId ? { customerId } : undefined} getLabel={projectLabel}
    getDescription={(p) => p.customerName} lookup={(id) => api.get<ProjectDetail>(`projects/${id}`).then((d) => projectLabel(d.project))} {...rest} />;
}

/** Async user search (needs users.view); staff only unless another userType is given. */
export function UserPicker({ onChange, userType = 'STAFF', ...rest }: PickerBase & { onChange: (id: number | null, u: UserLite | null) => void; userType?: 'STAFF' | 'CUSTOMER' | null }) {
  return <EntityPicker<UserLite> path="users" onChange={onChange} extraQuery={{ isActive: true, userType: userType ?? undefined }} getLabel={(u) => u.fullName} getDescription={(u) => u.email} {...rest} />;
}

type AnyRecord = Lead & Customer & Contact & Opportunity & Quotation & Contract & Payment & Task;
const RECORDS: Record<string, { path: string; label: (x: AnyRecord) => string; desc?: (x: AnyRecord) => string }> = {
  LEAD: { path: 'leads', label: (x) => join(x.code, x.fullName || x.companyName), desc: (x) => join(x.companyName, x.email ?? x.phone) },
  CUSTOMER: { path: 'customers', label: (x) => join(x.code, x.name) },
  CONTACT: { path: 'contacts', label: (x) => x.fullName, desc: (x) => join(x.customerName, x.email ?? x.phone) },
  OPPORTUNITY: { path: 'opportunities', label: (x) => join(x.code, x.name), desc: (x) => x.customerName ?? '' },
  QUOTATION: { path: 'quotations', label: (x) => quotationLabel(x), desc: (x) => x.customerName ?? '' },
  CONTRACT: { path: 'contracts', label: (x) => contractLabel(x), desc: (x) => x.customerName ?? '' },
  PAYMENT: { path: 'payments', label: (x) => join(x.code, formatMoney(x.amount, x.currency)), desc: (x) => join(x.contractCode, x.customerName) },
  TASK: { path: 'tasks', label: (x) => x.title },
};

export const hasRecordPicker = (entityType: string | null | undefined) => !!entityType && entityType in RECORDS;

/** Picker for a record of a CRM entity type chosen at runtime (LEAD, CUSTOMER, CONTACT, OPPORTUNITY, QUOTATION, CONTRACT, PAYMENT, TASK). */
export function RecordPicker({ entityType, onChange, ...rest }: PickerBase & { entityType: string; onChange: (id: number | null) => void }) {
  const r = RECORDS[entityType];
  if (!r) return null;
  return <EntityPicker<AnyRecord> key={entityType} path={r.path} onChange={(id) => onChange(id)} getLabel={r.label} getDescription={r.desc} {...rest} />;
}
