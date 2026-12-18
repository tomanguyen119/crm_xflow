import { beforeAll, describe, expect, it } from 'vitest';
import i18n from '@/i18n';
import { isWarningNotification, notificationLink, notificationTypeLabel } from './notifications';

beforeAll(async () => { await i18n.changeLanguage('vi'); });

describe('notifications', () => {
  it('opens the server link, else the entity (contract for a lost deployment condition)', () => {
    expect(notificationLink({ type: 'TICKET_ASSIGNED', link: '/tickets/3', entityType: 'TICKET', entityId: 3 })).toBe('/tickets/3');
    expect(notificationLink({ type: 'DEPLOYMENT_CONDITION_LOST', link: null, entityType: 'CONTRACT', entityId: 12 })).toBe('/contracts/12');
    expect(notificationLink({ type: 'X', link: 'https://evil.example', entityType: null, entityId: null })).toBeNull();
    expect(notificationLink({ type: 'X', link: '//evil.example', entityType: 'UNKNOWN', entityId: 1 })).toBeNull();
  });
  it('labels DEPLOYMENT_CONDITION_LOST in both languages and nothing else', async () => {
    expect(notificationTypeLabel('DEPLOYMENT_CONDITION_LOST')).toBe('Mất điều kiện triển khai');
    await i18n.changeLanguage('en');
    expect(notificationTypeLabel('DEPLOYMENT_CONDITION_LOST')).toBe('Deployment condition lost');
    await i18n.changeLanguage('vi');
    expect(notificationTypeLabel('TICKET_ASSIGNED')).toBeNull();
    expect(notificationTypeLabel(null)).toBeNull();
    expect(isWarningNotification('DEPLOYMENT_CONDITION_LOST')).toBe(true);
  });
});
