using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Threading;
using Microsoft.AspNetCore.Identity;
using Moq;
using VirtoCommerce.CustomerModule.Core.Model;
using VirtoCommerce.CustomerModule.Core.Services;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.Platform.Core.Security;

namespace VirtoCommerce.CustomerActivity.Tests;

/// <summary>
/// The platform's users and the Customer module's members as the service sees them, recording every user manager
/// created, every read of the users and every member call.
/// </summary>
public sealed class TestUsers
{
    private readonly Dictionary<string, ApplicationUser> _users = [];
    private readonly Dictionary<string, Member> _members = [];
    private bool _userReadFails;
    private Action _onFailingUserRead;
    private bool _memberLookupFails;

    public TestUsers()
    {
        var memberService = new Mock<IMemberService>();
        memberService
            .Setup(x => x.GetByIdsAsync(It.IsAny<string[]>(), It.IsAny<string>(), It.IsAny<string[]>()))
            .ReturnsAsync((string[] ids, string responseGroup, string[] _) =>
            {
                MemberCalls.Add((ids, responseGroup));

                return _memberLookupFails
                    ? throw new InvalidOperationException("the member store is down")
                    : ids.Where(_members.ContainsKey).Select(id => Load(_members[id], responseGroup)).ToArray();
            });
        Members = memberService.Object;
    }

    public static Func<UserManager<ApplicationUser>> None => new TestUsers().Factory;

    public static IMemberService NoMembers => new TestUsers().Members;

    public int ManagersCreated { get; private set; }

    /// <summary>The ids each query of the users asked for.</summary>
    public List<string[]> UserReads { get; } = [];

    /// <summary>The ids looked up one at a time, through the platform's cached <c>FindByIdAsync</c>.</summary>
    public List<string> UserFinds { get; } = [];

    /// <summary>The ids and the response group of every call to the member service.</summary>
    public List<(string[] Ids, string ResponseGroup)> MemberCalls { get; } = [];

    public IMemberService Members { get; }

    public TestUsers Add(string id, string email, string userName = null, string memberId = null)
    {
        _users[id] = new ApplicationUser { Id = id, Email = email, UserName = userName ?? email, MemberId = memberId };

        return this;
    }

    /// <summary>A query or a lookup of the users throws, as when the security database cannot be reached.</summary>
    /// <param name="onRead">Runs just before it throws, such as a cancellation of the write.</param>
    public TestUsers FailUserRead(Action onRead = null)
    {
        _userReadFails = true;
        _onFailingUserRead = onRead;

        return this;
    }

    /// <summary>A contact; its accounts are the users added with its id as their member id.</summary>
    public TestUsers AddContact(string id)
    {
        _members[id] = new Contact { Id = id };

        return this;
    }

    public TestUsers AddOrganization(string id)
    {
        _members[id] = new Organization { Id = id };

        return this;
    }

    /// <summary>The member service throws, as when the customer database cannot be reached.</summary>
    public TestUsers FailMemberLookup()
    {
        _memberLookupFails = true;

        return this;
    }

    public Func<UserManager<ApplicationUser>> Factory => () =>
    {
        ManagersCreated++;

        var userManager = new Mock<UserManager<ApplicationUser>>(Mock.Of<IUserStore<ApplicationUser>>(), null, null, null, null, null, null, null, null);
        userManager
            .Setup(x => x.FindByIdAsync(It.IsAny<string>()))
            .ReturnsAsync((string id) =>
            {
                UserFinds.Add(id);
                ThrowIfUserReadFails();

                return _users.GetValueOrDefault(id);
            });
        userManager
            .SetupGet(x => x.Users)
            .Returns(() => new AsyncQuery<ApplicationUser>(_users.Values.ToList(), OnQuery));

        return userManager.Object;
    };

    private void OnQuery(Expression expression)
    {
        if (expression is not MethodCallExpression { Method.Name: nameof(Queryable.Where) } where)
        {
            return;
        }

        UserReads.Add(new IdsFinder().Find(where.Arguments[1]));
        ThrowIfUserReadFails();
    }

    private void ThrowIfUserReadFails()
    {
        if (_userReadFails)
        {
            _onFailingUserRead?.Invoke();

            throw new InvalidOperationException("the security database is down");
        }
    }

    // As the member service does: the accounts only when the response group asks for them.
    private Member Load(Member member, string responseGroup)
    {
        if (member is not Contact contact)
        {
            return member;
        }

        var withAccounts = EnumUtility.SafeParseFlags(responseGroup, MemberResponseGroup.Full).HasFlag(MemberResponseGroup.WithSecurityAccounts);

        return new Contact
        {
            Id = contact.Id,
            SecurityAccounts = withAccounts ? _users.Values.Where(x => x.MemberId == contact.Id).ToList() : null,
        };
    }

    /// <summary>The list a filter's <c>Contains</c> tests the user id against.</summary>
    private sealed class IdsFinder : ExpressionVisitor
    {
        private string[] _ids = [];

        public string[] Find(Expression filter)
        {
            Visit(filter);

            return _ids;
        }

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            if (node.Method.Name == nameof(Enumerable.Contains))
            {
                var list = node.Object ?? node.Arguments[0];
                _ids = ((IEnumerable<string>)Expression.Lambda<Func<object>>(Expression.Convert(list, typeof(object))).Compile()()).ToArray();
            }

            return base.VisitMethodCall(node);
        }
    }

    /// <summary>An in-memory query that EF Core's async operators accept, as they accept the platform's user store.</summary>
    private sealed class AsyncQuery<T> : EnumerableQuery<T>, IAsyncEnumerable<T>, IQueryable<T>
    {
        private readonly Action<Expression> _onQuery;

        public AsyncQuery(IEnumerable<T> items, Action<Expression> onQuery)
            : base(items)
        {
            _onQuery = onQuery;
        }

        public AsyncQuery(Expression expression, Action<Expression> onQuery)
            : base(expression)
        {
            _onQuery = onQuery;
        }

        IQueryProvider IQueryable.Provider => new AsyncQueryProvider(this, _onQuery);

        public IAsyncEnumerator<T> GetAsyncEnumerator(CancellationToken cancellationToken = default)
        {
            return this.AsEnumerable().ToAsyncEnumerable().GetAsyncEnumerator(cancellationToken);
        }
    }

    private sealed class AsyncQueryProvider(IQueryProvider inner, Action<Expression> onQuery) : IQueryProvider
    {
        public IQueryable CreateQuery(Expression expression)
        {
            return inner.CreateQuery(expression);
        }

        public IQueryable<TElement> CreateQuery<TElement>(Expression expression)
        {
            onQuery(expression);

            return new AsyncQuery<TElement>(expression, onQuery);
        }

        public object Execute(Expression expression)
        {
            return inner.Execute(expression);
        }

        public TResult Execute<TResult>(Expression expression)
        {
            return inner.Execute<TResult>(expression);
        }
    }
}
