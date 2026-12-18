import type { CampaignLink, CampaignVariant } from '@/types/marketing';

/** Client mirrors of CampaignService input rules (the backend stays authoritative). Return i18n keys. */
export const CAMPAIGN_CODE_RE = /^[A-Za-z0-9][A-Za-z0-9_-]{2,49}$/;
export const VARIANT_KEY_RE = /^[A-Z0-9]{1,10}$/;
export const LINK_KEY_RE = /^[A-Za-z0-9_]{1,50}$/;

export function splitTotal(variants: CampaignVariant[]): number {
  return variants.reduce((s, v) => s + (Number(v.splitPercent) || 0), 0);
}

/** Even split that sums to exactly 100 (the first variants take the remainder). */
export function evenSplit(n: number): number[] {
  if (n <= 0) return [];
  const base = Math.floor(100 / n);
  return Array.from({ length: n }, (_, i) => base + (i < 100 - base * n ? 1 : 0));
}

export function nextVariantKey(variants: CampaignVariant[]): string {
  for (const c of 'ABCDEFGHIJ') if (!variants.some((v) => v.key === c)) return c;
  return String(variants.length + 1);
}

export function validateVariants(channel: string, variants: CampaignVariant[]): { key: string; params?: Record<string, unknown> } | null {
  if (variants.length === 0) return null;
  if (channel !== 'EMAIL') return { key: 'marketing.variantsEmailOnly' };
  if (variants.length < 2 || variants.length > 5) return { key: 'marketing.variantsCount' };
  const keys = variants.map((v) => v.key.trim().toUpperCase());
  if (keys.some((k) => !VARIANT_KEY_RE.test(k))) return { key: 'marketing.keyFormat' };
  if (new Set(keys).size !== keys.length) return { key: 'marketing.duplicateKey' };
  if (variants.some((v) => !v.subject.trim() || v.subject.length > 300)) return { key: 'validation.required' };
  const sum = splitTotal(variants);
  if (variants.some((v) => !(v.splitPercent >= 1 && v.splitPercent <= 99)) || sum !== 100) return { key: 'marketing.splitSum', params: { sum } };
  return null;
}

export function isHttpUrl(s: string): boolean {
  if (s.length > 2000) return false;
  try { const u = new URL(s); return u.protocol === 'http:' || u.protocol === 'https:'; } catch { return false; }
}

export function validateLinks(links: CampaignLink[]): { index: number; key: string }[] {
  const out: { index: number; key: string }[] = [];
  const seen = new Set<string>();
  links.forEach((l, i) => {
    const k = l.key.trim();
    if (!LINK_KEY_RE.test(k)) out.push({ index: i, key: 'marketing.keyFormat' });
    else if (seen.has(k.toLowerCase())) out.push({ index: i, key: 'marketing.duplicateKey' });
    else if (!isHttpUrl(l.url.trim())) out.push({ index: i, key: 'marketing.urlInvalid' });
    seen.add(k.toLowerCase());
  });
  return out;
}

/** Turns the backend's English tracking warnings into a localisable kind; unknown text is shown as-is. */
export type TrackingWarning =
  | { kind: 'undefinedLink' | 'unusedLink'; key: string }
  | { kind: 'noPixel' }
  | { kind: 'untrackableHref'; href: string }
  | { kind: 'untrackedLinks'; count: number }
  | { kind: 'smsUrl' }
  | { kind: 'raw'; text: string };
export function parseTrackingWarning(w: string): TrackingWarning {
  let m = /^Template uses \{\{link\.([A-Za-z0-9_]+)\}\}/.exec(w);
  if (m) return { kind: 'undefinedLink', key: m[1] };
  m = /^Link '([A-Za-z0-9_]+)' is not used by the template/.exec(w);
  if (m) return { kind: 'unusedLink', key: m[1] };
  m = /^Link '(.*)' is not an absolute http\(s\) URL/s.exec(w);
  if (m) return { kind: 'untrackableHref', href: m[1] };
  m = /^(\d+) link\(s\) of the template point directly to a URL/.exec(w);
  if (m) return { kind: 'untrackedLinks', count: Number(m[1]) };
  if (/openPixelUrl/.test(w)) return { kind: 'noPixel' };
  if (/^The SMS text contains a URL/.test(w)) return { kind: 'smsUrl' };
  return { kind: 'raw', text: w };
}

/** Clicks of a link from the stats (matched by key), or null while the stats are not loaded / the link has none recorded. */
export function linkClicks(stats: { links: { key: string; totalClicks: number; uniqueClicks: number }[] } | null | undefined, key: string) {
  const l = stats?.links.find((x) => x.key === key);
  return l ? { totalClicks: l.totalClicks, uniqueClicks: l.uniqueClicks } : null;
}

/** Fraction (0.5) → "50%"; null → "—". */
export function pct(v: number | null | undefined, digits = 1): string {
  if (v === null || v === undefined || !Number.isFinite(v)) return '—';
  return `${new Intl.NumberFormat('vi-VN', { maximumFractionDigits: digits }).format(v * 100)}%`;
}
