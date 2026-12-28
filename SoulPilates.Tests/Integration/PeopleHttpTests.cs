using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MongoDB.Bson;
using MongoDB.Driver;
using SoulPilates.Core.Entities;
using SoulPilates.Core.Interfaces;
using SoulPilates.Tests.Fixtures;
using SoulPilates.Tests.TestHelpers;

namespace SoulPilates.Tests.Integration;

public sealed class PeopleHttpFixture : ApiHttpFixture
{
    protected override void ConfigureTestServices(IServiceCollection services)
    {
        services.RemoveAll<IEmailService>();
        services.AddSingleton<IEmailService, NoOpEmailService>();
        services.RemoveAll<INotificationPublisher>();
        services.AddSingleton<INotificationPublisher, NoOpNotificationPublisher>();
    }
}

[Collection("API host")]
public sealed class PeopleHttpTests(PeopleHttpFixture fixture) : IClassFixture<PeopleHttpFixture>
{
    private static string Id() => ObjectId.GenerateNewId().ToString();

    private static async Task<JsonElement> Login(HttpClient http, string path, object credentials)
    {
        var response = await http.PostAsJsonAsync(path, credentials);
        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<JsonElement>();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", result.GetProperty("token").GetString());
        return result;
    }

    [Fact]
    public async Task Staff_login_links_both_records_and_applies_custom_access_after_sign_in()
    {
        using var admin = fixture.Client("Admin");
        using var employee = fixture.Client();
        var staff = await admin.PostAsJsonAsync("/api/staff", new { name = "An", role = "INSTRUCTOR" });
        staff.EnsureSuccessStatusCode();
        var staffId = (await staff.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString();
        var credentials = new { email = "An@studio.test", password = "Example-test-1" };
        var created = await admin.PostAsJsonAsync($"/api/staff/{staffId}/login", credentials);
        created.EnsureSuccessStatusCode();
        var userId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("userId").GetString();
        var access = $"/api/user-access/{userId}/modules";
        (await admin.PutAsJsonAsync(access, new { allowedAdminModules = Array.Empty<string>() })).EnsureSuccessStatusCode();
        var login = await Login(employee, "/api/auth/login", credentials);
        Assert.Equal(staffId, login.GetProperty("staffId").GetString());
        Assert.Equal("Instructor", login.GetProperty("userRole").GetString());
        Assert.True(login.GetProperty("mustChangePassword").GetBoolean());
        Assert.Equal(HttpStatusCode.Forbidden, (await employee.GetAsync("/api/client")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await employee.GetAsync("/api/staff")).StatusCode);
        var profile = await employee.GetFromJsonAsync<JsonElement>("/api/me");
        Assert.Equal(staffId, profile.GetProperty("staffId").GetString());
        Assert.False(profile.TryGetProperty("passwordHash", out _));
        await fixture.Db.GetCollection<RoleModuleDefinition>("RoleModuleDefinitions")
            .InsertOneAsync(new RoleModuleDefinition { Key = "clients", Label = "Clients" });
        (await admin.PutAsJsonAsync(access, new { allowedAdminModules = new[] { " Clients ", "invalid" } })).EnsureSuccessStatusCode();
        var password = "Changed-test-2";
        (await employee.PostAsJsonAsync("/api/auth/change-password",
            new { newPassword = password, confirmPassword = password })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Unauthorized, (await employee.PostAsJsonAsync("/api/auth/login", credentials)).StatusCode);
        var next = await Login(employee, "/api/auth/login", new { credentials.email, password });
        Assert.False(next.GetProperty("mustChangePassword").GetBoolean());
        var accessView = await employee.GetFromJsonAsync<JsonElement>("/api/management-access");
        Assert.Equal("clients", Assert.Single(accessView.GetProperty("enabledModuleKeys").EnumerateArray()).GetString());
        var client = await employee.PostAsJsonAsync("/api/client", new { name = "Test client" });
        client.EnsureSuccessStatusCode();
        var clientId = (await client.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString();
        var note = await employee.PostAsJsonAsync($"/api/client/{clientId}/notes", new { text = " Follow up " });
        note.EnsureSuccessStatusCode();
        var content = await note.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("An", content.GetProperty("authorName").GetString());
        Assert.Equal("Follow up", content.GetProperty("text").GetString());
        Assert.Equal(userId, content.GetProperty("authorId").GetString());
    }

    [Fact]
    public async Task Customer_reuses_existing_client_and_can_access_own_profile_and_bookings()
    {
        var clients = fixture.Db.GetCollection<Client>("Clients");
        var clientId = Id();
        await clients.InsertOneAsync(new Client { Id = clientId, Email = "Member@studio.test", FullName = "Member" });
        var credentials = new { email = "member@studio.test", password = "Member-test-1", fullName = "Member" };
        using var http = fixture.Client();
        (await http.PostAsJsonAsync("/api/customer/register", credentials)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsJsonAsync("/api/customer/register", credentials)).StatusCode);
        var login = await Login(http, "/api/customer/login", credentials);
        Assert.Equal(clientId, login.GetProperty("clientId").GetString());
        (await http.PutAsJsonAsync("/api/customer/profile", new { fullName = "New name", phone = "12345678", country = "Vietnam" }))
            .EnsureSuccessStatusCode();
        (await http.PostAsJsonAsync("/api/customer/onboarding", new { referralSource = "Studio" })).EnsureSuccessStatusCode();
        var linked = await clients.Find(c => c.Id == clientId).SingleAsync();
        Assert.Equal("New name", linked.FullName);
        Assert.Equal("Studio", linked.ReferralSource);
        foreach (var route in new[] { "me", "my-bookings", "my-packages", "reschedule-eligibility" })
            (await http.GetAsync("/api/customer/" + route)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Forbidden, (await http.GetAsync("/api/user-access")).StatusCode);
    }

    [Fact]
    public async Task Freelance_instructor_has_one_linked_rental_profile_after_edit()
    {
        using var admin = fixture.Client("Admin");
        var result = await admin.PostAsJsonAsync("/api/studio-rentals/instructors", new { name = "Rental" });
        result.EnsureSuccessStatusCode();
        var staff = await result.Content.ReadFromJsonAsync<Staff>();
        Assert.NotNull(staff!.StudioRentalClientId);
        staff.Name = "Edited";
        (await admin.PutAsJsonAsync($"/api/staff/{staff.Id}", staff)).EnsureSuccessStatusCode();
        var client = await fixture.Db.GetCollection<Client>("Clients").Find(c => c.StudioRentalStaffId == staff.Id).SingleAsync();
        Assert.True(client.IsStudioRentalProfile);
        Assert.Equal(staff.StudioRentalClientId, client.Id);
        Assert.Equal(staff.Name, client.FullName);
    }

    [Theory]
    [InlineData("/api/me/dashboard")]
    [InlineData("/api/management-access")]
    [InlineData("/api/staff-shifts/raw")]
    [InlineData("/api/customer/my-bookings")]
    [InlineData("/api/client")]
    public async Task Protected_routes_deny_anonymous_requests(string path)
    {
        using var guest = fixture.Client();
        Assert.Equal(HttpStatusCode.Unauthorized, (await guest.GetAsync(path)).StatusCode);
    }
}
