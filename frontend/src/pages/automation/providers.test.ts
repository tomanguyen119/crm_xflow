import { describe, expect, it } from 'vitest';
import { changesEndpoint, providerChanges, type ProviderField } from './MessagingPages';

const fields: ProviderField[] = [
  { name: 'host', secret: false, required: true, endpoint: true },
  { name: 'port', secret: false, required: true, default: '587', endpoint: true },
  { name: 'username', secret: false, required: false },
  { name: 'password', secret: true, required: false },
  { name: 'fromName', secret: false, required: false, default: 'xFlow AI' },
];
const stored = { host: 'smtp.example.com', port: '587', username: 'crm', password: '********', fromName: null };

describe('providerChanges', () => {
  it('returns null when nothing changed and a masked secret was left blank', () => {
    expect(providerChanges(fields, stored, { host: 'smtp.example.com', port: '587', username: 'crm', password: '', fromName: '' })).toBeNull();
  });
  it('sends only changed plain fields as a flat dictionary, blank clears to null', () => {
    expect(providerChanges(fields, stored, { host: 'smtp.example.com', port: '587', username: '', password: '', fromName: 'Sales' }))
      .toEqual({ username: null, fromName: 'Sales' });
  });
  it('sends a secret only when re-entered', () => {
    expect(providerChanges(fields, stored, { host: 'smtp.example.com', port: '587', username: 'crm', password: ' s3cret ', fromName: '' }))
      .toEqual({ password: 's3cret' });
  });
});

describe('changesEndpoint', () => {
  it('flags an endpoint change (stored secrets will be cleared unless re-entered)', () => {
    const body = providerChanges(fields, stored, { host: 'mail.other.vn', port: '587', username: 'crm', password: '', fromName: '' });
    expect(body).toEqual({ host: 'mail.other.vn' });
    expect(changesEndpoint(fields, body)).toBe(true);
    expect(changesEndpoint(fields, { fromName: 'x' })).toBe(false);
    expect(changesEndpoint(fields, null)).toBe(false);
  });
});
