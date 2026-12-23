using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Moq;
using VirtoCommerce.CustomerActivity.Core;
using VirtoCommerce.CustomerActivity.Core.Models;
using VirtoCommerce.CustomerActivity.Core.Services;
using VirtoCommerce.CustomerActivity.Xapi.Commands;
using VirtoCommerce.CustomerActivity.Xapi.Models;
using Xunit;

namespace VirtoCommerce.CustomerActivity.Tests;

[Trait("Category", "Unit")]
public class PushCustomerActivityEventsCommandHandlerTests
{
    private readonly Mock<ICustomerActivityEventService> _service = new Mock<ICustomerActivityEventService>();
    private IReadOnlyCollection<CustomerActivityEvent> _written = [];

    public PushCustomerActivityEventsCommandHandlerTests()
    {
        _service
            .Setup(x => x.SaveChangesAsync(It.IsAny<IReadOnlyCollection<CustomerActivityEvent>>(), It.IsAny<CancellationToken>()))
            .Callback<IReadOnlyCollection<CustomerActivityEvent>, CancellationToken>((events, _) => _written = events)
            .ReturnsAsync((IReadOnlyCollection<CustomerActivityEvent> events, CancellationToken _) => events.Count);
    }

    [Fact]
    public async Task Handle_StampsTheTokenIdentityAndTheBatchContextOnEveryEvent()
    {
        var command = BuildCommand(Input("e-1", properties: "{\"search_term\":\"bolt\"}", context: "{\"path\":\"/search\"}"));
        command.MemberId = "contact-1";
        command.OperatorUserId = "rep-1";
        command.SessionId = "session-1";
        command.AnonymousId = "anon-1";

        var count = await HandleAsync(command);
        var written = Assert.Single(_written);

        Assert.Equal(1, count);
        Assert.Equal("e-1", written.EventId);
        Assert.Equal(ModuleConstants.Sources.Browser, written.Source);
        Assert.Equal("store-1", written.StoreId);
        Assert.Equal("user-1", written.UserId);
        Assert.Equal("org-1", written.OrganizationId);
        Assert.Equal("contact-1", written.MemberId);
        Assert.Equal("rep-1", written.OperatorUserId);
        Assert.Equal("session-1", written.SessionId);
        Assert.Equal("anon-1", written.AnonymousId);
        Assert.Equal("bolt", written.Properties["search_term"]);
        Assert.Equal("/search", written.Context["path"]);
    }

    [Fact]
    public async Task Handle_DropsAnEventOfAnotherUserOrAnotherOrganization()
    {
        var command = BuildCommand(
            Input("e-same"),
            Input("e-other-user", userId: "user-2"),
            Input("e-signed-out", userId: null, organizationId: null),
            Input("e-other-organization", organizationId: "org-2"));

        await HandleAsync(command);

        Assert.Equal("e-same", Assert.Single(_written).EventId);
    }

    [Fact]
    public async Task Handle_SignedOutCaller_KeepsOnlyEventsOfASignedOutVisitor()
    {
        var command = BuildCommand(Input("e-anonymous", userId: "", organizationId: ""), Input("e-user"));
        command.UserId = null;
        command.OrganizationId = null;

        await HandleAsync(command);

        var written = Assert.Single(_written);
        Assert.Equal("e-anonymous", written.EventId);
        Assert.Null(written.UserId);
    }

    [Theory]
    [InlineData("[1,2]")]
    [InlineData("{not json")]
    public async Task Handle_DropsAnEventWhoseBodyIsNotAJsonObject(string properties)
    {
        await HandleAsync(BuildCommand(Input("e-bad", properties: properties), Input("e-good")));

        Assert.Equal("e-good", Assert.Single(_written).EventId);
    }

    [Fact]
    public async Task Handle_KeepsAnEventWithACharacterTheDatabaseCannotHold_ForTheServiceToRemoveIt()
    {
        var escaped = Input("e-escaped", properties: "{\"search_term\":\"bo\\u0000lt\"}", context: "{\"utm_source\":\"\\u0000x\"}");
        var raw = Input("e-raw", properties: "{\"search_term\":\"bo\0lt\"}");
        var halfPair = Input("e-half-pair", properties: "{\"search_term\":\"bo" + (char)0xD800 + "lt\"}");

        await HandleAsync(BuildCommand(escaped, raw, halfPair));

        Assert.Equal(["e-escaped", "e-raw", "e-half-pair"], _written.Select(x => x.EventId));
        Assert.Equal("\0x", _written.First().Context["utm_source"]);
    }

    [Fact]
    public async Task Handle_DropsAnEventWhoseBodyIsTooLong()
    {
        var tooLong = "{\"a\":\"" + new string('x', ModuleConstants.Limits.MaxPropertiesLength) + "\"}";

        await HandleAsync(BuildCommand(Input("e-long", properties: tooLong), Input("e-good")));

        Assert.Equal("e-good", Assert.Single(_written).EventId);
    }

    [Fact]
    public async Task Handle_IgnoresEventsPastTheBatchLimit()
    {
        var inputs = Enumerable.Range(0, ModuleConstants.Limits.MaxBatchSize + 10).Select(i => Input($"e-{i}")).ToArray();

        await HandleAsync(BuildCommand(inputs));

        Assert.Equal(ModuleConstants.Limits.MaxBatchSize, _written.Count);
    }

    private Task<int> HandleAsync(PushCustomerActivityEventsCommand command)
    {
        return new PushCustomerActivityEventsCommandHandler(_service.Object).Handle(command, CancellationToken.None);
    }

    private static PushCustomerActivityEventsCommand BuildCommand(params CustomerActivityEventInput[] events)
    {
        return new PushCustomerActivityEventsCommand
        {
            StoreId = "store-1",
            UserId = "user-1",
            OrganizationId = "org-1",
            Events = events,
        };
    }

    private static CustomerActivityEventInput Input(
        string id,
        string userId = "user-1",
        string organizationId = "org-1",
        string properties = null,
        string context = null)
    {
        return new CustomerActivityEventInput
        {
            Id = id,
            Name = ModuleConstants.EventNames.Search,
            OccurredDate = DateTime.UtcNow,
            UserId = userId,
            OrganizationId = organizationId,
            Properties = properties,
            Context = context,
        };
    }
}
