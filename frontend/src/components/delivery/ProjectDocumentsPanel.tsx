import { useMemo, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Download, Folder, FolderOpen, History, Lock, Tag, Trash2, Upload } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { errorMessage } from '@/lib/errors';
import { formatBytes, formatDateTime } from '@/lib/format';
import { useApiMutation } from '@/lib/hooks';
import { P } from '@/lib/permissions';
import { useToast } from '@/lib/toast';
import type { ProjectPhase } from '@/types/delivery';
import { ProjectDocumentTypes, type ProjectDocument, type ProjectDocumentType } from '@/types/projectDocuments';
import { Button } from '@/components/ui/Button';
import { Card } from '@/components/ui/Card';
import { Badge, StatusBadge } from '@/components/ui/Badge';
import { DataTable } from '@/components/ui/DataTable';
import { Field, Input, Select, Toggle } from '@/components/ui/form';
import { ConfirmDialog, Modal } from '@/components/ui/Modal';
import { EmptyState, ErrorState, LoadingState } from '@/components/ui/states';
import { DocumentAccessDialog, DocumentFolderTree, FolderSelect, RestrictedBadge, folderAndDescendants, useProjectFolders } from './ProjectDocumentFolders';

type PhaseRef = Pick<ProjectPhase, 'id' | 'name' | 'sortOrder'>;

/** Folder of a document: its phase (or no phase), or the "unclassified" folder for project files that have no document type yet. */
export interface DocFolder<D> { key: string; phaseName: string | null; unclassified: boolean; types: { docType: ProjectDocumentType | null; docs: D[] }[]; count: number }

/** Groups documents phase → type, following the project's phase order and the fixed type order; empty folders are left out. */
export function groupDocuments<D extends { docType?: string | null; phaseId?: number | null }>(docs: D[], phases: PhaseRef[]): DocFolder<D>[] {
  const folder = (key: string, phaseName: string | null, unclassified: boolean, items: D[]): DocFolder<D> => ({
    key, phaseName, unclassified, count: items.length,
    types: unclassified ? [{ docType: null, docs: items }]
      : ProjectDocumentTypes.map((docType) => ({ docType, docs: items.filter((d) => d.docType === docType) })).filter((g) => g.docs.length > 0),
  });
  const classified = docs.filter((d) => d.docType);
  const known = new Set(phases.map((p) => p.id));
  const result = [...phases].sort((a, b) => a.sortOrder - b.sortOrder)
    .map((p) => folder(`phase-${p.id}`, p.name, false, classified.filter((d) => d.phaseId === p.id)));
  result.push(folder('no-phase', null, false, classified.filter((d) => d.phaseId == null || !known.has(d.phaseId))));
  result.push(folder('unclassified', null, true, docs.filter((d) => !d.docType)));
  return result.filter((f) => f.count > 0);
}

function DocumentDialog({ projectId, phases, previous, classify, folderId: defaultFolder, onClose }: {
  projectId: number; phases: PhaseRef[]; previous?: ProjectDocument | null; classify?: ProjectDocument | null; folderId?: number | null; onClose: () => void;
}) {
  const { t } = useTranslation();
  const base = classify ?? previous;
  const [docType, setDocType] = useState<string>(base?.docType ?? '');
  const [phaseId, setPhaseId] = useState<string>(base?.phaseId ? String(base.phaseId) : '');
  const [title, setTitle] = useState(base?.title ?? '');
  const [file, setFile] = useState<File | null>(null);
  const folders = useProjectFolders(projectId);
  const [folderId, setFolderId] = useState<number | null>(base ? base.folderId ?? null : defaultFolder ?? null);
  const inv = [['projects', projectId, 'documents'], ['projects', projectId, 'document-folders']];
  const save = useApiMutation({
    fn: () => {
      if (classify)
        return api.put(`projects/${projectId}/documents/${classify.fileId}`, { docType, phaseId: phaseId ? Number(phaseId) : null, title: title.trim() || null, folderId, rowVersion: classify.rowVersion ?? null });
      const fd = new FormData();
      if (docType) fd.append('docType', docType);
      if (phaseId) fd.append('phaseId', phaseId);
      if (title.trim()) fd.append('title', title.trim());
      if (folderId) fd.append('folderId', String(folderId));
      if (previous) fd.append('previousFileId', String(previous.fileId));
      fd.append('file', file!);
      return api.post(`projects/${projectId}/documents`, fd);
    },
    invalidate: inv,
    success: classify ? t('projectDocuments.classified') : t('projectDocuments.uploaded'),
    onSuccess: onClose,
  });
  const valid = !!docType && (classify || file);
  const heading = classify ? t('projectDocuments.classify') : previous ? t('projectDocuments.newVersion') : t('projectDocuments.upload');
  return (
    <Modal open onClose={onClose} title={heading}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button disabled={!valid} loading={save.isPending} onClick={() => save.mutate()}>{t('common.save')}</Button></>}>
      <div className="space-y-3">
        {previous && <p className="text-sm text-slate-500">{previous.fileName} · v{previous.versionNo} — {t('projectDocuments.versionKeeps')}</p>}
        {!classify && (
          <Field label={t('projectDocuments.file')} required htmlFor="doc-file">
            <input id="doc-file" type="file" className="block w-full text-sm" onChange={(e) => setFile(e.target.files?.[0] ?? null)} />
          </Field>
        )}
        <Field label={t('projectDocuments.docType')} required htmlFor="doc-type">
          <Select id="doc-type" value={docType} onChange={(e) => setDocType(e.target.value)}>
            <option value="">{t('common.select')}</option>
            {ProjectDocumentTypes.map((c) => <option key={c} value={c}>{t(`projectDocuments.types.${c}`)}</option>)}
          </Select>
        </Field>
        <Field label={t('projectDocuments.phase')} htmlFor="doc-phase">
          <Select id="doc-phase" value={phaseId} onChange={(e) => setPhaseId(e.target.value)}>
            <option value="">{t('projectDocuments.noPhase')}</option>
            {phases.map((p) => <option key={p.id} value={p.id}>{p.name}</option>)}
          </Select>
        </Field>
        {!previous && (
          <Field label={t('deliveryX.folders.folder')} htmlFor="doc-folder">
            <FolderSelect id="doc-folder" folders={folders.data ?? []} value={folderId} onChange={setFolderId} />
          </Field>
        )}
        <Field label={t('projectDocuments.titleField')} htmlFor="doc-title">
          <Input id="doc-title" maxLength={300} value={title} onChange={(e) => setTitle(e.target.value)} />
        </Field>
      </div>
    </Modal>
  );
}

function VersionsDialog({ projectId, doc, onClose, download }: { projectId: number; doc: ProjectDocument; onClose: () => void; download: (d: ProjectDocument) => void }) {
  const { t } = useTranslation();
  const q = useQuery({
    queryKey: ['projects', projectId, 'documents', doc.fileId, 'versions'],
    queryFn: () => api.get<ProjectDocument[]>(`projects/${projectId}/documents/${doc.fileId}/versions`),
  });
  return (
    <Modal open onClose={onClose} size="lg" title={`${t('projectDocuments.versions')} — ${doc.title || doc.fileName}`}>
      <DataTable<ProjectDocument> rows={q.data} loading={q.isLoading} error={q.error} rowKey={(d) => d.fileId} columns={[
        { key: 'versionNo', header: t('projectDocuments.version'), render: (d) => `v${d.versionNo}` },
        { key: 'fileName', header: t('projectDocuments.file'), render: (d) => <button type="button" className="text-brand-700 hover:underline" onClick={() => download(d)}>{d.fileName}</button> },
        { key: 'scanStatus', header: t('projectDocuments.scan'), render: (d) => <StatusBadge group="scanStatus" code={d.scanStatus} /> },
        { key: 'visibility', header: t('projectDocuments.visibility'), render: (d) => <VisibilityBadge doc={d} /> },
        { key: 'createdAt', header: t('projectDocuments.uploadedAt'), render: (d) => <span>{formatDateTime(d.createdAt)}{d.createdByName ? ` · ${d.createdByName}` : ''}</span> },
      ]} />
    </Modal>
  );
}

function VisibilityBadge({ doc }: { doc: ProjectDocument }) {
  const { t } = useTranslation();
  return doc.visibility === 'CUSTOMER' ? <Badge tone="success">{t('projectDocuments.customer')}</Badge> : <Badge>{t('projectDocuments.internal')}</Badge>;
}

/**
 * "Tài liệu" tab of a project (staff): documents filed phase → type, upload with type + phase, new versions with history,
 * classification and sharing with the customer portal (projects.manage or the project's PM; only CLEAN files can be shared).
 */
export function ProjectDocumentsPanel({ projectId, phases, projectManagerId }: { projectId: number; phases: PhaseRef[]; projectManagerId?: number | null }) {
  const { t } = useTranslation();
  const toast = useToast();
  const { can, user } = useAuth();
  const canUpload = can(P.ProjectsManage);
  const canManage = canUpload || (projectManagerId != null && user?.id === projectManagerId);
  const [phaseFilter, setPhaseFilter] = useState('');
  const [typeFilter, setTypeFilter] = useState('');
  const [dialog, setDialog] = useState<{ previous?: ProjectDocument; classify?: ProjectDocument } | null>(null);
  const [versionsOf, setVersionsOf] = useState<ProjectDocument | null>(null);
  const [toDelete, setToDelete] = useState<ProjectDocument | null>(null);
  const [accessOf, setAccessOf] = useState<ProjectDocument | null>(null);
  const [folderFilter, setFolderFilter] = useState<number | null>(null);
  const folderQ = useProjectFolders(projectId);
  const key = ['projects', projectId, 'documents'];
  const q = useQuery({ queryKey: key, queryFn: () => api.get<ProjectDocument[]>(`projects/${projectId}/documents`) });
  const share = useApiMutation({
    fn: (v: { doc: ProjectDocument; shared: boolean }) => api.post(`projects/${projectId}/documents/${v.doc.fileId}/share`, { shared: v.shared, rowVersion: v.doc.rowVersion ?? null }),
    invalidate: [key],
    success: false,
    onSuccess: (_, v) => toast.success(v.shared ? t('projectDocuments.shared') : t('projectDocuments.unshared')),
  });
  const remove = useApiMutation({ fn: (fileId: number) => api.del(`files/${fileId}`), invalidate: [key], success: t('common.deleted'), onSuccess: () => setToDelete(null) });
  const download = (d: ProjectDocument) => void api.download(`files/${d.fileId}/download`, d.fileName).catch((e) => toast.error(errorMessage(e)));

  const inFolder = useMemo(() => (folderFilter == null ? null : folderAndDescendants(folderQ.data ?? [], folderFilter)), [folderFilter, folderQ.data]);
  const filtered = useMemo(() => (q.data ?? []).filter((d) =>
    (!inFolder || (d.folderId != null && inFolder.has(d.folderId)))
    && (!typeFilter || d.docType === typeFilter)
    && (!phaseFilter || (phaseFilter === 'none' ? d.docType && d.phaseId == null : d.phaseId === Number(phaseFilter)))), [q.data, typeFilter, phaseFilter, inFolder]);
  const folders = useMemo(() => groupDocuments(filtered, phases), [filtered, phases]);

  return (
    <Card title={t('projectDocuments.title')} actions={(
      <>
        <Select aria-label={t('projectDocuments.phase')} className="h-8 !w-44" value={phaseFilter} onChange={(e) => setPhaseFilter(e.target.value)}>
          <option value="">{t('projectDocuments.allPhases')}</option>
          {phases.map((p) => <option key={p.id} value={p.id}>{p.name}</option>)}
          <option value="none">{t('projectDocuments.noPhase')}</option>
        </Select>
        <Select aria-label={t('projectDocuments.docType')} className="h-8 !w-44" value={typeFilter} onChange={(e) => setTypeFilter(e.target.value)}>
          <option value="">{t('projectDocuments.allTypes')}</option>
          {ProjectDocumentTypes.map((c) => <option key={c} value={c}>{t(`projectDocuments.types.${c}`)}</option>)}
        </Select>
        {canUpload && <Button size="sm" icon={<Upload className="h-4 w-4" />} onClick={() => setDialog({})}>{t('projectDocuments.upload')}</Button>}
      </>
    )}>
      <div className="grid grid-cols-1 gap-4 lg:grid-cols-[14rem_minmax(0,1fr)]">
      <DocumentFolderTree projectId={projectId} folders={folderQ.data ?? []} selected={folderFilter} onSelect={setFolderFilter} canManage={canManage} />
      <div className="min-w-0">
      {q.isLoading ? <LoadingState /> : q.error ? <ErrorState error={q.error} onRetry={() => void q.refetch()} />
        : folders.length === 0 ? <EmptyState message={t('projectDocuments.empty')} />
        : (
          <div className="space-y-5">
            {folders.map((f) => (
              <section key={f.key} data-folder={f.key}>
                <h3 className="mb-2 flex items-center gap-2 text-sm font-semibold text-slate-900">
                  <FolderOpen className="h-4 w-4 text-amber-500" />
                  {f.unclassified ? t('projectDocuments.unclassified') : f.phaseName ?? t('projectDocuments.noPhase')}
                  <span className="font-normal text-slate-500">· {t('projectDocuments.count', { count: f.count })}</span>
                </h3>
                {f.unclassified && <p className="mb-2 text-xs text-slate-500">{t('projectDocuments.unclassifiedHint')}</p>}
                <div className="space-y-3 border-l border-slate-200 pl-4">
                  {f.types.map((g) => (
                    <div key={g.docType ?? 'none'}>
                      {g.docType && (
                        <div className="mb-1 flex items-center gap-1.5 text-xs font-medium uppercase tracking-wide text-slate-600">
                          <Folder className="h-3.5 w-3.5 text-amber-400" />{t(`projectDocuments.types.${g.docType}`)}
                        </div>
                      )}
                      <DataTable<ProjectDocument> rows={g.docs} rowKey={(d) => d.fileId} columns={[
                        {
                          key: 'fileName', header: t('projectDocuments.file'), render: (d) => (
                            <div>
                              <button type="button" className="text-left font-medium text-brand-700 hover:underline" onClick={() => download(d)}>{d.title || d.fileName}</button>
                              {d.title && <div className="text-xs text-slate-500">{d.fileName}</div>}
                              {(d.folderName || d.isRestricted) && <div className="mt-0.5 flex flex-wrap items-center gap-1 text-xs text-slate-500">{d.folderName && <span><Folder className="mr-0.5 inline h-3 w-3" />{d.folderName}</span>}<RestrictedBadge doc={d} /></div>}
                            </div>
                          ),
                        },
                        {
                          key: 'versionNo', header: t('projectDocuments.version'), align: 'center', render: (d) => d.versionNo > 1
                            ? <button type="button" className="text-brand-700 hover:underline" title={t('projectDocuments.versions')} onClick={() => setVersionsOf(d)}>v{d.versionNo}</button>
                            : `v${d.versionNo}`,
                        },
                        { key: 'sizeBytes', header: t('projectDocuments.size'), align: 'right', render: (d) => formatBytes(d.sizeBytes) },
                        { key: 'scanStatus', header: t('projectDocuments.scan'), render: (d) => <StatusBadge group="scanStatus" code={d.scanStatus} /> },
                        {
                          key: 'visibility', header: t('projectDocuments.visibility'), render: (d) => {
                            if (d.uploadedByCustomer) return <Badge tone="info">{t('projectDocuments.customerUpload')}</Badge>;
                            if (!canManage || !d.docType) return <VisibilityBadge doc={d} />;
                            const on = d.visibility === 'CUSTOMER';
                            const blocked = !on && d.scanStatus !== 'CLEAN';
                            return (
                              <span title={blocked ? t('projectDocuments.notCleanHint') : on && d.sharedByName && d.sharedAt ? t('projectDocuments.sharedBy', { name: d.sharedByName, at: formatDateTime(d.sharedAt) }) : undefined}>
                                <Toggle checked={on} disabled={blocked || share.isPending} onChange={(v) => share.mutate({ doc: d, shared: v })}
                                  label={on ? t('projectDocuments.customer') : t('projectDocuments.internal')} />
                              </span>
                            );
                          },
                        },
                        { key: 'createdAt', header: t('projectDocuments.uploadedAt'), render: (d) => <span className="text-xs">{formatDateTime(d.createdAt)}{d.createdByName ? <><br />{d.createdByName}</> : null}</span> },
                        {
                          key: 'actions', header: '', align: 'right', render: (d) => (
                            <div className="flex justify-end gap-1">
                              <Button size="sm" variant="ghost" icon={<Download className="h-4 w-4" />} aria-label={t('common.download')} onClick={() => download(d)} />
                              {d.versionNo > 1 && <Button size="sm" variant="ghost" icon={<History className="h-4 w-4" />} aria-label={t('projectDocuments.versions')} onClick={() => setVersionsOf(d)} />}
                              {canUpload && d.docType && <Button size="sm" variant="ghost" icon={<Upload className="h-4 w-4" />} aria-label={t('projectDocuments.newVersion')} onClick={() => setDialog({ previous: d })} />}
                              {canManage && d.docType && <Button size="sm" variant="ghost" icon={<Lock className="h-4 w-4" />} aria-label={t('deliveryX.access.title')} title={t('deliveryX.access.title')} onClick={() => setAccessOf(d)} />}
                              {canManage && <Button size="sm" variant="ghost" icon={<Tag className="h-4 w-4" />} aria-label={t('projectDocuments.classify')} onClick={() => setDialog({ classify: d })} />}
                              {canUpload && !d.uploadedByCustomer && <Button size="sm" variant="ghost" icon={<Trash2 className="h-4 w-4 text-red-500" />} aria-label={t('common.delete')} onClick={() => setToDelete(d)} />}
                            </div>
                          ),
                        },
                      ]} />
                    </div>
                  ))}
                </div>
              </section>
            ))}
          </div>
        )}
      </div>
      </div>
      {dialog && <DocumentDialog projectId={projectId} phases={phases} previous={dialog.previous} classify={dialog.classify} folderId={folderFilter} onClose={() => setDialog(null)} />}
      {accessOf && <DocumentAccessDialog projectId={projectId} doc={accessOf} onClose={() => setAccessOf(null)} />}
      {versionsOf && <VersionsDialog projectId={projectId} doc={versionsOf} download={download} onClose={() => setVersionsOf(null)} />}
      <ConfirmDialog open={!!toDelete} onClose={() => setToDelete(null)} danger loading={remove.isPending} onConfirm={() => toDelete && remove.mutate(toDelete.fileId)} />
    </Card>
  );
}
