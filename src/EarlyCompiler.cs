using System.Reflection;
using System.Runtime.CompilerServices;
using SnowLandscape.Scene;

namespace SnowLandscape;

/// <summary>
/// Compiles all code of the scene at the start. Otherwise that happens when a piece of code is used for the
/// first time. Cats do some things for the first time after half an hour, and that step would then take long.
/// </summary>
internal static class EarlyCompiler
{
    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;

    public static void Run()
    {
        var types = typeof(SnowScene).Assembly.GetTypes().Where(p => p.Namespace == typeof(SnowScene).Namespace && !p.ContainsGenericParameters);
        foreach (var method in types.SelectMany(p => p.GetMethods(All).Concat<MethodBase>(p.GetConstructors(All))))
        {
            if (!method.IsAbstract && !method.ContainsGenericParameters)
                RuntimeHelpers.PrepareMethod(method.MethodHandle);
        }
    }
}
