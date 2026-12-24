using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;

namespace PalaceMod.Builder.Logic
{
    /// <summary>Patch targets for a virtual game method: a patch on the base doesn't run for an override that doesn't
    /// call it (many of the DLC's weapons, towers and projectiles don't).</summary>
    internal static class GameOverrides
    {
        /// <summary>The method as <paramref name="type"/> and every game subclass declare it. An override that calls the
        /// base goes through a patch once per level.</summary>
        public static IEnumerable<MethodBase> Of(Type type, string method) =>
            AccessTools.GetTypesFromAssembly(type.Assembly)
                .Where(t => t != null && type.IsAssignableFrom(t) && !t.IsGenericTypeDefinition)
                .SelectMany(t => t.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                .Where(m => m.Name == method && !m.IsAbstract && (m.DeclaringType == type || m.GetBaseDefinition().DeclaringType != m.DeclaringType));
    }
}
