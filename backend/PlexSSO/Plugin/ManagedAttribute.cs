using System;

namespace PlexSSO.Plugin;

/// <summary>
/// Marks a plugin config property that only the plugin itself changes. Updates from the admin panel never do, whether they
/// include it or not.
/// </summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class ManagedAttribute : Attribute;
