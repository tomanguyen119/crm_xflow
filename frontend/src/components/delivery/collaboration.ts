import { useState } from 'react';
import { useQueryClient, type QueryKey } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { errorMessage } from '@/lib/errors';
import { useToast } from '@/lib/toast';
import type { FileItem } from '@/types/models';

/** A person who can be @mentioned (project team / ticket support staff), as returned by the `mentionable` endpoints. */
export interface MentionableUser { userId: number; fullName: string; role?: string | null }

/** What the comment box hands to its owner. Files are uploaded after the comment exists (they are attached to it). */
export interface PostComment { body: string; isInternal: boolean; parentId?: number | null; mentionUserIds?: number[]; files?: File[] }

/** File types the server accepts (FileTypePolicy) — used as the picker's `accept` list. */
export const ATTACHMENT_ACCEPT = '.pdf,.doc,.docx,.xls,.xlsx,.csv,.ppt,.pptx,.png,.jpg,.jpeg,.gif,.webp,.mp4,.zip,.txt';

/**
 * Uploads files to an entity (virus-scanned server side). Returns the files that failed with a readable reason; a refused
 * file (infected, too large, wrong type) does not stop the others.
 */
export async function uploadFiles(entityType: string, entityId: number, files: File[]): Promise<{ file: File; error: string }[]> {
  const failed: { file: File; error: string }[] = [];
  for (const file of files) {
    const fd = new FormData();
    fd.append('entityType', entityType);
    fd.append('entityId', String(entityId));
    fd.append('file', file);
    try { await api.post<FileItem>('files', fd); } catch (e) { failed.push({ file, error: errorMessage(e) }); }
  }
  return failed;
}

/** Keeps only the mentions whose "@Full Name" is still in the text (the user may have deleted it after picking). */
export function mentionsInBody(body: string, picked: MentionableUser[]): number[] {
  return [...new Set(picked.filter((m) => body.includes(`@${m.fullName}`)).map((m) => m.userId))];
}

/**
 * Posts a comment to `postUrl` (body, internal flag, reply target, task, mentions), then uploads the chosen files as
 * attachments of the new comment (`entityType` PROJECT_COMMENT / TICKET_COMMENT) and refreshes `invalidate`.
 */
export function useCommentPoster({ postUrl, entityType, taskId, invalidate }: { postUrl: string; entityType: 'PROJECT_COMMENT' | 'TICKET_COMMENT'; taskId?: number | null; invalidate: QueryKey[] }) {
  const { t } = useTranslation();
  const toast = useToast();
  const qc = useQueryClient();
  const [posting, setPosting] = useState(false);
  const post = async (c: PostComment) => {
    setPosting(true);
    try {
      const res = await api.post<{ id: number }>(postUrl, {
        body: c.body, isInternal: c.isInternal, parentId: c.parentId ?? null, taskId: taskId ?? null, mentionUserIds: c.mentionUserIds?.length ? c.mentionUserIds : null,
      });
      const failed = c.files?.length ? await uploadFiles(entityType, res.id, c.files) : [];
      failed.forEach((f) => toast.error(t('collab.uploadFailed', { name: f.file.name, error: f.error })));
    } finally {
      setPosting(false);
      invalidate.forEach((k) => void qc.invalidateQueries({ queryKey: k }));
    }
  };
  return { post, posting };
}
