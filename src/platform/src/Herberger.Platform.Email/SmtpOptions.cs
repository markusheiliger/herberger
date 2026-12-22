namespace Herberger.Platform.Email;

/// <summary>The operator's external SMTP relay (contracts/operations.md).</summary>
public sealed class SmtpOptions
{
    public string? Host { get; set; }

    public int Port { get; set; } = 587;

    public string? UserName { get; set; }

    /// <summary>Read from the optional <c>smtp_password</c> secret.</summary>
    public string? Password { get; set; }

    public string? From { get; set; }

    public bool UseStartTls { get; set; } = true;
}

/// <summary>Values every email can use, such as the club name and the base URL for links.</summary>
public sealed class EmailOptions
{
    public Uri? PublicBaseUrl { get; set; }

    public string ClubName { get; set; } = "Herberger";

    /// <summary>How often the dispatcher looks for due emails.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Whether the background dispatcher runs; tests switch it off and dispatch explicitly.</summary>
    public bool DispatcherEnabled { get; set; } = true;
}
