import { describe, expect, it } from 'vitest';
import {
  addBlock, applyTexts, collectTexts, designFields, domainFormBody, emptyDesign, insertMergeField, moveBlock, parseDesign, removeBlock, sampleContext,
  validateDomainForm, webhookUrl, type Design, type SendingDomainForm,
} from './emailX';

const form = (o: Partial<SendingDomainForm> = {}): SendingDomainForm => ({
  domain: 'mail.xflow.vn', provider: 'SMTP', fromEmail: 'sales@mail.xflow.vn', fromName: '', replyTo: '', spfInclude: '', dkimSelector: '', isDefault: false, ...o,
});

describe('sending domain form', () => {
  it('accepts a valid domain and sender', () => {
    expect(validateDomainForm(form())).toEqual({});
  });
  it('rejects a sender outside the domain and invalid input', () => {
    expect(validateDomainForm(form({ fromEmail: 'sales@other.vn' })).fromEmail).toBe('emailX.domains.fromMustMatch');
    expect(validateDomainForm(form({ domain: 'not a domain' })).domain).toBe('validation.invalid');
    expect(validateDomainForm(form({ domain: '', fromEmail: '' }))).toEqual({ domain: 'validation.required', fromEmail: 'validation.required' });
    expect(validateDomainForm(form({ replyTo: 'nope' })).replyTo).toBe('validation.email');
  });
  it('builds the API body: SMTP-only fields dropped for API providers, blanks become null', () => {
    expect(domainFormBody(form({ domain: ' Mail.XFlow.vn ', spfInclude: '_spf.google.com' }))).toMatchObject({ domain: 'mail.xflow.vn', spfInclude: '_spf.google.com', fromName: null });
    expect(domainFormBody(form({ provider: 'SENDGRID', spfInclude: '_spf.google.com', dkimSelector: 'google' }))).toMatchObject({ spfInclude: null, dkimSelector: null });
  });
  it('builds the public webhook URL from the API base', () => {
    expect(webhookUrl('sendgrid', 'https://crm.xflow.vn')).toBe('https://crm.xflow.vn/api/public/email-events/sendgrid');
  });
});

describe('designer helpers', () => {
  const design = (): Design => ({
    version: 1, settings: {},
    blocks: [
      { type: 'header', title: 'xFlow' },
      { type: 'text', text: 'Xin chào {{fullName}}' },
      { type: 'columns', columns: [{ blocks: [{ type: 'text', text: 'A' }] }, { blocks: [{ type: 'image', src: 'https://x/a.png' }, { type: 'text', text: 'B' }] }] },
      { type: 'footer', text: 'xFlow' },
    ],
  });

  it('keeps the footer last and mandatory', () => {
    const d = addBlock(design(), 'button', 'vi');
    expect(d.blocks.map((b) => b.type)).toEqual(['header', 'text', 'columns', 'button', 'footer']);
    expect(addBlock(d, 'footer', 'vi')).toBe(d);
    expect(removeBlock(d, 4)).toBe(d);
    expect(moveBlock(d, 3, 1)).toBe(d);
    expect(moveBlock(d, 4, -1)).toBe(d);
    expect(moveBlock(d, 1, -1).blocks.map((b) => b.type)).toEqual(['text', 'header', 'columns', 'button', 'footer']);
    expect(emptyDesign('en').blocks.at(-1)).toMatchObject({ type: 'footer', unsubscribeLabel: 'Unsubscribe' });
  });

  it('collects and applies text blocks in document order, including columns', () => {
    const d = design();
    expect(collectTexts(d).map((x) => x.text)).toEqual(['Xin chào {{fullName}}', 'A', 'B']);
    const next = applyTexts(d, ['Hello {{fullName}}', 'One', 'Two']);
    expect(collectTexts(next).map((x) => x.text)).toEqual(['Hello {{fullName}}', 'One', 'Two']);
    expect(collectTexts(d).map((x) => x.text)).toEqual(['Xin chào {{fullName}}', 'A', 'B']); // original untouched
    const generated = applyTexts(d, ['1', '2', '3', '4', '5'], true);
    expect(generated.blocks.map((b) => b.type)).toEqual(['header', 'text', 'text', 'text', 'columns', 'footer']);
    expect(collectTexts(generated).map((x) => x.text)).toEqual(['1', '4', '5', '2', '3']);
  });

  it('inserts merge fields at the caret and builds a sample context', () => {
    expect(insertMergeField('Chào !', 'fullName', 5)).toEqual({ value: 'Chào {{fullName}}!', caret: 17 });
    expect(insertMergeField('abc', 'x', null).value).toBe('abc{{x}}');
    const fields = designFields(design(), 'Báo giá {{quotationCode}}');
    expect(fields.sort()).toEqual(['fullName', 'quotationCode']);
    const ctx = sampleContext([...fields, 'unsubscribeUrl'], [{ key: 'fullName', group: 'contact', labelVi: 'Họ tên', labelEn: 'Full name' }], 'en');
    expect(ctx).toEqual({ fullName: '[Full name]', quotationCode: '[quotationCode]' });
  });

  it('parses stored designs defensively', () => {
    expect(parseDesign(null)).toBeNull();
    expect(parseDesign('{bad')).toBeNull();
    expect(parseDesign('{"blocks":"x"}')).toBeNull();
    expect(parseDesign(JSON.stringify(design()))?.blocks).toHaveLength(4);
  });
});
