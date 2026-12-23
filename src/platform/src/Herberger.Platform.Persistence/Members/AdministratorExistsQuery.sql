SELECT EXISTS (
    SELECT 1 FROM app.member WHERE is_administrator AND status <> 'revoked'
);
