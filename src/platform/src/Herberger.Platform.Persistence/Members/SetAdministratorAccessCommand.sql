UPDATE app.member
SET is_administrator = @IsAdministrator,
    security_stamp = @SecurityStamp,
    version = version + 1
WHERE id = @Id AND version = @ExpectedVersion
  AND (@IsAdministrator OR NOT (is_administrator AND status = 'active')
       OR EXISTS (SELECT 1 FROM app.member o WHERE o.id <> @Id AND o.is_administrator AND o.status = 'active'))
RETURNING version;
