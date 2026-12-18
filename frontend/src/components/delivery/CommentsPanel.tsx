import { useMemo, useState } from 'react';
import { Lock, Paperclip, Reply } from 'lucide-react';
import clsx from 'clsx';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { errorMessage } from '@/lib/errors';
import { formatDateTime } from '@/lib/format';
import { useToast } from '@/lib/toast';
import type { Attachment, Comment } from '@/types/delivery';
import { Badge } from '@/components/ui/Badge';
import { Button } from '@/components/ui/Button';
import { Checkbox, Textarea } from '@/components/ui/form';
import { EmptyState } from '@/components/ui/states';

function attachments(c: Comment): Attachment[] {
  if (!c.attachmentsJson) return [];
  try { return JSON.parse(c.attachmentsJson) as Attachment[]; } catch { return []; }
}

export interface PostComment { body: string; isInternal: boolean; parentId?: number | null }

/**
 * Discussion thread (one reply level). Internal notes are only offered when `allowInternal` (staff) and are
 * highlighted; the backend never returns them to customers.
 */
export function CommentsPanel({ comments, onPost, allowInternal, posting, taskTitle, threaded = true }: {
  comments: Comment[] | undefined; onPost: (c: PostComment) => Promise<unknown>; allowInternal?: boolean; posting?: boolean; taskTitle?: (id: number) => string | undefined; threaded?: boolean;
}) {
  const { t } = useTranslation();
  const toast = useToast();
  const [body, setBody] = useState('');
  const [internal, setInternal] = useState(false);
  const [replyTo, setReplyTo] = useState<Comment | null>(null);
  const roots = useMemo(() => (comments ?? []).filter((c) => !c.parentId || !(comments ?? []).some((p) => p.id === c.parentId)), [comments]);
  const replies = (id: number) => (comments ?? []).filter((c) => c.parentId === id);
  const submit = () => {
    if (!body.trim()) return;
    onPost({ body: body.trim(), isInternal: allowInternal ? internal : false, parentId: replyTo?.id ?? null })
      .then(() => { setBody(''); setReplyTo(null); })
      .catch((e: unknown) => toast.error(errorMessage(e)));
  };
  const item = (c: Comment, nested = false) => (
    <li key={c.id} className={clsx('rounded-lg border p-3', c.isInternal ? 'border-amber-200 bg-amber-50' : 'border-slate-200 bg-white', nested && 'ml-8 mt-2')}>
      <div className="mb-1 flex flex-wrap items-center gap-2 text-xs text-slate-500">
        <span className="font-semibold text-slate-800">{c.authorName ?? '—'}</span>
        {c.authorType === 'CUSTOMER' && <Badge tone="brand">{t('projects.customerBadge')}</Badge>}
        {c.isInternal && <Badge tone="warning"><Lock className="mr-1 h-3 w-3" />{t('projects.internalBadge')}</Badge>}
        {c.taskId && taskTitle?.(c.taskId) && <span className="truncate">· {taskTitle(c.taskId)}</span>}
        <span className="ml-auto">{formatDateTime(c.createdAt)}</span>
      </div>
      <div className="whitespace-pre-wrap text-sm text-slate-800">{c.body}</div>
      {attachments(c).length > 0 && (
        <div className="mt-2 flex flex-wrap gap-2">
          {attachments(c).map((a) => (
            <button key={a.id} type="button" className="inline-flex items-center gap-1 rounded bg-slate-100 px-2 py-0.5 text-xs text-brand-700 hover:underline"
              onClick={() => api.download(`files/${a.id}/download`, a.fileName).catch((e) => toast.error(errorMessage(e)))}>
              <Paperclip className="h-3 w-3" />{a.fileName}
            </button>
          ))}
        </div>
      )}
      {!nested && threaded && <button type="button" className="mt-1 inline-flex items-center gap-1 text-xs text-slate-500 hover:text-brand-700" onClick={() => setReplyTo(c)}><Reply className="h-3 w-3" />{t('projects.reply')}</button>}
      {!nested && replies(c.id).length > 0 && <ul>{replies(c.id).map((r) => item(r, true))}</ul>}
    </li>
  );
  return (
    <div className="space-y-4" data-testid="comments">
      <div className="rounded-lg border border-slate-200 bg-slate-50 p-3">
        {replyTo && (
          <div className="mb-2 flex items-center gap-2 text-xs text-slate-600">
            <Reply className="h-3 w-3" /><span className="truncate">{replyTo.authorName}: {replyTo.body.slice(0, 80)}</span>
            <button type="button" className="ml-auto text-slate-400 hover:text-slate-700" onClick={() => setReplyTo(null)}>{t('common.cancel')}</button>
          </div>
        )}
        <Textarea rows={3} value={body} placeholder={t('projects.commentPlaceholder')} onChange={(e) => setBody(e.target.value)} />
        <div className="mt-2 flex items-center gap-3">
          {allowInternal && <Checkbox label={t('projects.internalComment')} checked={internal} onChange={(e) => setInternal(e.target.checked)} />}
          <Button className="ml-auto" size="sm" disabled={!body.trim()} loading={posting} onClick={submit}>{t('projects.post')}</Button>
        </div>
      </div>
      {roots.length === 0 ? <EmptyState message={t('projects.noComments')} /> : <ul className="space-y-2">{roots.map((c) => item(c))}</ul>}
    </div>
  );
}
