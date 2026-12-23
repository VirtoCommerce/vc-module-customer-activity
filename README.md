# Virto Commerce Customer Activity Module

The Customer Activity module records what a store's customers do: page views, searches, product views and cart changes
from the storefront, and sign-ins, registrations, orders and payments from the platform. Both land in one table under
one identity, so a report can start with a search on the site and end with an order in the database. Other modules read
the table through a service, and reports and connectors in plain SQL.

The storefront sends what only the browser knows; the platform writes what was actually saved. No third-party analytics
service is involved, and Google Analytics tracking is untouched: this is the data the platform itself reads back. The
storefront's tracker is the `customer-activity` module of [vc-frontend](https://github.com/VirtoCommerce/vc-frontend).

## Key features

* Browser events through the `pushCustomerActivityEvents` mutation, for signed-in and signed-out visitors
* Server events from what was saved: sign-ins, registrations, orders, their payments and status changes
* The caller's identity comes from the token and the saved data, never from the browser; a session on a customer's
  behalf is told apart from the customer's own
* A browser event delivered twice is stored once, and so is an order, payment or registration event handled twice; a
  sign-in has no such key, so each published attempt is a row
* Server events are queued and written in the background, so a slow or absent event database never delays or fails a
  sign-in or an order
* Per-store switches: collection on or off, anonymous visitors, allowed events, excluded email domains, internal
  organizations, session timeout, retention
* A daily job deletes the events past their store's retention
* A search service, grouped reads and a cursor for connectors that copy the events elsewhere
* Extension points: other modules add their own server events, rules on what is stored, and mapping
* SQL Server, PostgreSQL and MySQL, in the platform's database or a separate one

## Settings

Per store (Stores → *store* → Settings → **Customer Activity** → **General**):

| Setting | Default | Public | Purpose |
|---------|---------|--------|---------|
| `CustomerActivity.Enabled` | `false` | yes | Master switch: the storefront tracker and the server events of this store. |
| `CustomerActivity.CollectAnonymous` | `false` | yes | Also store browser events of signed-out visitors. Server-side facts, a guest's order included, are stored either way. |
| `CustomerActivity.SessionTimeoutMinutes` | `30` | yes | The storefront ends a visit after this many minutes without activity, and the next action starts a new one. `0` means no timeout: no pause ends a visit, nor does closing the browser. |
| `CustomerActivity.RetentionDays` | `395` | no | Events that happened longer ago than this are deleted by the retention job. |
| `CustomerActivity.AllowedEvents` | | no | Comma-separated event names to keep, from any source: a module's own server events too. Empty keeps every well-formed name. |
| `CustomerActivity.ExcludedEmailDomains` | | no | Comma-separated email domains (`staff.example`, `@test.example`). No event of a user whose email or user name is in one of them, or in a subdomain, is stored: browser and server events alike. An event that names a member and no user, such as an order created in the admin, is not stored when one of the member's accounts is in one. |
| `CustomerActivity.InternalOrganizationIds` | | no | Comma-separated organization ids. An event recorded in one of these organizations is stored as `SessionKind = internal`: an order of the organization, or a browser event of a user acting for it. Sign-ins and registrations have no organization and are not marked. |

For the platform (Settings → **Customer Activity** → **Background Jobs**):

| Setting | Default | Purpose |
|---------|---------|---------|
| `CustomerActivity.EnableRetention` | `true` | Runs the retention job. |
| `CustomerActivity.CronRetention` | `0 3 * * *` | When it runs, in UTC. |

The list settings are long text, so a list is not cut at 512 characters.

### Retention

`CustomerActivity.Retention` is a recurring job of the platform's background-job engine, listed, scheduled and run as
any other module's job; with no engine installed it does not run. It deletes in batches of 2,000 rows, the oldest first,
until no expired row of the store is left. Measured on SQL Server 2022 with 200,000 rows in the table, every full batch
of 4,000 locked the whole table, which blocks the inserts, and no batch of 2,000 did. Each batch commits on its own, so
a run cut short keeps its progress. A store whose cleanup fails does not stop the others, but the run then fails, naming
the stores, so the job list shows it; a failed run is not retried, since the next one covers it. Runs do not overlap:
one that finds another holding the platform's distributed lock is skipped and logged.

### Excluded email domains

An event that names a user is judged by that user alone: its email and user name are looked up on the server by user id,
in the same lookup that names an order's member (see [Who an order or payment event
names](#who-an-order-or-payment-event-names)). The user's member and its other accounts are not checked, so a customer's
sign-in is kept when their contact also has a staff account. A member's accounts are checked in two cases only: the
`UserId` turns out to be a member's id, as the customer of an order created in the admin is, or the event names no user
but a `MemberId`, as another module's event may. The event is not stored when any of those accounts is in an excluded
domain. The member's own email addresses in the Customer module are not checked, so an event of a member without an
account is stored.

A user or member whose lookup fails is treated as excluded and logged once per batch; several users of a batch are read
in one query, so a failed read counts for all of them, and the batch's other events are stored. A failed sign-in also
checks the user name it was attempted with. Nothing the browser sends is taken as an email. Only the event's user is
checked, not its operator: a rep's session on a customer's behalf is kept, as `impersonated`.

## Database

One table, `CustomerActivityEvent`, in the module's own `DbContext`. The module follows the platform's
`DatabaseProvider`, and its connection string is `ConnectionStrings:VirtoCommerce.CustomerActivity`, falling back to
`ConnectionStrings:VirtoCommerce`, so a separate database is a deployment choice, not a requirement.

**SQL Server** 2016 or later (Azure SQL included), the default. The JSON check needs `ISJSON`, which SQL Server 2016
introduced.

* Turn on read committed snapshot in a separate database (`ALTER DATABASE … SET READ_COMMITTED_SNAPSHOT ON`; Azure SQL
  has it on by default): without it, reads wait for the writes and for the retention batches. The module does not change
  database options.
* `Properties` and `Context` are `nvarchar(max)`, each checked to be JSON. There is no native `json` column and no
  `OPENJSON` in the module's queries, so the database works at compatibility level 120.
* The platform's `SqlServer:CompatibilityLevel` and `SqlServer:ParameterTranslationMode` apply. Keep the platform's
  default `ParameterTranslationMode` (`Constant`), or set `CompatibilityLevel` to 120 with it: `Parameter` alone makes
  EF Core send `OPENJSON`, which a database at level 120 refuses.
* The table is clustered on `(StoreId, OccurredDate)`, the order rows arrive in and are read and deleted in; the primary
  key on the random `Id` and the unique index on `Sequence` are nonclustered.

**PostgreSQL**: the same table, with `jsonb` for `Properties` and `Context`.

**MySQL** 8.0.13 or later, the first version that takes an expression as a column's default: the same table, with `json`
for `Properties` and `Context`. `Sequence` is numbered through a unique key instead of a unique index. The server's
default collation ignores accents as well as case, so `resume` and `résumé` are one `Subject` in a grouped read.

### The CustomerActivityEvent table

`CustomerActivityEvent` is a contract: reports, connectors and other modules read it, through the service below or in
plain SQL. Within one `SchemaVersion`, a column and a property keep their name and meaning; a release may add a column,
a property or an event. A change of meaning raises `SchemaVersion` for the rows written from then on, and the rows
already stored keep theirs, so a reader can tell them apart. The current version is 1.

| Column | Meaning |
|--------|---------|
| `Id` | Random, assigned on receipt. Says nothing about order. |
| `Sequence` | Numbered by the database as rows are stored: the order to copy them in, see [Copying the events](#copying-the-events-to-another-system). Not the order events happened in: rows written together are numbered in no particular order, so order by `OccurredDate` for that. |
| `EventId`, `Source` | Unique together. The sender assigns the id once, so a repeated delivery is stored once. `Source` is `browser` or `server`. |
| `Name`, `SchemaVersion` | The event, see the [event catalog](#event-catalog); the meaning its columns and properties had when it was written. |
| `OccurredDate`, `ReceivedDate` | When it happened, and when the database inserted the row, by the database's own clock (UTC). An `OccurredDate` more than five minutes ahead of, or a day behind, the clock of the instance that writes the event is replaced by that clock's time, whoever sent it. An acceptance filter sees that instance's time in `ReceivedDate` too, as the row is not inserted yet. |
| `StoreId` | The store's id as the platform spells it, whatever spelling the caller found it by. |
| `UserId`, `MemberId`, `OrganizationId` | A browser event: from the caller's token, never from the request body. A server event: from what was saved, such as the order's customer and organization, see [How events are written](#how-events-are-written); one that names a user and no member gets the user's member. `MemberId` is a member of the Customer module: a contact, an employee or a vendor. It is the id to select one customer's rows by (`MemberIds` and `ExcludedMemberIds` in [Reading the events](#reading-the-events)): the token's member, the signed-in or registered user's, the order's customer's; empty for a guest, and where the lookup failed or found no member. |
| `OperatorUserId`, `SessionKind` | Who acted on the user's behalf, from the token's operator claim only; the kind of session, see below. |
| `AnonymousId`, `SessionId` | As the browser reports them; never used as an identity. The storefront starts a new session after `CustomerActivity.SessionTimeoutMinutes` without activity; the server stores the id as reported. A browser event's `AnonymousId` is the storefront tracker's own random id (prefix `ca_`); a guest's order carries the platform's guest id instead, see below. |
| `Subject`, `Value` | What the event is about and its one number, lifted out of the properties for grouping. Up to 512 characters; `numeric(18,4)`. |
| `Properties`, `Context` | JSON objects: the event's own properties; page, referrer and campaign. At most 16,384 and 4,096 characters of the stored JSON, whoever sent the event: a larger event is not stored. |

`MemberId` is the user's `MemberId`: `AspNetUsers.MemberId` in the database, the `memberId` claim of the token,
`me.memberId` in X-API; it joins to `Member.Id` of the Customer module. A storefront customer's member is a contact, so
there the value equals `me.contact.id`. A user without a member, such as a back-office administrator, has none.

`SessionKind`, the first that applies:

| Kind | When |
|------|------|
| `impersonated` | `OperatorUserId` is set: someone acted on the user's behalf. |
| `anonymous` | No user and no member: a signed-out visitor, a guest's order. |
| `internal` | The event's organization is one of the store's `CustomerActivity.InternalOrganizationIds`. |
| `self` | The user or member, on their own. |

### Event catalog

Browser events use the GA4 names the storefront already sends, so one vocabulary describes a funnel in every tool.

| Event | `Subject` | `Value` |
|-------|-----------|---------|
| `search` | search term, lower-cased | `items_count` |
| `view_search_results` | search term, lower-cased | `results_count` |
| `view_item`, `select_item`, `add_to_cart`, `remove_from_cart` (one item) | product code | `value` |
| `update_cart_item` | `item_id` | `new_quantity` |
| `clear_cart`, `begin_checkout` | | `value` |
| `campaign_details` | `source` | |
| `$pageview` | `page_type` | |
| `session_start` | | |

The storefront's tracker sends all of these but `select_item`, which gets its subject when a storefront is set up to
send it. A browser event of any other well-formed name is stored too, without a subject or a value.

* `begin_checkout` can be sent when the cart page opens, because the storefront's default checkout is on that page: by
  itself it is no sign that the customer means to check out.
* A line removed by setting its quantity to 0 arrives as `update_cart_item` with a `new_quantity` of 0, not as
  `remove_from_cart`. Removing the last lines on the cart page sends `clear_cart` after `remove_from_cart`, so do not
  add their values up.
* `campaign_details` is sent when a page load inside a session that has already begun arrives with a campaign:
  `source`, `medium`, `campaign`, `term`, `content`.

Server events are written by the platform, from what was saved; [How events are written](#how-events-are-written) says
when each one is.

| Event | `Subject` | `Value` | Properties |
|-------|-----------|---------|------------|
| `order_created`, `order_paid`, `order_cancelled`, `order_withdrawn`, `order_restored`, `order_status_changed` | order id | order total | `order_id`, `order_number`, `currency`, `total`, `sub_total`, `items_count`, `quantity`, `item_ids`, `item_skus`, `status`, `payment_methods`; `previous_status` on `order_status_changed`; `actor_user_id`, see below. `item_ids` and `item_skus` list the first 50 lines, so an order of any size fits the properties limit; `items_count` counts every line, `items_truncated` is `true` when lines were left out, and the order module has them all by order id. |
| `payment_paid` | id of the payment's order | payment sum | `payment_id`, `order_id`, `order_number`, `parent_order_id`, `gateway_code`, `currency` |
| `login`, `login_failed`, `login_on_behalf`, `logout` | sign-in type | | `sign_in_type`, `provider`, `failure_reason`, `client_id` |
| `user_registered` | | | `user_type` |

Another module adds its own events through the queue, see [Extending](#extending). A server event's name, the platform's
or one another module declares, is refused from a browser, whichever way the event reaches the module.

## XAPI specification

`pushCustomerActivityEvents` is on the main schema, `POST /graphql`. A scoped schema with only this module's types,
`POST /graphql/customer-activity`, exists for the storefront's code generation; its only query field, `_empty`, is there
because a schema without a query cannot be introspected.

```graphql
mutation {
  pushCustomerActivityEvents(command: {
    storeId: "B2B-store"
    sessionId: "<the browser session>"
    anonymousId: "<the visitor's own id while signed out>"
    events: [{
      id: "<assigned once, kept on every retry>"
      name: "search"
      occurredDate: "2026-12-01T09:00:00Z"
      userId: "<who was signed in; empty for a signed-out visitor>"
      organizationId: "<the organization that was current>"
      properties: "{\"search_term\":\"bolt\",\"items_count\":12}"
      context: "{\"path\":\"/search\"}"
    }]
  })
}
```

It takes up to 50 events and returns how many were new. The user, the member, the organization and the operator come
from the token. Each event also states who the browser believed was signed in when the action happened; an event whose
user or organization differs from the token is dropped, because the session changed between the action and the delivery.
The names of server events, the platform's and those other modules declare, are refused. A body that is not a JSON
object or is over the limit (16,384 characters of properties, 4,096 of context) drops its event alone; the rest of its
batch stays.

The mutation is open to signed-out callers, and it has no quota of its own: the limit is 50 events per call, and a
caller chooses the store id. Rate limiting belongs to the gateway in front of `/graphql` and
`/graphql/customer-activity`.

## How events are written

A NUL character or half of a surrogate pair, which PostgreSQL refuses, is removed from every string and key of
`Properties` and `Context`, whoever wrote the event: a `?utm_source=%00` costs that character, not the visit.

Server events come from handlers on domain events. They run inside the request that saved the order or signed the user
in, so they only map and queue; a background writer stores the queue. A slow or absent event database therefore costs
that request nothing, and never fails it. Up to 10,000 events wait in memory; what is still queued when the process dies
is lost. A graceful stop goes on writing for up to 10 seconds from the moment the host stops, the write under way then
included, and then cancels it, finishing only a batch already being committed; what is left is lost and logged. When the
queue is full, new events are dropped and counted, and the count is logged at most once a minute. While the event
database is unreachable nothing is retried, so the events of an outage are lost. A database unreachable when the
platform starts fails the module's migration: the platform logs it and goes on, and no server event is recorded until
it is restarted.

The same events may be delivered several times at once, by a storefront's retries or by two instances handling one fact.
An insert that fails, on such a delivery (a duplicate, a deadlock) or on an event the database refuses, is repeated once
without what has been stored meanwhile, and then done one event at a time, so a refused event costs only itself. After
three refusals with no insert between them the rest of the batch is given up: a locked or read-only table would refuse
every event, each after as long as a command timeout.

What is lost this way, from a browser or from the server, is logged as one warning per batch, with the count and the
last failure; `Debug` names the events refused one by one. One call of the mutation is one batch, so a browser adds one
line a call at most, however many events it sends. An event that another delivery stored is not lost and not in the
count.

A write that fails before the insert, as when the database is down, is not repeated. The queue logs it as a warning, and
what it had not stored is lost; the mutation answers with an error. EF Core's own error about a failed insert is logged
at `Debug`, because a duplicate that the module handles is one as well; its errors about the connection and about reads
are logged as errors.

| Event | Source event | When |
|-------|--------------|------|
| `login` | `UserSignInAttemptEvent` | A storefront user signed in by password or an external provider. |
| `login_failed` | `UserSignInAttemptEvent` | A sign-in of an existing storefront user failed; `failure_reason` says why. |
| `login_on_behalf` | `UserSignInAttemptEvent` | Someone signed in on the user's behalf; `OperatorUserId` says who. One row per grant: the platform also publishes a successful attempt whenever it re-issues that session's tokens, so an attempt published inside a `refresh_token` or `authorization_code` token request is dropped. A grant the platform gives an authorization id is keyed by it in `EventId` (not `SessionId`, which is the tracker's); the storefront's grant has none (it sends no client id). |
| `logout` | `UserSignInAttemptEvent` | A storefront user's sign-out, when the platform publishes one. The storefront signs out by revoking its tokens (`/revoke/token`), which publishes no sign-in event, so a storefront sign-out gives no row; the back-office sign-out that does publish one is not a storefront user's. |
| `user_registered` | `UserChangedEvent`, `EntryState.Added` | A user with a `StoreId` is created (back-office users are skipped). |
| `order_created` | `OrderChangedEvent` | A sale is placed: a top-level order (no `ParentOperationId`) that is not a prototype; or a saved order starts to count, see `order_restored`. Once per order. |
| `order_paid` | `OrderChangedEvent` | A sale's paid sum crosses from below the total to covering it; once per order. |
| `order_cancelled` | `OrderChangedEvent` | A sale's `IsCancelled` flipped to `true`. |
| `order_status_changed` | `OrderChangedEvent`, `EntryState.Modified` | A sale's `Status` changed; `previous_status` and `status` say from what to what. Every change is kept, two to the same status included. |
| `order_withdrawn` | `OrderChangedEvent`, `EntryState.Modified` | A sale stopped counting: it became a prototype. |
| `order_restored` | `OrderChangedEvent`, `EntryState.Modified` | An order that did not count starts to count. The same save also gives what a new sale gives: `order_created`, and `order_paid` or `order_cancelled` when already true; each is stored once per order. |
| `payment_paid` | `OrderChangedEvent` | An incoming payment of any order, a child order included, became `Paid`, or was added already paid; once per payment. |

An order counts when `order_created` exists and the latest of `order_withdrawn` / `order_restored`, if any, is
`order_restored`. Both are keyed like `order_status_changed`, by the version the save replaced: every withdrawal and
every return is kept, and one save handled twice is stored once.

Child orders (an order with a parent) and prototypes give none of the order events; their payments still give
`payment_paid`, a prototype's excepted. An order without a store, as an import or an API call may create, gives none. An
event id is made of the event name and the entity id; when the entity id would make it longer than 128 characters, its
SHA-256 takes its place.

Properties of these events are ids, codes and amounts only. A user name is never stored: for most storefront accounts it
is an email. An attempt for an unknown user name has no store to belong to and is left to the platform's own sign-in
log. Browser properties are the storefront's and do include what the visitor typed into the search box.

### Who an order or payment event names

An order event and a `payment_paid` both name the order's customer, the order's `CustomerId`. Who saved the order
decides the rest; the handler reads the caller's token while the save runs, before the event is queued:

| Saved by | `OperatorUserId` | `actor_user_id` property | `SessionKind` |
|----------|------------------|--------------------------|---------------|
| The customer, at checkout, or paying an order created for them in the admin (the token's `memberId` is the `CustomerId`) | empty | none | `self`, or `internal` |
| A rep signed in on behalf | the rep, from the token's operator claim | none | `impersonated` |
| A back-office user, or another signed-in user than the customer | empty | that user | as if they had not saved it: `self`, `internal`, or `anonymous` for a guest's order |
| A background job | empty: a job has no caller | none | `self`, `internal`, or `anonymous` for a guest's order |

The `CustomerId` is a user's id for an order placed in the storefront and a contact's for one created in the admin. The
handler looks nothing up, so the background writer settles which it is, once per batch and id:

| The order's `CustomerId` is | `UserId` | `MemberId` |
|-----------------------------|----------|------------|
| A user's id | that user | the user's member |
| A member's id, the member having exactly one account | that account | the `CustomerId` |
| A member's id, the member having no account or several | empty: no account is the customer more than another | the `CustomerId` |
| Neither a user's nor a member's that can have accounts: a user deleted since, or an organization | the `CustomerId`, as it came | empty |
| Unknown: the lookup failed, which is logged once per batch | the `CustomerId`, as it came | empty |
| A guest's id (`IsAnonymous`), not looked up | empty | empty; `AnonymousId` is the platform's guest id, the owner of the guest's cart |

A guest's browser events and the guest's order do not join in this version. The storefront tracker marks a signed-out
visitor with its own random id, because the storefront can reuse an account's id as the guest id after a sign-in
expired; the platform marks the guest's cart and order with its own guest id. The two meet again once the storefront
keeps a true guest id, or through a cart id on both.

A member here is one that can have accounts: a contact, an employee or a vendor. An account belongs to its member by id
whatever the member's type, and a user's member is named without asking which type it is; an order for an employee or a
vendor is named the same way, and the exclusion rule sees a staff account on whichever member holds it. The member's
only account is named as the user so that the customer's storefront rows and the orders created for them in the admin
share both ids. A reader that selects or leaves out a customer's rows by `MemberIds` or `ExcludedMemberIds` sees every
row that names the customer's member, which is every row of theirs but one whose lookup failed. By user id it misses the
orders of a member with no account or several, which name no user.

A batch that names one user, as every browser push does, looks it up through the platform's `FindByIdAsync`, which
caches a user it finds. The users of a batch that names several are read in one query of four columns, their ids,
members, emails and user names, and no roles: the platform's user search filters by id too (`ObjectIds`), but it reads
every column, counts the users and loads the roles of each user it finds. The ids no user has then go to the Customer
module's member service in one call, with only the members and their accounts asked for. The member service keeps its
answer in the platform's memory cache until one of those members, their relations or their accounts changes, and it
keeps an answer that an id is no member's as well. A failed read or call leaves every id it was for unknown.

The same rule holds for any server event that names a user and no member, another module's included; an event that names
its member keeps it, and a browser event keeps what its token says.

## Reading the events

Other modules read through `ICustomerActivityEventSearchService` (`VirtoCommerce.CustomerActivity.Core.Services`), a
platform `ISearchService`. The service applies the criteria as given; access rules are the caller's.

| Method | Returns |
|--------|---------|
| `SearchAsync(criteria)` | The matching events, newest first unless `criteria.Sort` says otherwise, and their total count. A zero `Take` returns the total only. |
| `GetSubjectSummariesAsync(criteria)` | The matching events grouped by `Subject`: count, last date, smallest and largest value. `Sort`, `Skip` and `Take` apply to the groups, by any of those properties (`lastOccurredDate:desc`); the most frequent come first by default. |
| `GetNameCountsAsync(criteria)` | How many events of each name match, and the last date of each. |
| `GetEventsAfterAsync(sequence, take)` | Every store's events after a `Sequence`, see below. |

`StartDate` and `EndDate` bound `OccurredDate`; a date without a kind is taken as UTC. One customer's rows are selected
by `MemberIds`, not `UserIds`: an order created in the admin for a contact with no account or several names no user.
`ExcludedUserIds` and `ExcludedMemberIds` keep a row that has no user or no member, such as a signed-out visitor's: it
is none of those named, and a reader that hides its staff still sees the store's anonymous traffic.

`Keyword` finds a part of `Subject`. It is compared as the database compares text, so on PostgreSQL the case counts; no
index serves it, so give the store and the dates with it. `ObjectType`, `ObjectTypes`, `LanguageCode` and
`ResponseGroup`, which the criteria inherit from the platform, are not used.

`Sort` takes any column of the table, several of them separated by a semicolon (`name;occurredDate:desc`), and in
`GetSubjectSummariesAsync` `subject`, `count`, `lastOccurredDate`, `minValue` and `maxValue`. A column that is not there
is left out, and the default order applies when none is left.

### Copying the events to another system

A connector that copies the events to another system reads them in the order they were stored:
`GetEventsAfterAsync(sequence, take)` returns up to `take` events (1,000 at most) of every store whose `Sequence` is
greater, in `Sequence` order. It starts at 0, keeps the `Sequence` of the last event it handled, and reads on from
there; the numbers have gaps. The database numbers a row when it inserts it but shows it when the write commits, so a
page ends before the first event the database received less than five minutes ago, judged by the database's own clock
against `ReceivedDate`, which the database sets. No event is passed by as long as every write commits within two and a
half minutes of the start of its insert. A connector that stops between sending a page and saving its position sends
that page again, so the target keys the rows by `Source` and `EventId`. Rows older than a store's retention are gone,
whether a connector read them or not. A connector reads from the primary database: a readable secondary or a hot standby
that lags shows a row that much later, and the five minutes no longer cover the gap.

The same read in SQL, for a loader that keeps the last `Sequence` itself. It reads the page once, so the rows it returns
and the recent row it stops at come from the same read, and it uses the clock the service uses:

```sql
-- The next page after @last, on SQL Server.
-- PostgreSQL: "quoted" names, limit 1000 instead of top (1000), now() - interval '5 minutes'
-- MySQL: `quoted` names, limit 1000 instead of top (1000), utc_timestamp(6) - interval 5 minute
select * from (
    select *, min(case when [ReceivedDate] > dateadd(minute, -5, getutcdate()) then [Sequence] end) over () as [FirstRecent]
    from (select top (1000) * from [CustomerActivityEvent] where [Sequence] > @last order by [Sequence]) as [Page]
) as [Checked]
where [FirstRecent] is null or [Sequence] < [FirstRecent]
order by [Sequence];
```

A BI tool that loads by date instead filters its incremental refresh on `ReceivedDate`, not `OccurredDate`, and reloads
at least the last day on every refresh.

### Reports in SQL

```sql
-- Searches that found nothing, most repeated first
select top 20 [Subject] as term, count(*) as times, max([OccurredDate]) as last_seen
from [CustomerActivityEvent]
where [StoreId] = 'B2B-store' and [Name] = 'view_search_results' and [Value] = 0
  and [OccurredDate] > dateadd(day, -30, sysutcdatetime())
group by [Subject] order by times desc;

-- Orders by currency: a JSON property
select json_value([Properties], '$.currency') as currency, count(*) as orders
from [CustomerActivityEvent]
where [StoreId] = 'B2B-store' and [Name] = 'order_created'
group by json_value([Properties], '$.currency');
```

On PostgreSQL a property is `"Properties"->>'currency'`, and a nested one `"Properties"->'items'->0->>'item_id'`. On
MySQL they are `Properties->>'$.currency'` and `Properties->>'$.items[0].item_id'`.

## Extending

What an installation or another product module needs belongs in its own module, which declares a dependency on
`VirtoCommerce.CustomerActivity` in its `module.manifest`. Every extension point below is a DI registration in that
module's `Initialize`; this module is not changed. A module that depends on this one initializes after it, so its
registration of a service or a mapper is the one that is used.

### A module's own server events

Map the module's domain event and hand the result to `ICustomerActivityEventQueue`
(`VirtoCommerce.CustomerActivity.Core.Services`); `CustomerActivityEventHandlerBase<TEvent>`
(`VirtoCommerce.CustomerActivity.Data.Handlers`) is a domain event handler that does just that and lets no failure out.
`Enqueue` never blocks and never throws, so a request that saved a quote is not slowed or failed by it; a full queue
drops and logs. `ICustomerActivityEventService.SaveChangesAsync` stores the events at once, for a job that wants the
count.

An event needs a `StoreId`, `Source = server`, a `Name` that starts with a lower-case letter and goes on with lower-case
letters, digits and underscores (63 characters at most), and an `EventId` the module derives from the fact, so a domain
event handled twice is stored once: `quote_requested:<quote id>`, 128 characters at most (`EventIds.Compose` in
`VirtoCommerce.CustomerActivity.Data.Services` hashes an entity id too long for that). A server event that misses one of
these is logged as a warning and not stored. Set `UserId`, `MemberId` and `OrganizationId` from what was saved (a
`MemberId` left empty is filled in as for [an order](#who-an-order-or-payment-event-names)), and `OperatorUserId` from
the request's user with `GetOperatorUserId()` (`VirtoCommerce.CustomerActivity.Core.Extensions`), so a rep's action on a
customer's behalf is `impersonated` as the platform's own events are. Set `Subject` and `Value` if a report should group
by them. `Properties` and `Context` hold plain values: text, numbers, booleans, and lists or dictionaries of them.

The queue owns what it is given: build a new `CustomerActivityEvent` for every event and do not change it after
`Enqueue`. Saving sets its id, store, user and member, session kind, `ReceivedDate`, an `OccurredDate` too far from the
instance's own clock, subject and value, and cleans its properties, context, session id and anonymous id, all on another
thread, so one object enqueued twice is stored as one row.

Declare the names so they are refused from a browser; a declared name that is not a valid event name is logged as a
warning at startup:

```csharp
serviceCollection.Configure<CustomerActivityOptions>(options => options.ServerOnlyEventNames.Add("quote_requested"));
```

A store that lists `CustomerActivity.AllowedEvents` needs the module's names in its list.

### A rule on what is stored

Implement `ICustomerActivityEventAcceptanceFilter` and register it with
`serviceCollection.AddSingleton<ICustomerActivityEventAcceptanceFilter, MyFilter>()`. Every registered filter runs, in
registration order, on what the store's settings and the filters before it kept, for browser and server events alike. It
sees each event as it will be stored: session kind, subject and cleaned properties are final, and a property has the
type a reader gets back (a `string`, `long`, `double` or `bool` at the top level, a `JArray` or `JObject` below). It
returns the events to store, taken from those it was given. A filter that throws or returns null drops the events it was
given and is logged: a rule that could not answer has not agreed. `CustomerActivityEventService` is a singleton and also
runs outside any request, so a filter takes what it needs per call (a repository factory, a cache), not a scoped
service.

### What an order save, a sign-in or a registration records

Derive from `OrderEventMapper` or `UserEventMapper` (`VirtoCommerce.CustomerActivity.Data.Services`), override their
virtual members, and register the derived class: `serviceCollection.AddSingleton<OrderEventMapper,
MyOrderEventMapper>()`.

* `OrderEventMapper`: `IsCounted`, `IsFullyPaid`, `IsPaid`, `MapOrderEvents`, `MapCountedOrderEvents`,
  `MapPaymentEvents`, `BuildOrderEvent`, `BuildPaymentEvent`, `BuildStatusChangedEvent`, `GetActorUserId`, ... `Map`
  sets `OperatorUserId` and `actor_user_id` only where a `Build*` override left them empty. A changed `IsCounted` gives
  `order_withdrawn` and `order_restored` when its answer for an order changes.
* `UserEventMapper`: `IsStorefrontUser`, `BuildRegisteredEvent`, `BuildSignInEvent`, `GetSignInEventName`,
  `GetSignInEventId`, `IsReissueGrant`, ...

### Models and services

`CustomerActivityEvent`, `CustomerActivityEventEntity` and `CustomerActivityEventSearchResult` are created through
`AbstractTypeFactory`, so an extended type is used once it is registered there. `CustomerActivityEventService` and
`CustomerActivityEventSearchService` have virtual members as well, for a need the points above do not cover.

## Dependencies

| Module | Why |
|--------|-----|
| `VirtoCommerce.Customer` | Whether an order's customer is a member, and the member's accounts. Orders and Xapi already require it. |
| `VirtoCommerce.Orders` | The order change event and its payments. |
| `VirtoCommerce.Store` | Stores and their settings. |
| `VirtoCommerce.Xapi` | GraphQL infrastructure and the scoped schema. |

The retention job needs a background-job engine module (`VirtoCommerce.BackgroundJobs`); without one the module works
and nothing expires.

The module needs platform 3.1076.28 or later. It is built against EF Core 10.0.16, which the stable line ships from
3.1076.28 and the edge line from 3.1112.0. Edge builds 3.1077.0 to 3.1111.0 pass the manifest's version check but ship
EF Core 10.0.12 or 10.0.13, so the platform cannot load the module there.

## Tests

`tests/VirtoCommerce.CustomerActivity.Tests` holds unit tests (`Category=Unit`), run by `dotnet test` or `vc-build
Test`. Those that store events run on an in-memory SQLite database; each provider's model, migrations and generated SQL
are checked without a database.

## References

* [Virto Commerce Documentation](https://docs.virtocommerce.org)
* [Experience API (X-API)](https://github.com/VirtoCommerce/vc-module-x-api)
* [Virto Commerce Frontend](https://github.com/VirtoCommerce/vc-frontend)

## License

Copyright (c) Virto Solutions LTD. All rights reserved.

Licensed under the Virto Commerce Open Software License (the "License"); you may not use this file except in compliance with the License. You may obtain a copy of the License at

<https://virtocommerce.com/open-source-license>

Unless required by applicable law or agreed to in writing, software distributed under the License is distributed on an "AS IS" BASIS, WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
