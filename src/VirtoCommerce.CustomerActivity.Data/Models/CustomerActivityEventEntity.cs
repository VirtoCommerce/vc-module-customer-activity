using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using Newtonsoft.Json;
using VirtoCommerce.CustomerActivity.Core.Models;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.Platform.Core.Domain;

namespace VirtoCommerce.CustomerActivity.Data.Models;

public class CustomerActivityEventEntity : Entity, IDataEntity<CustomerActivityEventEntity, CustomerActivityEvent>
{
    public long Sequence { get; set; }

    [Required]
    [StringLength(128)]
    public string EventId { get; set; }

    [Required]
    [StringLength(16)]
    public string Source { get; set; }

    [Required]
    [StringLength(64)]
    public string Name { get; set; }

    public int SchemaVersion { get; set; }

    public DateTime OccurredDate { get; set; }

    public DateTime ReceivedDate { get; set; }

    [Required]
    [StringLength(128)]
    public string StoreId { get; set; }

    [StringLength(128)]
    public string UserId { get; set; }

    [StringLength(128)]
    public string AnonymousId { get; set; }

    [StringLength(128)]
    public string MemberId { get; set; }

    [StringLength(128)]
    public string OrganizationId { get; set; }

    [StringLength(128)]
    public string OperatorUserId { get; set; }

    [StringLength(16)]
    public string SessionKind { get; set; }

    [StringLength(64)]
    public string SessionId { get; set; }

    [StringLength(512)]
    public string Subject { get; set; }

    public decimal? Value { get; set; }

    public string Properties { get; set; }

    public string Context { get; set; }

    public virtual CustomerActivityEvent ToModel(CustomerActivityEvent model)
    {
        ArgumentNullException.ThrowIfNull(model);

        model.Id = Id;
        model.Sequence = Sequence;
        model.EventId = EventId;
        model.Source = Source;
        model.Name = Name;
        model.SchemaVersion = SchemaVersion;
        model.OccurredDate = OccurredDate;
        model.ReceivedDate = ReceivedDate;
        model.StoreId = StoreId;
        model.UserId = UserId;
        model.AnonymousId = AnonymousId;
        model.MemberId = MemberId;
        model.OrganizationId = OrganizationId;
        model.OperatorUserId = OperatorUserId;
        model.SessionKind = SessionKind;
        model.SessionId = SessionId;
        model.Subject = Subject;
        model.Value = Value;
        model.Properties = Deserialize(Properties);
        model.Context = Deserialize(Context);

        return model;
    }

    public virtual CustomerActivityEventEntity FromModel(CustomerActivityEvent model, PrimaryKeyResolvingMap pkMap)
    {
        ArgumentNullException.ThrowIfNull(model);

        pkMap.AddPair(model, this);

        Id = model.Id;
        EventId = model.EventId;
        Source = model.Source;
        Name = model.Name;
        SchemaVersion = model.SchemaVersion;
        OccurredDate = model.OccurredDate;
        ReceivedDate = model.ReceivedDate;
        StoreId = model.StoreId;
        UserId = NullIfEmpty(model.UserId);
        AnonymousId = NullIfEmpty(model.AnonymousId);
        MemberId = NullIfEmpty(model.MemberId);
        OrganizationId = NullIfEmpty(model.OrganizationId);
        OperatorUserId = NullIfEmpty(model.OperatorUserId);
        SessionKind = model.SessionKind;
        SessionId = NullIfEmpty(model.SessionId);
        Subject = NullIfEmpty(model.Subject);
        Value = model.Value;
        Properties = Serialize(model.Properties);
        Context = Serialize(model.Context);

        return this;
    }

    public virtual void Patch(CustomerActivityEventEntity target)
    {
        // Rows are append-only: a stored event is never changed.
    }

    // A property that looks like a date is still the text that was sent.
    internal static readonly JsonSerializerSettings ReadSettings = new() { DateParseHandling = DateParseHandling.None };

    private static string NullIfEmpty(string value)
    {
        return string.IsNullOrEmpty(value) ? null : value;
    }

    private static string Serialize(IDictionary<string, object> values)
    {
        return values == null || values.Count == 0 ? null : JsonConvert.SerializeObject(values);
    }

    private static IDictionary<string, object> Deserialize(string json)
    {
        return string.IsNullOrEmpty(json)
            ? new Dictionary<string, object>()
            : JsonConvert.DeserializeObject<Dictionary<string, object>>(json, ReadSettings);
    }
}
