using System.Linq;
using VirtoCommerce.CustomerActivity.Core;
using VirtoCommerce.Platform.Core.Settings;
using VirtoCommerce.Platform.Data.Validators;
using Xunit;

namespace VirtoCommerce.CustomerActivity.Tests;

[Trait("Category", "Unit")]
public class ModuleSettingsTests
{
    [Fact]
    public void PublicSettings_AreTheStoresOwn_AndOnlyWhatTheStorefrontNeeds()
    {
        var publicNames = ModuleConstants.Settings.AllSettings.Where(x => x.IsPublic).Select(x => x.Name).ToList();

        Assert.Equal(["CustomerActivity.Enabled", "CustomerActivity.CollectAnonymous", "CustomerActivity.SessionTimeoutMinutes"], publicNames);
        Assert.Equal(publicNames, ModuleConstants.Settings.StoreLevelSettings.Where(x => x.IsPublic).Select(x => x.Name));
    }

    [Fact]
    public void SessionTimeout_IsThirtyMinutes_AndThePlatformTakesZeroForNone()
    {
        var setting = ModuleConstants.Settings.General.SessionTimeoutMinutes;

        var validation = new ObjectSettingEntryValidator().Validate(new ObjectSettingEntry(setting) { Value = 0 });

        Assert.Equal(30, setting.DefaultValue);
        Assert.True(validation.IsValid);
    }
}
