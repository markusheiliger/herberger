UPDATE app.media_cleanup SET not_before = @retryAt, retrying = true WHERE object_key = @key
