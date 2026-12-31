SELECT status
FROM app.email_retry_receipt
WHERE email_delivery_id = @DeliveryId AND operation_id = @OperationId;
