import { useEffect, useState } from 'react';
import { Pencil, Plus, Trash2 } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { useApiMutation } from '@/lib/hooks';
import { P } from '@/lib/permissions';
import { Button } from '@/components/ui/Button';
import { Card, PageHeader } from '@/components/ui/Card';
import { DataTable } from '@/components/ui/DataTable';
import { Field, Input, Select } from '@/components/ui/form';
import { ConfirmDialog, Modal } from '@/components/ui/Modal';
import { UserSelect, useUserName } from '@/components/shared/pickers';
import { useDepartments, type Department } from './UsersPage';

export default function DepartmentsPage() {
  const { t } = useTranslation();
  const { can } = useAuth();
  const userName = useUserName();
  const q = useDepartments();
  const [editing, setEditing] = useState<Department | null | 'new'>(null);
  const [toDelete, setToDelete] = useState<Department | null>(null);
  const [v, setV] = useState({ code: '', name: '', parentId: '', managerUserId: null as number | null });
  const current = editing === 'new' ? null : editing;
  useEffect(() => { if (editing !== null) setV({ code: current?.code ?? '', name: current?.name ?? '', parentId: current?.parentId ? String(current.parentId) : '', managerUserId: current?.managerUserId ?? null }); }, [editing]); // eslint-disable-line react-hooks/exhaustive-deps
  const save = useApiMutation({
    fn: () => {
      const body = { code: v.code.trim(), name: v.name.trim(), parentId: v.parentId ? Number(v.parentId) : null, managerUserId: v.managerUserId, rowVersion: current?.rowVersion };
      return current ? api.put(`departments/${current.id}`, body) : api.post('departments', body);
    },
    invalidate: [['departments']],
    onSuccess: () => setEditing(null),
  });
  const remove = useApiMutation({ fn: (id: number) => api.del(`departments/${id}`), invalidate: [['departments']], success: t('common.deleted'), onSuccess: () => setToDelete(null) });
  const manage = can(P.UsersManage);
  const name = (id?: number | null) => q.data?.find((d) => d.id === id)?.name ?? '—';
  return (
    <div>
      <PageHeader title={t('departments.title')} actions={manage && <Button icon={<Plus className="h-4 w-4" />} onClick={() => setEditing('new')}>{t('departments.create')}</Button>} />
      <Card bodyClassName="p-0">
        <DataTable<Department> rows={q.data} loading={q.isLoading} error={q.error} onRetry={() => void q.refetch()} columns={[
          { key: 'code', header: t('common.code'), render: (d) => <span className="font-mono text-xs">{d.code}</span> },
          { key: 'name', header: t('common.name') },
          { key: 'parentId', header: t('departments.parent'), render: (d) => name(d.parentId) },
          { key: 'managerUserId', header: t('departments.manager'), render: (d) => userName(d.managerUserId) },
          { key: 'actions', header: '', align: 'right', render: (d) => manage && (
            <div className="flex justify-end gap-1">
              <Button size="sm" variant="ghost" icon={<Pencil className="h-4 w-4" />} onClick={() => setEditing(d)} aria-label={t('common.edit')} />
              <Button size="sm" variant="ghost" icon={<Trash2 className="h-4 w-4 text-red-500" />} onClick={() => setToDelete(d)} aria-label={t('common.delete')} />
            </div>
          ) },
        ]} />
      </Card>
      <Modal open={editing !== null} onClose={() => setEditing(null)} title={current ? t('departments.edit') : t('departments.create')}
        footer={<><Button variant="secondary" onClick={() => setEditing(null)}>{t('common.cancel')}</Button><Button disabled={!v.code.trim() || !v.name.trim()} loading={save.isPending} onClick={() => save.mutate()}>{t('common.save')}</Button></>}>
        <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
          <Field label={t('common.code')} required><Input value={v.code} onChange={(e) => setV({ ...v, code: e.target.value })} /></Field>
          <Field label={t('common.name')} required><Input value={v.name} onChange={(e) => setV({ ...v, name: e.target.value })} /></Field>
          <Field label={t('departments.parent')}><Select value={v.parentId} onChange={(e) => setV({ ...v, parentId: e.target.value })}><option value="">—</option>{(q.data ?? []).filter((d) => d.id !== current?.id).map((d) => <option key={d.id} value={d.id}>{d.name}</option>)}</Select></Field>
          <Field label={t('departments.manager')}><UserSelect value={v.managerUserId} onChange={(x) => setV({ ...v, managerUserId: x })} /></Field>
        </div>
      </Modal>
      <ConfirmDialog open={!!toDelete} onClose={() => setToDelete(null)} danger loading={remove.isPending} onConfirm={() => toDelete && remove.mutate(toDelete.id)} />
    </div>
  );
}
