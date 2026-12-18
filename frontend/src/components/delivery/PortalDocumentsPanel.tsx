import { useMemo } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Download, Folder, FolderOpen } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { errorMessage } from '@/lib/errors';
import { formatBytes, formatDateTime } from '@/lib/format';
import { useToast } from '@/lib/toast';
import type { ProjectPhase } from '@/types/delivery';
import type { PortalDocument } from '@/types/projectDocuments';
import { Button } from '@/components/ui/Button';
import { DataTable } from '@/components/ui/DataTable';
import { EmptyState, ErrorState, LoadingState } from '@/components/ui/states';
import { groupDocuments } from './ProjectDocumentsPanel';

/** "Tài liệu" tab of the customer portal: documents the project team shared with the customer, filed phase → type. */
export function PortalDocumentsPanel({ projectId, phases }: { projectId: number; phases: Pick<ProjectPhase, 'id' | 'name' | 'sortOrder'>[] }) {
  const { t } = useTranslation();
  const toast = useToast();
  const q = useQuery({ queryKey: ['portal', 'projects', projectId, 'documents'], queryFn: () => api.get<PortalDocument[]>(`portal/projects/${projectId}/documents`) });
  const folders = useMemo(() => groupDocuments(q.data ?? [], phases), [q.data, phases]);
  const download = (d: PortalDocument) => void api.download(`files/${d.fileId}/download`, d.fileName).catch((e) => toast.error(errorMessage(e)));

  if (q.isLoading) return <LoadingState />;
  if (q.error) return <ErrorState error={q.error} onRetry={() => void q.refetch()} />;
  if (folders.length === 0) return <EmptyState message={t('projectDocuments.portalEmpty')} />;
  return (
    <div className="space-y-5">
      {folders.map((f) => (
        <section key={f.key} data-folder={f.key}>
          <h3 className="mb-2 flex items-center gap-2 text-sm font-semibold text-slate-900">
            <FolderOpen className="h-4 w-4 text-amber-500" />{f.phaseName ?? t('projectDocuments.noPhase')}
            <span className="font-normal text-slate-500">· {t('projectDocuments.count', { count: f.count })}</span>
          </h3>
          <div className="space-y-3 border-l border-slate-200 pl-4">
            {f.types.map((g) => (
              <div key={g.docType ?? 'none'}>
                {g.docType && (
                  <div className="mb-1 flex items-center gap-1.5 text-xs font-medium uppercase tracking-wide text-slate-600">
                    <Folder className="h-3.5 w-3.5 text-amber-400" />{t(`projectDocuments.types.${g.docType}`)}
                  </div>
                )}
                <DataTable<PortalDocument> rows={g.docs} rowKey={(d) => d.fileId} columns={[
                  {
                    key: 'fileName', header: t('projectDocuments.file'), render: (d) => (
                      <div>
                        <button type="button" className="text-left font-medium text-brand-700 hover:underline" onClick={() => download(d)}>{d.title || d.fileName}</button>
                        {d.title && <div className="text-xs text-slate-500">{d.fileName}</div>}
                      </div>
                    ),
                  },
                  { key: 'versionNo', header: t('projectDocuments.version'), align: 'center', render: (d) => `v${d.versionNo}` },
                  { key: 'sizeBytes', header: t('projectDocuments.size'), align: 'right', render: (d) => formatBytes(d.sizeBytes) },
                  { key: 'sharedAt', header: t('projectDocuments.uploadedAt'), render: (d) => formatDateTime(d.sharedAt ?? d.createdAt) },
                  { key: 'actions', header: '', align: 'right', render: (d) => <Button size="sm" variant="ghost" icon={<Download className="h-4 w-4" />} aria-label={t('common.download')} onClick={() => download(d)} /> },
                ]} />
              </div>
            ))}
          </div>
        </section>
      ))}
    </div>
  );
}
