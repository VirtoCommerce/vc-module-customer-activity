using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using VirtoCommerce.CustomerActivity.Core;
using VirtoCommerce.CustomerActivity.Core.Models;
using VirtoCommerce.CustomerActivity.Core.Services;
using VirtoCommerce.CustomerActivity.Data.Handlers;
using VirtoCommerce.CustomerActivity.Data.Services;
using VirtoCommerce.CustomerActivity.Web;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.Platform.Core.Events;
using VirtoCommerce.Platform.Core.Modularity;
using VirtoCommerce.Platform.Core.Security;
using VirtoCommerce.Platform.Core.Security.Events;
using VirtoCommerce.Platform.Core.Security.SignInLog;
using Xunit;

namespace VirtoCommerce.CustomerActivity.Tests;

[Trait("Category", "Unit")]
public class UserEventMapperTests
{
    private readonly UserEventMapper _mapper = new UserEventMapper();

    [Fact]
    public void User_AddedStorefrontAccount_GivesUserRegistered()
    {
        var user = new ApplicationUser { Id = "user-1", StoreId = "store-1", MemberId = "contact-1", UserName = "jane@example.com", Email = "jane@example.com", UserType = "Customer" };

        var registered = Assert.Single(_mapper.MapRegistered(new GenericChangedEntry<ApplicationUser>(user, EntryState.Added)));

        Assert.Equal(ModuleConstants.EventNames.UserRegistered, registered.Name);
        Assert.Equal("user_registered:user-1", registered.EventId);
        Assert.Equal("user-1", registered.UserId);
        Assert.Equal("contact-1", registered.MemberId);
        EventAssert.HasNoPersonalData(registered);
        Assert.DoesNotContain("jane@example.com", registered.Properties.Values.Select(x => x?.ToString()));
    }

    [Fact]
    public void User_BackOfficeAccountOrModifiedAccount_GivesNothing()
    {
        var backOffice = new ApplicationUser { Id = "admin-1" };
        var customer = new ApplicationUser { Id = "user-1", StoreId = "store-1" };

        Assert.Empty(_mapper.MapRegistered(new GenericChangedEntry<ApplicationUser>(backOffice, EntryState.Added)));
        Assert.Empty(_mapper.MapRegistered(new GenericChangedEntry<ApplicationUser>(customer, customer, EntryState.Modified)));
    }

    [Theory]
    [InlineData(SignInType.Password, true, ModuleConstants.EventNames.Login)]
    [InlineData(SignInType.External, true, ModuleConstants.EventNames.Login)]
    [InlineData(SignInType.Password, false, ModuleConstants.EventNames.LoginFailed)]
    [InlineData(SignInType.Impersonation, true, ModuleConstants.EventNames.LoginOnBehalf)]
    [InlineData(SignInType.Logout, true, ModuleConstants.EventNames.Logout)]
    public void SignIn_MapsTheAttemptToItsEvent(string signInType, bool succeeded, string expectedName)
    {
        var attempt = BuildAttempt(signInType, succeeded);

        var result = Assert.Single(_mapper.MapSignInAttempt(attempt, null));

        Assert.Equal(expectedName, result.Name);
        Assert.Equal("user-1", result.UserId);
        Assert.Equal("contact-1", result.MemberId);
        Assert.Equal("store-1", result.StoreId);
        Assert.Equal(signInType, result.Subject);
    }

    [Theory]
    [InlineData(SignInType.ClientCredentials, true)]
    [InlineData(SignInType.ImpersonationRevert, true)]
    [InlineData(SignInType.Impersonation, false)]
    public void SignIn_OtherAttempts_GiveNothing(string signInType, bool succeeded)
    {
        Assert.Empty(_mapper.MapSignInAttempt(BuildAttempt(signInType, succeeded), null));
    }

    [Fact]
    public void SignIn_WithoutStoreOrUser_GivesNothing()
    {
        var backOffice = BuildAttempt(SignInType.Password, true);
        backOffice.StoreId = null;
        var unknownUser = BuildAttempt(SignInType.Password, false);
        unknownUser.UserId = null;

        Assert.Empty(_mapper.MapSignInAttempt(backOffice, null));
        Assert.Empty(_mapper.MapSignInAttempt(unknownUser, null));
        Assert.Empty(_mapper.MapSignInAttempt(null, null));
    }

    [Fact]
    public void SignIn_NeverStoresTheUserNameAndKeepsTheReasonAndTheOperator()
    {
        var failed = BuildAttempt(SignInType.Password, false);
        failed.FailureReason = SignInFailureReason.InvalidPassword;
        var onBehalf = BuildAttempt(SignInType.Impersonation, true);
        onBehalf.OperatorUserId = "rep-1";
        onBehalf.OperatorUserName = "rep@example.com";

        var failedEvent = Assert.Single(_mapper.MapSignInAttempt(failed, null));
        var onBehalfEvent = Assert.Single(_mapper.MapSignInAttempt(onBehalf, null));

        Assert.Equal(SignInFailureReason.InvalidPassword, failedEvent.Properties[ModuleConstants.PropertyNames.FailureReason]);
        Assert.Equal("rep-1", onBehalfEvent.OperatorUserId);
        Assert.DoesNotContain("jane@example.com", failedEvent.Properties.Values.Select(x => x?.ToString()));
        Assert.DoesNotContain("rep@example.com", onBehalfEvent.Properties.Values.Select(x => x?.ToString()));
        EventAssert.HasNoPersonalData(failedEvent);
    }

    [Theory]
    [InlineData("impersonate", true)]
    [InlineData(null, true)]
    [InlineData("refresh_token", false)]
    [InlineData("authorization_code", false)]
    public void SignInOnBehalf_IsRecordedForTheGrant_AndNotWhenTheSessionsTokensAreReissued(string grantType, bool isRecorded)
    {
        var attempt = BuildAttempt(SignInType.Impersonation, true);
        attempt.OperatorUserId = "rep-1";
        attempt.SessionId = "auth-1";

        var result = _mapper.MapSignInAttempt(attempt, grantType);

        Assert.Equal(isRecorded ? 1 : 0, result.Count);
    }

    [Fact]
    public void SignInOnBehalf_IsKeyedByThePlatformsAuthorization_WhenItNamesOne_WhichIsNotTheTrackersSession()
    {
        var withSession = BuildAttempt(SignInType.Impersonation, true);
        withSession.SessionId = "auth-1";
        var withoutSession = BuildAttempt(SignInType.Impersonation, true);
        var keyed = Assert.Single(_mapper.MapSignInAttempt(withSession, "impersonate"));

        Assert.Equal("login_on_behalf:auth-1", keyed.EventId);
        Assert.Null(keyed.SessionId);
        Assert.NotEqual(
            Assert.Single(_mapper.MapSignInAttempt(withoutSession, "impersonate")).EventId,
            Assert.Single(_mapper.MapSignInAttempt(withoutSession, "impersonate")).EventId);
    }

    [Theory]
    [InlineData("grant_type=refresh_token&refresh_token=x", true, false)]
    [InlineData("grant_type=impersonate&user_id=user-1", true, true)]
    [InlineData("grant_type=refresh_token&refresh_token=x", false, true)]
    [InlineData("grant_type=authorization_code&code=x", true, false)]
    public async Task SignInHandler_TakesTheGrantTypeFromTheTokenRequestsFormOnlyOnceRead(string form, bool formRead, bool isRecorded)
    {
        var queued = new List<CustomerActivityEvent>();
        var queue = new Mock<ICustomerActivityEventQueue>();
        queue.Setup(x => x.Enqueue(It.IsAny<IReadOnlyCollection<CustomerActivityEvent>>())).Callback<IReadOnlyCollection<CustomerActivityEvent>>(queued.AddRange);
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Method = "POST";
        httpContext.Request.ContentType = "application/x-www-form-urlencoded";
        httpContext.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(form));

        if (formRead)
        {
            await httpContext.Request.ReadFormAsync(TestContext.Current.CancellationToken);
        }

        var attempt = BuildAttempt(SignInType.Impersonation, true);
        attempt.SessionId = "auth-1";
        var handler = new UserSignInAttemptEventHandler(queue.Object, _mapper, new HttpContextAccessor { HttpContext = httpContext }, NullLogger<UserSignInAttemptEventHandler>.Instance);

        await handler.Handle(attempt);

        Assert.Equal(isRecorded ? 1 : 0, queued.Count);

        if (!formRead)
        {
            Assert.Equal(0, httpContext.Request.Body.Position);
        }
    }

    [Fact]
    public async Task SignInHandler_OutsideARequest_RecordsTheSignInOnBehalf()
    {
        var queued = new List<CustomerActivityEvent>();
        var queue = new Mock<ICustomerActivityEventQueue>();
        queue.Setup(x => x.Enqueue(It.IsAny<IReadOnlyCollection<CustomerActivityEvent>>())).Callback<IReadOnlyCollection<CustomerActivityEvent>>(queued.AddRange);
        var handler = new UserSignInAttemptEventHandler(queue.Object, _mapper, new HttpContextAccessor(), NullLogger<UserSignInAttemptEventHandler>.Instance);

        await handler.Handle(BuildAttempt(SignInType.Impersonation, true));

        Assert.Equal(ModuleConstants.EventNames.LoginOnBehalf, Assert.Single(queued).Name);
    }

    [Fact]
    public async Task UserMapperOfADependentModule_MapsForBothUserHandlers()
    {
        var queued = new List<CustomerActivityEvent>();
        var queue = new Mock<ICustomerActivityEventQueue>();
        queue.Setup(x => x.Enqueue(It.IsAny<IReadOnlyCollection<CustomerActivityEvent>>())).Callback<IReadOnlyCollection<CustomerActivityEvent>>(queued.AddRange);
        var services = new ServiceCollection();
        var module = new Module
        {
            ModuleInfo = new ManifestModuleInfo(),
            Configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string> { ["DatabaseProvider"] = "SqlServer" }).Build(),
        };

        module.Initialize(services);
        services.AddSingleton<UserEventMapper, BackOfficeUsersTooMapper>();
        services.AddSingleton(queue.Object);
        services.AddSingleton<IHttpContextAccessor, HttpContextAccessor>();
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        var provider = services.BuildServiceProvider();
        var backOffice = new ApplicationUser { Id = "admin-1" };
        var adminSignIn = BuildAttempt(SignInType.Password, true);
        adminSignIn.StoreId = null;

        await provider.GetRequiredService<UserChangedEventHandler>().Handle(new UserChangedEvent([new GenericChangedEntry<ApplicationUser>(backOffice, EntryState.Added)]));
        await provider.GetRequiredService<UserSignInAttemptEventHandler>().Handle(adminSignIn);

        Assert.Equal([ModuleConstants.EventNames.UserRegistered, ModuleConstants.EventNames.Login], queued.Select(x => x.Name));
        Assert.All(queued, x => Assert.Equal(BackOfficeUsersTooMapper.StoreId, x.StoreId));
    }

    private static UserSignInAttemptEvent BuildAttempt(string signInType, bool succeeded)
    {
        return new UserSignInAttemptEvent
        {
            UserName = "jane@example.com",
            UserId = "user-1",
            MemberId = "contact-1",
            StoreId = "store-1",
            SignInType = signInType,
            Succeeded = succeeded,
            ClientId = "storefront",
        };
    }

    /// <summary>A project that also records its back-office users, under a store of its own.</summary>
    private sealed class BackOfficeUsersTooMapper : UserEventMapper
    {
        public const string StoreId = "back-office";

        public override IList<CustomerActivityEvent> MapSignInAttempt(UserSignInAttemptEvent attempt, string grantType)
        {
            attempt.StoreId ??= StoreId;

            return base.MapSignInAttempt(attempt, grantType);
        }

        protected override bool IsStorefrontUser(ApplicationUser user)
        {
            return true;
        }

        protected override CustomerActivityEvent BuildRegisteredEvent(ApplicationUser user)
        {
            var result = base.BuildRegisteredEvent(user);
            result.StoreId ??= StoreId;

            return result;
        }
    }
}
