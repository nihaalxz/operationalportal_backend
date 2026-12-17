using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Threading.Tasks;
using TexasOperationalPortal.Contracts.Auth;
using TexasOperationalPortal.Contracts.ViewHistory;
using TexasOperationalPortal.Domain.Entities;
using TexasOperationalPortal.Infrastructure.Persistence;
using Xunit;

namespace TexasOperationalPortal.IntegrationTests;

[Collection("OperationalApi")]
public class ViewHistoryTests : IClassFixture<OperationalApiTestFactory>, IAsyncLifetime
{
    private readonly OperationalApiTestFactory _factory;
    private readonly HttpClient _client;

    public ViewHistoryTests(OperationalApiTestFactory factory)
    {
        _factory = factory;
        _client = _factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions
        {
            HandleCookies = false
        });
    }

    public async Task InitializeAsync()
    {
        await _factory.InitializeDatabaseAsync();

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OperationalDbContext>();

        await db.Database.ExecuteSqlRawAsync("DELETE FROM [ApplicationViewEvents]; DELETE FROM [ApplicationViewSummaries];");

        if (!await db.Users.AnyAsync(u => u.Email == "op.viewhistory@texasconnect.site"))
        {
            db.Users.Add(new OperationalUser
            {
                Name = "View Operator",
                Email = "op.viewhistory@texasconnect.site",
                PasswordHash = BCrypt.Net.BCrypt.HashPassword("Operator@123"),
                UserType = UserType.Operations,
                IsActive = true,
                PermissionsJson = "[\"visas\", \"vfs\"]"
            });
            await db.SaveChangesAsync();
        }
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<string> LoginAndGetTokenAsync(string email, string password)
    {
        var res = await _client.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, password));
        res.EnsureSuccessStatusCode();
        var auth = await res.Content.ReadFromJsonAsync<LoginResponse>();
        return auth!.AccessToken;
    }

    [Fact]
    public async Task OperatorAndReceptionistViews_AreTracked_WithCooldownAdminExclusionAndFilters()
    {
        // 1. Operator views Visa #101 -> Recorded (VisitCount = 1)
        var opToken = await LoginAndGetTokenAsync("op.viewhistory@texasconnect.site", "Operator@123");
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", opToken);

        var firstTrack = await _client.PostAsJsonAsync("/api/view-history/track",
            new TrackApplicationViewRequest("Visa", 101, "TXSVISA-101", "Amina Yusuf", "pending"));
        Assert.Equal(HttpStatusCode.OK, firstTrack.StatusCode);
        var firstPayload = await firstTrack.Content.ReadFromJsonAsync<TrackApplicationViewResponse>();
        Assert.NotNull(firstPayload);
        Assert.True(firstPayload!.Recorded);
        Assert.NotNull(firstPayload.SummaryId);
        Assert.Equal(1, firstPayload.VisitCount);

        // 2. Immediate repeat within 5-second cooldown -> Not double-counted
        var rapidTrack = await _client.PostAsJsonAsync("/api/view-history/track",
            new TrackApplicationViewRequest("Visa", 101, "TXSVISA-101", "Amina Yusuf", "processing"));
        Assert.Equal(HttpStatusCode.OK, rapidTrack.StatusCode);
        var rapidPayload = await rapidTrack.Content.ReadFromJsonAsync<TrackApplicationViewResponse>();
        Assert.NotNull(rapidPayload);
        Assert.False(rapidPayload!.Recorded);
        Assert.Equal(1, rapidPayload.VisitCount);

        // 3. After cooldown elapses -> VisitCount increments to 2 and a second event is logged
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OperationalDbContext>();
            var summary = await db.ApplicationViewSummaries.FirstAsync(s => s.Id == firstPayload.SummaryId);
            summary.LastViewedAtUtc = DateTime.UtcNow.AddSeconds(-15);
            await db.SaveChangesAsync();
        }

        var secondTrack = await _client.PostAsJsonAsync("/api/view-history/track",
            new TrackApplicationViewRequest("Visa", 101, "TXSVISA-101", "Amina Yusuf", "processing"));
        Assert.Equal(HttpStatusCode.OK, secondTrack.StatusCode);
        var secondPayload = await secondTrack.Content.ReadFromJsonAsync<TrackApplicationViewResponse>();
        Assert.NotNull(secondPayload);
        Assert.True(secondPayload!.Recorded);
        Assert.Equal(2, secondPayload.VisitCount);

        // 4. Operator without Holidays permission gets 403 when tracking Holiday
        var forbiddenTrack = await _client.PostAsJsonAsync("/api/view-history/track",
            new TrackApplicationViewRequest("Holiday", 303, "TXSHOL-303", "No Access", "pending"));
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenTrack.StatusCode);

        // 5. Operator cannot read Admin view-history endpoints
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.GetAsync("/api/view-history")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.GetAsync("/api/view-history/events")).StatusCode);

        // 6. Receptionist views VFS #202 & Holiday #303
        var recToken = await LoginAndGetTokenAsync("receptionist@texasconnect.site", "Reception@123");
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", recToken);

        var recVfsTrack = await _client.PostAsJsonAsync("/api/view-history/track",
            new TrackApplicationViewRequest("VFS", 202, "TXSVFS-202", "Karim Hassan", "scheduled"));
        Assert.Equal(HttpStatusCode.OK, recVfsTrack.StatusCode);
        var recVfsPayload = await recVfsTrack.Content.ReadFromJsonAsync<TrackApplicationViewResponse>();
        Assert.True(recVfsPayload!.Recorded);
        Assert.Equal(1, recVfsPayload.VisitCount);

        Assert.Equal(HttpStatusCode.Forbidden, (await _client.GetAsync("/api/view-history")).StatusCode);

        // 7. Admin self-views must NOT be recorded
        var adminToken = await LoginAndGetTokenAsync("admin@texasconnect.site", "Admin@123");
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);

        var adminTrack = await _client.PostAsJsonAsync("/api/view-history/track",
            new TrackApplicationViewRequest("Visa", 101, "TXSVISA-101", "Amina Yusuf", "processing"));
        Assert.Equal(HttpStatusCode.OK, adminTrack.StatusCode);
        var adminTrackPayload = await adminTrack.Content.ReadFromJsonAsync<TrackApplicationViewResponse>();
        Assert.False(adminTrackPayload!.Recorded);
        Assert.Null(adminTrackPayload.SummaryId);

        // 8. Admin reads summaries, filters, timeline events, and summary timestamp detail
        var listRes = await _client.GetAsync("/api/view-history?sort=mostVisited");
        Assert.Equal(HttpStatusCode.OK, listRes.StatusCode);
        var list = await listRes.Content.ReadFromJsonAsync<ViewHistorySummaryListResponse>();
        Assert.NotNull(list);
        Assert.Equal(2, list!.TotalCount);
        Assert.Equal(3, list.Metrics.TotalVisits);
        Assert.Equal(2, list.Metrics.UniqueApplicationsCount);
        Assert.Equal(2, list.Metrics.OperatorVisitsCount);
        Assert.Equal(1, list.Metrics.ReceptionistVisitsCount);
        Assert.Equal(2, list.Metrics.ActiveViewersCount);
        Assert.Equal("TXSVISA-101", list.Items[0].DocumentNumber);
        Assert.Equal(2, list.Items[0].VisitCount);
        Assert.Equal("processing", list.Items[0].LastProcessingStatus);

        var filteredRes = await _client.GetAsync("/api/view-history?role=Receptionist&serviceType=VFS&search=Karim");
        Assert.Equal(HttpStatusCode.OK, filteredRes.StatusCode);
        var filtered = await filteredRes.Content.ReadFromJsonAsync<ViewHistorySummaryListResponse>();
        Assert.Single(filtered!.Items);
        Assert.Equal("TXSVFS-202", filtered.Items[0].DocumentNumber);

        var eventsRes = await _client.GetAsync("/api/view-history/events");
        Assert.Equal(HttpStatusCode.OK, eventsRes.StatusCode);
        var events = await eventsRes.Content.ReadFromJsonAsync<ViewHistoryEventsListResponse>();
        Assert.Equal(3, events!.TotalCount);

        var detailRes = await _client.GetAsync($"/api/view-history/{firstPayload.SummaryId}/events");
        Assert.Equal(HttpStatusCode.OK, detailRes.StatusCode);
        var detail = await detailRes.Content.ReadFromJsonAsync<ViewHistoryDetailEventsResponse>();
        Assert.Equal(2, detail!.Events.Count);
        Assert.Equal(2, detail.Summary.VisitCount);
        Assert.True(detail.Events.All(e => e.ViewerName == "View Operator"));
    }
}
