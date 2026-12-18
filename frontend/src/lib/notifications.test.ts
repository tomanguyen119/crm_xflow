import { beforeAll, describe, expect, it } from 'vitest';
import i18n from '@/i18n';
import { isWarningNotification, notificationLink, notificationTypeLabel } from './notifications';

beforeAll(async () => { await i18n.changeLanguage('vi'); });

describe('notifications', () => {
  it('opens the server link, else the entity (contract for a lost deployment condition)', () => {
    expect(notificationLink({ type: 'TICKET_ASSIGNED', link: '/tickets/3', entityType: 'TICKET', entityId: 3 })).toBe('/tickets/3');
    expect(notificationLink({ type: 'CONTRACT_DEPLOYMENT_CONDITION_LOST', link: null, entityType: 'CONTRACT', entityId: 12 })).toBe('/contracts/12');
    expect(notificationLink({ type: 'X', link: 'https://evil.example', entityType: null, entityId: null })).toBeNull();
    expect(notificationLink({ type: 'X', link: '//evil.example', entityType: 'UNKNOWN', entityId: 1 })).toBeNull();
  });
  it('labels the deployment-condition types in both languages and nothing else', async () => {
    expect(notificationTypeLabel('CONTRACT_DEPLOYMENT_CONDITION_LOST')).toBe('Hợp đồng mất điều kiện triển khai');
    expect(notificationTypeLabel('PROJECT_DEPLOYMENT_CONDITION_RESTORED')).toBe('Dự án đủ điều kiện triển khai trở lại');
    await i18n.changeLanguage('en');
    expect(notificationTypeLabel('PROJECT_DEPLOYMENT_CONDITION_LOST')).toBe('Project deployment condition lost');
    await i18n.changeLanguage('vi');
    expect(notificationTypeLabel('TICKET_ASSIGNED')).toBeNull();
    expect(notificationTypeLabel(null)).toBeNull();
    expect(isWarningNotification('CONTRACT_DEPLOYMENT_CONDITION_LOST')).toBe(true);
    expect(isWarningNotification('PROJECT_DEPLOYMENT_CONDITION_LOST')).toBe(true);
    expect(isWarningNotification('PROJECT_DEPLOYMENT_CONDITION_RESTORED')).toBe(false);
  });
});
