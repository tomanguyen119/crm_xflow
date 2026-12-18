import { useState } from 'react';
import { Copy, ShieldAlert } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { useToast } from '@/lib/toast';
import { Button } from '@/components/ui/Button';
import { Checkbox } from '@/components/ui/form';
import { Modal } from '@/components/ui/Modal';

export function CopyField({ label, value }: { label: string; value: string }) {
  const { t } = useTranslation();
  const toast = useToast();
  return (
    <div>
      <div className="mb-1 text-xs font-medium text-slate-600">{label}</div>
      <div className="flex gap-2">
        <code className="flex-1 break-all rounded-md border border-slate-200 bg-slate-50 px-3 py-2 font-mono text-xs text-slate-800" data-testid={`secret-${label}`}>{value}</code>
        <Button variant="secondary" size="sm" icon={<Copy className="h-4 w-4" />} onClick={() => void navigator.clipboard?.writeText(value).then(() => toast.success(t('common.copied')))}>{t('common.copy')}</Button>
      </div>
    </div>
  );
}

/** Shows one-time secrets. The dialog can only be closed after the user confirms they stored them. */
export function SecretRevealDialog({ open, onClose, title, secrets }: { open: boolean; onClose: () => void; title: string; secrets: { label: string; value: string }[] }) {
  const { t } = useTranslation();
  const [ack, setAck] = useState(false);
  const close = () => { setAck(false); onClose(); };
  return (
    <Modal open={open} onClose={close} dismissable={false} title={title} footer={<Button disabled={!ack} onClick={close}>{t('common.close')}</Button>}>
      <div className="space-y-4">
        <div className="flex gap-2 rounded-md border border-amber-200 bg-amber-50 p-3 text-sm text-amber-900"><ShieldAlert className="h-5 w-5 shrink-0" />{t('integration.shownOnce')}</div>
        {secrets.map((s) => <CopyField key={s.label} label={s.label} value={s.value} />)}
        <Checkbox label={t('integration.savedSecrets')} checked={ack} onChange={(e) => setAck(e.target.checked)} />
      </div>
    </Modal>
  );
}
