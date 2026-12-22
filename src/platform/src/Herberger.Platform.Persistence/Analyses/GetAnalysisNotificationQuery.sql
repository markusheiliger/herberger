SELECT an.requested_by,
       EXISTS (SELECT 1 FROM app.team_assignment ta WHERE ta.team_id = t.id AND ta.member_id = an.requested_by) AS still_coaches_team,
       v.original_file_name AS video_name, m.title AS match_title, t.name AS team_name
FROM app.analysis an
JOIN app.video v ON v.id = an.video_id
JOIN app.match m ON m.id = v.match_id
JOIN app.team t ON t.id = m.team_id
WHERE an.id = @AnalysisId;
