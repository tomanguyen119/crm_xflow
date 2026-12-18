import { useState } from 'react';
import { Download, Upload } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { errorMessage } from '@/lib/errors';
import { useApiMutation } from '@/lib/hooks';
import { useToast } from '@/lib/toast';
import { Button } from '@/components/ui/Button';
import { Field } from '@/components/ui/form';
import { Modal } from '@/components/ui/Modal';
import { Badge } from '@/components/ui/Badge';

interface ImportResult { created: number; duplicates: number; errors: { row: number; message: string }[] }

export function LeadImportDialog({ open, onClose }: { open: boolean; onClose: () => void }) {
  const { t } = useTranslation();
  const toast = useToast();
  const [file, setFile] = useState<File | null>(null);
  const [result, setResult] = useState<ImportResult | null>(null);
  const run = useApiMutation({
    fn: (f: File) => {
      const fd = new FormData();
      fd.append('file', f);
      return api.post<ImportResult>('leads/import', fd);
    },
    invalidate: [['leads']],
    success: false,
    onSuccess: (r) => setResult(r),
  });
  const close = () => {
    setFile(null);
    setResult(null);
    onClose();
  };
  return (
    <Modal open={open} onClose={close} title={t('leads.importTitle')} size="lg"
      footer={<><Button variant="secondary" onClick={close}>{t('common.close')}</Button><Button icon={<Upload className="h-4 w-4" />} disabled={!file} loading={run.isPending} onClick={() => file && run.mutate(file)}>{t('common.upload')}</Button></>}>
      <div className="space-y-4">
        <Button variant="secondary" icon={<Download className="h-4 w-4" />} onClick={() => api.download('leads/import-template', 'lead-import-template.xlsx').catch((e) => toast.error(errorMessage(e)))}>
          {t('leads.downloadTemplate')}
        </Button>
        <Field label={t('leads.chooseFile')}>
          <input type="file" accept=".xlsx,.csv" className="text-sm" onChange={(e) => { setFile(e.target.files?.[0] ?? null); setResult(null); }} />
        </Field>
        {result && (
          <div className="rounded-lg border border-slate-200 p-3" data-testid="import-result">
            <div className="mb-2 text-sm font-semibold text-slate-800">{t('leads.importResult')}</div>
            <div className="flex flex-wrap gap-2">
              <Badge tone="success">{t('leads.importCreated', { count: result.created })}</Badge>
              <Badge tone="warning">{t('leads.importDuplicates', { count: result.duplicates })}</Badge>
              <Badge tone={result.errors?.length ? 'danger' : 'neutral'}>{t('leads.importErrors', { count: result.errors?.length ?? 0 })}</Badge>
            </div>
            {result.errors?.length > 0 && (
              <table className="mt-3 w-full text-sm">
                <thead><tr className="text-left text-xs text-slate-500"><th className="w-16 py-1">{t('leads.row')}</th><th>{t('integration.errorMessage')}</th></tr></thead>
                <tbody>{result.errors.map((e, i) => <tr key={i} className="border-t border-slate-100"><td className="py-1">{e.row}</td><td className="text-red-700">{e.message}</td></tr>)}</tbody>
              </table>
            )}
          </div>
        )}
      </div>
    </Modal>
  );
}
