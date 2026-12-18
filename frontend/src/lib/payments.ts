import type { Payment } from '@/types/models';

/** Separation of duties (backend PaymentService.ConfirmAsync): whoever recorded a payment cannot confirm it. */
export function canConfirmPayment(p: Pick<Payment, 'status' | 'createdBy'>, userId: number | null | undefined): boolean {
  return p.status === 'PENDING_CONFIRMATION' && !!userId && p.createdBy !== userId;
}
