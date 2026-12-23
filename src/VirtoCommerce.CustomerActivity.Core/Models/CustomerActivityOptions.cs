using System;
using System.Collections.Generic;

namespace VirtoCommerce.CustomerActivity.Core.Models;

/// <summary>What another module declares with <c>services.Configure&lt;CustomerActivityOptions&gt;(...)</c> in its <c>Initialize</c>.</summary>
public class CustomerActivityOptions
{
    /// <summary>Names of the module's own server events, refused from a browser like <see cref="ModuleConstants.EventNames.ServerOnly"/>.</summary>
    public ISet<string> ServerOnlyEventNames { get; } = new HashSet<string>(StringComparer.Ordinal);
}
