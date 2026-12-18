import { useRef, useState } from 'react';
import { Download, Trash2, Upload } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { formatBytes, formatDateTime } from '@/lib/format';
import { useApiMutation, usePaged } from '@/lib/hooks';
import { errorMessage } from '@/lib/errors';
import { useToast } from '@/lib/toast';
import type { FileItem } from '@/types/models';
import { Button } from '@/components/ui/Button';
import { Card } from '@/components/ui/Card';
import { StatusBadge } from '@/components/ui/Badge';
import { DataTable } from '@/components/ui/DataTable';
import { Input } from '@/components/ui/form';
import { ConfirmDialog } from '@/components/ui/Modal';

export function FilesPanel({ entityType, entityId, canUpload = true }: { entityType: string; entityId: number; canUpload?: boolean }) {
  const { t } = useTranslation();
  const toast = useToast();
  const input = useRef<HTMLInputElement>(null);
  const [category, setCategory] = useState('');
  const [replace, setReplace] = useState<FileItem | null>(null);
  const [toDelete, setToDelete] = useState<FileItem | null>(null);
  const list = usePaged<FileItem>('files', { entityType, entityId });
  const upload = useApiMutation({
    fn: (file: File) => {
      const fd = new FormData();
      fd.append('entityType', entityType);
      fd.append('entityId', String(entityId));
      if (category) fd.append('category', category);
      if (replace) fd.append('previousFileId', String(replace.id));
      fd.append('file', file);
      return api.post('files', fd);
    },
    invalidate: [['files']],
    success: t('files.uploaded'),
    onSuccess: () => setReplace(null),
  });
  const remove = useApiMutation({ fn: (id: number) => api.del(`files/${id}`), invalidate: [['files']], success: t('common.deleted'), onSuccess: () => setToDelete(null) });
  const download = (f: FileItem) => api.download(`files/${f.id}/download`, f.fileName).catch((e) => toast.error(errorMessage(e)));

  return (
    <Card
      title={t('files.title')}
      bodyClassName="p-0"
      actions={canUpload && (
        <>
          <Input className="h-8 w-36" placeholder={t('files.category')} value={category} onChange={(e) => setCategory(e.target.value)} />
          <Button size="sm" icon={<Upload className="h-4 w-4" />} loading={upload.isPending} onClick={() => { setReplace(null); input.current?.click(); }}>{t('files.upload')}</Button>
        </>
      )}
    >
      <input ref={input} type="file" className="hidden" onChange={(e) => { const f = e.target.files?.[0]; if (f) upload.mutate(f); e.target.value = ''; }} />
      <DataTable<FileItem>
        rows={list.data?.items}
        loading={list.isLoading}
        error={list.error}
        empty={<div className="py-6 text-center text-sm text-slate-500">{t('files.empty')}</div>}
        columns={[
          { key: 'fileName', header: t('files.fileName'), render: (f) => <button type="button" className="text-brand-700 hover:underline" onClick={() => void download(f)}>{f.fileName}</button> },
          { key: 'category', header: t('files.category') },
          { key: 'versionNo', header: t('files.version'), align: 'center' },
          { key: 'sizeBytes', header: t('files.size'), align: 'right', render: (f) => formatBytes(f.sizeBytes) },
          { key: 'scanStatus', header: t('files.scan'), render: (f) => <StatusBadge group="scanStatus" code={f.scanStatus} /> },
          { key: 'createdAt', header: t('files.uploadedAt'), render: (f) => formatDateTime(f.createdAt) },
          {
            key: 'actions', header: '', align: 'right', render: (f) => (
              <div className="flex justify-end gap-1">
                <Button size="sm" variant="ghost" icon={<Download className="h-4 w-4" />} onClick={() => void download(f)} aria-label={t('common.download')} />
                {canUpload && <Button size="sm" variant="ghost" icon={<Upload className="h-4 w-4" />} title={t('files.newVersion')} onClick={() => { setReplace(f); input.current?.click(); }} />}
                {canUpload && <Button size="sm" variant="ghost" icon={<Trash2 className="h-4 w-4 text-red-500" />} onClick={() => setToDelete(f)} aria-label={t('common.delete')} />}
              </div>
            ),
          },
        ]}
      />
      <ConfirmDialog open={!!toDelete} onClose={() => setToDelete(null)} danger loading={remove.isPending} onConfirm={() => toDelete && remove.mutate(toDelete.id)} />
    </Card>
  );
}
