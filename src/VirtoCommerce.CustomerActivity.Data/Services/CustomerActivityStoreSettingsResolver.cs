using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using VirtoCommerce.CustomerActivity.Core;
using VirtoCommerce.CustomerActivity.Core.Models;
using VirtoCommerce.CustomerActivity.Core.Services;
using VirtoCommerce.Platform.Core.Settings;
using VirtoCommerce.StoreModule.Core.Services;

namespace VirtoCommerce.CustomerActivity.Data.Services;

public class CustomerActivityStoreSettingsResolver : ICustomerActivityStoreSettingsResolver
{
    private readonly IStoreService _storeService;

    public CustomerActivityStoreSettingsResolver(IStoreService storeService)
    {
        _storeService = storeService;
    }

    // Not cached here: the store service caches stores and drops them on an edit.
    public virtual async Task<CustomerActivityStoreSettings> ResolveAsync(string storeId)
    {
        var result = new CustomerActivityStoreSettings();

        if (string.IsNullOrEmpty(storeId))
        {
            return result;
        }

        var store = (await _storeService.GetAsync(new[] { storeId }, responseGroup: null, clone: false)).FirstOrDefault();
        var settings = store?.Settings;

        if (settings == null)
        {
            return result;
        }

        result.StoreId = store.Id;
        result.IsEnabled = settings.GetValue<bool>(ModuleConstants.Settings.General.Enabled);
        result.CollectAnonymous = settings.GetValue<bool>(ModuleConstants.Settings.General.CollectAnonymous);

        var retentionDays = settings.GetValue<int>(ModuleConstants.Settings.General.RetentionDays);
        result.RetentionDays = retentionDays > 0 ? retentionDays : ModuleConstants.Settings.DefaultRetentionDays;

        result.AllowedEvents = new HashSet<string>(GetList(settings, ModuleConstants.Settings.General.AllowedEvents));

        result.ExcludedEmailDomains = new HashSet<string>(
            GetList(settings, ModuleConstants.Settings.General.ExcludedEmailDomains).Select(x => x.TrimStart('@')).Where(x => x.Length > 0),
            StringComparer.OrdinalIgnoreCase);

        result.InternalOrganizationIds = new HashSet<string>(
            GetList(settings, ModuleConstants.Settings.General.InternalOrganizationIds),
            StringComparer.OrdinalIgnoreCase);

        return result;
    }

    private static string[] GetList(IEnumerable<ObjectSettingEntry> settings, SettingDescriptor descriptor)
    {
        return (settings.GetValue<string>(descriptor) ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }
}
