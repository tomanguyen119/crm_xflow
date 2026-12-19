import { tx } from '@/lib/i18n-helpers';

/** SMS provider routing (eSMS / SpeedSMS) and Zalo notice workflows of the automation engine. */
export const SMS_PROVIDERS = ['ESMS', 'SPEEDSMS'] as const;
export type SmsProviderCode = (typeof SMS_PROVIDERS)[number];

export interface SmsProviderStatus { code: string; channel: string; configured: boolean; active: boolean; dailyLimit?: number | null }
export interface SmsRoutingState { active: string; providers: SmsProviderStatus[]; speedSmsCallbackUrl?: string | null; updatedAt?: string | null; updatedBy?: number | null }

export interface ZaloNoticeTemplateStatus {
  nodeId: string; templateCode: string; requireMapping: boolean; templateExists: boolean; mapped: boolean;
  providerTemplateId?: string | null; znsStatus?: string | null; optInKind?: string | null;
}
export interface ZaloNoticeWorkflow {
  workflowId: number; code: string; name: string; triggerEvent: string; triggerLabel?: string | null; status: string; isSystem: boolean;
  templates: ZaloNoticeTemplateStatus[]; ready: boolean;
}

/** Mapping state of one send_zalo node, as shown on the Zalo page. */
export type MappingState = 'ready' | 'unmapped' | 'notApproved' | 'missingTemplate' | 'fallback';

export function mappingState(t: ZaloNoticeTemplateStatus): MappingState {
  if (!t.templateExists) return 'missingTemplate';
  if (t.mapped && (!t.znsStatus || t.znsStatus === 'ENABLE')) return 'ready';
  if (!t.requireMapping) return 'fallback';
  return t.mapped ? 'notApproved' : 'unmapped';
}

/** Whether the workflow can be activated (every node that requires a mapping has an approved ZNS template). */
export function canActivate(w: ZaloNoticeWorkflow): boolean {
  return w.templates.every((t) => !t.requireMapping || mappingState(t) === 'ready');
}

/** Provider settings channel of an SMS provider code (the card on the providers page). */
export function smsProviderChannel(code: string): string {
  return code === 'SPEEDSMS' ? 'sms_speedsms' : 'sms';
}

/** Card title of the SMS provider settings (one card per adapter); other channels keep their default title. */
export function smsProviderTitle(channel: string): string | undefined {
  if (channel === 'sms') return tx('messagingX.sms.cardTitle', { provider: tx('messagingX.sms.provider.ESMS') });
  if (channel === 'sms_speedsms') return tx('messagingX.sms.cardTitle', { provider: tx('messagingX.sms.provider.SPEEDSMS') });
  return undefined;
}

/** Field labels of the SpeedSMS card: the shared provider labels plus its own fields. */
export function speedSmsFieldLabel(name: string): string {
  if (name === 'marketingSender' || name === 'sender' || name === 'smsType') return tx(`messagingX.sms.field.${name}`);
  return tx(`automation.providerField.${name}`, { defaultValue: name });
}
