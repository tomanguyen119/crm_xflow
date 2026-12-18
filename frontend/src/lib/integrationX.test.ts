import { describe, expect, it } from 'vitest';
import vi from '@/i18n/vi';
import en from '@/i18n/en';
import {
  IntegrationScopeCodes, LegacyCallbackEventCodes, LicenseStatusCodes, OutboundEventCodes, TrialStatusCodes, codeKey, emptyRegisterForm, invalidIps, isHttpsUrl,
  licenseActions, overlapValid, registerPayload, splitCsv, toggle, trialActions, validateRegisterForm, validateSubscriptionForm, validateTrialForm,
} from './integrationX';

describe('integrationX helpers', () => {
  it('validates the registration form', () => {
    const f = { ...emptyRegisterForm(), code: 'Bad Code', name: ' ', scopes: [], ipAllowlist: '10.0.0.1, nope', rateLimitPerMinute: '0', website: 'ftp://x' };
    expect(validateRegisterForm(f)).toEqual({ code: 'invalid', name: 'required', scopes: 'required', ipAllowlist: 'invalid', rateLimitPerMinute: 'range', website: 'invalid' });
    const ok = { ...emptyRegisterForm(), code: 'hronline-web', name: 'HROnline', ipAllowlist: '203.0.113.0/24 , 203.0.113.0/24, 2001:db8::1' };
    expect(validateRegisterForm(ok)).toEqual({});
    expect(registerPayload(ok)).toMatchObject({ code: 'hronline-web', scopes: ['lead.write'], ipAllowlist: '203.0.113.0/24,2001:db8::1', rateLimitPerMinute: 60, website: null });
  });

  it('validates subscriptions, overlap hours and trial forms', () => {
    expect(validateSubscriptionForm({ name: '', url: 'http://site.vn/hook', eventTypes: [], isActive: true })).toEqual({ name: 'required', url: 'invalid', eventTypes: 'required' });
    expect(validateSubscriptionForm({ name: 'Main', url: 'https://site.vn/hook', eventTypes: ['trial.status_changed'], isActive: true })).toEqual({});
    expect(overlapValid('0')).toBe(true);
    expect(overlapValid('168')).toBe(true);
    expect(overlapValid('169')).toBe(false);
    expect(overlapValid('1.5')).toBe(false);
    expect(overlapValid('')).toBe(false);
    expect(validateTrialForm({ productId: null, durationDays: '400', trialPlan: '', notes: '' })).toEqual({ productId: 'required', durationDays: 'range' });
    expect(validateTrialForm({ productId: 3, durationDays: '14', trialPlan: 'PRO', notes: '' })).toEqual({});
  });

  it('mirrors the backend state machines', () => {
    expect(trialActions('REQUESTED')).toEqual(['activate', 'convert', 'cancel']);
    expect(trialActions('EXPIRED')).toEqual(['extend', 'convert']);
    expect(trialActions('CONVERTED')).toEqual([]);
    expect(licenseActions('ACTIVE')).toContain('reset');
    expect(licenseActions('ISSUED')).not.toContain('reset');
    expect(licenseActions('SUSPENDED')).toContain('reinstate');
    expect(licenseActions('REVOKED')).toEqual([]);
  });

  it('small utilities', () => {
    expect(splitCsv(' a, b ,,a ')).toEqual(['a', 'b']);
    expect(invalidIps('1.2.3.4, x.y')).toEqual(['x.y']);
    expect(isHttpsUrl('https://a.vn/x')).toBe(true);
    expect(isHttpsUrl('http://a.vn')).toBe(false);
    expect(toggle(['a'], 'b')).toEqual(['a', 'b']);
    expect(toggle(['a', 'b'], 'a')).toEqual(['b']);
    expect(codeKey('lead.status_changed')).toBe('lead_status_changed');
    expect(LegacyCallbackEventCodes).not.toContain('trial.status_changed');
  });

  it('has a translation for every scope, event and status in both languages', () => {
    for (const dict of [vi, en]) {
      const x = dict.integrationX as unknown as Record<string, Record<string, string>>;
      IntegrationScopeCodes.forEach((c) => expect(x.scopes[codeKey(c)]).toBeTruthy());
      OutboundEventCodes.forEach((c) => expect(x.events[codeKey(c)]).toBeTruthy());
      TrialStatusCodes.forEach((c) => expect(x.trialStatus[c]).toBeTruthy());
      LicenseStatusCodes.forEach((c) => expect(x.licenseStatus[c]).toBeTruthy());
      ['trial_invalid_transition', 'license_already_activated', 'subscription_inactive'].forEach((c) =>
        expect((dict.errors.codes as Record<string, string>)[c]).toBeTruthy());
    }
  });
});
