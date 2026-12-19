import { useMemo, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Folder, FolderOpen, FolderPlus, Lock, Pencil, Trash2 } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { ProjectRoles } from '@/lib/codes';
import { useApiMutation } from '@/lib/hooks';
import { useEnumLabel } from '@/lib/i18n-helpers';
import type { ProjectDetail } from '@/types/delivery';
import type { ProjectDocument, ProjectFolder } from '@/types/projectDocuments';
import { Badge } from '@/components/ui/Badge';
import { Button } from '@/components/ui/Button';
import { Checkbox, Field, Input, Select } from '@/components/ui/form';
import { ConfirmDialog, Modal } from '@/components/ui/Modal';

/** Deepest folder level (ProjectDocumentService.MaxFolderDepth / CK_ProjectDocumentFolders_Depth). */
export const MaxFolderDepth = 3;

export interface FolderNode extends ProjectFolder { children: FolderNode[] }

/** Builds the folder tree (siblings by sort order, then name). */
export function buildFolderTree(folders: ProjectFolder[]): FolderNode[] {
  const nodes = new Map<number, FolderNode>(folders.map((f) => [f.id, { ...f, children: [] }]));
  const roots: FolderNode[] = [];
  for (const n of nodes.values()) (n.parentId != null && nodes.has(n.parentId) ? nodes.get(n.parentId)!.children : roots).push(n);
  const sort = (list: FolderNode[]) => { list.sort((a, b) => a.sortOrder - b.sortOrder || a.name.localeCompare(b.name)); list.forEach((n) => sort(n.children)); };
  sort(roots);
  return roots;
}

/** Ids of a folder and all folders below it (documents of sub-folders are shown when a folder is selected). */
export function folderAndDescendants(folders: ProjectFolder[], id: number): Set<number> {
  const result = new Set<number>([id]);
  let grew = true;
  while (grew) {
    grew = false;
    for (const f of folders) if (f.parentId != null && result.has(f.parentId) && !result.has(f.id)) { result.add(f.id); grew = true; }
  }
  return result;
}

/** Folder path "A / B / C" for selects. */
export function folderPath(folders: ProjectFolder[], id: number): string {
  const byId = new Map(folders.map((f) => [f.id, f]));
  const parts: string[] = [];
  for (let f = byId.get(id); f; f = f.parentId != null ? byId.get(f.parentId) : undefined) parts.unshift(f.name);
  return parts.join(' / ');
}

export function useProjectFolders(projectId: number) {
  return useQuery({ queryKey: ['projects', projectId, 'document-folders'], queryFn: () => api.get<ProjectFolder[]>(`projects/${projectId}/document-folders`) });
}

/** Folder select used by the upload / classify dialog. */
export function FolderSelect({ folders, value, onChange, id, maxDepth = MaxFolderDepth, exclude }: {
  folders: ProjectFolder[]; value: number | null; onChange: (id: number | null) => void; id?: string; maxDepth?: number; exclude?: Set<number>;
}) {
  const { t } = useTranslation();
  const options = useMemo(() => folders.filter((f) => f.depth <= maxDepth && !exclude?.has(f.id))
    .map((f) => ({ id: f.id, label: folderPath(folders, f.id) })).sort((a, b) => a.label.localeCompare(b.label)), [folders, maxDepth, exclude]);
  return (
    <Select id={id} value={value ?? ''} onChange={(e) => onChange(e.target.value ? Number(e.target.value) : null)}>
      <option value="">{t('deliveryX.folders.none')}</option>
      {options.map((o) => <option key={o.id} value={o.id}>{o.label}</option>)}
    </Select>
  );
}

function FolderDialog({ projectId, folders, folder, parentId, onClose }: {
  projectId: number; folders: ProjectFolder[]; folder?: ProjectFolder | null; parentId?: number | null; onClose: () => void;
}) {
  const { t } = useTranslation();
  const [name, setName] = useState(folder?.name ?? '');
  const [parent, setParent] = useState<number | null>(folder ? folder.parentId ?? null : parentId ?? null);
  const [sortOrder, setSortOrder] = useState(String(folder?.sortOrder ?? 0));
  const exclude = useMemo(() => (folder ? folderAndDescendants(folders, folder.id) : undefined), [folders, folder]);
  const save = useApiMutation({
    fn: () => {
      const body = { name: name.trim(), parentId: parent, sortOrder: Number(sortOrder) || 0 };
      return folder ? api.put(`projects/${projectId}/document-folders/${folder.id}`, body) : api.post(`projects/${projectId}/document-folders`, body);
    },
    invalidate: [['projects', projectId, 'document-folders'], ['projects', projectId, 'documents']],
    onSuccess: onClose,
  });
  return (
    <Modal open onClose={onClose} size="sm" title={folder ? t('deliveryX.folders.rename') : t('deliveryX.folders.create')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button disabled={!name.trim()} loading={save.isPending} onClick={() => save.mutate()}>{t('common.save')}</Button></>}>
      <div className="space-y-3">
        <Field label={t('deliveryX.folders.name')} required htmlFor="folder-name"><Input id="folder-name" maxLength={200} value={name} onChange={(e) => setName(e.target.value)} /></Field>
        <Field label={t('deliveryX.folders.parent')} htmlFor="folder-parent" hint={t('deliveryX.folders.depthHint', { max: MaxFolderDepth })}>
          <FolderSelect id="folder-parent" folders={folders} value={parent} onChange={setParent} maxDepth={MaxFolderDepth - 1} exclude={exclude} />
        </Field>
        <Field label={t('deliveryX.folders.sortOrder')} htmlFor="folder-sort"><Input id="folder-sort" type="number" value={sortOrder} onChange={(e) => setSortOrder(e.target.value)} /></Field>
      </div>
    </Modal>
  );
}

/**
 * Folder tree of the project's documents (at most 3 levels). Selecting a folder filters the documents to it and its sub-folders;
 * project managers create, rename, move and delete (empty) folders.
 */
export function DocumentFolderTree({ projectId, folders, selected, onSelect, canManage }: {
  projectId: number; folders: ProjectFolder[]; selected: number | null; onSelect: (id: number | null) => void; canManage: boolean;
}) {
  const { t } = useTranslation();
  const tree = useMemo(() => buildFolderTree(folders), [folders]);
  const [dialog, setDialog] = useState<{ folder?: ProjectFolder; parentId?: number | null } | null>(null);
  const [toDelete, setToDelete] = useState<ProjectFolder | null>(null);
  const remove = useApiMutation({
    fn: (id: number) => api.del(`projects/${projectId}/document-folders/${id}`),
    invalidate: [['projects', projectId, 'document-folders']],
    success: t('common.deleted'),
    onSuccess: (_, id) => { setToDelete(null); if (selected === id) onSelect(null); },
  });
  const item = (n: FolderNode) => (
    <li key={n.id}>
      <div className={`group flex items-center gap-1 rounded px-1.5 py-1 text-sm ${selected === n.id ? 'bg-brand-50 text-brand-800' : 'text-slate-700 hover:bg-slate-50'}`}>
        <button type="button" className="flex min-w-0 flex-1 items-center gap-1.5 text-left" onClick={() => onSelect(n.id)} data-folder-id={n.id}>
          {selected === n.id ? <FolderOpen className="h-4 w-4 shrink-0 text-amber-500" /> : <Folder className="h-4 w-4 shrink-0 text-amber-400" />}
          <span className="truncate">{n.name}</span>
          <span className="text-xs text-slate-400">{n.documentCount}</span>
        </button>
        {canManage && (
          <span className="hidden gap-0.5 group-hover:flex">
            {n.depth < MaxFolderDepth && <button type="button" className="rounded p-0.5 hover:bg-slate-200" aria-label={t('deliveryX.folders.addSub')} title={t('deliveryX.folders.addSub')} onClick={() => setDialog({ parentId: n.id })}><FolderPlus className="h-3.5 w-3.5" /></button>}
            <button type="button" className="rounded p-0.5 hover:bg-slate-200" aria-label={t('deliveryX.folders.rename')} title={t('deliveryX.folders.rename')} onClick={() => setDialog({ folder: n })}><Pencil className="h-3.5 w-3.5" /></button>
            <button type="button" className="rounded p-0.5 hover:bg-slate-200" aria-label={t('common.delete')} title={t('common.delete')} onClick={() => setToDelete(n)}><Trash2 className="h-3.5 w-3.5 text-red-500" /></button>
          </span>
        )}
      </div>
      {n.children.length > 0 && <ul className="ml-3 border-l border-slate-100 pl-1">{n.children.map(item)}</ul>}
    </li>
  );
  return (
    <nav aria-label={t('deliveryX.folders.title')} className="text-sm">
      <div className="mb-1 flex items-center justify-between">
        <span className="text-xs font-semibold uppercase tracking-wide text-slate-500">{t('deliveryX.folders.title')}</span>
        {canManage && <Button size="sm" variant="ghost" icon={<FolderPlus className="h-4 w-4" />} aria-label={t('deliveryX.folders.create')} title={t('deliveryX.folders.create')} onClick={() => setDialog({ parentId: null })} />}
      </div>
      <button type="button" className={`mb-1 w-full rounded px-1.5 py-1 text-left ${selected == null ? 'bg-brand-50 text-brand-800' : 'text-slate-700 hover:bg-slate-50'}`} onClick={() => onSelect(null)}>
        {t('deliveryX.folders.all')}
      </button>
      {tree.length === 0 ? <p className="px-1.5 text-xs text-slate-400">{t('deliveryX.folders.empty')}</p> : <ul>{tree.map(item)}</ul>}
      {dialog && <FolderDialog projectId={projectId} folders={folders} folder={dialog.folder} parentId={dialog.parentId} onClose={() => setDialog(null)} />}
      <ConfirmDialog open={!!toDelete} onClose={() => setToDelete(null)} danger loading={remove.isPending}
        message={toDelete ? t('deliveryX.folders.deleteConfirm', { name: toDelete.name }) : undefined} onConfirm={() => toDelete && remove.mutate(toDelete.id)} />
    </nav>
  );
}

/** Lock badge of a document restricted to some project roles / members. */
export function RestrictedBadge({ doc }: { doc: ProjectDocument }) {
  const { t } = useTranslation();
  if (!doc.isRestricted) return null;
  return <span title={t('deliveryX.access.restrictedHint')}><Badge tone="warning"><Lock className="mr-1 inline h-3 w-3" />{t('deliveryX.access.restricted')}</Badge></span>;
}

/**
 * Who of the project team may see an internal document: everyone (default) or only the chosen project roles and members (the PM and
 * project administrators always can). Customer visibility is still controlled by the sharing switch.
 */
export function DocumentAccessDialog({ projectId, doc, onClose }: { projectId: number; doc: ProjectDocument; onClose: () => void }) {
  const { t } = useTranslation();
  const label = useEnumLabel();
  const detail = useQuery({ queryKey: ['projects', projectId], queryFn: () => api.get<ProjectDetail>(`projects/${projectId}`) });
  const [roles, setRoles] = useState<string[]>(doc.accessRoles ?? []);
  const [users, setUsers] = useState<number[]>(doc.accessUserIds ?? []);
  const members = (detail.data?.members ?? []).filter((m) => m.projectRole !== 'CUSTOMER' && m.projectRole !== 'PM');
  const toggle = <T,>(list: T[], v: T, on: boolean) => (on ? [...list, v] : list.filter((x) => x !== v));
  const save = useApiMutation({
    fn: (body: { roles: string[]; userIds: number[] }) => api.put(`projects/${projectId}/documents/${doc.fileId}/access`, body),
    invalidate: [['projects', projectId, 'documents']],
    success: t('deliveryX.access.saved'),
    onSuccess: onClose,
  });
  return (
    <Modal open onClose={onClose} title={`${t('deliveryX.access.title')} — ${doc.title || doc.fileName}`}
      footer={(
        <>
          <Button variant="secondary" className="mr-auto" disabled={save.isPending} onClick={() => save.mutate({ roles: [], userIds: [] })}>{t('deliveryX.access.everyone')}</Button>
          <Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button>
          <Button disabled={roles.length === 0 && users.length === 0} loading={save.isPending} onClick={() => save.mutate({ roles, userIds: users })}>{t('common.save')}</Button>
        </>
      )}>
      <div className="space-y-4">
        <p className="text-sm text-slate-600">{t('deliveryX.access.hint')}</p>
        <fieldset>
          <legend className="mb-1 text-sm font-medium text-slate-800">{t('deliveryX.access.roles')}</legend>
          <div className="grid grid-cols-2 gap-1">
            {ProjectRoles.filter((r) => r !== 'CUSTOMER' && r !== 'PM').map((r) => (
              <Checkbox key={r} label={label('projectRole', r)} checked={roles.includes(r)} onChange={(e) => setRoles(toggle(roles, r, e.target.checked))} />
            ))}
          </div>
        </fieldset>
        <fieldset>
          <legend className="mb-1 text-sm font-medium text-slate-800">{t('deliveryX.access.members')}</legend>
          {members.length === 0 ? <p className="text-xs text-slate-500">{detail.isLoading ? t('common.loading') : t('deliveryX.access.noMembers')}</p> : (
            <div className="grid grid-cols-1 gap-1 sm:grid-cols-2">
              {members.map((m) => (
                <Checkbox key={m.userId} label={`${m.fullName} · ${label('projectRole', m.projectRole)}`} checked={users.includes(m.userId)}
                  onChange={(e) => setUsers(toggle(users, m.userId, e.target.checked))} />
              ))}
            </div>
          )}
        </fieldset>
      </div>
    </Modal>
  );
}
