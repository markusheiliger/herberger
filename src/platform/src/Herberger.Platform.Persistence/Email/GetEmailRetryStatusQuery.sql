SELECT CASE WHEN r.superseded THEN 'failed' ELSE d.status END
FROM app.email_retry r JOIN app.email_delivery d ON d.id = r.delivery_id
WHERE r.delivery_id = @DeliveryId AND r.id = @OperationId
