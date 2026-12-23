using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using VirtoCommerce.CustomerActivity.Core;
using VirtoCommerce.CustomerActivity.Core.Models;
using VirtoCommerce.CustomerActivity.Data.Services;
using Xunit;

namespace VirtoCommerce.CustomerActivity.Tests;

[Trait("Category", "Unit")]
public class CustomerActivityEventNormalizerTests
{
    private static readonly DateTime _now = new DateTime(2026, 11, 24, 12, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData("search", true)]
    [InlineData("$pageview", true)]
    [InlineData("view_search_results", true)]
    [InlineData("Search", false)]
    [InlineData("drop table", false)]
    [InlineData("", false)]
    public void IsWellFormed_ChecksTheEventName(string name, bool expected)
    {
        Assert.Equal(expected, CustomerActivityEventNormalizer.IsWellFormed(Build(name)));
    }

    [Fact]
    public void IsWellFormed_RejectsAnEventWithoutStoreIdOrKnownSource()
    {
        var withoutStore = Build("search");
        withoutStore.StoreId = null;
        var unknownSource = Build("search");
        unknownSource.Source = "import";
        var withoutId = Build("search");
        withoutId.EventId = null;

        Assert.False(CustomerActivityEventNormalizer.IsWellFormed(withoutStore));
        Assert.False(CustomerActivityEventNormalizer.IsWellFormed(unknownSource));
        Assert.False(CustomerActivityEventNormalizer.IsWellFormed(withoutId));
        Assert.False(CustomerActivityEventNormalizer.IsWellFormed(null));
    }

    [Fact]
    public void Normalize_Search_TakesTheLowerCasedTermAndTheCountFound()
    {
        var search = Build(ModuleConstants.EventNames.Search, new { search_term = "  Hex Nut ", items_count = 0 });

        CustomerActivityEventNormalizer.Normalize(search, _now);

        Assert.Equal("hex nut", search.Subject);
        Assert.Equal(0m, search.Value);
    }

    [Fact]
    public void Normalize_ViewSearchResults_TakesTheResultsCount()
    {
        var results = Build(ModuleConstants.EventNames.ViewSearchResults, new { search_term = "bolt", results_count = 42, results_page = 1 });

        CustomerActivityEventNormalizer.Normalize(results, _now);

        Assert.Equal("bolt", results.Subject);
        Assert.Equal(42m, results.Value);
    }

    [Fact]
    public void Normalize_ViewItem_TakesTheProductCodeOfTheOnlyItem()
    {
        var view = Build(ModuleConstants.EventNames.ViewItem, new { value = 12.5, items = new[] { new { item_id = "5ZU94", item_name = "Eyebolt" } } });

        CustomerActivityEventNormalizer.Normalize(view, _now);

        Assert.Equal("5ZU94", view.Subject);
        Assert.Equal(12.5m, view.Value);
    }

    [Fact]
    public void Normalize_BulkAddToCart_HasNoSingleSubject()
    {
        var add = Build(ModuleConstants.EventNames.AddToCart, new { value = 30, items = new[] { new { item_id = "A" }, new { item_id = "B" } } });

        CustomerActivityEventNormalizer.Normalize(add, _now);

        Assert.Null(add.Subject);
        Assert.Equal(30m, add.Value);
    }

    [Fact]
    public void Normalize_RemoveFromCart_TakesTheProductCodeOfTheOnlyItem_AndNoneOfSeveral()
    {
        var one = Build(ModuleConstants.EventNames.RemoveFromCart, new { value = 13.1, items = new[] { new { item_id = "4GVA7" } } });
        var several = Build(ModuleConstants.EventNames.RemoveFromCart, new { value = 30, items = new[] { new { item_id = "A" }, new { item_id = "B" } } });

        CustomerActivityEventNormalizer.Normalize(one, _now);
        CustomerActivityEventNormalizer.Normalize(several, _now);

        Assert.Equal("4GVA7", one.Subject);
        Assert.Equal(13.1m, one.Value);
        Assert.Null(several.Subject);
        Assert.Equal(30m, several.Value);
    }

    [Theory]
    [InlineData(ModuleConstants.EventNames.ClearCart)]
    [InlineData(ModuleConstants.EventNames.BeginCheckout)]
    public void Normalize_AnEventOfTheWholeCart_TakesItsValue_AndNoSubjectEvenForOneItem(string name)
    {
        var cart = Build(name, new { value = 161.3, items = new[] { new { item_id = "4GVA7" } }, items_count = 1 });

        CustomerActivityEventNormalizer.Normalize(cart, _now);

        Assert.Null(cart.Subject);
        Assert.Equal(161.3m, cart.Value);
    }

    [Fact]
    public void Normalize_CampaignDetails_TakesTheSource()
    {
        var campaign = Build(ModuleConstants.EventNames.CampaignDetails, new { source = "newsletter", medium = "email", campaign = "spring", term = "bolt", content = "banner" });

        CustomerActivityEventNormalizer.Normalize(campaign, _now);

        Assert.Equal("newsletter", campaign.Subject);
        Assert.Null(campaign.Value);
    }

    [Fact]
    public void Normalize_PageView_TakesThePageType()
    {
        var view = Build(ModuleConstants.EventNames.PageView, new { page_type = "product", route_name = "Matcher" });

        CustomerActivityEventNormalizer.Normalize(view, _now);

        Assert.Equal("product", view.Subject);
        Assert.Null(view.Value);
    }

    [Fact]
    public void Normalize_KeepsASubjectTheProducerSet()
    {
        var order = Build(ModuleConstants.EventNames.OrderCreated, new { order_id = "o-1" });
        order.Subject = "o-1";
        order.Value = 99m;

        CustomerActivityEventNormalizer.Normalize(order, _now);

        Assert.Equal("o-1", order.Subject);
        Assert.Equal(99m, order.Value);
    }

    [Fact]
    public void Normalize_TruncatesALongSubject()
    {
        var search = Build(ModuleConstants.EventNames.Search, new { search_term = new string('a', 600) });

        CustomerActivityEventNormalizer.Normalize(search, _now);

        Assert.Equal(ModuleConstants.Limits.MaxSubjectLength, search.Subject.Length);
    }

    [Theory]
    [InlineData(-30, true)]
    [InlineData(2, true)]
    [InlineData(10, false)]
    [InlineData(-60 * 25, false)]
    public void Normalize_ReplacesAnOccurredDateTooFarFromTheMomentOfReceipt(int minutesFromNow, bool isKept)
    {
        var occurredDate = _now.AddMinutes(minutesFromNow);
        var search = Build(ModuleConstants.EventNames.Search);
        search.OccurredDate = occurredDate;

        CustomerActivityEventNormalizer.Normalize(search, _now);

        Assert.Equal(isKept ? occurredDate : _now, search.OccurredDate);
        Assert.Equal(_now, search.ReceivedDate);
    }

    [Theory]
    [InlineData(null, null, null, ModuleConstants.SessionKinds.Anonymous)]
    [InlineData("user-1", null, null, ModuleConstants.SessionKinds.Self)]
    [InlineData(null, "contact-1", null, ModuleConstants.SessionKinds.Self)]
    [InlineData("user-1", null, "rep-1", ModuleConstants.SessionKinds.Impersonated)]
    public void Normalize_DerivesTheSessionKindFromTheIdentity(string userId, string memberId, string operatorUserId, string expected)
    {
        var search = Build(ModuleConstants.EventNames.Search);
        search.UserId = userId;
        search.MemberId = memberId;
        search.OperatorUserId = operatorUserId;

        CustomerActivityEventNormalizer.Normalize(search, _now);

        Assert.Equal(expected, search.SessionKind);
    }

    [Theory]
    [InlineData("user-1", null, null, ModuleConstants.SessionKinds.Internal)]
    [InlineData(null, "contact-1", null, ModuleConstants.SessionKinds.Internal)]
    [InlineData("user-1", null, "rep-1", ModuleConstants.SessionKinds.Impersonated)]
    [InlineData(null, null, null, ModuleConstants.SessionKinds.Anonymous)]
    public void Normalize_KeepsTheServicesInternalMarkBelowImpersonation(string userId, string memberId, string operatorUserId, string expected)
    {
        var search = Build(ModuleConstants.EventNames.Search);
        search.UserId = userId;
        search.MemberId = memberId;
        search.OperatorUserId = operatorUserId;
        search.SessionKind = ModuleConstants.SessionKinds.Internal;

        CustomerActivityEventNormalizer.Normalize(search, _now);

        Assert.Equal(expected, search.SessionKind);
    }

    [Theory]
    [InlineData("search\n")]
    [InlineData("search ")]
    public void Name_WithATrailingNewlineOrSpace_IsNotWellFormed(string name)
    {
        Assert.False(CustomerActivityEventNormalizer.IsWellFormed(TestEvents.Browser("e-1", name)));
    }

    [Theory]
    [InlineData("plain", true)]
    [InlineData("", true)]
    [InlineData("with\0nul", false)]
    [InlineData("pair😀ok", true)]
    public void IsStorable_RefusesWhatPostgreSqlCannotHold(string value, bool expected)
    {
        Assert.Equal(expected, CustomerActivityEventNormalizer.IsStorable(value));
    }

    // Built at run time: an attribute argument is stored as UTF-8, which cannot carry half a pair.
    [Fact]
    public void IsStorable_RefusesHalfOfASurrogatePair()
    {
        Assert.False(CustomerActivityEventNormalizer.IsStorable("lone" + (char)0xD800 + "high"));
        Assert.False(CustomerActivityEventNormalizer.IsStorable("lone" + (char)0xDC00 + "low"));
        Assert.False(CustomerActivityEventNormalizer.IsStorable("ends on high" + (char)0xD800));
    }

    [Fact]
    public void Normalize_DropsASessionIdOrAnonymousIdTheDatabaseCannotHold()
    {
        var search = TestEvents.Browser("e-1");
        search.SessionId = "s\0";
        search.AnonymousId = "a" + (char)0xD800;

        CustomerActivityEventNormalizer.Normalize(search, _now);

        Assert.Null(search.SessionId);
        Assert.Null(search.AnonymousId);
        Assert.False(CustomerActivityEventNormalizer.IsWellFormed(TestEvents.Browser("e\0")));
    }

    // Built at run time, like the halves of surrogate pairs below: a NUL in a key, a value, an array and a nested object.
    [Fact]
    public void Normalize_RemovesNulAndHalvesOfSurrogatePairs_FromEveryStringAndKey_AndKeepsTheEvent()
    {
        var highHalf = ((char)0xD800).ToString();
        var lowHalf = ((char)0xDC00).ToString();
        var search = TestEvents.Browser("e-1");
        search.Properties = new Dictionary<string, object>
        {
            ["search_term"] = "Bo\0lt" + highHalf,
            ["fil\0ter"] = new Dictionary<string, object> { ["brand"] = lowHalf + "Acme", ["tags"] = new[] { "a\0", "😀" } },
            ["items_count"] = 3,
        };
        search.Context = new Dictionary<string, object> { ["utm_source"] = "\0x", ["path"] = "/search" };

        CustomerActivityEventNormalizer.Normalize(search, _now);
        var properties = JObject.FromObject(search.Properties);

        Assert.Equal("bolt", search.Subject);
        Assert.Equal(3m, search.Value);
        Assert.Equal("Bolt", (string)properties["search_term"]);
        Assert.Equal("Acme", (string)properties["filter"]["brand"]);
        Assert.Equal(["a", "😀"], properties["filter"]["tags"].Values<string>());
        Assert.Equal("x", search.Context["utm_source"]?.ToString());
        Assert.True(CustomerActivityEventNormalizer.IsStorable(JsonConvert.SerializeObject(search.Properties)));
        Assert.True(CustomerActivityEventNormalizer.IsStorable(JsonConvert.SerializeObject(search.Context)));
    }

    [Fact]
    public void Normalize_AKeyThatDiffersOnlyByARemovedCharacter_KeepsTheValueOfTheCleanKey()
    {
        var search = TestEvents.Browser("e-1");
        search.Properties = new Dictionary<string, object> { ["source\0"] = "dirty", ["source"] = "clean", ["sour\0ce"] = "dirty too" };

        CustomerActivityEventNormalizer.Normalize(search, _now);

        Assert.Equal("clean", Assert.Single(search.Properties).Value?.ToString());
    }

    [Fact]
    public void Normalize_CleansAnArrayItem_ANestedKey_AndASubjectTheProducerSet_WhenNothingElseNeedsIt()
    {
        var order = TestEvents.Browser("e-1", ModuleConstants.EventNames.OrderCreated);
        order.Subject = "CO-1\0" + (char)0xDC00;
        order.Properties = new Dictionary<string, object> { ["item_skus"] = new[] { "A\0", "B" } };
        var search = TestEvents.Browser("e-2");
        search.Properties = new Dictionary<string, object> { ["filter"] = new Dictionary<string, object> { ["br\0and"] = "Acme" } };

        CustomerActivityEventNormalizer.Normalize(order, _now);
        CustomerActivityEventNormalizer.Normalize(search, _now);

        Assert.Equal("CO-1", order.Subject);
        Assert.Equal("{\"item_skus\":[\"A\",\"B\"]}", JsonConvert.SerializeObject(order.Properties));
        Assert.Equal("{\"filter\":{\"brand\":\"Acme\"}}", JsonConvert.SerializeObject(search.Properties));
    }

    [Fact]
    public void Normalize_TwoDirtyKeysThatCleanToTheSameOne_KeepTheFirst()
    {
        var search = TestEvents.Browser("e-1");
        search.Properties = new Dictionary<string, object> { ["source\0"] = "first", ["sour" + (char)0xD800 + "ce"] = "second" };

        CustomerActivityEventNormalizer.Normalize(search, _now);

        Assert.Equal("{\"source\":\"first\"}", JsonConvert.SerializeObject(search.Properties));
    }

    [Fact]
    public void Normalize_KeepsItsOwnCopyOfThePropertiesAndContext_SerializedAsTheProducerBuiltThem()
    {
        var order = TestEvents.Browser("e-1", ModuleConstants.EventNames.OrderCreated);
        var skus = new List<string> { "SKU-1" };
        var properties = new Dictionary<string, object> { ["item_skus"] = skus, ["total"] = 10m };
        var expected = JsonConvert.SerializeObject(properties);
        order.Properties = properties;

        CustomerActivityEventNormalizer.Normalize(order, _now);
        skus.Add("SKU-2");
        properties["total"] = 20m;

        Assert.NotSame(properties, order.Properties);
        Assert.Equal(expected, JsonConvert.SerializeObject(order.Properties));
    }

    [Theory]
    [InlineData("{\"items_count\":99999999999999999999999}")]
    [InlineData("{\"items_count\":1e30}")]
    [InlineData("{\"items_count\":1e15}")]
    public void Normalize_ANumberTheColumnCannotHold_IsLeftInThePropertiesOnly(string properties)
    {
        var search = TestEvents.Browser("e-1");
        search.Properties = JObject.Parse(properties).ToObject<Dictionary<string, object>>();
        search.Properties["search_term"] = "bolt";

        CustomerActivityEventNormalizer.Normalize(search, _now);

        Assert.Equal("bolt", search.Subject);
        Assert.Null(search.Value);
    }

    [Fact]
    public void Normalize_BoundsAValueTheProducerSetAndCutsASubjectBetweenCharacters()
    {
        var order = TestEvents.Browser("e-1", ModuleConstants.EventNames.OrderCreated);
        order.Subject = new string('a', ModuleConstants.Limits.MaxSubjectLength - 1) + "😀";
        order.Value = ModuleConstants.Limits.MaxValue * 10;

        CustomerActivityEventNormalizer.Normalize(order, _now);

        Assert.Null(order.Value);
        Assert.Equal(ModuleConstants.Limits.MaxSubjectLength - 1, order.Subject.Length);
        Assert.True(CustomerActivityEventNormalizer.IsStorable(order.Subject));
    }

    private static CustomerActivityEvent Build(string name, object properties = null)
    {
        return new CustomerActivityEvent
        {
            EventId = Guid.NewGuid().ToString("N"),
            Source = ModuleConstants.Sources.Browser,
            Name = name,
            OccurredDate = _now,
            StoreId = "store-1",
            UserId = "user-1",
            Properties = properties == null
                ? new Dictionary<string, object>()
                : JObject.FromObject(properties).ToObject<Dictionary<string, object>>(),
        };
    }
}
