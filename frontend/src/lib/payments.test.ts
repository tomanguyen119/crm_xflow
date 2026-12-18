import { describe, expect, it } from 'vitest';
import { canConfirmPayment } from './payments';

describe('canConfirmPayment', () => {
  it('refuses the recorder and non-pending payments', () => {
    expect(canConfirmPayment({ status: 'PENDING_CONFIRMATION', createdBy: 7 }, 7)).toBe(false);
    expect(canConfirmPayment({ status: 'PENDING_CONFIRMATION', createdBy: 7 }, 8)).toBe(true);
    expect(canConfirmPayment({ status: 'CONFIRMED', createdBy: 7 }, 8)).toBe(false);
    expect(canConfirmPayment({ status: 'PENDING_CONFIRMATION', createdBy: 7 }, null)).toBe(false);
  });
});
