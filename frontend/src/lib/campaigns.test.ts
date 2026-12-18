import { describe, expect, it } from 'vitest';
import { evenSplit, linkClicks, nextVariantKey, parseTrackingWarning, pct, validateLinks, validateVariants } from './campaigns';

describe('campaign form rules', () => {
  it('splits evenly to exactly 100', () => {
    expect(evenSplit(3)).toEqual([34, 33, 33]);
    expect(evenSplit(2)).toEqual([50, 50]);
  });
  it('validates A/B variants like the backend', () => {
    const v = (key: string, subject: string, splitPercent: number) => ({ key, subject, splitPercent });
    expect(validateVariants('EMAIL', [])).toBeNull();
    expect(validateVariants('SMS', [v('A', 'x', 50), v('B', 'y', 50)])?.key).toBe('marketing.variantsEmailOnly');
    expect(validateVariants('EMAIL', [v('A', 'x', 100)])?.key).toBe('marketing.variantsCount');
    expect(validateVariants('EMAIL', [v('A', 'x', 50), v('a', 'y', 50)])?.key).toBe('marketing.duplicateKey');
    expect(validateVariants('EMAIL', [v('A', 'x', 60), v('B', 'y', 30)])).toEqual({ key: 'marketing.splitSum', params: { sum: 90 } });
    expect(validateVariants('EMAIL', [v('A', 'x', 60), v('B', 'y', 40)])).toBeNull();
    expect(nextVariantKey([v('A', '', 0), v('C', '', 0)])).toBe('B');
  });
  it('validates tracked links', () => {
    expect(validateLinks([{ key: 'cta', url: 'https://x.vn/a', appendUtm: true }])).toEqual([]);
    expect(validateLinks([{ key: 'cta', url: 'javascript:alert(1)', appendUtm: true }])[0].key).toBe('marketing.urlInvalid');
    expect(validateLinks([{ key: 'a b', url: 'https://x.vn', appendUtm: true }])[0].key).toBe('marketing.keyFormat');
    expect(validateLinks([{ key: 'a', url: 'https://x.vn', appendUtm: true }, { key: 'A', url: 'https://y.vn', appendUtm: false }])).toEqual([{ index: 1, key: 'marketing.duplicateKey' }]);
  });
  it('parses tracking warnings', () => {
    expect(parseTrackingWarning("Template uses {{link.cta}} but the campaign has no link 'cta' (it would render empty).")).toEqual({ kind: 'undefinedLink', key: 'cta' });
    expect(parseTrackingWarning("Link 'promo' is not used by the template (add {{link.promo}} to track clicks on it).")).toEqual({ kind: 'unusedLink', key: 'promo' });
    expect(parseTrackingWarning('Template has no <img src="{{openPixelUrl}}"> – opens cannot be tracked.').kind).toBe('noPixel');
    expect(parseTrackingWarning('something else')).toEqual({ kind: 'raw', text: 'something else' });
  });
  it('formats rates', () => {
    expect(pct(0.125)).toBe('12,5%');
    expect(pct(null)).toBe('—');
  });
});

describe('auto-tracking warnings and link clicks', () => {
  it('recognises the automatic tracking warnings of CampaignService.TrackingWarnings', () => {
    expect(parseTrackingWarning("Link '/pricing' is not an absolute http(s) URL – clicks on it cannot be tracked.")).toEqual({ kind: 'untrackableHref', href: '/pricing' });
    expect(parseTrackingWarning("Link 'it's' is not an absolute http(s) URL – clicks on it cannot be tracked.")).toEqual({ kind: 'untrackableHref', href: "it's" });
    expect(parseTrackingWarning('3 link(s) of the template point directly to a URL and automatic tracking is off – clicks on them are not tracked.')).toEqual({ kind: 'untrackedLinks', count: 3 });
    expect(parseTrackingWarning('Template has no <img src="{{openPixelUrl}}"> and automatic tracking is off – opens cannot be tracked.').kind).toBe('noPixel');
    expect(parseTrackingWarning('The SMS text contains a URL that is not a campaign link – use {{link.<key>}} to track clicks on it.').kind).toBe('smsUrl');
    // the unused-link warning still wins for a plain key
    expect(parseTrackingWarning("Link 'promo' is not used by the template (add {{link.promo}} to track clicks on it).").kind).toBe('unusedLink');
  });
  it('finds the clicks of a link by key', () => {
    const stats = { links: [{ key: 'auto:abc', url: 'https://x.vn', isAuto: true, totalClicks: 5, uniqueClicks: 3 }] };
    expect(linkClicks(stats, 'auto:abc')).toEqual({ totalClicks: 5, uniqueClicks: 3 });
    expect(linkClicks(stats, 'cta')).toBeNull();
    expect(linkClicks(undefined, 'auto:abc')).toBeNull();
  });
});
