using Herberger.Platform.Api.Authentication;
using Herberger.Platform.Api.Authorization;
using Herberger.Platform.Domain.Authorization;
using Herberger.Platform.Persistence.Members;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Persistence.Teams;

namespace Herberger.Platform.Api.Management;

internal static class AdministratorWrite
{
    internal static async Task<IResult> ExecuteAsync<T>(
        HttpContext http, PlatformDatabase database, Func<DbSession, Task<T>> write, Func<T, IResult> respond,
        CancellationToken cancellationToken, bool lockAdministrators = false, bool lockCoachRoster = false,
        bool updatesMember = false)
    {
        var member = http.GetCurrentMember();
        var (denial, value) = await database.WriteAsync<(DenialReason? Denial, T? Value)>(
            async session =>
            {
                // Eligibility locks precede member and target rows, even when the caller is also the target.
                if (lockAdministrators)
                {
                    await LockAdministratorsCommand.ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
                }

                if (lockCoachRoster)
                {
                    await LockCoachRosterCommand.ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
                }

                var reason = await new LockAdministratorAccessQuery(member.Id, member.SecurityStamp, ForUpdate: updatesMember)
                    .ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
                return reason is not null ? (reason, default) : (null, await write(session).ConfigureAwait(false));
            },
            cancellationToken).ConfigureAwait(false);

        return denial is { } reason
            ? await DenialResultHandler.AuthorizationFailureAsync(
                http, reason, http.RequestServices.GetRequiredService<AccessDenialRecorder>()).ConfigureAwait(false)
            : respond(value!);
    }
}
