using System.Net.Http.Headers;
using HamzetWasl.Application.Common;
using HamzetWasl.Application.Contracts.Auth;
using HamzetWasl.Application.Contracts.Chat;
using HamzetWasl.Application.Contracts.Profile;
using HamzetWasl.Application.Contracts.Social;
using HamzetWasl.Domain.Constants;
using HamzetWasl.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace HamzetWasl.IntegrationTests;

/// <summary>Account deletion (self and admin), permanent ban, and what stays behind.</summary>
[Collection("Api")]
public class AccountDeletionTests(ApiFixture fixture)
{
    private HttpClient Client => fixture.AnonymousClient;
    private string Suffix { get; } = Guid.NewGuid().ToString("N")[..10];
    private int _counter;

    private string Email(string prefix) => $"{prefix}{Suffix}{_counter++}@example.com";
    private static string Phone() => "010" + Random.Shared.Next(0, 100_000_000).ToString("D8");

    private HttpClient Authed(string accessToken)
    {
        var client = fixture.Factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("http://localhost")
        });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        return client;
    }

    private Task<AuthResponse> RegisterAsync(string role, string name, string? email = null) =>
        Client.RegisterVerifiedAsync(fixture.Messages, new
        {
            role,
            name,
            email = email ?? Email(role),
            phone = Phone(),
            password = "Passw0rd!2026",
            confirmPassword = "Passw0rd!2026",
            termsAccepted = true,
            policyVersion = "1.0"
        });

    private async Task<AuthResponse> AdminLoginAsync()
    {
        var (status, data, _) = await Client.PostAsync<AuthResponse>("/api/v1/auth/login", new
        {
            emailOrPhone = "admin@hamzetwasl.local",
            password = "Admin@12345"
        });
        Assert.Equal(200, status);
        return data!;
    }

    private async Task<T> WithDbAsync<T>(Func<HamzetWaslDbContext, Task<T>> read)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        return await read(scope.ServiceProvider.GetRequiredService<HamzetWaslDbContext>());
    }

    // ---------------------------------------------------------------- self deletion

    [Fact]
    public async Task A_user_deletes_their_own_account_and_shared_content_stays_readable()
    {
        var admin = Authed((await AdminLoginAsync()).AccessToken);
        var duAuth = await RegisterAsync("disabled_user", "Leaving User");
        var volAuth = await RegisterAsync("volunteer", "Staying Volunteer");
        var du = Authed(duAuth.AccessToken);
        var vol = Authed(volAuth.AccessToken);

        var (_, community, _) = await admin.PostAsync<CommunityDto>("/api/v1/social/communities",
            new { name = "مجتمع الحذف " + Suffix, description = "وصف", rules = "قواعد" });
        await du.PostAsync<object?>($"/api/v1/social/communities/{community!.CommunityId}/join");
        await vol.PostAsync<object?>($"/api/v1/social/communities/{community.CommunityId}/join");

        var (_, duPost, _) = await du.PostAsync<PostDto>("/api/v1/social/posts",
            new { communityId = community.CommunityId, body = "بوست هيتمسح" });
        var (_, volPost, _) = await vol.PostAsync<PostDto>("/api/v1/social/posts",
            new { communityId = community.CommunityId, body = "بوست المتطوع" });
        await vol.PostAsync<object?>($"/api/v1/social/posts/{duPost!.PostId}/comments", new { body = "تعليق على بوست هيتمسح" });
        var (sComment, _, _) = await du.PostAsync<object?>($"/api/v1/social/posts/{volPost!.PostId}/comments", new { body = "تعليق المستخدم" });
        Assert.Equal(201, sComment);
        await du.PutAsync<object?>($"/api/v1/social/posts/{volPost.PostId}/reaction", new { type = "like" });

        var (_, conv, _) = await du.PostAsync<ChatConversationDto>("/api/v1/chat/conversations", new { userId = volAuth.UserId });
        await du.PostAsync<ChatMessageDto>($"/api/v1/chat/conversations/{conv!.ConversationId}/messages", new { body = "رسالة قبل الحذف" });

        // A pending request from before must be closed by the deletion itself.
        await du.PostAsync<DeletionRequestResponse>("/api/v1/me/deletion-request");

        var (status, _, error) = await du.PostAsync<object?>("/api/v1/me/delete-account", new { password = "Passw0rd!2026" });
        Assert.Equal(204, status);
        Assert.Null(error);

        // The old session is dead and the old credentials no longer work.
        var (sMe, _, eMe) = await du.GetAsync<ProfileResponse>("/api/v1/me/profile");
        Assert.Equal(401, sMe);
        Assert.Equal(ErrorCodes.AccountDeleted, eMe!.Code);
        var (sLogin, _, _) = await Client.PostAsync<AuthResponse>("/api/v1/auth/login",
            new { emailOrPhone = duAuth.Email, password = "Passw0rd!2026" });
        Assert.Equal(401, sLogin);

        // Their post is gone; the other person's post stays, without the deleted person's comment and reaction.
        var (sGone, _, _) = await vol.GetAsync<PostDetailDto>($"/api/v1/social/posts/{duPost.PostId}");
        Assert.Equal(404, sGone);
        var (sKept, kept, _) = await vol.GetAsync<PostDetailDto>($"/api/v1/social/posts/{volPost.PostId}");
        Assert.Equal(200, sKept);
        Assert.Empty(kept!.Comments);
        Assert.Equal(0, kept.Post.ReactionsCount);

        // The chat the volunteer is in is not orphaned and does not crash: the message stays under an anonymous name.
        var (sConvs, convs, _) = await vol.GetAsync<List<ChatConversationDto>>("/api/v1/chat/conversations");
        Assert.Equal(200, sConvs);
        var kept1 = Assert.Single(convs!, c => c.ConversationId == conv.ConversationId);
        Assert.Equal("حساب محذوف", kept1.Other.DisplayName);
        var (sMsgs, msgs, _) = await vol.GetAsync<PagedResult<ChatMessageDto>>($"/api/v1/chat/conversations/{conv.ConversationId}/messages");
        Assert.Equal(200, sMsgs);
        var message = Assert.Single(msgs!.Items);
        Assert.Equal("حساب محذوف", message.SenderName);

        await WithDbAsync(async db =>
        {
            var account = await db.UserAccounts.AsNoTracking().SingleAsync(a => a.UserId == duAuth.UserId);
            Assert.Equal(AccountStatuses.Deleted, account.AccountStatus);
            Assert.Equal($"deleted-{duAuth.UserId:N}@deleted.local", account.Email);
            Assert.Null(account.Phone);
            Assert.False(await db.Posts.AnyAsync(p => p.AuthorId == duAuth.UserId));
            Assert.False(await db.Comments.AnyAsync(c => c.AuthorId == duAuth.UserId));
            Assert.False(await db.PostReactions.AnyAsync(r => r.UserId == duAuth.UserId));
            Assert.False(await db.CommunityMemberships.AnyAsync(m => m.UserId == duAuth.UserId));
            Assert.False(await db.UserTokens.AnyAsync(t => t.UserId == duAuth.UserId));
            Assert.False(await db.ConsentRecords.AnyAsync(c => c.UserId == duAuth.UserId));
            var profile = await db.UserProfiles.AsNoTracking().SingleAsync(p => p.UserId == duAuth.UserId);
            Assert.Equal("حساب محذوف", profile.DisplayName);
            Assert.True(await db.ChatMessages.AnyAsync(m => m.SenderId == duAuth.UserId));
            var request = await db.DeletionRequests.AsNoTracking().SingleAsync(r => r.UserId == duAuth.UserId);
            Assert.Equal(DeletionRequestStatuses.Completed, request.Status);
            var audit = await db.AdminAudits.AsNoTracking().SingleAsync(a =>
                a.TargetId == duAuth.UserId && a.Action == AdminActions.DeleteOwnAccount);
            Assert.Equal(duAuth.UserId, audit.ActorUserId);
            return 0;
        });
    }

    [Fact]
    public async Task Self_deletion_needs_the_right_password_and_never_works_for_an_admin()
    {
        var auth = await RegisterAsync("volunteer", "Careful User");
        var client = Authed(auth.AccessToken);

        var (sWrong, _, eWrong) = await client.PostAsync<object?>("/api/v1/me/delete-account", new { password = "wrong-Pass1!" });
        Assert.Equal(401, sWrong);
        Assert.Equal(ErrorCodes.InvalidCredentials, eWrong!.Code);
        var (sNone, _, _) = await client.PostAsync<object?>("/api/v1/me/delete-account");
        Assert.Equal(401, sNone);

        // Nothing happened: the session still works and the account is untouched.
        var (sMe, _, _) = await client.GetAsync<ProfileResponse>("/api/v1/me/profile");
        Assert.Equal(200, sMe);
        await WithDbAsync(async db =>
        {
            Assert.Equal(AccountStatuses.Active,
                (await db.UserAccounts.AsNoTracking().SingleAsync(a => a.UserId == auth.UserId)).AccountStatus);
            return 0;
        });

        var admin = await AdminLoginAsync();
        var (sAdmin, _, _) = await Authed(admin.AccessToken)
            .PostAsync<object?>("/api/v1/me/delete-account", new { password = "Admin@12345" });
        Assert.Equal(403, sAdmin);
        await WithDbAsync(async db =>
        {
            Assert.Equal(AccountStatuses.Active,
                (await db.UserAccounts.AsNoTracking().SingleAsync(a => a.UserId == admin.UserId)).AccountStatus);
            return 0;
        });
    }

    // ---------------------------------------------------------------- admin deletion

    [Fact]
    public async Task An_admin_deletes_an_account_and_it_is_audited_and_irreversible()
    {
        var adminAuth = await AdminLoginAsync();
        var admin = Authed(adminAuth.AccessToken);
        var target = await RegisterAsync("volunteer", "Target For Delete");
        var other = await RegisterAsync("volunteer", "Bystander");

        var (status, _, error) = await admin.DeleteAsync<object?>($"/api/v1/admin/users/{target.UserId}");
        Assert.Equal(204, status);
        Assert.Null(error);

        await WithDbAsync(async db =>
        {
            var account = await db.UserAccounts.AsNoTracking().SingleAsync(a => a.UserId == target.UserId);
            Assert.Equal(AccountStatuses.Deleted, account.AccountStatus);
            var audit = await db.AdminAudits.AsNoTracking().SingleAsync(a =>
                a.TargetId == target.UserId && a.Action == AdminActions.DeleteUser);
            Assert.Equal(adminAuth.UserId, audit.ActorUserId);
            return 0;
        });

        // The old token and password are dead.
        var (sOld, _, _) = await Authed(target.AccessToken).GetAsync<ProfileResponse>("/api/v1/me/profile");
        Assert.Equal(401, sOld);
        var (sLogin, _, _) = await Client.PostAsync<AuthResponse>("/api/v1/auth/login",
            new { emailOrPhone = target.Email, password = "Passw0rd!2026" });
        Assert.Equal(401, sLogin);

        // Irreversible: a second delete conflicts, and suspension cannot bring it back.
        var (sAgain, _, _) = await admin.DeleteAsync<object?>($"/api/v1/admin/users/{target.UserId}");
        Assert.Equal(409, sAgain);
        var (sReactivate, _, eReactivate) = await admin.PutAsync<object?>(
            $"/api/v1/admin/users/{target.UserId}/suspension", new { suspend = false });
        Assert.Equal(422, sReactivate);
        Assert.Equal(ErrorCodes.InvalidState, eReactivate!.Code);

        // The bystander is untouched.
        await WithDbAsync(async db =>
        {
            Assert.Equal(AccountStatuses.Active,
                (await db.UserAccounts.AsNoTracking().SingleAsync(a => a.UserId == other.UserId)).AccountStatus);
            return 0;
        });
    }

    [Fact]
    public async Task Admin_deletion_refuses_admins_yourself_non_admins_and_unknown_accounts()
    {
        var adminAuth = await AdminLoginAsync();
        var admin = Authed(adminAuth.AccessToken);
        var user = await RegisterAsync("volunteer", "Not An Admin");
        var victim = await RegisterAsync("volunteer", "Victim");

        var (sSelf, _, eSelf) = await admin.DeleteAsync<object?>($"/api/v1/admin/users/{adminAuth.UserId}");
        Assert.Equal(422, sSelf);
        Assert.Equal(ErrorCodes.SelfActionNotAllowed, eSelf!.Code);

        // A second admin account: deleting it must be refused.
        var secondAdminId = await WithDbAsync(async db =>
        {
            var adminRole = await db.AccountRoles.SingleAsync(r => r.RoleName == RoleNames.Admin);
            var promoted = await db.UserAccounts.SingleAsync(a => a.UserId == victim.UserId);
            promoted.RoleId = adminRole.RoleId;
            await db.SaveChangesAsync();
            return promoted.UserId;
        });
        var (sAdmin, _, _) = await admin.DeleteAsync<object?>($"/api/v1/admin/users/{secondAdminId}");
        Assert.Equal(403, sAdmin);
        var (sBanAdmin, _, _) = await admin.PostAsync<object?>($"/api/v1/admin/users/{secondAdminId}/ban", new { reason = "x" });
        Assert.Equal(403, sBanAdmin);

        var (sUnknown, _, _) = await admin.DeleteAsync<object?>($"/api/v1/admin/users/{Guid.NewGuid()}");
        Assert.Equal(404, sUnknown);

        // A normal user cannot call the admin endpoints.
        var plain = Authed(user.AccessToken);
        var (sPlain, _, _) = await plain.DeleteAsync<object?>($"/api/v1/admin/users/{secondAdminId}");
        Assert.Equal(403, sPlain);
        var (sPlainBan, _, _) = await plain.PostAsync<object?>($"/api/v1/admin/users/{secondAdminId}/ban", new { reason = "x" });
        Assert.Equal(403, sPlainBan);
        var (sAnon, _, _) = await Client.DeleteAsync<object?>($"/api/v1/admin/users/{user.UserId}");
        Assert.Equal(401, sAnon);

        await WithDbAsync(async db =>
        {
            Assert.Equal(AccountStatuses.Active,
                (await db.UserAccounts.AsNoTracking().SingleAsync(a => a.UserId == secondAdminId)).AccountStatus);
            Assert.False(await db.AdminAudits.AnyAsync(a => a.TargetId == secondAdminId));
            return 0;
        });
    }

    [Fact]
    public async Task Approving_a_deletion_request_erases_the_account_in_full()
    {
        var adminAuth = await AdminLoginAsync();
        var admin = Authed(adminAuth.AccessToken);
        var user = await RegisterAsync("volunteer", "Requesting User");
        var client = Authed(user.AccessToken);

        var (_, request, _) = await client.PostAsync<DeletionRequestResponse>("/api/v1/me/deletion-request");
        var (sResolve, _, eResolve) = await admin.PostAsync<object?>(
            $"/api/v1/admin/deletion-requests/{request!.DeletionRequestId}/resolve", new { approve = true });
        Assert.Equal(204, sResolve);
        Assert.Null(eResolve);

        await WithDbAsync(async db =>
        {
            Assert.Equal(AccountStatuses.Deleted,
                (await db.UserAccounts.AsNoTracking().SingleAsync(a => a.UserId == user.UserId)).AccountStatus);
            Assert.Equal(DeletionRequestStatuses.Completed,
                (await db.DeletionRequests.AsNoTracking().SingleAsync(r => r.DeletionRequestId == request.DeletionRequestId)).Status);
            Assert.True(await db.AdminAudits.AnyAsync(a => a.TargetId == user.UserId && a.Action == AdminActions.DeleteUser));
            return 0;
        });

        var (sOld, _, _) = await client.GetAsync<ProfileResponse>("/api/v1/me/profile");
        Assert.Equal(401, sOld);

        // Resolving the same request again is refused.
        var (sAgain, _, _) = await admin.PostAsync<object?>(
            $"/api/v1/admin/deletion-requests/{request.DeletionRequestId}/resolve", new { approve = true });
        Assert.Equal(422, sAgain);
    }

    // ---------------------------------------------------------------- ban

    [Fact]
    public async Task A_ban_is_permanent_blocks_login_and_keeps_the_email_reserved()
    {
        var adminAuth = await AdminLoginAsync();
        var admin = Authed(adminAuth.AccessToken);
        var email = Email("banned");
        var target = await RegisterAsync("volunteer", "Banned Person", email);

        var (status, _, error) = await admin.PostAsync<object?>($"/api/v1/admin/users/{target.UserId}/ban", new { reason = "إساءة" });
        Assert.Equal(204, status);
        Assert.Null(error);

        var (sOld, _, eOld) = await Authed(target.AccessToken).GetAsync<ProfileResponse>("/api/v1/me/profile");
        Assert.Equal(403, sOld);
        Assert.Equal(ErrorCodes.AccountBanned, eOld!.Code);

        var (sLogin, _, eLogin) = await Client.PostAsync<AuthResponse>("/api/v1/auth/login",
            new { emailOrPhone = email, password = "Passw0rd!2026" });
        Assert.Equal(403, sLogin);
        Assert.Equal(ErrorCodes.AccountBanned, eLogin!.Code);

        var (sRefresh, _, _) = await Client.PostAsync<AuthResponse>("/api/v1/auth/refresh",
            new { refreshToken = target.RefreshToken });
        Assert.NotEqual(200, sRefresh);

        // Permanent: it cannot be lifted through suspension, and it cannot be repeated.
        var (sLift, _, eLift) = await admin.PutAsync<object?>($"/api/v1/admin/users/{target.UserId}/suspension", new { suspend = false });
        Assert.Equal(422, sLift);
        Assert.Equal(ErrorCodes.InvalidState, eLift!.Code);
        var (sAgain, _, _) = await admin.PostAsync<object?>($"/api/v1/admin/users/{target.UserId}/ban", new { reason = "تاني" });
        Assert.Equal(409, sAgain);

        // The email stays reserved so the person cannot simply register again.
        var (sReg, _, eReg) = await Client.PostAsync<RegisterPendingResponse>("/api/v1/auth/register", new
        {
            role = "volunteer",
            name = "Same Person Again",
            email,
            phone = Phone(),
            password = "Passw0rd!2026",
            confirmPassword = "Passw0rd!2026",
            termsAccepted = true,
            policyVersion = "1.0"
        });
        Assert.Equal(409, sReg);
        Assert.Equal(ErrorCodes.EmailAlreadyExists, eReg!.Code);

        await WithDbAsync(async db =>
        {
            Assert.Equal(AccountStatuses.Banned,
                (await db.UserAccounts.AsNoTracking().SingleAsync(a => a.UserId == target.UserId)).AccountStatus);
            var audit = await db.AdminAudits.AsNoTracking().SingleAsync(a =>
                a.TargetId == target.UserId && a.Action == AdminActions.BanUser);
            Assert.Equal(adminAuth.UserId, audit.ActorUserId);
            return 0;
        });

        // An admin can still delete a banned account afterwards.
        var (sDelete, _, _) = await admin.DeleteAsync<object?>($"/api/v1/admin/users/{target.UserId}");
        Assert.Equal(204, sDelete);
    }

    [Fact]
    public async Task Ban_refuses_yourself_and_unknown_accounts_and_suspension_still_works()
    {
        var adminAuth = await AdminLoginAsync();
        var admin = Authed(adminAuth.AccessToken);

        var (sSelf, _, eSelf) = await admin.PostAsync<object?>($"/api/v1/admin/users/{adminAuth.UserId}/ban", new { reason = "x" });
        Assert.Equal(422, sSelf);
        Assert.Equal(ErrorCodes.SelfActionNotAllowed, eSelf!.Code);
        var (sUnknown, _, _) = await admin.PostAsync<object?>($"/api/v1/admin/users/{Guid.NewGuid()}/ban", new { reason = "x" });
        Assert.Equal(404, sUnknown);

        // Suspension is a separate, reversible state and is not affected by the ban work.
        var target = await RegisterAsync("volunteer", "Only Suspended");
        var (sSuspend, _, _) = await admin.PutAsync<object?>($"/api/v1/admin/users/{target.UserId}/suspension", new { suspend = true });
        Assert.Equal(204, sSuspend);
        var (sBlocked, _, eBlocked) = await Authed(target.AccessToken).GetAsync<ProfileResponse>("/api/v1/me/profile");
        Assert.Equal(403, sBlocked);
        Assert.Equal(ErrorCodes.AccountSuspended, eBlocked!.Code);
        var (sBack, _, _) = await admin.PutAsync<object?>($"/api/v1/admin/users/{target.UserId}/suspension", new { suspend = false });
        Assert.Equal(204, sBack);
    }
}
