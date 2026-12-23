using System;
using System.Collections.Generic;
using VirtoCommerce.CustomerActivity.Core;
using VirtoCommerce.CustomerActivity.Core.Models;
using VirtoCommerce.CustomerActivity.Data.Extensions;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.Platform.Core.Events;
using VirtoCommerce.Platform.Core.Security;
using VirtoCommerce.Platform.Core.Security.SignInLog;

namespace VirtoCommerce.CustomerActivity.Data.Services;

/// <summary>Registered in DI, so another module can register a derived class to change what a registration or a sign-in records.</summary>
public class UserEventMapper
{
    public virtual IList<CustomerActivityEvent> MapRegistered(GenericChangedEntry<ApplicationUser> changedEntry)
    {
        var user = changedEntry?.NewEntry;

        return user != null && changedEntry.EntryState == EntryState.Added && IsStorefrontUser(user)
            ? [BuildRegisteredEvent(user)]
            : [];
    }

    /// <summary>The user name is never stored: it is mostly an email. An attempt for an unknown user name has no store and is left to the platform's sign-in log.</summary>
    /// <param name="grantType">The grant type of the token request that published the attempt; null outside one.</param>
    public virtual IList<CustomerActivityEvent> MapSignInAttempt(UserSignInAttemptEvent attempt, string grantType)
    {
        var eventName = GetSignInEventName(attempt, grantType);

        return eventName != null && !string.IsNullOrEmpty(attempt.StoreId) && !string.IsNullOrEmpty(attempt.UserId)
            ? [BuildSignInEvent(attempt, eventName)]
            : [];
    }

    // A storefront account carries a StoreId; back-office users do not and stay out of the store's activity.
    protected virtual bool IsStorefrontUser(ApplicationUser user)
    {
        return !string.IsNullOrEmpty(user.StoreId);
    }

    protected virtual CustomerActivityEvent BuildRegisteredEvent(ApplicationUser user)
    {
        var result = CreateEvent(ModuleConstants.EventNames.UserRegistered, EventIds.Compose(ModuleConstants.EventNames.UserRegistered, user.Id), user.StoreId);

        result.UserId = user.Id;
        result.MemberId = user.MemberId;
        result.Properties = new Dictionary<string, object>()
            .With(ModuleConstants.PropertyNames.UserType, user.UserType);

        return result;
    }

    protected virtual CustomerActivityEvent BuildSignInEvent(UserSignInAttemptEvent attempt, string eventName)
    {
        var result = CreateEvent(eventName, GetSignInEventId(attempt, eventName), attempt.StoreId);

        result.UserId = attempt.UserId;
        result.UserEmail = attempt.UserName?.Contains('@') == true ? attempt.UserName : null;
        result.MemberId = attempt.MemberId;
        result.OperatorUserId = attempt.OperatorUserId;
        result.Subject = attempt.SignInType;
        result.Properties = new Dictionary<string, object>()
            .With(ModuleConstants.PropertyNames.SignInType, attempt.SignInType)
            .With(ModuleConstants.PropertyNames.Provider, attempt.Provider)
            .With(ModuleConstants.PropertyNames.FailureReason, attempt.FailureReason)
            .With(ModuleConstants.PropertyNames.ClientId, attempt.ClientId);

        return result;
    }

    // Keyed by the platform's authorization id when it names one, so one grant is one row; that id is not the tracker's SessionId.
    protected virtual string GetSignInEventId(UserSignInAttemptEvent attempt, string eventName)
    {
        return eventName == ModuleConstants.EventNames.LoginOnBehalf && !string.IsNullOrEmpty(attempt.SessionId)
            ? EventIds.Compose(eventName, attempt.SessionId)
            : Guid.NewGuid().ToString("N");
    }

    protected virtual string GetSignInEventName(UserSignInAttemptEvent attempt, string grantType)
    {
        switch (attempt?.SignInType)
        {
            case SignInType.Password:
            case SignInType.External:
                return attempt.Succeeded ? ModuleConstants.EventNames.Login : ModuleConstants.EventNames.LoginFailed;
            case SignInType.Impersonation:
                return attempt.Succeeded && !IsReissueGrant(grantType) ? ModuleConstants.EventNames.LoginOnBehalf : null;
            case SignInType.Logout:
                return ModuleConstants.EventNames.Logout;
            default:
                return null;
        }
    }

    /// <summary>The platform also publishes a successful impersonation for refresh_token and authorization_code, which open no new session.</summary>
    protected virtual bool IsReissueGrant(string grantType)
    {
        return grantType is "refresh_token" or "authorization_code";
    }

    protected virtual CustomerActivityEvent CreateEvent(string eventName, string eventId, string storeId)
    {
        var result = AbstractTypeFactory<CustomerActivityEvent>.TryCreateInstance();

        result.EventId = eventId;
        result.Source = ModuleConstants.Sources.Server;
        result.Name = eventName;
        result.OccurredDate = DateTime.UtcNow;
        result.StoreId = storeId;

        return result;
    }
}
