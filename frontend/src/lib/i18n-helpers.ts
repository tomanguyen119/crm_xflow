import { useCallback } from 'react';
import { useTranslation } from 'react-i18next';
import i18n from '@/i18n';

type LooseT = (key: string, options?: Record<string, unknown>) => string;

/** Translate a key computed at runtime (enum labels etc.). Falls back to `defaultValue` or the key itself. */
export function tx(key: string, options?: Record<string, unknown>): string {
  return (i18n.t as unknown as LooseT)(key, options);
}

export type EnumGroup =
  | 'productLine' | 'leadStatus' | 'grade' | 'priority' | 'requestType' | 'sourceChannel' | 'stage' | 'customerStatus' | 'contactRole'
  | 'activityType' | 'entityType' | 'taskStatus' | 'productCategory' | 'licenseModel' | 'itemType' | 'quotationType' | 'quotationStatus'
  | 'contractType' | 'contractStatus' | 'scheduleStatus' | 'paymentMethod' | 'paymentSource' | 'paymentStatus' | 'refundMethod' | 'refundStatus' | 'requestStatus'
  | 'webhookStatus' | 'syncStatus' | 'workflowStatus' | 'executionStatus' | 'channel' | 'purpose' | 'messageStatus' | 'dataScope'
  | 'scanStatus' | 'discoveryStatus' | 'userType' | 'language' | 'nodeType' | 'report'
  | 'projectStatus' | 'health' | 'projectRole' | 'projectTaskStatus' | 'dependencyType' | 'approvalType' | 'approvalStatus' | 'dataCategory' | 'dataStatus' | 'ticketType' | 'ticketPriority' | 'ticketStatus' | 'ticketChannel' | 'scopeDecision' | 'crStatus' | 'kbStatus'
  | 'campaignStatus' | 'recipientStatus' | 'skipReason' | 'segmentEntity' | 'segmentMatch' | 'segmentOp' | 'segmentField'
  | 'aiAgent' | 'aiActionType' | 'aiActionStatus' | 'aiOutcome' | 'aiConvStatus';

export function enumLabel(group: EnumGroup, code: string | null | undefined): string {
  if (code === null || code === undefined || code === '') return '—';
  return tx(`enums.${group}.${code}`, { defaultValue: code });
}

/** Hook variant that re-renders on language change. */
export function useEnumLabel() {
  const { i18n: inst } = useTranslation();
  // eslint-disable-next-line react-hooks/exhaustive-deps
  return useCallback((group: EnumGroup, code: string | null | undefined) => enumLabel(group, code), [inst.language]);
}
