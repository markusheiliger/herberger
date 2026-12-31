using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Herberger.Platform.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace Herberger.Platform.ContractTests.Infrastructure;

/// <summary>An HTTPS client that calls the Client API with a member's bearer token (contracts/client-api.md).</summary>
public sealed class ClientSession : IDisposable
{
    public const string Prefix = "/api/client/v1";
    private static readonly Uri _baseAddress = new("https://localhost");

    private ClientSession(HttpClient client, string? refreshToken)
    {
        Client = client;
        RefreshToken = refreshToken;
    }

    public HttpClient Client { get; }

    public string? RefreshToken { get; }

    public static ClientSession Anonymous(PlatformFactory factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        return new ClientSession(factory.CreateDefaultClient(_baseAddress), null);
    }

    public static Task<ClientSession> SignInAsync(PlatformFactory factory, SeededMember member) =>
        SignInAsync(factory.CreateDefaultClient(_baseAddress), member);

    public static async Task<ClientSession> SignInAsync(HttpClient client, SeededMember member)
    {
        ArgumentNullException.ThrowIfNull(member);
        using var response = await client.PostAsJsonAsync(
            $"{Prefix}/auth/token", new { email = member.Email, password = member.Password }, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var token = await ManagementSession.JsonAsync(response);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.GetProperty("accessToken").GetString());
        return new ClientSession(client, token.GetProperty("refreshToken").GetString());
    }

    public Task<HttpResponseMessage> GetAsync(string path) => Client.GetAsync(Prefix + path, TestContext.Current.CancellationToken);

    public Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body = null, int? ifMatch = null)
    {
        var request = new HttpRequestMessage(method, Prefix + path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        if (ifMatch is { } version)
        {
            request.Headers.TryAddWithoutValidation("If-Match", $"\"{version}\"");
        }

        return Client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    public Task<HttpResponseMessage> PutPartAsync(Guid matchId, Guid uploadId, int partNumber, byte[] content)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, $"{Prefix}/matches/{matchId}/videos/uploads/{uploadId}/parts/{partNumber}")
        {
            Content = new ByteArrayContent(content),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return Client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    /// <summary>Uploads a whole small file (one part) and completes it; returns the completion response.</summary>
    public async Task<HttpResponseMessage> UploadVideoAsync(Guid matchId, string fileName, byte[] content)
    {
        var created = await SendAsync(
            HttpMethod.Post, $"/matches/{matchId}/videos/uploads", new { fileName, sizeBytes = content.LongLength, contentType = "video/x-matroska" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var uploadId = (await ManagementSession.JsonAsync(created)).GetProperty("uploadId").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await PutPartAsync(matchId, uploadId, 1, content)).StatusCode);
        return await SendAsync(HttpMethod.Post, $"/matches/{matchId}/videos/uploads/{uploadId}/complete");
    }

    public void Dispose() => Client.Dispose();
}

/// <summary>Seeds teams, matches and videos directly in the database and object store.</summary>
public static class MediaSeed
{
    public static async Task<Guid> TeamAsync(PlatformFactory factory, string name, params Guid[] coachIds)
    {
        ArgumentNullException.ThrowIfNull(factory);
        var id = Guid.NewGuid();
        await Seed.ExecuteAsync(
            factory, "INSERT INTO app.team (id, name, created_at) VALUES (@id, @name, @now)", new { id, name, now = PlatformFactory.Start });
        foreach (var coachId in coachIds)
        {
            await Seed.ExecuteAsync(
                factory,
                "INSERT INTO app.team_assignment (team_id, member_id, assigned_at) VALUES (@id, @coachId, @now)",
                new { id, coachId, now = PlatformFactory.Start });
        }

        return id;
    }

    public static async Task<Guid> MatchAsync(PlatformFactory factory, Guid teamId, Guid createdBy, string title = "Home game")
    {
        var id = Guid.NewGuid();
        await Seed.ExecuteAsync(
            factory,
            "INSERT INTO app.match (id, team_id, title, created_by, created_at) VALUES (@id, @teamId, @title, @createdBy, @now)",
            new { id, teamId, title, createdBy, now = PlatformFactory.Start });
        return id;
    }

    /// <summary>An accepted video whose playback object holds <paramref name="playback"/>.</summary>
    public static async Task<(Guid Id, string SourceKey, string PlaybackKey)> AcceptedVideoAsync(
        PlatformFactory factory, Guid matchId, Guid uploadedBy, byte[] playback)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(playback);
        var id = Guid.NewGuid();
        var sourceKey = $"media/{id:N}/source";
        var playbackKey = $"media/{id:N}/playback.mp4";
        var store = await StoreAsync(factory);
        await store.PutAsync(sourceKey, new MemoryStream(playback), "video/mp4", TestContext.Current.CancellationToken);
        await store.PutAsync(playbackKey, new MemoryStream(playback), "video/mp4", TestContext.Current.CancellationToken);
        await Seed.ExecuteAsync(
            factory,
            """
            INSERT INTO app.video (id, match_id, uploaded_by, original_file_name, source_key, playback_key, inspection_state,
                                   container, video_codec, size_bytes, created_at)
            VALUES (@id, @matchId, @uploadedBy, 'game.mp4', @sourceKey, @playbackKey, 'accepted', 'mov,mp4', 'h264', @size, @now)
            """,
            new { id, matchId, uploadedBy, sourceKey, playbackKey, size = playback.LongLength, now = PlatformFactory.Start });
        return (id, sourceKey, playbackKey);
    }

    public static async Task<Guid> PendingVideoAsync(PlatformFactory factory, Guid matchId, Guid uploadedBy)
    {
        var id = Guid.NewGuid();
        await Seed.ExecuteAsync(
            factory,
            """
            INSERT INTO app.video (id, match_id, uploaded_by, original_file_name, source_key, inspection_state, size_bytes, created_at)
            VALUES (@id, @matchId, @uploadedBy, 'game.mkv', @key, 'pending', 1, @now)
            """,
            new { id, matchId, uploadedBy, key = $"media/{id:N}/source", now = PlatformFactory.Start });
        return id;
    }

    /// <summary>The factory's object store, with its private bucket created.</summary>
    public static async Task<ObjectStore> StoreAsync(PlatformFactory factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        var store = factory.Services.GetRequiredService<ObjectStore>();
        await store.EnsurePrivateBucketAsync(TestContext.Current.CancellationToken);
        return store;
    }
}
