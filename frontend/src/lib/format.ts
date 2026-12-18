export const TIME_ZONE = 'Asia/Ho_Chi_Minh';

const vnd = new Intl.NumberFormat('vi-VN', { style: 'currency', currency: 'VND', maximumFractionDigits: 0 });
const num = new Intl.NumberFormat('vi-VN', { maximumFractionDigits: 2 });
const dateFmt = new Intl.DateTimeFormat('vi-VN', { timeZone: TIME_ZONE, day: '2-digit', month: '2-digit', year: 'numeric' });
const dateTimeFmt = new Intl.DateTimeFormat('vi-VN', {
  timeZone: TIME_ZONE, day: '2-digit', month: '2-digit', year: 'numeric', hour: '2-digit', minute: '2-digit', hour12: false,
});

/** Backend DATETIME2 values are UTC; values without an offset are treated as UTC. */
export function parseDate(value: string | Date | null | undefined): Date | null {
  if (!value) return null;
  if (value instanceof Date) return value;
  const s = /^\d{4}-\d{2}-\d{2}$/.test(value) ? `${value}T00:00:00Z` : /[zZ]|[+-]\d{2}:?\d{2}$/.test(value) ? value : `${value}Z`;
  const d = new Date(s);
  return Number.isNaN(d.getTime()) ? null : d;
}

export function formatMoney(value: number | null | undefined, currency = 'VND'): string {
  if (value === null || value === undefined || Number.isNaN(value)) return '—';
  if (currency === 'VND') return vnd.format(value);
  return new Intl.NumberFormat('vi-VN', { style: 'currency', currency }).format(value);
}

export function formatNumber(value: number | null | undefined): string {
  if (value === null || value === undefined || Number.isNaN(value)) return '—';
  return num.format(value);
}

/** dd/MM/yyyy in Asia/Ho_Chi_Minh. */
export function formatDate(value: string | Date | null | undefined): string {
  const d = parseDate(value);
  return d ? dateFmt.format(d) : '—';
}

/** dd/MM/yyyy HH:mm in Asia/Ho_Chi_Minh. */
export function formatDateTime(value: string | Date | null | undefined): string {
  const d = parseDate(value);
  return d ? dateTimeFmt.format(d).replace(',', '') : '—';
}

/** yyyy-MM-dd of a date in Asia/Ho_Chi_Minh, for <input type="date"> and DATE API fields. */
export function toDateInput(value: string | Date | null | undefined): string {
  const d = parseDate(value);
  if (!d) return '';
  const parts = new Intl.DateTimeFormat('en-CA', { timeZone: TIME_ZONE, year: 'numeric', month: '2-digit', day: '2-digit' }).format(d);
  return parts;
}

export function todayInput(): string {
  return toDateInput(new Date());
}

/** yyyy-MM-ddTHH:mm in Asia/Ho_Chi_Minh for <input type="datetime-local">. */
export function toDateTimeInput(value: string | Date | null | undefined): string {
  const d = parseDate(value);
  if (!d) return '';
  const p = Object.fromEntries(
    new Intl.DateTimeFormat('en-GB', { timeZone: TIME_ZONE, year: 'numeric', month: '2-digit', day: '2-digit', hour: '2-digit', minute: '2-digit', hour12: false })
      .formatToParts(d)
      .map((x) => [x.type, x.value]),
  );
  return `${p.year}-${p.month}-${p.day}T${p.hour === '24' ? '00' : p.hour}:${p.minute}`;
}

/** Interprets a datetime-local value as Asia/Ho_Chi_Minh (UTC+7, no DST) and returns an ISO UTC string. */
export function fromDateTimeInput(value: string | null | undefined): string | null {
  if (!value) return null;
  const d = new Date(`${value}:00+07:00`);
  return Number.isNaN(d.getTime()) ? null : d.toISOString();
}

export function formatBytes(bytes: number | null | undefined): string {
  if (!bytes && bytes !== 0) return '—';
  const u = ['B', 'KB', 'MB', 'GB'];
  let i = 0;
  let v = bytes;
  while (v >= 1024 && i < u.length - 1) {
    v /= 1024;
    i++;
  }
  return `${num.format(Math.round(v * 10) / 10)} ${u[i]}`;
}

export function humanize(key: string): string {
  return key
    .replace(/([a-z0-9])([A-Z])/g, '$1 $2')
    .replace(/[_-]+/g, ' ')
    .replace(/^\w/, (c) => c.toUpperCase());
}
