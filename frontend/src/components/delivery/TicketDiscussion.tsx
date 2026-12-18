import { useRef } from 'react';
import { useQuery, useQueryClient, type QueryKey } from '@tanstack/react-query';
import { Download, Upload } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { errorMessage } from '@/lib/errors';
import { formatBytes, formatDateTime } from '@/lib/format';
import { useToast } from '@/lib/toast';
import type { Comment } from '@/types/delivery';
import type { FileItem } from '@/types/models';
import { Button } from '@/components/ui/Button';
import { StatusBadge } from '@/components/ui/Badge';
import { EmptyState, ErrorState, LoadingState } from '@/components/ui/states';
import { CommentsPanel, FileIcon } from './CommentsPanel';
import { ATTACHMENT_ACCEPT, uploadFiles, useCommentPoster, type MentionableUser } from './collaboration';

/**
 * Ticket conversation, staff (`base` = tickets/{id}) or portal (`base` = portal/tickets/{id}): mentions of the support
 * staff the author may reach and attachments (TICKET_COMMENT files). `invalidate` refreshes the ticket detail.
 */
export function TicketDiscussion({ base, comments, allowInternal, invalidate }: { base: string; comments: Comment[]; allowInternal?: boolean; invalidate: QueryKey[] }) {
  const people = useQuery({ queryKey: [base, 'mentionable'], queryFn: () => api.get<MentionableUser[]>(`${base}/mentionable`), staleTime: 60_000 });
  const { post, posting } = useCommentPoster({ postUrl: `${base}/comments`, entityType: 'TICKET_COMMENT', invalidate });
  return <CommentsPanel comments={comments} threaded={false} allowInternal={allowInternal} onPost={post} posting={posting} mentionable={people.data} canAttach />;
}

/**
 * Evidence files of a ticket (screenshots, videos, logs) that the user can see — for portal users only the files shared
 * with them. `canUpload` adds an upload button (portal users may add evidence to their own company's tickets).
 */
export function TicketEvidence({ ticketId, canUpload }: { ticketId: number; canUpload?: boolean }) {
  const { t } = useTranslation();
  const toast = useToast();
  const qc = useQueryClient();
  const input = useRef<HTMLInputElement>(null);
  const key = ['files', 'TICKET', ticketId];
  const list = useQuery({ queryKey: key, queryFn: () => api.get<FileItem[]>('files', { entityType: 'TICKET', entityId: ticketId }) });
  const add = async (files: File[]) => {
    const failed = await uploadFiles('TICKET', ticketId, files);
    failed.forEach((f) => toast.error(t('collab.uploadFailed', { name: f.file.name, error: f.error })));
    if (failed.length < files.length) toast.success(t('files.uploaded'));
    void qc.invalidateQueries({ queryKey: key });
  };
  return (
    <div>
      {canUpload && (
        <div className="mb-2 flex items-center justify-between gap-2">
          <span className="text-xs text-slate-500">{t('collab.evidenceHint')}</span>
          <input ref={input} type="file" multiple accept={ATTACHMENT_ACCEPT} className="hidden" data-testid="evidence-input"
            onChange={(e) => { const files = Array.from(e.target.files ?? []); e.target.value = ''; if (files.length) void add(files); }} />
          <Button size="sm" variant="secondary" icon={<Upload className="h-4 w-4" />} onClick={() => input.current?.click()}>{t('collab.addEvidence')}</Button>
        </div>
      )}
      {list.isLoading ? <LoadingState /> : list.error ? <ErrorState error={list.error} onRetry={() => void list.refetch()} /> : (list.data ?? []).length === 0 ? (
        <EmptyState message={t('collab.noEvidence')} />
      ) : (
        <ul className="divide-y divide-slate-100" data-testid="ticket-evidence">
          {(list.data ?? []).map((f) => (
            <li key={f.id} className="flex items-center gap-2 py-1.5 text-sm">
              <FileIcon type={f.contentType} />
              <div className="min-w-0 flex-1">
                <div className="truncate">{f.fileName}</div>
                <div className="text-xs text-slate-500">{formatBytes(f.sizeBytes)} · {formatDateTime(f.createdAt)}</div>
              </div>
              <StatusBadge group="scanStatus" code={f.scanStatus} />
              {f.scanStatus !== 'INFECTED' && (
                <Button size="sm" variant="ghost" icon={<Download className="h-4 w-4" />} aria-label={t('common.download')}
                  onClick={() => api.download(`files/${f.id}/download`, f.fileName).catch((e) => toast.error(errorMessage(e)))} />
              )}
            </li>
          ))}
        </ul>
      )}
    </div>
  );
}
