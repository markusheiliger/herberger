SELECT is_administrator
FROM app.member
WHERE id = @Id AND status = 'active' AND security_stamp = @SecurityStamp
FOR NO KEY UPDATE;
