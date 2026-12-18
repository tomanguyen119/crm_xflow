import { useQuery, type QueryKey } from '@tanstack/react-query';
import { MessageSquare } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import type { Comment, ProjectTask } from '@/types/delivery';
import { Modal } from '@/components/ui/Modal';
import { Button } from '@/components/ui/Button';
import { ErrorState, LoadingState } from '@/components/ui/states';
import { CommentsPanel } from './CommentsPanel';
import { useCommentPoster, type MentionableUser } from './collaboration';

/**
 * Discussion of a project (or of one task with `taskId`), staff (`base` = projects/{id}) or portal (`base` = portal/projects/{id}).
 * Loads the comments and the people who can be @mentioned, posts with mentions and attachments (PROJECT_COMMENT files).
 */
export function ProjectDiscussion({ base, queryKey, taskId, allowInternal, taskTitle }: {
  base: string; queryKey: QueryKey; taskId?: number | null; allowInternal?: boolean; taskTitle?: (id: number) => string | undefined;
}) {
  const key = [...queryKey, 'comments', taskId ?? 'all'];
  const comments = useQuery({ queryKey: key, queryFn: () => api.get<Comment[]>(`${base}/comments`, taskId ? { taskId } : undefined) });
  const people = useQuery({ queryKey: [...queryKey, 'mentionable'], queryFn: () => api.get<MentionableUser[]>(`${base}/mentionable`), staleTime: 60_000 });
  const { post, posting } = useCommentPoster({ postUrl: `${base}/comments`, entityType: 'PROJECT_COMMENT', taskId, invalidate: [[...queryKey, 'comments']] });
  if (comments.isLoading) return <LoadingState />;
  if (comments.error) return <ErrorState error={comments.error} onRetry={() => void comments.refetch()} />;
  return <CommentsPanel comments={comments.data} onPost={post} posting={posting} allowInternal={allowInternal} taskTitle={taskId ? undefined : taskTitle}
    mentionable={people.data} canAttach />;
}

/** Opens the discussion of one task (staff or portal). */
export function TaskCommentsButton({ onClick }: { onClick: () => void }) {
  const { t } = useTranslation();
  return <Button size="sm" variant="ghost" icon={<MessageSquare className="h-4 w-4" />} title={t('collab.taskDiscussion')} aria-label={t('collab.taskDiscussion')} onClick={onClick} />;
}

/** Dialog with the discussion of a single task, filtered by taskId. Customers only reach customer-visible tasks. */
export function TaskCommentsDrawer({ task, onClose, base, queryKey, allowInternal }: {
  task: Pick<ProjectTask, 'id' | 'title'> | null; onClose: () => void; base: string; queryKey: QueryKey; allowInternal?: boolean;
}) {
  const { t } = useTranslation();
  return (
    <Modal open={!!task} onClose={onClose} size="lg" title={task ? t('collab.taskDiscussionTitle', { title: task.title }) : ''}>
      {task && <ProjectDiscussion base={base} queryKey={queryKey} taskId={task.id} allowInternal={allowInternal} />}
    </Modal>
  );
}
