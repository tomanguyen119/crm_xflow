import type { FieldValues, Path, UseFormSetError } from 'react-hook-form';
import i18n from '@/i18n';
import { ApiError } from './api';

/** Default English title of a bare ForbiddenException / permission filter — not worth showing over the translated text. */
const GENERIC_FORBIDDEN = /^(forbidden|you do not have permission to perform this action\.?)$/i;

/**
 * Many server titles are bilingual "Tiếng Việt / English". Picks the half for the UI language; other titles are returned as-is.
 */
export function localizeTitle(title: string, lang: string = i18n.language): string {
  const parts = title.split(' / ');
  if (parts.length !== 2 || !parts[0].trim() || !parts[1].trim()) return title;
  return (lang.startsWith('en') ? parts[1] : parts[0]).trim();
}

/** Translated text for a business error `code` (`errors.codes.*`, AI codes under `ai.errors.*`), or null when unknown. */
export function codeMessage(code: string | undefined | null): string | null {
  if (!code) return null;
  if (code.startsWith('ai_') && i18n.exists(`ai.errors.${code}`)) return i18n.t(`ai.errors.${code}` as never);
  if (i18n.exists(`errors.codes.${code}`)) return i18n.t(`errors.codes.${code}` as never);
  return null;
}

/** Link to the record a 409 duplicate points at (`existingCustomerId`, `existingLeadId`, `existingContactId`). */
export function errorLink(err: unknown): { to: string; label: string } | null {
  if (!(err instanceof ApiError) || !err.problem) return null;
  const p = err.problem as Record<string, unknown>;
  const routes: [string, string][] = [['existingCustomerId', 'customers'], ['existingLeadId', 'leads'], ['existingContactId', 'contacts'], ['existingOpportunityId', 'opportunities']];
  for (const [key, route] of routes) {
    const id = p[key];
    if (typeof id === 'number' || (typeof id === 'string' && /^\d+$/.test(id))) {
      return { to: route === 'contacts' ? `/contacts?search=${id}` : `/${route}/${id}`, label: i18n.t('errors.openExisting') };
    }
  }
  return null;
}

/** Localised, user-facing message for any error thrown by the API client. */
export function errorMessage(err: unknown): string {
  const t = i18n.t.bind(i18n);
  if (err instanceof ApiError) {
    const title = err.problem?.title ? localizeTitle(err.problem.title) : '';
    if (err.status === 401) return codeMessage(err.code) ?? t('errors.unauthorized');
    if (err.status === 403) {
      const specific = err.code && err.code !== 'forbidden' ? codeMessage(err.code) : null;
      if (specific) return specific;
      // keep the server's explanation (e.g. separation of duties); the generic text only when there is none
      return title && !GENERIC_FORBIDDEN.test(err.problem?.title ?? '') ? title : t('errors.forbidden');
    }
    if (err.status === 404) return t('errors.notFound');
    if (err.status === 409 && (err.code === 'conflict' || err.code === 'concurrency')) return title || t('errors.conflict');
    if (err.status >= 500) return t('errors.server');
    if (err.status === 400 && err.errors && Object.keys(err.errors).length) {
      const first = Object.values(err.errors)[0]?.[0];
      const head = codeMessage(err.code) ?? (title || t('errors.validation'));
      const detail = first ? localizeTitle(first) : '';
      return detail && detail !== head ? `${head} — ${detail}` : head;
    }
    return codeMessage(err.code) ?? (title || t('errors.validation'));
  }
  if (err instanceof TypeError) return t('errors.network');
  if (err instanceof Error) return err.message;
  return t('common.error');
}

const camel = (k: string) => k.replace(/^\$\./, '').split('.').map((p) => p.charAt(0).toLowerCase() + p.slice(1)).join('.');

/** RFC7807 `errors` as `{field: message}` with camelCased keys (for forms not built on react-hook-form). */
export function serverFieldErrors(err: unknown, fields?: readonly string[]): Record<string, string> {
  if (!(err instanceof ApiError) || !err.errors) return {};
  const out: Record<string, string> = {};
  for (const [key, messages] of Object.entries(err.errors)) {
    const name = camel(key);
    if (fields && !fields.includes(name)) continue;
    out[name] = messages.map((m) => localizeTitle(m)).join(' ');
  }
  return out;
}

/**
 * Pushes RFC7807 `errors` into react-hook-form fields. With `fields` (e.g. `Object.keys(form.getValues())`), only errors whose
 * root field is in the list are set. Returns true only when every server error landed on a field, so callers can let the
 * error toast show whatever no field displays.
 */
export function applyFieldErrors<T extends FieldValues>(err: unknown, setError: UseFormSetError<T>, fields?: readonly string[]): boolean {
  if (!(err instanceof ApiError) || !err.errors) return false;
  let matched = 0;
  const entries = Object.entries(err.errors);
  for (const [key, messages] of entries) {
    const name = camel(key);
    const root = name.split(/[.[]/)[0];
    if (fields && !fields.includes(name) && !fields.includes(root)) continue;
    setError(name as Path<T>, { type: 'server', message: messages.map((m) => localizeTitle(m)).join(' ') });
    matched++;
  }
  return matched > 0 && matched === entries.length;
}
