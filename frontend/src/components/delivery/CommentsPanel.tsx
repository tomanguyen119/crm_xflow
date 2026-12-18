import { Fragment, useMemo, useRef, useState, type ReactNode } from 'react';
import { Film, Image as ImageIcon, Lock, Paperclip, Reply, ShieldAlert, X } from 'lucide-react';
import clsx from 'clsx';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { errorMessage } from '@/lib/errors';
import { formatBytes, formatDateTime } from '@/lib/format';
import { useEnumLabel } from '@/lib/i18n-helpers';
import { useToast } from '@/lib/toast';
import type { Attachment, Comment } from '@/types/delivery';
import { Badge } from '@/components/ui/Badge';
import { Button } from '@/components/ui/Button';
import { Checkbox } from '@/components/ui/form';
import { EmptyState } from '@/components/ui/states';
import { ATTACHMENT_ACCEPT, mentionsInBody, type MentionableUser, type PostComment } from './collaboration';
import { MentionTextarea } from './MentionTextarea';

export type { PostComment } from './collaboration';

/** Attachments of a comment (FOR JSON PATH keeps the SQL column names: Id, FileName, ...). */
export function commentAttachments(c: Comment): Attachment[] {
  if (!c.attachmentsJson) return [];
  try {
    return (JSON.parse(c.attachmentsJson) as Record<string, unknown>[]).map((a) => ({
      id: Number(a.Id ?? a.id), fileName: String(a.FileName ?? a.fileName ?? ''), contentType: (a.ContentType ?? a.contentType) as string | undefined,
      sizeBytes: (a.SizeBytes ?? a.sizeBytes) as number | undefined, scanStatus: (a.ScanStatus ?? a.scanStatus) as string | undefined,
    }));
  } catch { return []; }
}

export function FileIcon({ type }: { type?: string }) {
  if (type?.startsWith('image/')) return <ImageIcon className="h-3 w-3" />;
  if (type?.startsWith('video/')) return <Film className="h-3 w-3" />;
  return <Paperclip className="h-3 w-3" />;
}

/** Comment text with the "@Full Name" of mentioned people highlighted. */
function Body({ text, names }: { text: string; names: string[] }) {
  if (names.length === 0) return <>{text}</>;
  const escaped = names.map((n) => `@${n}`.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')).sort((a, b) => b.length - a.length);
  const parts = text.split(new RegExp(`(${escaped.join('|')})`, 'g'));
  const out: ReactNode[] = parts.map((p, i) => (i % 2 === 1 ? <span key={i} className="rounded bg-brand-50 px-0.5 font-medium text-brand-700">{p}</span> : <Fragment key={i}>{p}</Fragment>));
  return <>{out}</>;
}

/**
 * Discussion thread (one reply level). Internal notes are only offered when `allowInternal` (staff) and are
 * highlighted; the backend never returns them (nor their files) to customers. With `mentionable` the author can
 * @mention those people; with `canAttach` images, videos and documents can be attached (virus-scanned server side).
 */
export function CommentsPanel({ comments, onPost, allowInternal, posting, taskTitle, threaded = true, mentionable, canAttach }: {
  comments: Comment[] | undefined; onPost: (c: PostComment) => Promise<unknown>; allowInternal?: boolean; posting?: boolean; taskTitle?: (id: number) => string | undefined; threaded?: boolean;
  mentionable?: MentionableUser[]; canAttach?: boolean;
}) {
  const { t } = useTranslation();
  const label = useEnumLabel();
  const toast = useToast();
  const fileInput = useRef<HTMLInputElement>(null);
  const [body, setBody] = useState('');
  const [internal, setInternal] = useState(false);
  const [replyTo, setReplyTo] = useState<Comment | null>(null);
  const [picked, setPicked] = useState<MentionableUser[]>([]);
  const [files, setFiles] = useState<File[]>([]);
  const people = useMemo(() => (mentionable ?? []).map((m) => ({
    ...m, role: m.role === 'ASSIGNEE' ? t('collab.roleAssignee') : m.role === 'SUPPORT' ? t('collab.roleSupport') : m.role ? label('projectRole', m.role) : null,
  })), [mentionable, label, t]);
  const nameById = useMemo(() => new Map((mentionable ?? []).map((m) => [m.userId, m.fullName])), [mentionable]);
  const roots = useMemo(() => (comments ?? []).filter((c) => !c.parentId || !(comments ?? []).some((p) => p.id === c.parentId)), [comments]);
  const replies = (id: number) => (comments ?? []).filter((c) => c.parentId === id);
  const submit = () => {
    if (!body.trim()) return;
    onPost({ body: body.trim(), isInternal: allowInternal ? internal : false, parentId: replyTo?.id ?? null, mentionUserIds: mentionsInBody(body, picked), files })
      .then(() => { setBody(''); setReplyTo(null); setPicked([]); setFiles([]); })
      .catch((e: unknown) => toast.error(errorMessage(e)));
  };
  const mentionedNames = (c: Comment) => (c.mentionUserIdsCsv ?? '').split(',').map((x) => nameById.get(Number(x))).filter((x): x is string => !!x);
  const item = (c: Comment, nested = false) => {
    const files = commentAttachments(c);
    return (
      <li key={c.id} className={clsx('rounded-lg border p-3', c.isInternal ? 'border-amber-200 bg-amber-50' : 'border-slate-200 bg-white', nested && 'ml-8 mt-2')}>
        <div className="mb-1 flex flex-wrap items-center gap-2 text-xs text-slate-500">
          <span className="font-semibold text-slate-800">{c.authorName ?? '—'}</span>
          {c.authorType === 'CUSTOMER' && <Badge tone="brand">{t('projects.customerBadge')}</Badge>}
          {c.isInternal && <Badge tone="warning"><Lock className="mr-1 h-3 w-3" />{t('projects.internalBadge')}</Badge>}
          {c.taskId && taskTitle?.(c.taskId) && <span className="truncate">· {taskTitle(c.taskId)}</span>}
          <span className="ml-auto">{formatDateTime(c.createdAt)}</span>
        </div>
        <div className="whitespace-pre-wrap text-sm text-slate-800"><Body text={c.body} names={mentionedNames(c)} /></div>
        {files.length > 0 && (
          <div className="mt-2 flex flex-wrap gap-2" data-testid="comment-attachments">
            {files.map((a) => (a.scanStatus === 'INFECTED' ? (
              <span key={a.id} className="inline-flex items-center gap-1 rounded bg-red-50 px-2 py-0.5 text-xs text-red-700"><ShieldAlert className="h-3 w-3" />{a.fileName} · {t('collab.infected')}</span>
            ) : (
              <button key={a.id} type="button" className="inline-flex items-center gap-1 rounded bg-slate-100 px-2 py-0.5 text-xs text-brand-700 hover:underline"
                onClick={() => api.download(`files/${a.id}/download`, a.fileName).catch((e) => toast.error(errorMessage(e)))}>
                <FileIcon type={a.contentType} />{a.fileName}{a.sizeBytes ? <span className="text-slate-400">({formatBytes(a.sizeBytes)})</span> : null}
              </button>
            )))}
          </div>
        )}
        {!nested && threaded && <button type="button" className="mt-1 inline-flex items-center gap-1 text-xs text-slate-500 hover:text-brand-700" onClick={() => setReplyTo(c)}><Reply className="h-3 w-3" />{t('projects.reply')}</button>}
        {!nested && replies(c.id).length > 0 && <ul>{replies(c.id).map((r) => item(r, true))}</ul>}
      </li>
    );
  };
  return (
    <div className="space-y-4" data-testid="comments">
      <div className="rounded-lg border border-slate-200 bg-slate-50 p-3">
        {replyTo && (
          <div className="mb-2 flex items-center gap-2 text-xs text-slate-600">
            <Reply className="h-3 w-3" /><span className="truncate">{replyTo.authorName}: {replyTo.body.slice(0, 80)}</span>
            <button type="button" className="ml-auto text-slate-400 hover:text-slate-700" onClick={() => setReplyTo(null)}>{t('common.cancel')}</button>
          </div>
        )}
        <MentionTextarea value={body} onChange={setBody} people={people} placeholder={people.length ? t('collab.placeholderMention') : t('projects.commentPlaceholder')}
          onPick={(u) => setPicked((p) => (p.some((x) => x.userId === u.userId) ? p : [...p, u]))} />
        {files.length > 0 && (
          <ul className="mt-2 flex flex-wrap gap-2" aria-label={t('collab.attachments')}>
            {files.map((f, i) => (
              <li key={`${f.name}-${i}`} className="inline-flex items-center gap-1 rounded bg-white px-2 py-0.5 text-xs text-slate-700 ring-1 ring-slate-200">
                <FileIcon type={f.type} />{f.name}<span className="text-slate-400">({formatBytes(f.size)})</span>
                <button type="button" className="text-slate-400 hover:text-red-600" aria-label={t('collab.removeFile')} onClick={() => setFiles((x) => x.filter((_, j) => j !== i))}><X className="h-3 w-3" /></button>
              </li>
            ))}
          </ul>
        )}
        <div className="mt-2 flex flex-wrap items-center gap-3">
          {canAttach && (
            <>
              <input ref={fileInput} type="file" multiple accept={ATTACHMENT_ACCEPT} className="hidden" data-testid="comment-file-input"
                onChange={(e) => { const list = Array.from(e.target.files ?? []); if (list.length) setFiles((x) => [...x, ...list]); e.target.value = ''; }} />
              <Button size="sm" variant="secondary" icon={<Paperclip className="h-4 w-4" />} onClick={() => fileInput.current?.click()} title={t('collab.attachHint')}>{t('collab.attach')}</Button>
            </>
          )}
          {allowInternal && <Checkbox label={t('projects.internalComment')} checked={internal} onChange={(e) => setInternal(e.target.checked)} />}
          <Button className="ml-auto" size="sm" disabled={!body.trim()} loading={posting} onClick={submit}>{t('projects.post')}</Button>
        </div>
      </div>
      {roots.length === 0 ? <EmptyState message={t('projects.noComments')} /> : <ul className="space-y-2">{roots.map((c) => item(c))}</ul>}
    </div>
  );
}
