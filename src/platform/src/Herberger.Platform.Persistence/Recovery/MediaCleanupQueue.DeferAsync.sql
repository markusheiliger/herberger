UPDATE app.media_cleanup SET not_before = @retryAt WHERE object_key = @key
