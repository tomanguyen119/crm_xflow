-- A requester can withdraw their own pending refund request (CANCELLED); deciding a request stays with someone else.
ALTER TABLE sales.PaymentRefunds DROP CONSTRAINT CK_PaymentRefunds_Status;
ALTER TABLE sales.PaymentRefunds ADD CONSTRAINT CK_PaymentRefunds_Status CHECK (Status IN ('PENDING_APPROVAL','CONFIRMED','REJECTED','CANCELLED'));
