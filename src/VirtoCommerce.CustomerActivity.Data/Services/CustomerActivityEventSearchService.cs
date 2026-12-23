using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using VirtoCommerce.CustomerActivity.Core.Models;
using VirtoCommerce.CustomerActivity.Core.Services;
using VirtoCommerce.CustomerActivity.Data.Models;
using VirtoCommerce.CustomerActivity.Data.Repositories;
using VirtoCommerce.Platform.Core.Common;

namespace VirtoCommerce.CustomerActivity.Data.Services;

public class CustomerActivityEventSearchService : ICustomerActivityEventSearchService
{
    private const int DefaultMaxEventsPerRead = 1000;

    private readonly Func<ICustomerActivityRepository> _repositoryFactory;

    public CustomerActivityEventSearchService(Func<ICustomerActivityRepository> repositoryFactory)
    {
        _repositoryFactory = repositoryFactory;
    }

    public virtual async Task<CustomerActivityEventSearchResult> SearchAsync(CustomerActivityEventSearchCriteria criteria, bool clone = true)
    {
        using var repository = _repositoryFactory();
        var query = BuildQuery(repository, criteria);
        var result = AbstractTypeFactory<CustomerActivityEventSearchResult>.TryCreateInstance();

        result.TotalCount = await query.CountAsync();

        if (criteria.Take > 0 && result.TotalCount > criteria.Skip)
        {
            // The id last, so rows that sort equal keep their place from page to page.
            var entities = await query
                .OrderBySortInfos(GetSortInfos(criteria))
                .ThenBy(x => x.Id)
                .Skip(criteria.Skip)
                .Take(criteria.Take)
                .AsNoTracking()
                .ToListAsync();

            result.Results = entities.Select(x => x.ToModel(AbstractTypeFactory<CustomerActivityEvent>.TryCreateInstance())).ToList();
        }

        return result;
    }

    public virtual async Task<IList<CustomerActivitySubjectSummary>> GetSubjectSummariesAsync(CustomerActivityEventSearchCriteria criteria)
    {
        if (criteria.Take <= 0)
        {
            return [];
        }

        using var repository = _repositoryFactory();

        return await BuildQuery(repository, criteria)
            .Where(x => x.Subject != null)
            .GroupBy(x => x.Subject)
            .Select(x => new CustomerActivitySubjectSummary
            {
                Subject = x.Key,
                Count = x.Count(),
                LastOccurredDate = x.Max(e => e.OccurredDate),
                MinValue = x.Min(e => e.Value),
                MaxValue = x.Max(e => e.Value),
            })
            .OrderBySortInfos(GetSubjectSummarySortInfos(criteria))
            .ThenBy(x => x.Subject)
            .Skip(criteria.Skip)
            .Take(criteria.Take)
            .ToListAsync();
    }

    public virtual async Task<IList<CustomerActivityNameCount>> GetNameCountsAsync(CustomerActivityEventSearchCriteria criteria)
    {
        using var repository = _repositoryFactory();

        return await BuildQuery(repository, criteria)
            .GroupBy(x => x.Name)
            .Select(x => new CustomerActivityNameCount
            {
                Name = x.Key,
                Count = x.Count(),
                LastOccurredDate = x.Max(e => e.OccurredDate),
            })
            .ToListAsync();
    }

    public virtual async Task<IList<CustomerActivityEvent>> GetEventsAfterAsync(long sequence, int take)
    {
        take = Math.Min(take, MaxEventsPerRead);

        if (take <= 0)
        {
            return [];
        }

        using var repository = _repositoryFactory();
        var settleSeconds = -CursorSettleDelay.TotalSeconds;

        // Numbered on insert, visible on commit: the page ends at the first row the database's own clock finds too recent.
        var page = await repository.CustomerActivityEvents
            .Where(x => x.Sequence > sequence)
            .OrderBy(x => x.Sequence)
            .Take(take)
            .Select(x => new { Entity = x, IsSettled = x.ReceivedDate <= DateTime.UtcNow.AddSeconds(settleSeconds) })
            .AsNoTracking()
            .ToListAsync();

        return page
            .TakeWhile(x => x.IsSettled)
            .Select(x => x.Entity.ToModel(AbstractTypeFactory<CustomerActivityEvent>.TryCreateInstance()))
            .ToList();
    }

    protected virtual IList<SortInfo> GetSortInfos(CustomerActivityEventSearchCriteria criteria)
    {
        // An extended entity's own columns are sortable too.
        var sortInfos = GetKnownSortInfos(criteria, AbstractTypeFactory<CustomerActivityEventEntity>.TryCreateInstance().GetType());

        return sortInfos.Count == 0
            ? [new SortInfo { SortColumn = nameof(CustomerActivityEvent.OccurredDate), SortDirection = SortDirection.Descending }]
            : sortInfos;
    }

    protected virtual IList<SortInfo> GetSubjectSummarySortInfos(CustomerActivityEventSearchCriteria criteria)
    {
        var sortInfos = GetKnownSortInfos(criteria, typeof(CustomerActivitySubjectSummary));

        return sortInfos.Count == 0
            ?
            [
                new SortInfo { SortColumn = nameof(CustomerActivitySubjectSummary.Count), SortDirection = SortDirection.Descending },
                new SortInfo { SortColumn = nameof(CustomerActivitySubjectSummary.LastOccurredDate), SortDirection = SortDirection.Descending },
            ]
            : sortInfos;
    }

    // The platform's sort gives up the whole order at a column it does not know.
    private static List<SortInfo> GetKnownSortInfos(CustomerActivityEventSearchCriteria criteria, Type type)
    {
        return criteria.SortInfos
            .Where(x => type.GetProperty(x.SortColumn, BindingFlags.IgnoreCase | BindingFlags.Public | BindingFlags.Instance) != null)
            .ToList();
    }

    /// <summary>Must be at least twice the longest a write takes from the start of its insert to its commit.</summary>
    protected virtual TimeSpan CursorSettleDelay => TimeSpan.FromMinutes(5);

    protected virtual int MaxEventsPerRead => DefaultMaxEventsPerRead;

    protected virtual IQueryable<CustomerActivityEventEntity> BuildQuery(ICustomerActivityRepository repository, CustomerActivityEventSearchCriteria criteria)
    {
        var query = repository.CustomerActivityEvents;

        if (!criteria.ObjectIds.IsNullOrEmpty())
        {
            query = query.Where(x => criteria.ObjectIds.Contains(x.Id));
        }

        if (!string.IsNullOrEmpty(criteria.StoreId))
        {
            query = query.Where(x => x.StoreId == criteria.StoreId);
        }

        if (!criteria.Names.IsNullOrEmpty())
        {
            query = query.Where(x => criteria.Names.Contains(x.Name));
        }

        query = FilterByVisitor(query, criteria);
        query = FilterBySubject(query, criteria);

        return FilterByDate(query, criteria);
    }

    private static IQueryable<CustomerActivityEventEntity> FilterByVisitor(IQueryable<CustomerActivityEventEntity> query, CustomerActivityEventSearchCriteria criteria)
    {
        if (!criteria.OrganizationIds.IsNullOrEmpty())
        {
            query = query.Where(x => criteria.OrganizationIds.Contains(x.OrganizationId));
        }

        if (!criteria.UserIds.IsNullOrEmpty())
        {
            query = query.Where(x => criteria.UserIds.Contains(x.UserId));
        }

        if (!criteria.ExcludedUserIds.IsNullOrEmpty())
        {
            query = query.Where(x => x.UserId == null || !criteria.ExcludedUserIds.Contains(x.UserId));
        }

        if (!criteria.MemberIds.IsNullOrEmpty())
        {
            query = query.Where(x => criteria.MemberIds.Contains(x.MemberId));
        }

        if (!criteria.ExcludedMemberIds.IsNullOrEmpty())
        {
            query = query.Where(x => x.MemberId == null || !criteria.ExcludedMemberIds.Contains(x.MemberId));
        }

        if (!criteria.SessionKinds.IsNullOrEmpty())
        {
            query = query.Where(x => criteria.SessionKinds.Contains(x.SessionKind));
        }

        return query;
    }

    private static IQueryable<CustomerActivityEventEntity> FilterBySubject(IQueryable<CustomerActivityEventEntity> query, CustomerActivityEventSearchCriteria criteria)
    {
        if (!string.IsNullOrEmpty(criteria.Source))
        {
            query = query.Where(x => x.Source == criteria.Source);
        }

        if (!string.IsNullOrEmpty(criteria.Subject))
        {
            query = query.Where(x => x.Subject == criteria.Subject);
        }
        else if (criteria.WithSubjectOnly)
        {
            query = query.Where(x => x.Subject != null);
        }

        if (!string.IsNullOrEmpty(criteria.Keyword))
        {
            query = query.Where(x => x.Subject.Contains(criteria.Keyword));
        }

        return query;
    }

    private static IQueryable<CustomerActivityEventEntity> FilterByDate(IQueryable<CustomerActivityEventEntity> query, CustomerActivityEventSearchCriteria criteria)
    {
        if (criteria.StartDate != null)
        {
            var startDate = ToUtc(criteria.StartDate.Value);
            query = query.Where(x => x.OccurredDate >= startDate);
        }

        if (criteria.EndDate != null)
        {
            var endDate = ToUtc(criteria.EndDate.Value);
            query = query.Where(x => x.OccurredDate <= endDate);
        }

        return query;
    }

    // A date with no kind is UTC, as stored: the platform's UtcDateTimeConverter would take it for local time.
    private static DateTime ToUtc(DateTime value)
    {
        return value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
        };
    }
}
