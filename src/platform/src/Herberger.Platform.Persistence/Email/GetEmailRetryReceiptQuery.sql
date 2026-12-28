SELECT status
FROM app.email_retry_receipt
WHERE email_delivery_id = @Id AND operation_id = @OperationId;
