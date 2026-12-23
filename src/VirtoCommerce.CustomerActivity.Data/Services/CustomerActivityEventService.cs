using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using VirtoCommerce.CustomerActivity.Core;
using VirtoCommerce.CustomerActivity.Core.Models;
using VirtoCommerce.CustomerActivity.Core.Services;
using VirtoCommerce.CustomerActivity.Data.Models;
using VirtoCommerce.CustomerActivity.Data.Repositories;
using VirtoCommerce.CustomerModule.Core.Model;
using VirtoCommerce.CustomerModule.Core.Services;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.Platform.Core.Security;

namespace VirtoCommerce.CustomerActivity.Data.Services;

public class CustomerActivityEventService : ICustomerActivityEventService
{
    private const int MaxRefusalsInARow = 3;
    private const int DefaultDeleteBatchSize = 2000;

    private readonly Func<ICustomerActivityRepository> _repositoryFactory;
    private readonly ICustomerActivityStoreSettingsResolver _settingsResolver;
    private readonly Func<UserManager<ApplicationUser>> _userManagerFactory;
    private readonly IMemberService _memberService;
    private readonly IEnumerable<ICustomerActivityEventAcceptanceFilter> _acceptanceFilters;
    private readonly IOptions<CustomerActivityOptions> _options;
    private readonly ILogger<CustomerActivityEventService> _logger;

    public CustomerActivityEventService(
        Func<ICustomerActivityRepository> repositoryFactory,
        ICustomerActivityStoreSettingsResolver settingsResolver,
        Func<UserManager<ApplicationUser>> userManagerFactory,
        IMemberService memberService,
        IEnumerable<ICustomerActivityEventAcceptanceFilter> acceptanceFilters,
        IOptions<CustomerActivityOptions> options,
        ILogger<CustomerActivityEventService> logger)
    {
        _repositoryFactory = repositoryFactory;
        _settingsResolver = settingsResolver;
        _userManagerFactory = userManagerFactory;
        _memberService = memberService;
        _acceptanceFilters = acceptanceFilters;
        _options = options;
        _logger = logger;
    }

    public virtual async Task<int> SaveChangesAsync(IReadOnlyCollection<CustomerActivityEvent> events, CancellationToken cancellationToken = default)
    {
        if (events == null || events.Count == 0)
        {
            return 0;
        }

        var receivedDate = DateTime.UtcNow;
        var normalized = (await FilterAcceptedAsync(events, cancellationToken)).Where(x => TryNormalize(x, receivedDate)).ToList();
        var accepted = await ApplyAcceptanceFiltersAsync(normalized);

        if (accepted.Count == 0)
        {
            return 0;
        }

        // EF Core inserts in key order: ids that ascend with the event ids let two deliveries of the same events wait for each other, not deadlock.
        var ids = accepted.Select(_ => Guid.NewGuid().ToString("N")).Order(StringComparer.Ordinal);

        foreach (var (activityEvent, id) in accepted.OrderBy(x => x.EventId, StringComparer.Ordinal).Zip(ids))
        {
            activityEvent.Id = id;
        }

        try
        {
            return await SaveWithRetryAsync(accepted, cancellationToken);
        }
        catch (Exception ex) when (IsSaveFailure(ex))
        {
            // The database refused one of them, or other deliveries of the same events got in the way twice.
            return await SaveOneByOneAsync(accepted, cancellationToken);
        }
    }

    public virtual async Task<int> DeleteExpiredAsync(DateTime now, CancellationToken cancellationToken = default)
    {
        var deleted = 0;
        var failures = new List<Exception>();
        var failedStoreIds = new List<string>();

        using var repository = _repositoryFactory();
        var storeIds = await repository.CustomerActivityEvents.Select(x => x.StoreId).Distinct().ToListAsync(cancellationToken);

        foreach (var storeId in storeIds)
        {
            try
            {
                var settings = await _settingsResolver.ResolveAsync(storeId);

                // No date is that old, and AddDays would throw for it.
                if (settings.RetentionDays > (now - DateTime.MinValue).TotalDays)
                {
                    continue;
                }

                var cutoff = now.AddDays(-settings.RetentionDays);

                var batchIds = repository.CustomerActivityEvents
                    .Where(x => x.StoreId == storeId && x.OccurredDate < cutoff)
                    .OrderBy(x => x.OccurredDate)
                    .Take(DeleteBatchSize)
                    .Select(x => x.Id);

                int batchDeleted;

                // Each batch commits alone: a run stopped by a timeout or a restart keeps what it deleted.
                do
                {
                    // Joined: MySQL refuses the LIMIT inside IN that Take().ExecuteDelete() alone gives, and SQL Server may scan for that form.
                    batchDeleted = await repository.CustomerActivityEvents
                        .Join(batchIds, x => x.Id, id => id, (x, _) => x)
                        .ExecuteDeleteAsync(cancellationToken);

                    deleted += batchDeleted;
                }
                while (batchDeleted == DeleteBatchSize);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failures.Add(ex);
                failedStoreIds.Add(storeId);
            }
        }

        if (deleted > 0)
        {
            _logger.LogInformation("Customer activity: {Count} expired event(s) deleted", deleted);
        }

        if (failures.Count > 0)
        {
            throw new AggregateException($"Customer activity: the retention cleanup failed for store(s) {string.Join(", ", failedStoreIds)}", failures);
        }

        return deleted;
    }

    // Page locks count as well as key locks: on SQL Server a full batch of 4,000 escalated to a table lock every time, 2,000 never did.
    protected virtual int DeleteBatchSize => DefaultDeleteBatchSize;

    // An event a producer built wrong, or too large, costs only itself.
    protected virtual bool TryNormalize(CustomerActivityEvent activityEvent, DateTime receivedDate)
    {
        bool fitsLimits;

        try
        {
            fitsLimits = CustomerActivityEventNormalizer.Normalize(activityEvent, receivedDate);
        }
        catch (Exception ex)
        {
            _logger.Log(GetDropLogLevel(activityEvent), ex, "Customer activity: event {Name} {EventId} could not be serialized, it is not stored", activityEvent.Name, activityEvent.EventId);

            return false;
        }

        if (fitsLimits)
        {
            return true;
        }

        _logger.Log(GetDropLogLevel(activityEvent), "Customer activity: event {Name} {EventId} has properties or a context over the size limit, it is not stored", activityEvent.Name, activityEvent.EventId);

        return false;
    }

    // A server event comes from trusted code, so a bad one is a bug; a browser can send anything.
    protected virtual LogLevel GetDropLogLevel(CustomerActivityEvent activityEvent)
    {
        return activityEvent.Source == ModuleConstants.Sources.Server ? LogLevel.Warning : LogLevel.Debug;
    }

    /// <summary>Saves each event alone, so one the database refuses costs only itself; gives up after <see cref="MaxRefusalsInARow"/> refusals with no insert between them.</summary>
    protected virtual async Task<int> SaveOneByOneAsync(IReadOnlyCollection<CustomerActivityEvent> events, CancellationToken cancellationToken)
    {
        var written = 0;
        var tried = 0;
        var refused = 0;
        var refusedInARow = 0;
        Exception lastRefusal = null;

        foreach (var activityEvent in events)
        {
            // A locked or read-only table refuses every event, and each may take a whole command timeout.
            if (refusedInARow == MaxRefusalsInARow)
            {
                break;
            }

            tried++;

            try
            {
                var saved = await SaveNewAsync([activityEvent], cancellationToken);

                // Only an insert shows that the table takes events: one already stored was just read.
                if (saved > 0)
                {
                    written += saved;
                    refusedInARow = 0;
                }
            }
            catch (Exception ex) when (IsSaveFailure(ex))
            {
                if (await IsStoredAsync(activityEvent, cancellationToken))
                {
                    continue;
                }

                refused++;
                refusedInARow++;
                lastRefusal = ex;
                _logger.LogDebug(ex, "Customer activity: event {Name} {EventId} could not be stored", activityEvent.Name, activityEvent.EventId);
            }
        }

        if (refused > 0)
        {
            // Once per batch: a call of the mutation is one batch, so a browser adds one line a call, however many events it sends.
            var untried = events.Count - tried;
            _logger.LogWarning(lastRefusal, "Customer activity: {Count} of {Total} event(s) could not be stored, {Untried} of them not tried one by one", refused + untried, events.Count, untried);
        }

        return written;
    }

    // A deadlock or a duplicate means another delivery of the same events: once more, and SaveNewAsync skips what that one stored.
    private async Task<int> SaveWithRetryAsync(IReadOnlyCollection<CustomerActivityEvent> events, CancellationToken cancellationToken)
    {
        try
        {
            return await SaveNewAsync(events, cancellationToken);
        }
        catch (Exception ex) when (IsSaveFailure(ex))
        {
            return await SaveNewAsync(events, cancellationToken);
        }
    }

    // EF Core wraps a transient failure, a deadlock among them, in an InvalidOperationException.
    private static bool IsSaveFailure(Exception ex)
    {
        return ex is DbUpdateException || ex.InnerException is DbUpdateException;
    }

    private async Task<bool> IsStoredAsync(CustomerActivityEvent activityEvent, CancellationToken cancellationToken)
    {
        using var repository = _repositoryFactory();

        return await repository.CustomerActivityEvents.AnyAsync(x => x.Source == activityEvent.Source && x.EventId == activityEvent.EventId, cancellationToken);
    }

    protected virtual async Task<List<CustomerActivityEvent>> ApplyAcceptanceFiltersAsync(List<CustomerActivityEvent> events)
    {
        foreach (var filter in _acceptanceFilters)
        {
            if (events.Count == 0)
            {
                break;
            }

            IReadOnlyCollection<CustomerActivityEvent> kept;

            try
            {
                kept = await filter.FilterAsync(events);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Customer activity: the acceptance filter {Filter} failed, {Count} event(s) are not stored", filter.GetType().FullName, events.Count);

                return [];
            }

            if (kept == null)
            {
                _logger.LogWarning("Customer activity: the acceptance filter {Filter} returned no list, {Count} event(s) are not stored", filter.GetType().FullName, events.Count);

                return [];
            }

            // By reference: events get their ids only once accepted, so Entity equality cannot tell them apart.
            var keptEvents = new HashSet<CustomerActivityEvent>(kept, ReferenceEqualityComparer.Instance);
            events = events.Where(keptEvents.Contains).ToList();
        }

        return events;
    }

    /// <summary>The store's own settings. An installation's rule belongs in an <see cref="ICustomerActivityEventAcceptanceFilter"/>.</summary>
    protected virtual async Task<List<CustomerActivityEvent>> FilterAcceptedAsync(IReadOnlyCollection<CustomerActivityEvent> events, CancellationToken cancellationToken)
    {
        var candidates = await GetCandidatesAsync(events);
        var accounts = await GetAccountsAsync(candidates, cancellationToken);
        var result = new List<CustomerActivityEvent>();

        foreach (var (activityEvent, settings) in candidates)
        {
            // Before SetMember, which can replace the user id the accounts are keyed by.
            if (IsExcludedUser(activityEvent, settings, accounts))
            {
                continue;
            }

            if (NeedsMember(activityEvent) && accounts.TryGetValue(activityEvent.UserId, out var userAccounts) && userAccounts != null)
            {
                SetMember(activityEvent, userAccounts);
            }

            // The platform finds a store by any spelling of its id; rows keep one.
            activityEvent.StoreId = settings.StoreId ?? activityEvent.StoreId;
            activityEvent.SessionKind = settings.IsInternalOrganization(activityEvent.OrganizationId)
                ? ModuleConstants.SessionKinds.Internal
                : null;

            result.Add(activityEvent);
        }

        return result
            .GroupBy(x => (x.Source, x.EventId))
            .Select(x => x.First())
            .ToList();
    }

    private async Task<List<(CustomerActivityEvent Event, CustomerActivityStoreSettings Settings)>> GetCandidatesAsync(IReadOnlyCollection<CustomerActivityEvent> events)
    {
        var candidates = new List<(CustomerActivityEvent Event, CustomerActivityStoreSettings Settings)>();
        var wellFormed = events.Where(IsWellFormed).ToList();

        if (wellFormed.Count != events.Count)
        {
            _logger.LogDebug("Customer activity: {Count} malformed or server-only event(s) dropped", events.Count - wellFormed.Count);
        }

        foreach (var storeEvents in wellFormed.GroupBy(x => x.StoreId))
        {
            var settings = await _settingsResolver.ResolveAsync(storeEvents.Key);

            if (!settings.IsEnabled)
            {
                continue;
            }

            // The anonymous switch is about visitors: an order a guest placed is a fact of the store either way.
            candidates.AddRange(storeEvents
                .Where(x => settings.Allows(x.Name)
                    && (settings.CollectAnonymous || !string.IsNullOrEmpty(x.UserId) || x.Source == ModuleConstants.Sources.Server))
                .Select(x => (x, settings)));
        }

        return candidates;
    }

    private Task<IDictionary<string, IList<ApplicationUser>>> GetAccountsAsync(List<(CustomerActivityEvent Event, CustomerActivityStoreSettings Settings)> candidates, CancellationToken cancellationToken)
    {
        // Every spelling of an id is looked up: a case-sensitive store finds a user by one spelling only.
        var userIds = candidates
            .Where(x => !string.IsNullOrEmpty(x.Event.UserId) && (x.Settings.ExcludedEmailDomains.Count > 0 || NeedsMember(x.Event)))
            .Select(x => x.Event.UserId)
            .Distinct()
            .ToList();
        var memberIds = candidates
            .Where(x => !string.IsNullOrEmpty(GetExcludableMemberId(x.Event)) && x.Settings.ExcludedEmailDomains.Count > 0)
            .Select(x => x.Event.MemberId)
            .Distinct()
            .ToList();

        return GetAccountsAsync(userIds, memberIds, cancellationToken);
    }

    protected virtual bool IsWellFormed(CustomerActivityEvent activityEvent)
    {
        if (!CustomerActivityEventNormalizer.IsWellFormed(activityEvent))
        {
            if (activityEvent?.Source == ModuleConstants.Sources.Server)
            {
                _logger.LogWarning("Customer activity: server event {Name} {EventId} of store {StoreId} is malformed, it is not stored", activityEvent.Name, activityEvent.EventId, activityEvent.StoreId);
            }

            return false;
        }

        return activityEvent.Source == ModuleConstants.Sources.Server || !IsServerOnly(activityEvent.Name);
    }

    /// <summary>A fact only the platform may state: from a browser it would be a made-up order or sign-in next to the real ones.</summary>
    protected virtual bool IsServerOnly(string eventName)
    {
        return ModuleConstants.EventNames.ServerOnly.Contains(eventName) || _options.Value.ServerOnlyEventNames.Contains(eventName);
    }

    protected virtual bool IsExcludedUser(CustomerActivityEvent activityEvent, CustomerActivityStoreSettings settings, IDictionary<string, IList<ApplicationUser>> accounts)
    {
        if (settings.ExcludedEmailDomains.Count == 0)
        {
            return false;
        }

        return settings.IsExcludedEmail(activityEvent.UserEmail)
            || HasExcludedAccount(activityEvent.UserId)
            || HasExcludedAccount(GetExcludableMemberId(activityEvent));

        // Null accounts are a lookup that failed: whether they are staff is unknown.
        bool HasExcludedAccount(string id)
        {
            return !string.IsNullOrEmpty(id)
                && accounts.TryGetValue(id, out var idAccounts)
                && (idAccounts == null || idAccounts.Any(x => settings.IsExcludedEmail(x.Email) || settings.IsExcludedEmail(x.UserName)));
        }
    }

    /// <summary>The member whose accounts the exclusion rule tests: only that of an event that names no user, since a user is judged alone.</summary>
    protected virtual string GetExcludableMemberId(CustomerActivityEvent activityEvent)
    {
        return string.IsNullOrEmpty(activityEvent.UserId) ? activityEvent.MemberId : null;
    }

    /// <summary>A server event that names a user and no member, as an order or a payment does with its customer. A browser event keeps what its token says.</summary>
    protected virtual bool NeedsMember(CustomerActivityEvent activityEvent)
    {
        return activityEvent.Source == ModuleConstants.Sources.Server
            && !string.IsNullOrEmpty(activityEvent.UserId)
            && string.IsNullOrEmpty(activityEvent.MemberId);
    }

    /// <summary>A user gets its member; a member's id, as an order created in the admin names its customer, moves to <see cref="CustomerActivityEvent.MemberId"/>, and its only account becomes the user.</summary>
    /// <param name="accounts">What <see cref="GetAccountsAsync"/> found for the event's user id.</param>
    protected virtual void SetMember(CustomerActivityEvent activityEvent, IList<ApplicationUser> accounts)
    {
        var user = accounts.FirstOrDefault(x => string.Equals(x.Id, activityEvent.UserId, StringComparison.OrdinalIgnoreCase));

        if (user != null)
        {
            activityEvent.MemberId = user.MemberId;
        }
        else
        {
            activityEvent.MemberId = activityEvent.UserId;
            activityEvent.UserId = accounts.Count == 1 ? accounts[0].Id : null;
        }
    }

    /// <summary>
    /// The accounts behind each id: the user with that id, or the accounts of the member with it. An id that is
    /// neither is left out; one whose lookup failed maps to null.
    /// </summary>
    protected virtual async Task<IDictionary<string, IList<ApplicationUser>>> GetAccountsAsync(IReadOnlyCollection<string> userIds, IReadOnlyCollection<string> memberIds, CancellationToken cancellationToken)
    {
        // Keyed by spelling: where ids compare case-sensitively, one spelling can find a user and another nothing.
        var result = new Dictionary<string, IList<ApplicationUser>>();
        var userFailure = await AddUsersAsync(result, userIds, cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();

        var possibleMemberIds = result
            .Where(x => x.Value is { Count: 0 })
            .Select(x => x.Key)
            .Concat(memberIds.Where(x => !result.ContainsKey(x)))
            .ToList();
        var memberFailure = await AddMembersAccountsAsync(result, possibleMemberIds);

        if ((userFailure ?? memberFailure) is { } failure)
        {
            var failed = result.Where(x => x.Value == null).Select(x => x.Key).ToList();

            _logger.LogWarning(failure, "Customer activity: the lookup of {Count} user or member id(s) failed, their events are not stored where the store excludes email domains, and keep the ids they came with elsewhere: {Ids}", failed.Count, failed);
        }

        return result;
    }

    /// <returns>Why the lookup failed, or null.</returns>
    private async Task<Exception> AddUsersAsync(Dictionary<string, IList<ApplicationUser>> accounts, IReadOnlyCollection<string> ids, CancellationToken cancellationToken)
    {
        if (ids.Count == 0)
        {
            return null;
        }

        try
        {
            var users = await FindUsersAsync(ids, cancellationToken);

            foreach (var id in ids)
            {
                accounts[id] = users.Where(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase)).ToList();
            }

            return null;
        }
        // SqlClient reports a cancelled command as a SqlException: once cancelled, a failure is not a failed lookup.
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            MarkFailed(accounts, ids);

            return ex;
        }
    }

    /// <returns>Why the lookup failed, or null.</returns>
    private async Task<Exception> AddMembersAccountsAsync(Dictionary<string, IList<ApplicationUser>> accounts, List<string> ids)
    {
        if (ids.Count == 0)
        {
            return null;
        }

        try
        {
            // Sorted: the member service caches by the list of ids.
            var members = await _memberService.GetByIdsAsync(ids.Order(StringComparer.Ordinal).ToArray(), MemberResponseGroup.WithSecurityAccounts.ToString());

            foreach (var id in ids)
            {
                if (members?.FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase)) is IHasSecurityAccounts member)
                {
                    accounts[id] = member.SecurityAccounts?.ToList() ?? [];
                }
                else
                {
                    accounts.Remove(id);
                }
            }

            return null;
        }
        catch (Exception ex)
        {
            MarkFailed(accounts, ids);

            return ex;
        }
    }

    private static void MarkFailed(Dictionary<string, IList<ApplicationUser>> accounts, IReadOnlyCollection<string> ids)
    {
        foreach (var id in ids)
        {
            accounts[id] = null;
        }
    }

    private async Task<IList<ApplicationUser>> FindUsersAsync(IReadOnlyCollection<string> ids, CancellationToken cancellationToken)
    {
        using var userManager = _userManagerFactory();

        if (ids.Count == 1)
        {
            var user = await userManager.FindByIdAsync(ids.First());

            return user != null ? [user] : [];
        }

        // Four columns and no roles: the platform's user search reads every column and loads the roles of each user.
        var idList = ids.ToList();

        return await userManager.Users
            .Where(x => idList.Contains(x.Id))
            .Select(x => new ApplicationUser { Id = x.Id, MemberId = x.MemberId, Email = x.Email, UserName = x.UserName })
            .ToListAsync(cancellationToken);
    }

    protected virtual async Task<int> SaveNewAsync(IReadOnlyCollection<CustomerActivityEvent> events, CancellationToken cancellationToken)
    {
        using var repository = _repositoryFactory();
        var newEvents = new List<CustomerActivityEvent>();

        foreach (var sourceEvents in events.GroupBy(x => x.Source))
        {
            var eventIds = sourceEvents.Select(x => x.EventId).ToArray();

            var storedIds = await repository.CustomerActivityEvents
                .Where(x => x.Source == sourceEvents.Key && eventIds.Contains(x.EventId))
                .Select(x => x.EventId)
                .ToListAsync(cancellationToken);

            newEvents.AddRange(sourceEvents.Where(x => !storedIds.Contains(x.EventId)));
        }

        var pkMap = new PrimaryKeyResolvingMap();

        foreach (var activityEvent in newEvents)
        {
            repository.Add(AbstractTypeFactory<CustomerActivityEventEntity>.TryCreateInstance().FromModel(activityEvent, pkMap));
        }

        if (newEvents.Count > 0)
        {
            // The platform's unit of work takes no token: a commit once started is finished.
            cancellationToken.ThrowIfCancellationRequested();
            await repository.UnitOfWork.CommitAsync();
        }

        return newEvents.Count;
    }
}
