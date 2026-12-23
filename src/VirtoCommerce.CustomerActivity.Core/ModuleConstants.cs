using System.Collections.Generic;
using System.Linq;
using VirtoCommerce.Platform.Core.Settings;

namespace VirtoCommerce.CustomerActivity.Core;

public static class ModuleConstants
{
    /// <summary>Bumped when the meaning of a stored column or property changes, so old rows stay readable.</summary>
    public const int SchemaVersion = 1;

    public static class Sources
    {
        /// <summary>Sent by the storefront tracker: what only the browser knows.</summary>
        public const string Browser = "browser";

        /// <summary>Written from platform domain events: what was actually saved.</summary>
        public const string Server = "server";
    }

    public static class SessionKinds
    {
        public const string Self = "self";
        public const string Impersonated = "impersonated";
        public const string Anonymous = "anonymous";

        /// <summary>An event recorded in one of the store's internal organizations, by a user acting under their own account.</summary>
        public const string Internal = "internal";
    }

    /// <summary>
    /// Browser names are the GA4 ones the storefront already sends, so one vocabulary describes a funnel in every tool.
    /// </summary>
    public static class EventNames
    {
        public const string PageView = "$pageview";
        public const string Search = "search";
        public const string ViewSearchResults = "view_search_results";
        public const string ViewItem = "view_item";
        public const string SelectItem = "select_item";
        public const string AddToCart = "add_to_cart";
        public const string UpdateCartItem = "update_cart_item";
        public const string RemoveFromCart = "remove_from_cart";
        public const string ClearCart = "clear_cart";
        public const string BeginCheckout = "begin_checkout";
        public const string CampaignDetails = "campaign_details";

        public const string Login = "login";
        public const string LoginFailed = "login_failed";
        public const string LoginOnBehalf = "login_on_behalf";
        public const string Logout = "logout";
        public const string UserRegistered = "user_registered";
        public const string OrderCreated = "order_created";
        public const string OrderPaid = "order_paid";
        public const string OrderCancelled = "order_cancelled";
        public const string OrderWithdrawn = "order_withdrawn";
        public const string OrderRestored = "order_restored";
        public const string OrderStatusChanged = "order_status_changed";
        public const string PaymentPaid = "payment_paid";

        /// <summary>Facts only the platform may state: they are refused from a browser.</summary>
        public static readonly IReadOnlySet<string> ServerOnly = new HashSet<string>
        {
            Login, LoginFailed, LoginOnBehalf, Logout, UserRegistered, OrderCreated, OrderPaid, OrderCancelled,
            OrderWithdrawn, OrderRestored, OrderStatusChanged, PaymentPaid,
        };
    }

    /// <summary>Server events carry ids, codes and amounts only; browser properties include what the visitor typed into the search box.</summary>
    public static class PropertyNames
    {
        public const string SearchTerm = "search_term";
        public const string ItemsCount = "items_count";
        public const string ResultsCount = "results_count";
        public const string Items = "items";
        public const string ItemId = "item_id";
        public const string NewQuantity = "new_quantity";
        public const string Value = "value";
        public const string PageType = "page_type";
        public const string Source = "source";

        public const string OrderId = "order_id";
        public const string OrderNumber = "order_number";
        public const string Currency = "currency";
        public const string Total = "total";
        public const string SubTotal = "sub_total";
        public const string Quantity = "quantity";
        public const string ItemIds = "item_ids";
        public const string ItemSkus = "item_skus";

        /// <summary>Set when <see cref="ItemIds"/> and <see cref="ItemSkus"/> list only the first lines; <see cref="ItemsCount"/> counts them all.</summary>
        public const string ItemsTruncated = "items_truncated";
        public const string Status = "status";
        public const string PreviousStatus = "previous_status";
        public const string PaymentMethods = "payment_methods";
        public const string ParentOrderId = "parent_order_id";
        public const string PaymentId = "payment_id";
        public const string GatewayCode = "gateway_code";
        public const string ActorUserId = "actor_user_id";

        public const string UserType = "user_type";
        public const string SignInType = "sign_in_type";
        public const string Provider = "provider";
        public const string FailureReason = "failure_reason";
        public const string ClientId = "client_id";
    }

    public static class Limits
    {
        public const int MaxBatchSize = 50;

        /// <summary>Characters of the stored JSON, for every source; a larger event is not stored.</summary>
        public const int MaxPropertiesLength = 16 * 1024;

        /// <summary>Characters of the stored JSON, for every source; a larger event is not stored.</summary>
        public const int MaxContextLength = 4 * 1024;
        public const int MaxSubjectLength = 512;
        public const int MaxEventIdLength = 128;
        public const int MaxAnonymousIdLength = 128;
        public const int MaxSessionIdLength = 64;

        /// <summary><c>Value</c> is <c>numeric(18,4)</c>.</summary>
        public const int ValuePrecision = 18;
        public const int ValueScale = 4;

        /// <summary>What <c>numeric(18,4)</c> holds; a larger number in a property is kept there and not lifted into <c>Value</c>.</summary>
        public const decimal MaxValue = 99_999_999_999_999m;
    }

    public static class Settings
    {
        public const int DefaultRetentionDays = 395;
        public const int DefaultSessionTimeoutMinutes = 30;

        public static class General
        {
            /// <summary>Public: the storefront tracker starts only when the store has it on.</summary>
            public static SettingDescriptor Enabled { get; } = new()
            {
                Name = "CustomerActivity.Enabled",
                GroupName = "Customer Activity|General",
                ValueType = SettingValueType.Boolean,
                DefaultValue = false,
                IsPublic = true,
            };

            /// <summary>Public: with it off the tracker sends nothing for a signed-out visitor, and the server drops what still arrives.</summary>
            public static SettingDescriptor CollectAnonymous { get; } = new()
            {
                Name = "CustomerActivity.CollectAnonymous",
                GroupName = "Customer Activity|General",
                ValueType = SettingValueType.Boolean,
                DefaultValue = false,
                IsPublic = true,
            };

            /// <summary>Public: the storefront ends a visit after this many minutes without activity. Not a positive integer, because 0 means no timeout.</summary>
            public static SettingDescriptor SessionTimeoutMinutes { get; } = new()
            {
                Name = "CustomerActivity.SessionTimeoutMinutes",
                GroupName = "Customer Activity|General",
                ValueType = SettingValueType.Integer,
                DefaultValue = DefaultSessionTimeoutMinutes,
                IsPublic = true,
            };

            public static SettingDescriptor RetentionDays { get; } = new()
            {
                Name = "CustomerActivity.RetentionDays",
                GroupName = "Customer Activity|General",
                ValueType = SettingValueType.PositiveInteger,
                DefaultValue = DefaultRetentionDays,
                IsPublic = false,
            };

            /// <summary>Comma-separated event names. Empty accepts every well-formed name.</summary>
            public static SettingDescriptor AllowedEvents { get; } = new()
            {
                Name = "CustomerActivity.AllowedEvents",
                GroupName = "Customer Activity|General",
                ValueType = SettingValueType.LongText,
                IsPublic = false,
            };

            /// <summary>Comma-separated email domains of staff and test accounts. Their users' events are not stored at all.</summary>
            public static SettingDescriptor ExcludedEmailDomains { get; } = new()
            {
                Name = "CustomerActivity.ExcludedEmailDomains",
                GroupName = "Customer Activity|General",
                ValueType = SettingValueType.LongText,
                IsPublic = false,
            };

            /// <summary>Comma-separated organization ids. Events recorded in one of them are stored with the <c>internal</c> session kind; sign-ins have no organization.</summary>
            public static SettingDescriptor InternalOrganizationIds { get; } = new()
            {
                Name = "CustomerActivity.InternalOrganizationIds",
                GroupName = "Customer Activity|General",
                ValueType = SettingValueType.LongText,
                IsPublic = false,
            };

            public static IEnumerable<SettingDescriptor> AllGeneralSettings
            {
                get
                {
                    yield return Enabled;
                    yield return CollectAnonymous;
                    yield return SessionTimeoutMinutes;
                    yield return RetentionDays;
                    yield return AllowedEvents;
                    yield return ExcludedEmailDomains;
                    yield return InternalOrganizationIds;
                }
            }
        }

        public static class BackgroundJobs
        {
            public static SettingDescriptor EnableRetention { get; } = new()
            {
                Name = "CustomerActivity.EnableRetention",
                GroupName = "Customer Activity|Background Jobs",
                ValueType = SettingValueType.Boolean,
                DefaultValue = true,
            };

            public static SettingDescriptor CronRetention { get; } = new()
            {
                Name = "CustomerActivity.CronRetention",
                GroupName = "Customer Activity|Background Jobs",
                ValueType = SettingValueType.ShortText,
                DefaultValue = "0 3 * * *",
            };

            public static IEnumerable<SettingDescriptor> AllBackgroundJobsSettings
            {
                get
                {
                    yield return EnableRetention;
                    yield return CronRetention;
                }
            }
        }

        public static IEnumerable<SettingDescriptor> AllSettings => General.AllGeneralSettings.Concat(BackgroundJobs.AllBackgroundJobsSettings);

        public static IEnumerable<SettingDescriptor> StoreLevelSettings => General.AllGeneralSettings;
    }
}
