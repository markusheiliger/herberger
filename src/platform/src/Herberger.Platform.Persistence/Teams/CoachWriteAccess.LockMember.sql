SELECT true FROM app.member WHERE id = @MemberId AND status = 'active' FOR SHARE;
