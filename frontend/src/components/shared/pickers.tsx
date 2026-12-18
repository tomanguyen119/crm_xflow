import { useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { api, type Paged } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { normalizePaged } from '@/lib/hooks';
import { P } from '@/lib/permissions';
import { Select } from '@/components/ui/form';
import type { Customer, Opportunity, Product, ProductModule, UserLite, Contact } from '@/types/models';
import { RemoteSelect } from './RemoteSelect';

/** Active staff users (needs users.view). Users without that permission can only pick themselves. */
export function useUsers() {
  const { can } = useAuth();
  return useQuery({
    queryKey: ['users', 'all-active'],
    queryFn: () => api.get<Paged<UserLite> | UserLite[]>('users', { page: 1, pageSize: 200, isActive: true }).then((d) => normalizePaged(d).items),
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
