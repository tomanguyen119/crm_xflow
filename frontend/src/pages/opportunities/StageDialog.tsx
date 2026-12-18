import { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { enumLabel } from '@/lib/i18n-helpers';
import { checkStageChange, isClosedStage, stageTargets } from '@/lib/opportunities';
import { Button } from '@/components/ui/Button';
import { EnumSelect, Field, Textarea } from '@/components/ui/form';
import { Modal } from '@/components/ui/Modal';

export interface StageChange { stage: string; note?: string | null; winLossReason?: string | null }

/**
 * Asks for a note and — for WON/LOST — a mandatory win/loss reason. Reopening a closed deal needs `canReopen`
 * (opportunities.reopen) and the note becomes the required reopen reason. When `fixedStage` is set the selector is hidden.
 */
export function StageDialog({ open, onClose, onSubmit, currentStage, fixedStage, loading, canReopen = false }: {
  open: boolean; onClose: () => void; onSubmit: (c: StageChange) => void; currentStage?: string; fixedStage?: string | null; loading?: boolean; canReopen?: boolean;
}) {
  const { t } = useTranslation();
  const [stage, setStage] = useState(fixedStage ?? currentStage ?? 'NEW');
  const [note, setNote] = useState('');
  const [reason, setReason] = useState('');
  const [touched, setTouched] = useState(false);
  useEffect(() => {
    if (open) { setStage(fixedStage ?? currentStage ?? 'NEW'); setNote(''); setReason(''); setTouched(false); }
  }, [open, fixedStage, currentStage]);
  const from = currentStage ?? '';
  const check = from ? checkStageChange(from, stage, canReopen) : { allowed: stage !== '', reopen: false, needsWinLossReason: isClosedStage(stage) };
  const closing = isClosedStage(stage);
  const reopen = check.allowed && 'reopen' in check && check.reopen;
  const invalid = !check.allowed || (closing && !reason.trim()) || (reopen && !note.trim());
  const lockedClosed = isClosedStage(from) && !canReopen;
  return (
    <Modal open={open} onClose={onClose} title={fixedStage ? t('opportunities.moveTo', { stage: enumLabel('stage', fixedStage) }) : t('opportunities.changeStage')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button loading={loading} disabled={!check.allowed} onClick={() => { setTouched(true); if (!invalid) onSubmit({ stage, note: note.trim() || null, winLossReason: closing ? reason.trim() : null }); }}>{t('common.confirm')}</Button></>}>
      <div className="space-y-3">
        {lockedClosed && <p className="rounded-md bg-amber-50 px-3 py-2 text-sm text-amber-800" role="status">{t('opportunities.reopenForbidden')}</p>}
        {!fixedStage && <Field label={t('opportunities.stage')}><EnumSelect group="stage" codes={stageTargets(from || stage, canReopen)} placeholder={false} value={stage} disabled={lockedClosed} onChange={(e) => setStage(e.target.value)} /></Field>}
        {reopen && <p className="rounded-md bg-sky-50 px-3 py-2 text-xs text-sky-800">{t('opportunities.reopenHint', { stage: enumLabel('stage', from) })}</p>}
        {closing && (
          <Field label={stage === 'WON' ? t('opportunities.wonReason') : t('opportunities.lostReason')} required error={touched && !reason.trim() ? t('opportunities.reasonRequired') : undefined}>
            <Textarea autoFocus value={reason} onChange={(e) => setReason(e.target.value)} invalid={touched && !reason.trim()} />
          </Field>
        )}
        <Field label={reopen ? t('opportunities.reopenReason') : t('common.note')} required={reopen} error={touched && reopen && !note.trim() ? t('opportunities.reasonRequired') : undefined}>
          <Textarea value={note} onChange={(e) => setNote(e.target.value)} invalid={touched && reopen && !note.trim()} />
        </Field>
      </div>
    </Modal>
  );
}
