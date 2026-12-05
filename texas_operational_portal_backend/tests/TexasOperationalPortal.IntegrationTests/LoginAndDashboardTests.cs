using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using TexasOperationalPortal.Application.Common.Interfaces;
using TexasOperationalPortal.Contracts.Auth;
using TexasOperationalPortal.Contracts.Common;
using TexasOperationalPortal.Contracts.Bookings;
using TexasOperationalPortal.Contracts.Dashboard;
using TexasOperationalPortal.Contracts.Staff;
using TexasOperationalPortal.Domain.Entities;
using TexasOperationalPortal.Infrastructure.Persistence;
using Xunit;

namespace TexasOperationalPortal.IntegrationTests;

[Collection("OperationalApi")]
public class LoginAndDashboardTests : IClassFixture<OperationalApiTestFactory>, IAsyncLifetime
{
    private readonly OperationalApiTestFactory _factory;
    private readonly HttpClient _client;

    public LoginAndDashboardTests(OperationalApiTestFactory factory)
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
        _factory.SalesClientMock.Reset();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private string? GetRefreshTokenCookie(HttpResponseMessage response)
    {
        if (response.Headers.TryGetValues("Set-Cookie", out var values))
        {
            foreach (var value in values)
            {
                if (value.StartsWith("refresh_token="))
                {
                    var endIdx = value.IndexOf(';');
                    return value.Substring("refresh_token=".Length, endIdx - "refresh_token=".Length);
                }
            }
        }
        return null;
    }

    [Fact]
    public async Task LocalLogin_Success_Returns_Token_And_SetsCookie()
    {
        var response = await _client.PostAsJsonAsync("/api/auth/login", new LoginRequest("admin@texasconnect.site", "Admin@123"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var authResult = await response.Content.ReadFromJsonAsync<LoginResponse>();
        Assert.NotNull(authResult);
        Assert.False(string.IsNullOrWhiteSpace(authResult.AccessToken));
        Assert.Equal("admin@texasconnect.site", authResult.Email);

        var cookie = GetRefreshTokenCookie(response);
        Assert.NotNull(cookie);
        Assert.False(string.IsNullOrWhiteSpace(cookie));
    }

    [Fact]
    public async Task LocalLogin_Failure_Returns_Generic401()
    {
        var response = await _client.PostAsJsonAsync("/api/auth/login", new LoginRequest("admin@texasconnect.site", "WrongPass123"));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task LocalLogin_DisabledUser_Returns_Generic401()
    {
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OperationalDbContext>();
            var admin = await db.Users.FirstAsync(u => u.Email == "admin@texasconnect.site");
            admin.IsActive = false;
            await db.SaveChangesAsync();
        }

        var response = await _client.PostAsJsonAsync("/api/auth/login", new LoginRequest("admin@texasconnect.site", "Admin@123"));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task LoginRateLimit_Returns_429()
    {
        using var customFactory = new OperationalApiTestFactory();
        using var client = customFactory.WithWebHostBuilder(b => b.UseEnvironment("Development")).CreateClient();

        for (int i = 0; i < 5; i++)
        {
            await client.PostAsJsonAsync("/api/auth/login", new LoginRequest("admin@texasconnect.site", "WrongPass123"));
        }

        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest("admin@texasconnect.site", "WrongPass123"));
        Assert.Equal((HttpStatusCode)429, response.StatusCode);
    }

    [Fact]
    public async Task RefreshTokenLifecycle_RotatesSuccessfully_And_DetectsReuse()
    {
        // 1. Login to get initial tokens
        var loginResponse = await _client.PostAsJsonAsync("/api/auth/login", new LoginRequest("admin@texasconnect.site", "Admin@123"));
        var loginResult = await loginResponse.Content.ReadFromJsonAsync<LoginResponse>();
        Assert.NotNull(loginResult);
        var firstRefreshToken = GetRefreshTokenCookie(loginResponse);
        Assert.NotNull(firstRefreshToken);

        // 2. Perform first refresh
        var refreshReq1 = new HttpRequestMessage(HttpMethod.Post, "/api/auth/refresh");
        refreshReq1.Headers.Add("Cookie", $"refresh_token={firstRefreshToken}");
        
        var refreshResponse1 = await _client.SendAsync(refreshReq1);
        Assert.Equal(HttpStatusCode.OK, refreshResponse1.StatusCode);
        var refreshResult1 = await refreshResponse1.Content.ReadFromJsonAsync<LoginResponse>();
        Assert.NotNull(refreshResult1);
        Assert.False(string.IsNullOrWhiteSpace(refreshResult1.AccessToken));
        
        var secondRefreshToken = GetRefreshTokenCookie(refreshResponse1);
        Assert.NotNull(secondRefreshToken);
        Assert.NotEqual(firstRefreshToken, secondRefreshToken);

        // 3. Attempt to REUSE the first refresh token (Breach detection check)
        var refreshReq2 = new HttpRequestMessage(HttpMethod.Post, "/api/auth/refresh");
        refreshReq2.Headers.Add("Cookie", $"refresh_token={firstRefreshToken}");
        
        var refreshResponse2 = await _client.SendAsync(refreshReq2);
        Assert.Equal(HttpStatusCode.Unauthorized, refreshResponse2.StatusCode);

        // Verify that the reuse breach invalidated the second refresh token as well!
        var refreshReq3 = new HttpRequestMessage(HttpMethod.Post, "/api/auth/refresh");
        refreshReq3.Headers.Add("Cookie", $"refresh_token={secondRefreshToken}");
        
        var refreshResponse3 = await _client.SendAsync(refreshReq3);
        Assert.Equal(HttpStatusCode.Unauthorized, refreshResponse3.StatusCode);
    }

    [Fact]
    public async Task Logout_InvalidatesRefreshToken()
    {
        var loginResponse = await _client.PostAsJsonAsync("/api/auth/login", new LoginRequest("admin@texasconnect.site", "Admin@123"));
        var loginResult = await loginResponse.Content.ReadFromJsonAsync<LoginResponse>();
        Assert.NotNull(loginResult);
        var refreshToken = GetRefreshTokenCookie(loginResponse);
        Assert.NotNull(refreshToken);

        // Call Logout with authorization and refresh token cookie
        var logoutReq = new HttpRequestMessage(HttpMethod.Post, "/api/auth/logout");
        logoutReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", loginResult.AccessToken);
        logoutReq.Headers.Add("Cookie", $"refresh_token={refreshToken}");

        var logoutResponse = await _client.SendAsync(logoutReq);
        Assert.Equal(HttpStatusCode.OK, logoutResponse.StatusCode);

        // Attempting refresh should fail now
        var refreshReq = new HttpRequestMessage(HttpMethod.Post, "/api/auth/refresh");
        refreshReq.Headers.Add("Cookie", $"refresh_token={refreshToken}");
        
        var refreshResponse = await _client.SendAsync(refreshReq);
        Assert.Equal(HttpStatusCode.Unauthorized, refreshResponse.StatusCode);
    }

    [Fact]
    public async Task GetMe_Returns_CurrentUserProfile()
    {
        var loginResponse = await _client.PostAsJsonAsync("/api/auth/login", new LoginRequest("admin@texasconnect.site", "Admin@123"));
        var loginResult = await loginResponse.Content.ReadFromJsonAsync<LoginResponse>();
        Assert.NotNull(loginResult);

        var meReq = new HttpRequestMessage(HttpMethod.Get, "/api/auth/me");
        meReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", loginResult.AccessToken);

        var meResponse = await _client.SendAsync(meReq);
        Assert.Equal(HttpStatusCode.OK, meResponse.StatusCode);

        var profile = await meResponse.Content.ReadFromJsonAsync<LoginResponse>();
        Assert.NotNull(profile);
        Assert.Equal("admin@texasconnect.site", profile.Email);
        Assert.Equal("Admin", profile.Name);
    }

    [Fact]
    public async Task DisabledUser_IsBlocked_Immediately_ByMiddleware()
    {
        var loginResponse = await _client.PostAsJsonAsync("/api/auth/login", new LoginRequest("admin@texasconnect.site", "Admin@123"));
        var loginResult = await loginResponse.Content.ReadFromJsonAsync<LoginResponse>();
        Assert.NotNull(loginResult);

        // Deactivate user in database
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OperationalDbContext>();
            var admin = await db.Users.FirstAsync(u => u.Email == "admin@texasconnect.site");
            admin.IsActive = false;
            await db.SaveChangesAsync();
        }

        // Try calling protected endpoint with previously active token
        var meReq = new HttpRequestMessage(HttpMethod.Get, "/api/auth/me");
        meReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", loginResult.AccessToken);

        var meResponse = await _client.SendAsync(meReq);
        Assert.Equal(HttpStatusCode.Unauthorized, meResponse.StatusCode);
    }

    [Fact]
    public async Task StaffSync_IdempotentUpsert_And_PermissionFilters()
    {
        var syncKey = "730f173df8e40c2284961c1b7e1333610f4158e2a2954fc3c2cfd908b43ffb5b";
        var staffSyncPayload = new StaffSyncRequest(
            Email: "synced.ops@texasconnect.site",
            Name: "Synced Ops Agent",
            UserType: "Operations",
            Permissions: new List<string> { "visas", "malicious_unallowed_permission" },
            PasswordHash: BCrypt.Net.BCrypt.HashPassword("Synced@Pass123"),
            IsActive: true
        );

        // 1. Sync User (Insert scenario)
        var syncReq = new HttpRequestMessage(HttpMethod.Post, "/api/internal/staff-sync");
        syncReq.Headers.Add("X-SYNC-KEY", syncKey);
        syncReq.Content = JsonContent.Create(staffSyncPayload);

        var syncResponse = await _client.SendAsync(syncReq);
        Assert.Equal(HttpStatusCode.OK, syncResponse.StatusCode);

        // Verify insertion and permission filtering
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OperationalDbContext>();
            var user = await db.Users.FirstOrDefaultAsync(u => u.Email == "synced.ops@texasconnect.site");
            Assert.NotNull(user);
            Assert.Equal("Synced Ops Agent", user.Name);
            Assert.Equal(UserType.Operations, user.UserType);
            Assert.True(user.IsActive);

            var permissions = System.Text.Json.JsonSerializer.Deserialize<List<string>>(user.PermissionsJson ?? "[]") ?? new List<string>();
            Assert.Contains("visas", permissions);
            Assert.DoesNotContain("malicious_unallowed_permission", permissions);
        }

        // 2. Perform local login with synced user
        var loginResponse = await _client.PostAsJsonAsync("/api/auth/login", new LoginRequest("synced.ops@texasconnect.site", "Synced@Pass123"));
        Assert.Equal(HttpStatusCode.OK, loginResponse.StatusCode);

        var loginResult = await loginResponse.Content.ReadFromJsonAsync<LoginResponse>();
        Assert.NotNull(loginResult);
        Assert.Equal("Synced Ops Agent", loginResult.Name);

        // 3. Update active status via sync (Update scenario)
        var updatePayload = staffSyncPayload with { IsActive = false, Name = "Synced Ops Updated" };
        var syncReq2 = new HttpRequestMessage(HttpMethod.Post, "/api/internal/staff-sync");
        syncReq2.Headers.Add("X-SYNC-KEY", syncKey);
        syncReq2.Content = JsonContent.Create(updatePayload);

        var syncResponse2 = await _client.SendAsync(syncReq2);
        Assert.Equal(HttpStatusCode.OK, syncResponse2.StatusCode);

        // Verify status update
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OperationalDbContext>();
            var user = await db.Users.FirstAsync(u => u.Email == "synced.ops@texasconnect.site");
            Assert.Equal("Synced Ops Updated", user.Name);
            Assert.False(user.IsActive);
        }
    }

    [Fact]
    public async Task StaffSync_InvalidKey_Returns_401()
    {
        var payload = new StaffSyncRequest("bad.ops@texasconnect.site", "Bad Agent", "Operations", new(), "hash", true);
        var syncReq = new HttpRequestMessage(HttpMethod.Post, "/api/internal/staff-sync");
        syncReq.Headers.Add("X-SYNC-KEY", "malicious_key_123");
        syncReq.Content = JsonContent.Create(payload);

        var response = await _client.SendAsync(syncReq);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task StaffSync_InvalidUserType_Returns_400()
    {
        var payload = new StaffSyncRequest("bad.ops@texasconnect.site", "Bad Agent", "InvalidRole", new(), "hash", true);
        var syncReq = new HttpRequestMessage(HttpMethod.Post, "/api/internal/staff-sync");
        syncReq.Headers.Add("X-SYNC-KEY", "730f173df8e40c2284961c1b7e1333610f4158e2a2954fc3c2cfd908b43ffb5b");
        syncReq.Content = JsonContent.Create(payload);

        var response = await _client.SendAsync(syncReq);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task ReceptionistLogin_CanReadQueues_And_IsForbiddenFromMutations()
    {
        var loginResponse = await _client.PostAsJsonAsync("/api/auth/login", new LoginRequest("receptionist@texasconnect.site", "Reception@123"));
        Assert.Equal(HttpStatusCode.OK, loginResponse.StatusCode);

        var authResult = await loginResponse.Content.ReadFromJsonAsync<LoginResponse>();
        Assert.NotNull(authResult);
        Assert.Equal("Receptionist", authResult.UserType);

        _factory.SalesClientMock
            .Setup(c => c.GetVisaApplicationsAsync(1, 10, null, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(PagedResponse<VisaApplicationSummaryResponse>.Create(new List<VisaApplicationSummaryResponse>(), 0, 1, 10));

        _factory.SalesClientMock
            .Setup(c => c.GetVfsAppointmentsAsync(1, 10, null, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(PagedResponse<VfsAppointmentSummaryResponse>.Create(new List<VfsAppointmentSummaryResponse>(), 0, 1, 10));

        _factory.SalesClientMock
            .Setup(c => c.GetHolidayPackagesAsync(1, 10, null, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(PagedResponse<HolidayPackageSummaryResponse>.Create(new List<HolidayPackageSummaryResponse>(), 0, 1, 10));

        using var authClient = _factory.CreateClient();
        authClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", authResult.AccessToken);

        // Read-only GET endpoints succeed
        Assert.Equal(HttpStatusCode.OK, (await authClient.GetAsync("/api/visas?page=1&pageSize=10")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await authClient.GetAsync("/api/vfs-appointments?page=1&pageSize=10")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await authClient.GetAsync("/api/holiday-packages?page=1&pageSize=10")).StatusCode);

        // Mutating endpoints return 403 Forbidden
        var claimRes = await authClient.PostAsJsonAsync("/api/assignments/claim", new { entityType = "Visa", entityId = 1 });
        Assert.Equal(HttpStatusCode.Forbidden, claimRes.StatusCode);

        var govRefRes = await authClient.PostAsJsonAsync("/api/visas/1/update-gov-ref", new { gov_application_no = "TEST123" });
        Assert.Equal(HttpStatusCode.Forbidden, govRefRes.StatusCode);

        var closeRes = await authClient.PostAsync("/api/visas/1/close", null);
        Assert.Equal(HttpStatusCode.Forbidden, closeRes.StatusCode);

        var vfsUpdateRes = await authClient.PostAsJsonAsync("/api/vfs-appointments/1/update-vfs-ref", new { vfs_app_id = "VFS123" });
        Assert.Equal(HttpStatusCode.Forbidden, vfsUpdateRes.StatusCode);

        var holidayStatusRes = await authClient.PostAsJsonAsync("/api/holiday-packages/1/status", new { status = "completed" });
        Assert.Equal(HttpStatusCode.Forbidden, holidayStatusRes.StatusCode);
    }

    [Fact]
    public async Task VisaWorkflow_ReceptionistOnlyDecides_AfterOperatorWorkComplete()
    {
        await _factory.InitializeDatabaseAsync();
        _factory.SalesClientMock.Reset();

        // Prepare Operations and Admin users + tokens
        var opLogin = await _client.PostAsJsonAsync("/api/auth/login", new LoginRequest("admin@texasconnect.site", "Admin@123"));
        opLogin.EnsureSuccessStatusCode();
        var adminAuth = await opLogin.Content.ReadFromJsonAsync<LoginResponse>();

        var recLogin = await _client.PostAsJsonAsync("/api/auth/login", new LoginRequest("receptionist@texasconnect.site", "Reception@123"));
        recLogin.EnsureSuccessStatusCode();
        var recAuth = await recLogin.Content.ReadFromJsonAsync<LoginResponse>();

        using var adminClient = _factory.CreateClient();
        adminClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", adminAuth!.AccessToken);

        using var recClient = _factory.CreateClient();
        recClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", recAuth!.AccessToken);

        _factory.SalesClientMock
            .Setup(c => c.CompleteOperatorVisaWorkAsync(55, It.IsAny<long>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Application.Common.Interfaces.OperatorCompleteVisaWorkResult(true, 200, null));

        // 1. Operations/Admin can mark Operator Work Complete
        var opCompleteRes = await adminClient.PostAsync("/api/visas/55/operator-complete", null);
        Assert.Equal(HttpStatusCode.OK, opCompleteRes.StatusCode);

        // 2. Receptionist CANNOT mark Operator Work Complete
        var recCompleteRes = await recClient.PostAsync("/api/visas/55/operator-complete", null);
        Assert.Equal(HttpStatusCode.Forbidden, recCompleteRes.StatusCode);

        // 3. Admin/Operator CANNOT Approve or Reject Visa (strictly Receptionist only)
        using var adminApproveContent = new MultipartFormDataContent();
        adminApproveContent.Add(new StringContent("note"), "desc_note");
        var adminApproveRes = await adminClient.PostAsync("/api/visas/55/approve", adminApproveContent);
        Assert.Equal(HttpStatusCode.Forbidden, adminApproveRes.StatusCode);

        // 4. Receptionist gets 400 if status is still under review
        _factory.SalesClientMock
            .Setup(c => c.GetVisaApplicationDetailsAsync(55, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Contracts.Bookings.VisaApplicationDetailResponse
            {
                Id = 55,
                ClientType = "customer",
                ProcessingStatus = "under review",
                PaymentStatus = "success"
            });

        using var earlyApprove = new MultipartFormDataContent();
        earlyApprove.Add(new StringContent("early"), "desc_note");
        var earlyRes = await recClient.PostAsync("/api/visas/55/approve", earlyApprove);
        Assert.Equal(HttpStatusCode.BadRequest, earlyRes.StatusCode);

        // 5. Once status is Operator Work Complete, Receptionist CAN Approve
        _factory.SalesClientMock
            .Setup(c => c.GetVisaApplicationDetailsAsync(55, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Contracts.Bookings.VisaApplicationDetailResponse
            {
                Id = 55,
                ClientType = "customer",
                ProcessingStatus = "Operator Work Complete",
                PaymentStatus = "success"
            });
        _factory.SalesClientMock
            .Setup(c => c.ApproveVisaAsync(55, It.IsAny<Application.Common.Interfaces.FileStreamInput?>(), "Approved by reception", It.IsAny<long>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        using var validApprove = new MultipartFormDataContent();
        validApprove.Add(new StringContent("Approved by reception"), "desc_note");
        var recApproveRes = await recClient.PostAsync("/api/visas/55/approve", validApprove);
        Assert.Equal(HttpStatusCode.OK, recApproveRes.StatusCode);

        // 6. Receptionist Reject puts booking in Reject Pending (reason only)
        _factory.SalesClientMock
            .Setup(c => c.MarkVisaRejectPendingAsync(55, "Embassy refused", It.IsAny<long>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var recRejectRes = await recClient.PostAsJsonAsync("/api/visas/55/reject", new { desc_note = "Embassy refused" });
        Assert.Equal(HttpStatusCode.OK, recRejectRes.StatusCode);
    }
}
