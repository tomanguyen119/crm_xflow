import { useEffect, useMemo, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Plus, Save } from 'lucide-react';
import clsx from 'clsx';
import { useTranslation } from 'react-i18next';
import { api, type Paged } from '@/lib/api';
import { DataScopes } from '@/lib/codes';
import { normalizePaged, useApiMutation, useApiQuery } from '@/lib/hooks';
import { useEnumLabel } from '@/lib/i18n-helpers';
import { Button } from '@/components/ui/Button';
import { Card, PageHeader } from '@/components/ui/Card';
import { EnumSelect, Field, Input, Textarea } from '@/components/ui/form';
import { Modal } from '@/components/ui/Modal';
import { Badge } from '@/components/ui/Badge';
import { EmptyState, ErrorState, LoadingState } from '@/components/ui/states';
import { useRoles, type Role } from './UsersPage';

interface Permission { id?: number; code: string; module: string; name: string }

function RoleDialog({ open, onClose, role }: { open: boolean; onClose: () => void; role: Role | null }) {
  const { t } = useTranslation();
  const [v, setV] = useState({ code: '', name: '', description: '', dataScope: 'OWN' });
  useEffect(() => { if (open) setV({ code: role?.code ?? '', name: role?.name ?? '', description: role?.description ?? '', dataScope: role?.dataScope ?? 'OWN' }); }, [open, role]);
  const save = useApiMutation({ fn: () => (role ? api.put(`roles/${role.id}`, { ...v, rowVersion: role.rowVersion }) : api.post('roles', v)), invalidate: [['roles']], onSuccess: onClose });
  return (
    <Modal open={open} onClose={onClose} title={role ? t('roles.edit') : t('roles.create')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button disabled={!v.code.trim() || !v.name.trim()} loading={save.isPending} onClick={() => save.mutate()}>{t('common.save')}</Button></>}>
      <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
        <Field label={t('common.code')} required><Input value={v.code} disabled={!!role} onChange={(e) => setV({ ...v, code: e.target.value.toUpperCase() })} /></Field>
        <Field label={t('common.name')} required><Input value={v.name} onChange={(e) => setV({ ...v, name: e.target.value })} /></Field>
        <Field label={t('roles.dataScope')} className="sm:col-span-2"><EnumSelect group="dataScope" codes={DataScopes} placeholder={false} value={v.dataScope} onChange={(e) => setV({ ...v, dataScope: e.target.value })} /></Field>
        <Field label={t('common.description')} className="sm:col-span-2"><Textarea value={v.description} onChange={(e) => setV({ ...v, description: e.target.value })} /></Field>
      </div>
    </Modal>
  );
}

export default function RolesPage() {
  const { t } = useTranslation();
  const label = useEnumLabel();
  const roles = useRoles();
  const perms = useQuery({ queryKey: ['permissions'], queryFn: () => api.get<Paged<Permission> | Permission[]>('permissions').then((d) => normalizePaged(d).items) });
  const [roleId, setRoleId] = useState<number | null>(null);
  const [editing, setEditing] = useState<Role | null | 'new'>(null);
  const role = useApiQuery<Role>(['roles', roleId], roleId ? `roles/${roleId}` : null);
  const [checked, setChecked] = useState<Set<string>>(new Set());
  useEffect(() => { if (role.data) setChecked(new Set(role.data.permissionCodes ?? [])); }, [role.data]);
  useEffect(() => { if (!roleId && roles.data?.length) setRoleId(roles.data[0].id); }, [roles.data, roleId]);
  const save = useApiMutation({ fn: () => api.put(`roles/${roleId}/permissions`, { permissionCodes: [...checked], rowVersion: role.data?.rowVersion }), invalidate: [['roles']], success: t('roles.permissionsSaved') });
  const modules = useMemo(() => {
    const m = new Map<string, Permission[]>();
    for (const p of perms.data ?? []) m.set(p.module, [...(m.get(p.module) ?? []), p]);
    return [...m.entries()];
  }, [perms.data]);
  const toggle = (code: string, on: boolean) => setChecked((s) => { const n = new Set(s); if (on) n.add(code); else n.delete(code); return n; });
  return (
    <div>
      <PageHeader title={t('roles.title')} actions={<Button icon={<Plus className="h-4 w-4" />} onClick={() => setEditing('new')}>{t('roles.create')}</Button>} />
      <div className="grid grid-cols-1 gap-4 lg:grid-cols-[280px_1fr]">
        <Card bodyClassName="p-2">
          {roles.isLoading ? <LoadingState /> : roles.error ? <ErrorState error={roles.error} /> : (
            <ul className="space-y-0.5">
              {(roles.data ?? []).map((r) => (
                <li key={r.id}>
                  <button type="button" onClick={() => setRoleId(r.id)} className={clsx('w-full rounded-md px-3 py-2 text-left text-sm', roleId === r.id ? 'bg-brand-50 text-brand-800' : 'hover:bg-slate-50')}>
                    <div className="flex items-center justify-between gap-2"><span className="font-medium">{r.name}</span>{r.isSystem && <Badge tone="info">{t('roles.isSystem')}</Badge>}</div>
                    <div className="text-xs text-slate-500">{r.code} · {label('dataScope', r.dataScope)}</div>
                  </button>
                </li>
              ))}
            </ul>
          )}
        </Card>
        <Card title={role.data ? `${t('roles.matrix')} — ${role.data.name}` : t('roles.matrix')}
          actions={role.data && <><Button size="sm" variant="secondary" onClick={() => setEditing(role.data!)}>{t('common.edit')}</Button><Button size="sm" icon={<Save className="h-4 w-4" />} loading={save.isPending} onClick={() => save.mutate()}>{t('roles.savePermissions')}</Button></>}>
          {!roleId ? <EmptyState message={t('roles.selectRole')} /> : role.isLoading || perms.isLoading ? <LoadingState /> : perms.error ? <ErrorState error={perms.error} /> : (
            <div className="grid grid-cols-1 gap-4 md:grid-cols-2 xl:grid-cols-3" data-testid="permission-matrix">
              {modules.map(([mod, ps]) => {
                const all = ps.every((p) => checked.has(p.code));
                return (
                  <div key={mod} className="rounded-lg border border-slate-200 p-3">
                    <label className="mb-2 flex items-center gap-2 text-sm font-semibold capitalize text-slate-800">
                      <input type="checkbox" className="h-4 w-4 rounded border-slate-300 text-brand-700" checked={all} onChange={(e) => ps.forEach((p) => toggle(p.code, e.target.checked))} />{mod}
                    </label>
                    <ul className="space-y-1">
                      {ps.map((p) => (
                        <li key={p.code}><label className="flex items-start gap-2 text-sm text-slate-700"><input type="checkbox" className="mt-0.5 h-4 w-4 rounded border-slate-300 text-brand-700" checked={checked.has(p.code)} onChange={(e) => toggle(p.code, e.target.checked)} /><span>{p.name}<span className="block font-mono text-[10px] text-slate-400">{p.code}</span></span></label></li>
                      ))}
                    </ul>
                  </div>
                );
              })}
            </div>
          )}
        </Card>
      </div>
      <RoleDialog open={editing !== null} onClose={() => setEditing(null)} role={editing === 'new' ? null : editing} />
    </div>
  );
}
