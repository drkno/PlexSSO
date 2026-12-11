using System;

namespace PlexSSO.Plugin
{
    /// <summary>
    /// Marks a config property as a secret (API key, password, signing key, ...). The admin panel never sends its
    /// value to the browser, whatever the property is called or whatever type it has.
    /// </summary>
    [AttributeUsage(AttributeTargets.Property)]
    public sealed class SecretAttribute : Attribute
    {
    }
}
