using System;
using System.Collections.Generic;
using HarmonyLib;

namespace Farvane.BuildTools;

/// <summary>
/// Field lookups that survive game updates. A field that a new SE2 build renamed or removed does not stop the
/// plugin loading (a throwing static initializer would): the lookup logs once and returns an accessor that throws
/// <see cref="InvalidOperationException"/>, which the UI shows as "unavailable in this game build" for that feature only.
/// </summary>
internal static class Reflect
{
    private static readonly HashSet<string> MissingFields = new(StringComparer.Ordinal);

    internal static AccessTools.FieldRef<T, F> FieldRef<T, F>(string name) where T : class
    {
        try
        {
            return AccessTools.FieldRefAccess<T, F>(name);
        }
        catch (Exception error)
        {
            var key = typeof(T).Name + "." + name;
            lock (MissingFields) MissingFields.Add(key);
            Diag.Info("Field " + key + " not found in this game build (" + error.GetType().Name + "); the feature that uses it is off.");
            return new Missing<T, F>(key).Get;
        }
    }

    /// <summary>True when <see cref="FieldRef{T,F}"/> could not find <paramref name="name"/> on <typeparamref name="T"/>.</summary>
    internal static bool IsMissing<T>(string name)
    {
        lock (MissingFields) return MissingFields.Contains(typeof(T).Name + "." + name);
    }

    private sealed class Missing<T, F> where T : class
    {
        private readonly string _key;
        internal Missing(string key) => _key = key;

        internal ref F Get(T instance) =>
            throw new InvalidOperationException("Unavailable in this game build (" + _key + " changed). Check for a Build Tools update");
    }
}
