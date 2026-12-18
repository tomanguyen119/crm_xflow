import { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { OpportunityStages } from '@/lib/codes';
import { enumLabel } from '@/lib/i18n-helpers';
import { Button } from '@/components/ui/Button';
import { EnumSelect, Field, Textarea } from '@/components/ui/form';
import { Modal } from '@/components/ui/Modal';

export interface StageChange { stage: string; note?: string | null; winLossReason?: string | null }

/** Asks for a note and — for WON/LOST — a mandatory win/loss reason. When `fixedStage` is set the stage selector is hidden. */
export function StageDialog({ open, onClose, onSubmit, currentStage, fixedStage, loading }: { open: boolean; onClose: () => void; onSubmit: (c: StageChange) => void; currentStage?: string; fixedStage?: string | null; loading?: boolean }) {
  const { t } = useTranslation();
  const [stage, setStage] = useState(fixedStage ?? currentStage ?? 'NEW');
  const [note, setNote] = useState('');
  const [reason, setReason] = useState('');
  const [touched, setTouched] = useState(false);
  useEffect(() => {
    if (open) { setStage(fixedStage ?? currentStage ?? 'NEW'); setNote(''); setReason(''); setTouched(false); }
  }, [open, fixedStage, currentStage]);
  const closing = stage === 'WON' || stage === 'LOST';
  const invalid = closing && !reason.trim();
  return (
    <Modal open={open} onClose={onClose} title={fixedStage ? t('opportunities.moveTo', { stage: enumLabel('stage', fixedStage) }) : t('opportunities.changeStage')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button loading={loading} disabled={!fixedStage && stage === currentStage} onClick={() => { setTouched(true); if (!invalid) onSubmit({ stage, note: note || null, winLossReason: closing ? reason.trim() : null }); }}>{t('common.confirm')}</Button></>}>
      <div className="space-y-3">
        {!fixedStage && <Field label={t('opportunities.stage')}><EnumSelect group="stage" codes={OpportunityStages} placeholder={false} value={stage} onChange={(e) => setStage(e.target.value)} /></Field>}
        {closing && (
          <Field label={stage === 'WON' ? t('opportunities.wonReason') : t('opportunities.lostReason')} required error={touched && invalid ? t('opportunities.reasonRequired') : undefined}>
            <Textarea autoFocus value={reason} onChange={(e) => setReason(e.target.value)} invalid={touched && invalid} />
          </Field>
        )}
        <Field label={t('common.note')}><Textarea value={note} onChange={(e) => setNote(e.target.value)} /></Field>
      </div>
    </Modal>
  );
}
