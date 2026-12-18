import { describe, expect, it } from 'vitest';
import { calculateQuotation, percentSum, roundAwayFromZero, splitByPercent } from './quotation';

// Expected values are the same as backend tests/XFlow.Crm.Tests/Sales/SalesRulesTests.cs (QuotationCalculator).
describe('calculateQuotation', () => {
  it('applies line discount, then header discount, then VAT per line', () => {
    const doc = calculateQuotation([
      { quantity: 1, unitPrice: 500_000_000, discountPercent: 0, vatPercent: 0 },
      { quantity: 1, unitPrice: 120_000_000, discountPercent: 10, vatPercent: 8 },
    ], 5);
    expect(doc.lines[0]).toEqual({ subTotal: 500_000_000, discount: 25_000_000, vat: 0, total: 475_000_000 });
    expect(doc.lines[1]).toEqual({ subTotal: 120_000_000, discount: 17_400_000, vat: 8_208_000, total: 110_808_000 });
    expect(doc.subTotal).toBe(620_000_000);
    expect(doc.discountAmount).toBe(42_400_000);
    expect(doc.vatAmount).toBe(8_208_000);
    expect(doc.totalAmount).toBe(585_808_000);
  });

  it('rounds VND to whole dong', () => {
    const doc = calculateQuotation([{ quantity: 3, unitPrice: 333_333.33, discountPercent: 0, vatPercent: 10 }]);
    expect(doc.lines[0].subTotal).toBe(1_000_000);
    expect(doc.lines[0].vat).toBe(100_000);
  });

  it('rounds half away from zero and keeps 2 decimals for other currencies', () => {
    expect(roundAwayFromZero(2.5, 0)).toBe(3);
    expect(roundAwayFromZero(-2.5, 0)).toBe(-3);
    expect(roundAwayFromZero(1.005, 2)).toBe(1.01);
    const usd = calculateQuotation([{ quantity: 1, unitPrice: 10.05, discountPercent: 50, vatPercent: 10 }], 0, 'USD');
    // sub 10.05, line discount 5.025 -> 5.03, net 5.02, VAT 0.502 -> 0.50
    expect(usd.lines[0]).toEqual({ subTotal: 10.05, discount: 5.03, vat: 0.5, total: 5.52 });
  });

  it('header discount is computed on the amount after line discount', () => {
    const doc = calculateQuotation([{ quantity: 2, unitPrice: 1_000_001, discountPercent: 0, vatPercent: 0 }], 50);
    // 2,000,002 * 50% = 1,000,001 exactly
    expect(doc.discountAmount).toBe(1_000_001);
    const odd = calculateQuotation([{ quantity: 1, unitPrice: 101, discountPercent: 0, vatPercent: 0 }], 50);
    // 50.5 rounds away from zero to 51
    expect(odd.discountAmount).toBe(51);
    expect(odd.totalAmount).toBe(50);
  });
});

describe('splitByPercent', () => {
  it('sums to total; the last installment absorbs rounding', () => {
    const parts = splitByPercent(1_000_000_001, [33.33, 33.33, 33.34]);
    expect(parts.reduce((a, b) => a + b, 0)).toBe(1_000_000_001);
    expect(parts[0]).toBe(333_300_000);
    expect(parts[2]).toBe(1_000_000_001 - 2 * 333_300_000);
    expect(percentSum([33.33, 33.33, 33.34])).toBe(100);
  });
});
