UPDATE app.staff_manager SET settlement_retrying = @Retrying
WHERE id = ANY(@ManagerIds) AND settlement_retrying <> @Retrying
