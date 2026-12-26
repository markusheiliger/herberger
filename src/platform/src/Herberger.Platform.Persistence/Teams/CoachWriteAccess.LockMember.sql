SELECT true FROM app.member WHERE id = @MemberId AND status = 'active' AND security_stamp = @SecurityStamp FOR SHARE;
