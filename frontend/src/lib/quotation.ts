/**
 * Mirror of backend XFlow.Crm.Core.Sales.QuotationCalculator.
 * VND rounds to whole units per line (other currencies to 2 decimals), MidpointRounding.AwayFromZero.
 * Header discount percent is applied on each line's net amount (after line discount) before VAT.
 */
export interface PricedLineInput {
  quantity: number;
  unitPrice: number;
  discountPercent: number;
  vatPercent: number;
}
export interface PricedLine {
  subTotal: number;
  discount: number;
  vat: number;
  total: number;
}
export interface PricedDocument {
  lines: PricedLine[];
  subTotal: number;
  discountAmount: number;
  vatAmount: number;
  totalAmount: number;
}

/** Math.round is half-up for positives only; this rounds half away from zero and avoids binary drift. */
export function roundAwayFromZero(value: number, decimals: number): number {
  const f = 10 ** decimals;
  const scaled = Number((Math.abs(value) * f).toPrecision(15));
  return (Math.sign(value) * Math.round(scaled)) / f;
}

const fix = (v: number, decimals: number) => Number(v.toFixed(decimals));

export function calculateQuotation(lines: PricedLineInput[], headerDiscountPercent = 0, currency = 'VND'): PricedDocument {
  const d = currency === 'VND' ? 0 : 2;
  const hdp = Number.isFinite(headerDiscountPercent) ? Math.min(Math.max(headerDiscountPercent, 0), 100) : 0;
  const result: PricedLine[] = lines.map((l) => {
    const qty = Number(l.quantity) || 0;
    const price = Number(l.unitPrice) || 0;
    const dp = Math.min(Math.max(Number(l.discountPercent) || 0, 0), 100);
    const vp = Math.min(Math.max(Number(l.vatPercent) || 0, 0), 100);
    const sub = roundAwayFromZero(qty * price, d);
    const lineDiscount = roundAwayFromZero((sub * dp) / 100, d);
    const afterLine = fix(sub - lineDiscount, d);
    const headerDiscount = roundAwayFromZero((afterLine * hdp) / 100, d);
    const discount = fix(lineDiscount + headerDiscount, d);
    const net = fix(sub - discount, d);
    const vat = roundAwayFromZero((net * vp) / 100, d);
    return { subTotal: sub, discount, vat, total: fix(net + vat, d) };
  });
  const sum = (f: (x: PricedLine) => number) => fix(result.reduce((a, x) => a + f(x), 0), d);
  return { lines: result, subTotal: sum((x) => x.subTotal), discountAmount: sum((x) => x.discount), vatAmount: sum((x) => x.vat), totalAmount: sum((x) => x.total) };
}

/** Mirror of QuotationCalculator.SplitByPercent: last installment absorbs rounding. */
export function splitByPercent(total: number, percents: number[], currency = 'VND'): number[] {
  const d = currency === 'VND' ? 0 : 2;
  if (percents.length === 0) return [];
  const amounts = percents.slice(0, -1).map((p) => roundAwayFromZero((total * p) / 100, d));
  amounts.push(fix(total - amounts.reduce((a, b) => a + b, 0), d));
  return amounts;
}

export function percentSum(percents: number[]): number {
  return Math.round(percents.reduce((a, b) => a + (Number(b) || 0), 0) * 1000) / 1000;
}
