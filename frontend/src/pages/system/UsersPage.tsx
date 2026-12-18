import { useEffect, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { KeyRound, Pencil, Plus, Power, Shield } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api, type Paged } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { Languages } from '@/lib/codes';
import { formatDateTime } from '@/lib/format';
import { normalizePaged, useApiMutation, useListParams, usePaged } from '@/lib/hooks';
import { P } from '@/lib/permissions';
import { Button } from '@/components/ui/Button';
import { Card, PageHeader } from '@/components/ui/Card';
import { DataTable, Pagination } from '@/components/ui/DataTable';
import { FilterBar, FilterItem } from '@/components/ui/FilterBar';
import { Checkbox, EnumSelect, Field, Input, Select } from '@/components/ui/form';
import { Modal } from '@/components/ui/Modal';
import { Badge, BoolBadge } from '@/components/ui/Badge';

export interface User { id: number; email: string; fullName: string; phone?: string | null; title?: string | null; departmentId?: number | null; departmentName?: string | null; userType?: string; preferredLanguage?: string; isActive: boolean; twoFactorEnabled?: boolean; lastLoginAt?: string | null; roles?: string[]; roleCodes?: string[]; rowVersion?: string }
export interface Role { id: number; code: string; name: string; description?: string | null; isSystem?: boolean; dataScope: string; permissionCodes?: string[]; rowVersion?: string }
export interface Department { id: number; code: string; name: string; parentId?: number | null; managerUserId?: number | null; rowVersion?: string }

export function useRoles() {
  return useQuery({ queryKey: ['roles', 'all'], queryFn: () => api.get<Paged<Role> | Role[]>('roles').then((d) => normalizePaged(d).items) });
}
export function useDepartments() {
  return useQuery({ queryKey: ['departments', 'all'], queryFn: () => api.get<Paged<Department> | Department[]>('departments').then((d) => normalizePaged(d).items) });
}
const strongPassword = (p: string) => p.length >= 8 && /[A-Z]/.test(p) && /[a-z]/.test(p) && /\d/.test(p);

function UserDialog({ open, onClose, user }: { open: boolean; onClose: () => void; user: User | null }) {
  const { t } = useTranslation();
  const depts = useDepartments();
  const roles = useRoles();
  const [v, setV] = useState({ email: '', fullName: '', phone: '', title: '', departmentId: '', preferredLanguage: 'vi', password: '', roleCodes: [] as string[] });
  const [touched, setTouched] = useState(false);
  useEffect(() => {
    if (open) { setTouched(false); setV({ email: user?.email ?? '', fullName: user?.fullName ?? '', phone: user?.phone ?? '', title: user?.title ?? '', departmentId: user?.departmentId ? String(user.departmentId) : '', preferredLanguage: user?.preferredLanguage ?? 'vi', password: '', roleCodes: user?.roleCodes ?? user?.roles ?? [] }); }
  }, [open, user]);
  const save = useApiMutation({
    fn: () => {
      const body = { email: v.email.trim(), fullName: v.fullName.trim(), phone: v.phone || null, title: v.title || null, departmentId: v.departmentId ? Number(v.departmentId) : null, preferredLanguage: v.preferredLanguage, rowVersion: user?.rowVersion };
      return user ? api.put(`users/${user.id}`, body) : api.post('users', { ...body, password: v.password, roleCodes: v.roleCodes, userType: 'STAFF' });
    },
    invalidate: [['users']],
    onSuccess: onClose,
  });
  const emailOk = /^\S+@\S+\.\S+$/.test(v.email);
  const invalid = !emailOk || !v.fullName.trim() || (!user && !strongPassword(v.password));
  return (
    <Modal open={open} onClose={onClose} title={user ? t('users.edit') : t('users.create')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button loading={save.isPending} onClick={() => { setTouched(true); if (!invalid) save.mutate(); }}>{t('common.save')}</Button></>}>
      <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
        <Field label={t('users.fullName')} required error={touched && !v.fullName.trim() ? t('validation.required') : undefined}><Input value={v.fullName} onChange={(e) => setV({ ...v, fullName: e.target.value })} /></Field>
        <Field label={t('users.email')} required error={touched && !emailOk ? t('validation.email') : undefined}><Input type="email" value={v.email} onChange={(e) => setV({ ...v, email: e.target.value })} /></Field>
        <Field label={t('users.phone')}><Input value={v.phone} onChange={(e) => setV({ ...v, phone: e.target.value })} /></Field>
        <Field label={t('users.title2')}><Input value={v.title} onChange={(e) => setV({ ...v, title: e.target.value })} /></Field>
        <Field label={t('users.department')}>
          <Select value={v.departmentId} onChange={(e) => setV({ ...v, departmentId: e.target.value })}><option value="">{t('common.select')}</option>{(depts.data ?? []).map((d) => <option key={d.id} value={d.id}>{d.name}</option>)}</Select>
        </Field>
        <Field label={t('users.language')}><EnumSelect group="language" codes={Languages} placeholder={false} value={v.preferredLanguage} onChange={(e) => setV({ ...v, preferredLanguage: e.target.value })} /></Field>
        {!user && (
          <>
            <Field label={t('users.password')} required className="sm:col-span-2" error={touched && !strongPassword(v.password) ? t('validation.minLength', { min: 8 }) : undefined}><Input type="password" autoComplete="new-password" value={v.password} onChange={(e) => setV({ ...v, password: e.target.value })} /></Field>
            <Field label={t('users.roles')} className="sm:col-span-2">
              <div className="grid grid-cols-2 gap-1">{(roles.data ?? []).map((r) => <Checkbox key={r.code} label={r.name} checked={v.roleCodes.includes(r.code)} onChange={(e) => setV({ ...v, roleCodes: e.target.checked ? [...v.roleCodes, r.code] : v.roleCodes.filter((x) => x !== r.code) })} />)}</div>
            </Field>
          </>
        )}
      </div>
    </Modal>
  );
}

function RolesDialog({ user, onClose }: { user: User | null; onClose: () => void }) {
  const { t } = useTranslation();
  const roles = useRoles();
  const [codes, setCodes] = useState<string[]>([]);
  useEffect(() => { if (user) setCodes(user.roleCodes ?? user.roles ?? []); }, [user]);
  const save = useApiMutation({ fn: () => api.put(`users/${user!.id}/roles`, { roleCodes: codes }), invalidate: [['users']], success: t('users.rolesSaved'), onSuccess: onClose });
  return (
    <Modal open={!!user} onClose={onClose} title={`${t('users.setRoles')} — ${user?.fullName ?? ''}`}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button loading={save.isPending} onClick={() => save.mutate()}>{t('common.save')}</Button></>}>
      <div className="grid grid-cols-1 gap-1.5 sm:grid-cols-2">
        {(roles.data ?? []).map((r) => <Checkbox key={r.code} label={<span>{r.name} <span className="text-xs text-slate-400">{r.code}</span></span>} checked={codes.includes(r.code)} onChange={(e) => setCodes(e.target.checked ? [...codes, r.code] : codes.filter((x) => x !== r.code))} />)}
      </div>
    </Modal>
  );
}

function ResetPasswordDialog({ user, onClose }: { user: User | null; onClose: () => void }) {
  const { t } = useTranslation();
  const [pw, setPw] = useState('');
  const [touched, setTouched] = useState(false);
  useEffect(() => { setPw(''); setTouched(false); }, [user]);
  const save = useApiMutation({ fn: () => api.post(`users/${user!.id}/reset-password`, { newPassword: pw }), success: t('users.passwordReset'), onSuccess: onClose });
  return (
    <Modal open={!!user} onClose={onClose} size="sm" title={`${t('users.resetPassword')} — ${user?.fullName ?? ''}`}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button loading={save.isPending} onClick={() => { setTouched(true); if (strongPassword(pw)) save.mutate(); }}>{t('common.save')}</Button></>}>
      <Field label={t('users.newPassword')} required error={touched && !strongPassword(pw) ? t('validation.minLength', { min: 8 }) : undefined}><Input type="password" autoComplete="new-password" value={pw} onChange={(e) => setPw(e.target.value)} /></Field>
    </Modal>
  );
}

export default function UsersPage() {
  const { t } = useTranslation();
  const { can } = useAuth();
  const roles = useRoles();
  const depts = useDepartments();
  const lp = useListParams();
  const list = usePaged<User>('users', lp.query);
  const [editing, setEditing] = useState<User | null | 'new'>(null);
  const [rolesFor, setRolesFor] = useState<User | null>(null);
  const [pwFor, setPwFor] = useState<User | null>(null);
  const active = useApiMutation({ fn: (u: User) => api.put(`users/${u.id}/active`, { isActive: !u.isActive }), invalidate: [['users']] });
  const manage = can(P.UsersManage);
  const f = lp.params.filters;
  return (
    <div>
      <PageHeader title={t('users.title')} actions={manage && <Button icon={<Plus className="h-4 w-4" />} onClick={() => setEditing('new')}>{t('users.create')}</Button>} />
      <Card bodyClassName="p-0">
        <FilterBar search={lp.params.search} onSearch={lp.setSearch} onReset={lp.reset}>
          <FilterItem label={t('users.roles')}><Select value={f.roleCode ?? ''} onChange={(e) => lp.setFilter('roleCode', e.target.value)}><option value="">{t('common.all')}</option>{(roles.data ?? []).map((r) => <option key={r.code} value={r.code}>{r.name}</option>)}</Select></FilterItem>
          <FilterItem label={t('users.department')}><Select value={f.departmentId ?? ''} onChange={(e) => lp.setFilter('departmentId', e.target.value)}><option value="">{t('common.all')}</option>{(depts.data ?? []).map((d) => <option key={d.id} value={d.id}>{d.name}</option>)}</Select></FilterItem>
          <FilterItem label={t('common.status')}><Select value={f.isActive ?? ''} onChange={(e) => lp.setFilter('isActive', e.target.value)}><option value="">{t('common.all')}</option><option value="true">{t('common.active')}</option><option value="false">{t('common.inactive')}</option></Select></FilterItem>
        </FilterBar>
        <DataTable<User> rows={list.data?.items} loading={list.isLoading} fetching={list.isFetching} error={list.error} onRetry={() => void list.refetch()} columns={[
          { key: 'fullName', header: t('users.fullName'), render: (u) => <div><div className="font-medium">{u.fullName}</div><div className="text-xs text-slate-500">{u.email}</div></div> },
          { key: 'title', header: t('users.title2') },
          { key: 'department', header: t('users.department'), render: (u) => u.departmentName ?? depts.data?.find((d) => d.id === u.departmentId)?.name ?? '—' },
          { key: 'roles', header: t('users.roles'), render: (u) => <div className="flex flex-wrap gap-1">{(u.roleCodes ?? u.roles ?? []).map((r) => <Badge key={r} tone="brand">{roles.data?.find((x) => x.code === r)?.name ?? r}</Badge>)}</div> },
          { key: 'twoFactorEnabled', header: t('users.twoFactor'), render: (u) => <BoolBadge value={u.twoFactorEnabled} yes={t('common.enabled')} no={t('common.disabled')} /> },
          { key: 'lastLoginAt', header: t('users.lastLogin'), render: (u) => formatDateTime(u.lastLoginAt) },
          { key: 'isActive', header: t('common.status'), render: (u) => <BoolBadge value={u.isActive} yes={t('common.active')} no={t('common.inactive')} /> },
          { key: 'actions', header: '', align: 'right', render: (u) => manage && (
            <div className="flex justify-end gap-1">
              <Button size="sm" variant="ghost" icon={<Pencil className="h-4 w-4" />} title={t('common.edit')} onClick={() => setEditing(u)} />
              <Button size="sm" variant="ghost" icon={<Shield className="h-4 w-4" />} title={t('users.setRoles')} onClick={() => setRolesFor(u)} />
              <Button size="sm" variant="ghost" icon={<KeyRound className="h-4 w-4" />} title={t('users.resetPassword')} onClick={() => setPwFor(u)} />
              <Button size="sm" variant="ghost" icon={<Power className={u.isActive ? 'h-4 w-4 text-red-500' : 'h-4 w-4 text-accent-600'} />} title={u.isActive ? t('users.deactivate') : t('users.activate')} onClick={() => active.mutate(u)} />
            </div>
          ) },
        ]} />
        {list.data && <Pagination page={lp.params.page} pageSize={lp.params.pageSize} total={list.data.total} onPage={lp.setPage} onPageSize={lp.setPageSize} />}
      </Card>
      <UserDialog open={editing !== null} onClose={() => setEditing(null)} user={editing === 'new' ? null : editing} />
      <RolesDialog user={rolesFor} onClose={() => setRolesFor(null)} />
      <ResetPasswordDialog user={pwFor} onClose={() => setPwFor(null)} />
    </div>
  );
}
