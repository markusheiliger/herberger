using Herberger.Platform.Api.Authentication;
using Herberger.Platform.Api.Management;
using Herberger.Platform.Persistence.Members;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Api.Client;

/// <summary><c>GET /me</c> and the member's own notification setting (FR-038b).</summary>
public static class MeEndpoints
{
    public static RouteGroupBuilder MapClientMe(this RouteGroupBuilder group)
    {
        ArgumentNullException.ThrowIfNull(group);
        group.MapGet("/me", (HttpContext http) => TypedResults.Ok(MeResponse.From(http.GetCurrentMember()))).Produces<MeResponse>();
        group.MapPatch("/me/notification-settings", UpdateAsync).Produces<MeResponse>();
        return group;
    }

    private static async Task<IResult> UpdateAsync(
        ClientNotificationSettingsRequest request, HttpContext http, PlatformDatabase database, CancellationToken cancellationToken)
    {
        if (request.NotificationEmailsEnabled is not { } enabled)
        {
            return FieldErrors.ForField("notificationEmailsEnabled", "Send true or false.");
        }

        var member = http.GetCurrentMember();
        await database.WriteAsync(s => new SetNotificationSettingCommand(member.Id, enabled).ExecuteAsync(s, cancellationToken), cancellationToken)
            .ConfigureAwait(false);
        member.NotificationEmailsEnabled = enabled;
        return TypedResults.Ok(MeResponse.From(member));
    }
}
