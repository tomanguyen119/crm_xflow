using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using XFlow.Crm.Core.Identity;
using XFlow.Crm.Tests.Infrastructure;
using static XFlow.Crm.Tests.Identity.IdentityTestSupport;

namespace XFlow.Crm.Tests.Identity;

public class AuthTests : IClassFixture<IdentityApiFactory>
{
    private readonly IdentityApiFactory _f;
    public AuthTests(IdentityApiFactory f) => _f = f;

    [Fact]
    public async Task Login_returns_tokens_and_user_profile()
    {
        var email = Email("sales");
        var id = await _f.CreateUserAsync(email, roles: new[] { "SALES_STAFF" }, fullName: "Trần Thị Bán Hàng");
        var client = _f.CreateClient();

        var body = await client.LoginRaw(email.ToUpperInvariant(), Password).ShouldBe(HttpStatusCode.OK);
        body.GetProperty("accessToken").GetString().Should().NotBeNullOrEmpty();
        body.GetProperty("refreshToken").GetString().Should().NotBeNullOrEmpty();
        body.GetProperty("expiresAt").GetDateTime().Should().BeAfter(DateTime.UtcNow);
        var user = body.GetProperty("user");
        user.GetProperty("id").GetInt64().Should().Be(id);
        user.GetProperty("fullName").GetString().Should().Be("Trần Thị Bán Hàng");
        user.GetProperty("userType").GetString().Should().Be("STAFF");
        user.GetProperty("dataScope").GetString().Should().Be("OWN");
        user.GetProperty("preferredLanguage").GetString().Should().Be("vi");
        user.GetProperty("roles").EnumerateArray().Select(r => r.GetString()).Should().Equal("SALES_STAFF");
        user.GetProperty("permissions").EnumerateArray().Select(r => r.GetString()).Should().Contain("leads.view");
        user.TryGetProperty("customerId", out _).Should().BeTrue();

        // access token works
        client.WithBearer(body.GetProperty("accessToken").GetString()!);
        var me = await client.GetAsync("/api/v1/auth/me").ShouldBe(HttpStatusCode.OK);
        me.GetProperty("email").GetString().Should().Be(email);

        await using var c = await _f.OpenAsync();
        (await c.ExecuteScalarAsync<DateTime?>("SELECT LastLoginAt FROM sec.Users WHERE Id=@id", new { id })).Should().NotBeNull();
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE Action='auth.login_success' AND UserId=@id", new { id })).Should().Be(1);
        var hash = await c.ExecuteScalarAsync<string>("SELECT TokenHash FROM sec.RefreshTokens WHERE UserId=@id", new { id });
        hash.Should().HaveLength(64).And.NotBe(body.GetProperty("refreshToken").GetString());
    }

    [Fact]
    public async Task Login_failures_are_generic()
    {
        var email = Email("generic");
        await _f.CreateUserAsync(email, roles: new[] { "SALES_STAFF" });
        var client = _f.CreateClient();

        var wrong = await client.LoginRaw(email, "Wrong-Passw0rd").ShouldBe(HttpStatusCode.Unauthorized);
        var unknown = await client.LoginRaw(Email("nobody"), Password).ShouldBe(HttpStatusCode.Unauthorized);
        wrong.GetProperty("code").GetString().Should().Be("invalid_credentials");
        unknown.GetProperty("code").GetString().Should().Be("invalid_credentials");
        wrong.GetProperty("title").GetString().Should().Be(unknown.GetProperty("title").GetString());

        await using var c = await _f.OpenAsync();
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE Action='auth.login_failed'")).Should().BeGreaterThanOrEqualTo(2);
    }

    [Fact]
    public async Task Inactive_user_cannot_login()
    {
        var email = Email("inactive");
        var id = await _f.CreateUserAsync(email, roles: new[] { "SALES_STAFF" });
        await using (var c = await _f.OpenAsync()) await c.ExecuteAsync("UPDATE sec.Users SET IsActive=0 WHERE Id=@id", new { id });
        await _f.CreateClient().LoginRaw(email, Password).ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Account_locks_after_five_failures_for_fifteen_minutes()
    {
        var email = Email("lock");
        var id = await _f.CreateUserAsync(email, roles: new[] { "SALES_STAFF" });
        var client = _f.CreateClient();
        for (var i = 0; i < 5; i++) await client.LoginRaw(email, "Wrong-Passw0rd").ShouldBe(HttpStatusCode.Unauthorized);

        // correct password is refused while locked, with the same generic error
        var locked = await client.LoginRaw(email, Password).ShouldBe(HttpStatusCode.Unauthorized);
        locked.GetProperty("code").GetString().Should().Be("invalid_credentials");

        await using var c = await _f.OpenAsync();
        var lockEnd = await c.ExecuteScalarAsync<DateTime>("SELECT LockoutEndAt FROM sec.Users WHERE Id=@id", new { id });
        lockEnd.Should().BeCloseTo(DateTime.UtcNow.AddMinutes(15), TimeSpan.FromMinutes(1));
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE Action='auth.locked_out' AND EntityId=@id", new { id })).Should().Be(1);

        // after the lockout expires the user can sign in and the counter resets
        await c.ExecuteAsync("UPDATE sec.Users SET LockoutEndAt=DATEADD(MINUTE,-1,SYSUTCDATETIME()) WHERE Id=@id", new { id });
        await client.LoginRaw(email, Password).ShouldBe(HttpStatusCode.OK);
        (await c.ExecuteScalarAsync<int>("SELECT FailedLoginCount FROM sec.Users WHERE Id=@id", new { id })).Should().Be(0);
    }

    [Fact]
    public async Task Refresh_rotates_and_reuse_revokes_the_family()
    {
        var email = Email("refresh");
        var id = await _f.CreateUserAsync(email, roles: new[] { "SALES_STAFF" });
        var client = _f.CreateClient();
        var login = await client.LoginRaw(email, Password).ShouldBe(HttpStatusCode.OK);
        var r1 = login.GetProperty("refreshToken").GetString();

        var second = await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = r1 }).ShouldBe(HttpStatusCode.OK);
        var r2 = second.GetProperty("refreshToken").GetString();
        r2.Should().NotBe(r1);
        second.GetProperty("accessToken").GetString().Should().NotBeNullOrEmpty();
        second.GetProperty("user").GetProperty("id").GetInt64().Should().Be(id);

        // replaying the rotated token => reuse detected => whole family revoked (r2 dies too)
        var reuse = await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = r1 }).ShouldBe(HttpStatusCode.Unauthorized);
        reuse.GetProperty("code").GetString().Should().Be("invalid_refresh_token");
        await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = r2 }).ShouldBe(HttpStatusCode.Unauthorized);

        await using var c = await _f.OpenAsync();
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE Action='auth.refresh_reuse_detected' AND UserId=@id", new { id }))
            .Should().BeGreaterThanOrEqualTo(1);
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM sec.RefreshTokens WHERE UserId=@id AND RevokedAt IS NULL", new { id })).Should().Be(0);

        await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = "garbage" }).ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Logout_revokes_refresh_token()
    {
        var email = Email("logout");
        await _f.CreateUserAsync(email, roles: new[] { "SALES_STAFF" });
        var client = _f.CreateClient();
        var r = (await client.LoginRaw(email, Password).ShouldBe(HttpStatusCode.OK)).GetProperty("refreshToken").GetString();
        await client.PostAsJsonAsync("/api/v1/auth/logout", new { refreshToken = r }).ShouldBe(HttpStatusCode.NoContent);
        await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = r }).ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Change_password_enforces_policy_and_revokes_old_tokens()
    {
        var email = Email("chpw");
        await _f.CreateUserAsync(email, roles: new[] { "SALES_STAFF" });
        var anon = _f.CreateClient();
        var login = await anon.LoginRaw(email, Password).ShouldBe(HttpStatusCode.OK);
        var oldRefresh = login.GetProperty("refreshToken").GetString();
        var client = _f.CreateClient().WithBearer(login.GetProperty("accessToken").GetString()!);

        var weak = await client.PostAsJsonAsync("/api/v1/auth/change-password", new { currentPassword = Password, newPassword = "short1A" })
            .ShouldBe(HttpStatusCode.BadRequest);
        weak.GetProperty("errors").TryGetProperty("newPassword", out _).Should().BeTrue();
        await client.PostAsJsonAsync("/api/v1/auth/change-password", new { currentPassword = "Wrong-Passw0rd", newPassword = "NewPassw0rd2026" })
            .ShouldBe(HttpStatusCode.BadRequest);

        var changed = await client.PostAsJsonAsync("/api/v1/auth/change-password", new { currentPassword = Password, newPassword = "NewPassw0rd2026" })
            .ShouldBe(HttpStatusCode.OK);

        // the old access token (old security stamp) and old refresh token are revoked
        await client.GetAsync("/api/v1/auth/me").ShouldBe(HttpStatusCode.Unauthorized);
        await anon.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = oldRefresh }).ShouldBe(HttpStatusCode.Unauthorized);
        var fresh = _f.CreateClient().WithBearer(changed.GetProperty("accessToken").GetString()!);
        await fresh.GetAsync("/api/v1/auth/me").ShouldBe(HttpStatusCode.OK);

        await anon.LoginRaw(email, Password).ShouldBe(HttpStatusCode.Unauthorized);
        await anon.LoginRaw(email, "NewPassw0rd2026").ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Language_preference_is_saved()
    {
        var (_, client) = await _f.LoginAsAsync("SALES_STAFF");
        await client.PutAsJsonAsync("/api/v1/auth/me/language", new { language = "fr" }).ShouldBe(HttpStatusCode.BadRequest);
        await client.PutAsJsonAsync("/api/v1/auth/me/language", new { language = "en" }).ShouldBe(HttpStatusCode.NoContent);
        (await client.GetAsync("/api/v1/auth/me").ShouldBe(HttpStatusCode.OK)).GetProperty("preferredLanguage").GetString().Should().Be("en");
    }

    [Fact]
    public async Task Anonymous_requests_are_rejected()
    {
        var anon = _f.CreateClient();
        await anon.GetAsync("/api/v1/auth/me").ShouldBe(HttpStatusCode.Unauthorized);
        await anon.GetAsync("/api/v1/notifications").ShouldBe(HttpStatusCode.Unauthorized);
        await anon.GetAsync("/api/v1/users").ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Two_factor_setup_enable_login_and_disable()
    {
        var email = Email("totp");
        var id = await _f.CreateUserAsync(email, roles: new[] { "SALES_STAFF" });
        var client = await _f.ClientForAsync(id);
        // avoid running across a 30 s TOTP boundary
        var secondsIntoStep = (DateTime.UtcNow - DateTime.UnixEpoch).TotalSeconds % Totp.StepSeconds;
        if (secondsIntoStep > Totp.StepSeconds - 5) await Task.Delay(TimeSpan.FromSeconds(Totp.StepSeconds - secondsIntoStep + 0.5));

        var setup = await client.PostAsync("/api/v1/auth/2fa/setup", null).ShouldBe(HttpStatusCode.OK);
        var secret = setup.GetProperty("secret").GetString()!;
        setup.GetProperty("otpauthUri").GetString().Should().StartWith("otpauth://totp/").And.Contain(secret);
        var key = Base32.Decode(secret);
        var step = Totp.TimeStep(DateTime.UtcNow);

        await using (var c = await _f.OpenAsync())
        {
            var enc = await c.ExecuteScalarAsync<string>("SELECT TwoFactorSecretEnc FROM sec.Users WHERE Id=@id", new { id });
            enc.Should().NotBeNullOrEmpty().And.NotContain(secret); // stored encrypted
        }

        await client.PostAsJsonAsync("/api/v1/auth/2fa/enable", new { code = "000000" == Totp.Compute(key, step) ? "111111" : "000000" })
            .ShouldBe(HttpStatusCode.BadRequest);
        await client.PostAsJsonAsync("/api/v1/auth/2fa/enable", new { code = Totp.Compute(key, step - 1) }).ShouldBe(HttpStatusCode.NoContent);

        var anon = _f.CreateClient();
        var needs = await anon.LoginRaw(email, Password).ShouldBe(HttpStatusCode.OK);
        needs.GetProperty("requiresTwoFactor").GetBoolean().Should().BeTrue();
        needs.TryGetProperty("accessToken", out _).Should().BeFalse();

        await anon.LoginRaw(email, Password, Totp.Compute(key, step + 5)).ShouldBe(HttpStatusCode.Unauthorized);
        // a code already used (enable consumed step-1) cannot be replayed
        await anon.LoginRaw(email, Password, Totp.Compute(key, step - 1)).ShouldBe(HttpStatusCode.Unauthorized);
        var ok = await anon.LoginRaw(email, Password, Totp.Compute(key, step)).ShouldBe(HttpStatusCode.OK);
        ok.GetProperty("user").GetProperty("twoFactorEnabled").GetBoolean().Should().BeTrue();

        var authed = _f.CreateClient().WithBearer(ok.GetProperty("accessToken").GetString()!);
        await authed.PostAsync("/api/v1/auth/2fa/setup", null).ShouldBe(HttpStatusCode.Conflict);
        await authed.PostAsJsonAsync("/api/v1/auth/2fa/disable", new { code = Totp.Compute(key, step + 1) }).ShouldBe(HttpStatusCode.NoContent);
        var plain = await anon.LoginRaw(email, Password).ShouldBe(HttpStatusCode.OK);
        plain.TryGetProperty("accessToken", out _).Should().BeTrue();
    }
}

/// <summary>Login rate limiting with a deliberately small limit.</summary>
public class LoginRateLimitTests : IClassFixture<LoginRateLimitTests.Factory>
{
    public class Factory : CrmApiFactory
    {
        protected override IDictionary<string, string?> ExtraSettings => new Dictionary<string, string?>
        {
            ["RateLimiting:Login:PermitLimit"] = "3",
            ["RateLimiting:Login:WindowSeconds"] = "300",
        };
    }

    private readonly Factory _f;
    public LoginRateLimitTests(Factory f) => _f = f;

    [Fact]
    public async Task Login_is_rate_limited_per_client()
    {
        var client = _f.CreateClient();
        for (var i = 0; i < 3; i++) await client.LoginRaw(Email("rl"), "Wrong-Passw0rd").ShouldBe(HttpStatusCode.Unauthorized);
        var res = await client.LoginRaw(Email("rl"), "Wrong-Passw0rd");
        res.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        res.Headers.RetryAfter.Should().NotBeNull();

        // other endpoints are not affected
        var (_, authed) = await _f.LoginAsAsync("SALES_STAFF");
        await authed.GetAsync("/api/v1/auth/me").ShouldBe(HttpStatusCode.OK);
    }
}

/// <summary>Bootstrap admin creation from configuration.</summary>
public class BootstrapAdminTests : IClassFixture<BootstrapAdminTests.Factory>
{
    public class Factory : CrmApiFactory
    {
        public const string AdminEmail = "bootstrap-admin@test.local";
        public const string AdminPassword = "Bootstrap-Adm1n-Pass";
        protected override IDictionary<string, string?> ExtraSettings => new Dictionary<string, string?>
        {
            ["Bootstrap:AdminEmail"] = AdminEmail,
            ["Bootstrap:AdminPassword"] = AdminPassword,
            ["Bootstrap:AdminName"] = "Quản trị viên",
        };
    }

    private readonly Factory _f;
    public BootstrapAdminTests(Factory f) => _f = f;

    [Fact]
    public async Task Creates_admin_once_and_admin_can_log_in()
    {
        await using var c = await _f.OpenAsync();
        (await c.ExecuteScalarAsync<int>(@"SELECT COUNT(*) FROM sec.Users u JOIN sec.UserRoles ur ON ur.UserId=u.Id JOIN sec.Roles r ON r.Id=ur.RoleId
WHERE r.Code='ADMIN' AND u.Email=@e", new { e = Factory.AdminEmail })).Should().Be(1);

        var login = await _f.CreateClient().LoginRaw(Factory.AdminEmail, Factory.AdminPassword).ShouldBe(HttpStatusCode.OK);
        login.GetProperty("user").GetProperty("dataScope").GetString().Should().Be("ALL");
        login.GetProperty("user").GetProperty("permissions").EnumerateArray().Select(p => p.GetString()).Should().Contain("roles.manage");
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE Action='user.bootstrap_admin_created'")).Should().Be(1);
    }
}

/// <summary>Password / TOTP re-verification inside an authenticated session counts toward the account lockout.</summary>
public class SessionVerificationLockoutTests : IClassFixture<IdentityApiFactory>
{
    private readonly IdentityApiFactory _f;
    public SessionVerificationLockoutTests(IdentityApiFactory f) => _f = f;

    private async Task<(long Id, string Email, string Secret, HttpClient Client)> UserWithTwoFactorAsync()
    {
        var email = Email("2fa-bf");
        var id = await _f.CreateUserAsync(email, roles: new[] { "SALES_STAFF" });
        var secret = Totp.GenerateSecret();
        var protector = _f.Services.GetRequiredService<XFlow.Crm.Core.Contracts.ISecretProtector>();
        await using (var c = await _f.OpenAsync())
            await c.ExecuteAsync("UPDATE sec.Users SET TwoFactorEnabled=1, TwoFactorSecretEnc=@enc WHERE Id=@id", new { id, enc = protector.Protect(secret) });
        return (id, email, secret, await _f.ClientForAsync(id));
    }

    private static string WrongCode(string secret)
    {
        var step = Totp.TimeStep(DateTime.UtcNow);
        var valid = new[] { -2, -1, 0, 1, 2 }.Select(d => Totp.Compute(Base32.Decode(secret), step + d)).ToHashSet();
        return new[] { "000000", "111111", "222222", "333333", "444444", "555555" }.First(c => !valid.Contains(c));
    }

    [Fact]
    public async Task Wrong_codes_on_2fa_disable_lock_the_account_and_end_the_session()
    {
        var (id, email, secret, client) = await UserWithTwoFactorAsync();
        var wrong = WrongCode(secret);
        for (var i = 0; i < 4; i++)
            await client.PostAsJsonAsync("/api/v1/auth/2fa/disable", new { code = wrong }).ShouldBe(HttpStatusCode.BadRequest);
        await using (var c = await _f.OpenAsync())
            (await c.ExecuteScalarAsync<int>("SELECT FailedLoginCount FROM sec.Users WHERE Id=@id", new { id })).Should().Be(4);

        // 5th failure: locked out, all sessions revoked
        await client.PostAsJsonAsync("/api/v1/auth/2fa/disable", new { code = wrong }).ShouldBe(HttpStatusCode.BadRequest);
        await client.GetAsync("/api/v1/auth/me").ShouldBe(HttpStatusCode.Unauthorized);
        await using (var c = await _f.OpenAsync())
        {
            (await c.ExecuteScalarAsync<DateTime?>("SELECT LockoutEndAt FROM sec.Users WHERE Id=@id", new { id })).Should().BeAfter(DateTime.UtcNow);
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE Action='auth.verification_failed' AND EntityId=@id", new { id })).Should().Be(5);
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE Action='auth.locked_out' AND EntityId=@id", new { id })).Should().Be(1);
            (await c.ExecuteScalarAsync<bool>("SELECT TwoFactorEnabled FROM sec.Users WHERE Id=@id", new { id })).Should().BeTrue();
        }
        // even a fresh session cannot use the right code while locked out, and login is refused
        var fresh = await _f.ClientForAsync(id);
        var locked = await fresh.PostAsJsonAsync("/api/v1/auth/2fa/disable", new { code = wrong }).ShouldBe((HttpStatusCode)422);
        locked.GetProperty("code").GetString().Should().Be("account_locked");
        await _f.CreateClient().LoginRaw(email, Password).ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Wrong_current_password_counts_toward_lockout_and_success_resets_the_counter()
    {
        var email = Email("chpw-bf");
        var id = await _f.CreateUserAsync(email, roles: new[] { "SALES_STAFF" });
        var client = await _f.ClientForAsync(id);
        for (var i = 0; i < 3; i++)
            await client.PostAsJsonAsync("/api/v1/auth/change-password", new { currentPassword = "Wrong-Passw0rd", newPassword = "NewPassw0rd2026" })
                .ShouldBe(HttpStatusCode.BadRequest);
        await using (var c = await _f.OpenAsync())
            (await c.ExecuteScalarAsync<int>("SELECT FailedLoginCount FROM sec.Users WHERE Id=@id", new { id })).Should().Be(3);
        await client.PostAsJsonAsync("/api/v1/auth/change-password", new { currentPassword = Password, newPassword = "NewPassw0rd2026" })
            .ShouldBe(HttpStatusCode.OK);
        await using (var c = await _f.OpenAsync())
            (await c.ExecuteScalarAsync<int>("SELECT FailedLoginCount FROM sec.Users WHERE Id=@id", new { id })).Should().Be(0);
    }

    [Fact]
    public async Task Wrong_codes_on_2fa_enable_count_toward_lockout()
    {
        var id = await _f.CreateUserAsync(Email("2fa-en"), roles: new[] { "SALES_STAFF" });
        var client = await _f.ClientForAsync(id);
        var setup = await client.PostAsync("/api/v1/auth/2fa/setup", null).ShouldBe(HttpStatusCode.OK);
        var wrong = WrongCode(setup.GetProperty("secret").GetString()!);
        for (var i = 0; i < 2; i++)
            await client.PostAsJsonAsync("/api/v1/auth/2fa/enable", new { code = wrong }).ShouldBe(HttpStatusCode.BadRequest);
        await using var c = await _f.OpenAsync();
        (await c.ExecuteScalarAsync<int>("SELECT FailedLoginCount FROM sec.Users WHERE Id=@id", new { id })).Should().Be(2);
    }
}
