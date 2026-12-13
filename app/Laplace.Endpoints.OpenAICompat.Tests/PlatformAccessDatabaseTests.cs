using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Laplace.Endpoints.OpenAICompat.Auth;
using Laplace.Engine.Core;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using Xunit;

namespace Laplace.Endpoints.OpenAICompat.Tests;

[Trait("Category", "RequiresDatabase")]
public sealed class PlatformAccessDatabaseTests : IClassFixture<GoldenFactory>
{
    private readonly GoldenFactory factory;
    public PlatformAccessDatabaseTests(GoldenFactory factory) => this.factory = factory;
    private static async Task<IdentityAccount> Person(NpgsqlDataSource database)
    {
        var unique = Guid.NewGuid().ToString("N");
        return await new PostgresIdentityStore(database).UpsertExternalIdentityAsync(
            new ExternalIdentityProfile("access-test", "https://access.example.test", unique, $"{unique}@example.test", "Access test", null), CancellationToken.None);
    }
    private static async Task Cleanup(NpgsqlDataSource database, params IdentityAccount[] people)
    {
        await using var command = database.CreateCommand("""
            DELETE FROM app.workspace_invitations WHERE created_by = ANY(@users) OR accepted_by = ANY(@users);
            DELETE FROM app.platform_role_events WHERE user_id = ANY(@users);
            DELETE FROM app.users WHERE user_id = ANY(@users);
            DELETE FROM app.tenants WHERE tenant_id = ANY(@tenants);
            """);
        command.Parameters.AddWithValue("users", people.Select(p => p.UserId).ToArray());
        command.Parameters.AddWithValue("tenants", people.Select(p => p.TenantId).ToArray());
        await command.ExecuteNonQueryAsync();
    }

    [Fact, Trait("Tier", "db")]
    public async Task RoleChangesAreAuditedRecheckTheActorAndPreserveAnAdministrator()
    {
        await using var database = NpgsqlDataSource.Create(LaplaceInstall.AppConnectionString());
        var first = await Person(database); var second = await Person(database);
        var store = new PostgresPlatformAccessStore(database);
        try
        {
            await using var count = database.CreateCommand("SELECT count(*) FROM app.platform_roles WHERE role = 'administrator'");
            var existingAdministrators = (long)(await count.ExecuteScalarAsync())!;
            await store.SetRoleAsync(first.UserId, "administrator", null, default);
            await store.SetRoleAsync(second.UserId, "administrator", first.UserId, default);
            Assert.Equal("administrator", await store.RoleAsync(second.UserId, default));
            Assert.Contains(await store.PeopleAsync(second.Email!, default), p => p.UserId == second.UserId && p.Role == "administrator");
            // The lock serializes competing demotions. With no other administrators,
            // exactly one succeeds; with existing administrators both are safe.
            async Task<bool> Demote(Guid user)
            {
                try { await store.SetRoleAsync(user, "operator", user, default); return true; }
                catch (AccessChangeException) { return false; }
            }
            var demotions = await Task.WhenAll(Demote(first.UserId), Demote(second.UserId));
            Assert.Equal(existingAdministrators == 0 ? 1 : 2, demotions.Count(x => x));
            Assert.True((long)(await count.ExecuteScalarAsync())! >= 1);
            var revokedActor = demotions[0] ? first : second;
            await Assert.ThrowsAsync<AccessChangeException>(() => store.SetRoleAsync(second.UserId, "observer", revokedActor.UserId, default));
            await Assert.ThrowsAsync<AccessChangeException>(() => store.SetRoleAsync(second.UserId, "invented-role", null, default));
            var events = (await store.EventsAsync(default)).Where(e => e.UserId == first.UserId || e.UserId == second.UserId).ToArray();
            Assert.Equal(2 + demotions.Count(x => x), events.Length);
            Assert.Contains(events, e => e.UserId == second.UserId && e.Actor == first.UserId.ToString() && e.Role == "administrator");
        }
        finally { await Cleanup(database, first, second); }
    }

    private sealed class IdentityHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, IdentityAccount account)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() => Task.FromResult(AuthenticateResult.Success(
            new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity([
                new Claim(LaplaceClaimTypes.User, account.UserId.ToString()), new Claim(LaplaceClaimTypes.Tenant, account.TenantId)
            ], Scheme.Name)), Scheme.Name)));
    }

    [Fact, Trait("Tier", "db")]
    public async Task ReceiptRemovalIsBoundToOwnerWorkspaceSessionAndReviewedVersion()
    {
        await using var database = NpgsqlDataSource.Create(LaplaceInstall.AppConnectionString());
        var owner = await Person(database);
        var peer = await Person(database);
        try
        {
            using var host = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            {
                services.AddKeyedSingleton<NpgsqlDataSource>(AppComposition.ApplicationDatabaseKey, database);
                services.AddSingleton(owner);
                services.AddAuthentication(o => o.DefaultAuthenticateScheme = "receipt-test")
                    .AddScheme<AuthenticationSchemeOptions, IdentityHandler>("receipt-test", _ => { });
            }));
            using var client = host.CreateClient();
            client.DefaultRequestHeaders.Add("X-Laplace-Request", "1");
            var id = Guid.NewGuid().ToString("N");
            async Task Write(string sql, params object[] values)
            {
                await using var command = database.CreateCommand(sql);
                foreach (var item in values) command.Parameters.AddWithValue(item);
                await command.ExecuteNonQueryAsync();
            }
            await Write("INSERT INTO app.tenant_memberships(tenant_id,user_id,role) VALUES($1,$2,'member')",
                owner.TenantId, peer.UserId);
            const string insert = """
                INSERT INTO app.content_receipts(tenant_id,user_id,principal,file_id,protected_receipt)
                VALUES($1,$2,'user/' || $2::uuid::text,$3,$4)
                """;
            await Write(insert, owner.TenantId, peer.UserId, id, new byte[] {1});
            var file = new AccountEndpoints.ReceiptRequest("file", id, owner.TenantId, owner.UserId, null, null);
            const string review = "/v1/account/receipts/review";
            const string remove = "/v1/account/receipts/remove";
            Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync(review, file)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(review, file with { UserId = peer.UserId })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(review, file with { TenantId = peer.TenantId })).StatusCode);
            await Write(insert, owner.TenantId, owner.UserId, id, new byte[] {2});
            async Task<AccountEndpoints.ReceiptRequest> Review(AccountEndpoints.ReceiptRequest request)
            {
                using var result = await client.PostAsJsonAsync(review, request);
                result.EnsureSuccessStatusCode();
                var body = await result.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
                return request with { Version = body.GetProperty("version").GetString() };
            }
            var prior = await Review(file);
            await Write("UPDATE app.content_receipts SET recorded_at=recorded_at+interval '1 second' WHERE tenant_id=$1 AND user_id=$2",
                owner.TenantId, owner.UserId);
            Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(remove, prior)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync(remove, await Review(file))).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync(review, file)).StatusCode);
            await using var verify = database.CreateCommand("SELECT user_id FROM app.content_receipts WHERE tenant_id=$1 AND file_id=$2");
            verify.Parameters.AddWithValue(owner.TenantId);
            verify.Parameters.AddWithValue(id);
            Assert.Equal(peer.UserId, await verify.ExecuteScalarAsync());
            foreach (var session in new[] { "alpha", "beta" })
            {
                await Write("INSERT INTO app.conversation_sessions(tenant_id,user_id,session_key) VALUES($1,$2,$3)",
                    owner.TenantId, owner.UserId, session);
                await Write("INSERT INTO app.conversation_receipts(tenant_id,user_id,session_key,turn_id,response_id,protected_receipt) VALUES($1,$2,$3,$4,$4,$5)",
                    owner.TenantId, owner.UserId, session, id, new byte[] {3});
            }
            var turn = file with { Kind = "turn", Session = "alpha" };
            Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync(remove, await Review(turn))).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync(review, turn)).StatusCode);
            Assert.NotNull((await Review(turn with { Session = "beta" })).Version);
        }
        finally { await Cleanup(database, owner, peer); }
    }

    [Fact, Trait("Tier", "db")]
    public async Task WorkspaceRoleChangesProtectTheLastOwnerAndCannotReachAnotherWorkspace()
    {
        await using var database = NpgsqlDataSource.Create(LaplaceInstall.AppConnectionString());
        var owner = await Person(database); var member = await Person(database);
        try
        {
            using var host = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            {
                services.AddKeyedSingleton<NpgsqlDataSource>(AppComposition.ApplicationDatabaseKey, database);
                services.AddSingleton(owner);
                services.AddSingleton<IBillingEntitlementStore, InMemoryBillingEntitlementStore>();
                services.AddAuthentication(o => o.DefaultAuthenticateScheme = "workspace-role-test")
                    .AddScheme<AuthenticationSchemeOptions, IdentityHandler>("workspace-role-test", _ => { });
            }));
            using var client = host.CreateClient(); client.DefaultRequestHeaders.Add("X-Laplace-Request", "1");
            // The other user is an owner elsewhere, but is not a member here.
            Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync($"/v1/account/members/{member.UserId}/role", new { role = "admin" })).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync($"/v1/account/members/{owner.UserId}/role", new { role = "member" })).StatusCode);
            await using (var add = database.CreateCommand("INSERT INTO app.tenant_memberships(tenant_id, user_id, role) VALUES($1, $2, 'member')"))
            {
                add.Parameters.AddWithValue(owner.TenantId); add.Parameters.AddWithValue(member.UserId); await add.ExecuteNonQueryAsync();
            }
            Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsJsonAsync($"/v1/account/members/{member.UserId}/role", new { role = "owner" })).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsJsonAsync($"/v1/account/members/{owner.UserId}/role", new { role = "admin" })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync($"/v1/account/members/{member.UserId}/role", new { role = "member" })).StatusCode);
            var history = await client.GetStringAsync("/v1/account/role-events");
            using var payload = System.Text.Json.JsonDocument.Parse(history);
            Assert.Equal(2, payload.RootElement.GetProperty("events").GetArrayLength());
            await using var verify = database.CreateCommand("SELECT role FROM app.tenant_memberships WHERE tenant_id = $1 AND user_id = $2");
            verify.Parameters.AddWithValue(member.TenantId); verify.Parameters.AddWithValue(member.UserId);
            Assert.Equal("owner", await verify.ExecuteScalarAsync());
            await host.Services.GetRequiredService<IBillingEntitlementStore>().ActivatePlanAsync(owner.TenantId,
                host.Services.GetRequiredService<IBillingCatalog>().ListPlans().First(), "fixture-customer", "fixture-subscription", DateTimeOffset.UtcNow, default);
            using var beforeRemoval = System.Text.Json.JsonDocument.Parse(await client.GetStringAsync("/v1/account"));
            Assert.Equal(1, beforeRemoval.RootElement.GetProperty("subscriptions").GetArrayLength());
            // Platform authority remains usable if the selected workspace membership
            // is removed. It must not restore access to that workspace's account data.
            await new PostgresPlatformAccessStore(database).SetRoleAsync(owner.UserId, "observer", null, default);
            await using var remove = database.CreateCommand("DELETE FROM app.tenant_memberships WHERE tenant_id = $1 AND user_id = $2");
            remove.Parameters.AddWithValue(owner.TenantId); remove.Parameters.AddWithValue(owner.UserId);
            await remove.ExecuteNonQueryAsync();
            using var access = await client.GetAsync("/v1/access");
            Assert.Equal(HttpStatusCode.OK, access.StatusCode);
            using var permissions = System.Text.Json.JsonDocument.Parse(await access.Content.ReadAsStringAsync());
            Assert.Equal("observer", permissions.RootElement.GetProperty("platform").GetProperty("role").GetString());
            Assert.Equal(System.Text.Json.JsonValueKind.Null, permissions.RootElement.GetProperty("workspace").GetProperty("role").ValueKind);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/v1/account/members")).StatusCode);
            using var discovery = System.Text.Json.JsonDocument.Parse(await client.GetStringAsync("/v1/account"));
            Assert.Equal(0, discovery.RootElement.GetProperty("subscriptions").GetArrayLength());
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync($"/v1/account/workspaces/{member.TenantId}/select", new { })).StatusCode);
            // A valid invitation can recover access even when the login ticket's
            // selected workspace no longer has a membership for this user.
            var token = Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
            await using var invitation = database.CreateCommand("""
                INSERT INTO app.workspace_invitations(invitation_id, tenant_id, token_hash, role, created_by, expires_at)
                VALUES($1, $2, $3, 'member', $4, now() + interval '1 day')
                """);
            invitation.Parameters.AddWithValue(Guid.NewGuid()); invitation.Parameters.AddWithValue(member.TenantId);
            invitation.Parameters.AddWithValue(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(token)));
            invitation.Parameters.AddWithValue(member.UserId);
            await invitation.ExecuteNonQueryAsync();
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/v1/account/invitations/preview", new { token = "invalid" })).StatusCode);
            using var preview = await client.PostAsJsonAsync("/v1/account/invitations/preview", new { token });
            Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
            Assert.True(preview.Headers.CacheControl?.NoStore);
            using var details = System.Text.Json.JsonDocument.Parse(await preview.Content.ReadAsStringAsync());
            Assert.Equal("member", details.RootElement.GetProperty("role").GetString());
            Assert.False(string.IsNullOrWhiteSpace(details.RootElement.GetProperty("workspaceName").GetString()));
            Assert.Equal(System.Text.Json.JsonValueKind.Null, details.RootElement.GetProperty("currentRole").ValueKind);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/v1/account/members")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/v1/account/invitations/accept", new { token })).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync("/v1/account/invitations/preview", new { token })).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync("/v1/account/invitations/accept", new { token })).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync($"/v1/account/workspaces/{member.TenantId}/select", new { })).StatusCode);
        }
        finally { await Cleanup(database, owner, member); }
    }
}
