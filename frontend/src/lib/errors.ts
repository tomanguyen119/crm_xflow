import type { FieldValues, Path, UseFormSetError } from 'react-hook-form';
import i18n from '@/i18n';
import { ApiError } from './api';

/** Localised, user-facing message for any error thrown by the API client. */
export function errorMessage(err: unknown): string {
  const t = i18n.t.bind(i18n);
  if (err instanceof ApiError) {
    if (err.status === 401) return t('errors.unauthorized');
    if (err.status === 403) return err.problem?.title && err.code !== 'forbidden' ? err.problem.title : t('errors.forbidden');
    if (err.status === 404) return t('errors.notFound');
    if (err.status === 409 && (err.code === 'conflict' || err.code === 'concurrency')) return err.message && err.message !== 'HTTP 409' ? err.message : t('errors.conflict');
    if (err.status >= 500) return t('errors.server');
    if (err.status === 400 && err.errors && Object.keys(err.errors).length) {
      const first = Object.values(err.errors)[0]?.[0];
      return first ? `${err.message} ${first !== err.message ? `— ${first}` : ''}`.trim() : err.message;
    }
    return err.message || t('errors.validation');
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
    out[name] = messages.join(' ');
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
    setError(name as Path<T>, { type: 'server', message: messages.join(' ') });
    matched++;
  }
  return matched > 0 && matched === entries.length;
}
