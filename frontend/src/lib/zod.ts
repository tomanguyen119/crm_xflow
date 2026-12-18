import { z } from 'zod';
import i18n from '@/i18n';

/** Localised zod messages (vi/en) resolved at validation time. */
export function installZodErrorMap() {
  z.setErrorMap((issue, ctx) => {
    const t = i18n.t.bind(i18n);
    switch (issue.code) {
      case z.ZodIssueCode.too_small:
        if (issue.type === 'string') return { message: issue.minimum === 1 ? t('validation.required') : t('validation.minLength', { min: Number(issue.minimum) }) };
        if (issue.type === 'number') return { message: t('validation.min', { min: Number(issue.minimum) }) };
        if (issue.type === 'array') return { message: t('validation.atLeastOneLine') };
        break;
      case z.ZodIssueCode.too_big:
        if (issue.type === 'string') return { message: t('validation.maxLength', { max: Number(issue.maximum) }) };
        if (issue.type === 'number') return { message: t('validation.max', { max: Number(issue.maximum) }) };
        break;
      case z.ZodIssueCode.invalid_string:
        if (issue.validation === 'email') return { message: t('validation.email') };
        if (issue.validation === 'url') return { message: t('validation.url') };
        break;
      case z.ZodIssueCode.invalid_type:
        if (issue.received === 'undefined' || issue.received === 'null') return { message: t('validation.required') };
        if (issue.expected === 'number') return { message: t('validation.number') };
        break;
      default:
        break;
    }
    return { message: ctx.defaultError === 'Required' ? t('validation.required') : t('validation.invalid') };
  });
}

/** Optional numeric input: '' / null → null, otherwise a number. */
export const optionalNumber = (schema: z.ZodNumber = z.number()) =>
  z.preprocess((v) => (v === '' || v === null || v === undefined || (typeof v === 'number' && Number.isNaN(v)) ? null : Number(v)), schema.nullable());

/** Required numeric input coming from a text box. */
export const requiredNumber = (schema: z.ZodNumber = z.number()) =>
  z.preprocess((v) => (v === '' || v === null || v === undefined ? undefined : Number(v)), schema);

export const optionalEmail = z.union([z.literal(''), z.string().trim().email()]).optional();
export const optionalText = (max = 4000) => z.string().max(max).optional().nullable();

/** Converts '' to null for API bodies. */
export function emptyToNull<T extends Record<string, unknown>>(obj: T): T {
  const out: Record<string, unknown> = {};
  for (const [k, v] of Object.entries(obj)) out[k] = v === '' ? null : v;
  return out as T;
}
