import i18n from '@/i18n';
import type { Notification } from '@/types/models';

/** Route of an entity a notification points at, when the server sent no link (types follow backend `NotificationService` usage). */
const entityRoutes: Record<string, string> = { CONTRACT: '/contracts', PAYMENT: '/payments', TICKET: '/tickets', PROJECT: '/projects', LEAD: '/leads' };

/** In-app route to open: the server's relative `link`, else the notification's entity (e.g. the contract or project of a *_DEPLOYMENT_CONDITION_LOST notification). */
export function notificationLink(n: Pick<Notification, 'link' | 'type' | 'entityType' | 'entityId'>): string | null {
  if (n.link && n.link.startsWith('/') && !n.link.startsWith('//')) return n.link;
  const base = n.entityType ? entityRoutes[n.entityType.toUpperCase()] : undefined;
  if (base && typeof n.entityId === 'number' && n.entityId > 0) return `${base}/${n.entityId}`;
  return null;
}

/** Translated label of a notification type that needs one (`topbar.notificationTypes.<TYPE>`), else null. */
export function notificationTypeLabel(type: string | null | undefined): string | null {
  if (!type) return null;
  const key = `topbar.notificationTypes.${type}`;
  return i18n.exists(key) ? i18n.t(key as never) : null;
}

/** Types shown as a warning (amber) in the bell. */
export const isWarningNotification = (type: string | null | undefined): boolean => !!type && type.endsWith('_DEPLOYMENT_CONDITION_LOST');
