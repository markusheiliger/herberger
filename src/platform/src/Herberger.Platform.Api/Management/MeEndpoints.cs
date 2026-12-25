using Herberger.Platform.Api.Authentication;
using Herberger.Platform.Persistence.Members;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Api.Management;

/// <summary>The signed-in administrator and their notification setting (FR-038b).</summary>
public static class MeEndpoints
{
    public static RouteGroupBuilder MapMe(this RouteGroupBuilder group)
    {
        ArgumentNullException.ThrowIfNull(group);
        group.MapGet("/me", (HttpContext http) => TypedResults.Ok(MeResponse.From(http.GetCurrentMember()))).Produces<MeResponse>();
        group.MapPatch("/me/notification-settings", UpdateNotificationsAsync).Produces<MeResponse>();
        return group;
    }

    private static async Task<IResult> UpdateNotificationsAsync(
        NotificationSettingsRequest request, HttpContext http, PlatformDatabase database, CancellationToken cancellationToken)
    {
        if (request.Enabled is not { } enabled)
        {
            return FieldErrors.ForField("enabled", "Send true or false.");
        }

        var member = http.GetCurrentMember();
        await database.WriteAsync(s => new SetNotificationSettingCommand(member.Id, enabled).ExecuteAsync(s, cancellationToken), cancellationToken).ConfigureAwait(false);
        member.NotificationEmailsEnabled = enabled;
        return TypedResults.Ok(MeResponse.From(member));
    }
}
