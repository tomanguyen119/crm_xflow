import { afterEach, describe, expect, it } from 'vitest';
import i18n from '@/i18n';
import { ApiError } from './api';
import { applyFieldErrors, codeMessage, errorLink, errorMessage, localizeTitle, serverFieldErrors } from './errors';

const err = (status: number, code?: string, title?: string, extra: Record<string, unknown> = {}) => new ApiError(status, { status, code, title, ...extra });

describe('errorMessage', () => {
  afterEach(() => { void i18n.changeLanguage('vi'); });

  it('translates business codes instead of showing the English server title', () => {
    expect(errorMessage(err(422, 'deployment_not_ready', 'The contract is not ready'))).toMatch(/chưa đủ điều kiện triển khai/);
    expect(errorMessage(err(422, 'opportunity_has_contract', 'x'))).toMatch(/không thể mở lại/);
    expect(errorMessage(err(422, 'account_locked', 'locked'))).toMatch(/tạm khóa/);
    expect(errorMessage(err(422, 'ai_not_configured', 'x'))).toBe(i18n.t('ai.errors.ai_not_configured'));
  });

  it('falls back to the server title for unknown codes, picking the UI language half of bilingual titles', async () => {
    expect(errorMessage(err(422, 'brand_new_rule', 'Something specific happened'))).toBe('Something specific happened');
    expect(errorMessage(err(409, 'conflict', 'Email đã được sử dụng / E-mail is already in use.'))).toBe('Email đã được sử dụng');
    await i18n.changeLanguage('en');
    expect(errorMessage(err(409, 'conflict', 'Email đã được sử dụng / E-mail is already in use.'))).toBe('E-mail is already in use.');
    expect(errorMessage(err(422, 'billing_locked', 'x'))).toMatch(/Draft or Estimated/);
  });

  it('keeps a specific 403 message, uses the generic text only when there is none', () => {
    expect(errorMessage(err(403, 'target_has_more_permissions', 'x'))).toMatch(/có quyền mà bạn không có/);
    expect(errorMessage(err(403, 'forbidden', 'Separation of duties: a payment must be confirmed by someone else.'))).toMatch(/^Separation of duties/);
    expect(errorMessage(err(403, 'forbidden', 'You do not have permission to perform this action.'))).toBe(i18n.t('errors.forbidden'));
    expect(errorMessage(err(403))).toBe(i18n.t('errors.forbidden'));
  });

  it('has a translation for every business code the backend throws', () => {
    const codes = ['deployment_not_ready', 'change_request_closed', 'change_request_committed', 'billing_locked', 'quotation_not_approved', 'scope_not_confirmed',
      'invalid_status_transition', 'opportunity_has_contract', 'probability_locked', 'opportunity_lost', 'quotation_already_contracted', 'installment_amount_not_positive',
      'stage_unchanged', 'file_not_customer_visible', 'lead_converted', 'validation_failed', 'not_found', 'endpoint_change_forbidden', 'duplicate_customer',
      'ticket_not_a_defect', 'ticket_already_linked', 'bug_closed', 'customer_mismatch', 'meeting_cancelled'];
    for (const c of codes) expect(codeMessage(c), c).not.toBeNull();
    for (const lng of ['vi', 'en']) for (const c of codes) expect(i18n.exists(`errors.codes.${c}`, { lng }), `${lng}:${c}`).toBe(true);
  });

  it('links a duplicate to the existing record', () => {
    expect(errorLink(err(409, 'duplicate_customer', 'dup', { existingCustomerId: 42 }))).toEqual({ to: '/customers/42', label: i18n.t('errors.openExisting') });
    expect(errorLink(err(409, 'duplicate', 'dup'))).toBeNull();
    expect(localizeTitle('a / b / c')).toBe('a / b / c');
  });
});

describe('field errors', () => {
  const v = err(400, 'validation_failed', 'Invalid', { errors: { CurrentPassword: ['Mật khẩu hiện tại không đúng / Current password is incorrect.'], rowVersion: ['stale'] } });
  it('maps server field errors to camelCase keys, localised', () => {
    expect(serverFieldErrors(v)).toEqual({ currentPassword: 'Mật khẩu hiện tại không đúng', rowVersion: 'stale' });
  });
  it('reports success only when every error landed on a form field', () => {
    const set: string[] = [];
    expect(applyFieldErrors(v, (n) => set.push(String(n)), ['currentPassword'])).toBe(false);
    expect(set).toEqual(['currentPassword']);
    expect(applyFieldErrors(v, () => undefined, ['currentPassword', 'rowVersion'])).toBe(true);
  });
});
