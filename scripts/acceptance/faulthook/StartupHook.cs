// T17 (R7.5) fault injection, harness side. Loaded into the test Jellyfin only, through
// DOTNET_STARTUP_HOOKS. AF_FAULT_FEATURES names the mirrored features to break (';'-separated,
// the names FeatureGuard uses). When the plugin assembly loads, the methods that do each feature's
// work are patched to throw, as a server interface that changed would make them throw. The plugin
// itself has no switch for this (T22). What was patched is written to AF_FAULT_REPORT.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using HarmonyLib;

#pragma warning disable CA1050 // a startup hook must be a type named StartupHook outside any namespace
public static class StartupHook
#pragma warning restore CA1050
{
    private static readonly string HookDirectory = Path.GetDirectoryName(typeof(StartupHook).Assembly.Location)!;

    public static void Initialize()
    {
        var wanted = (Environment.GetEnvironmentVariable("AF_FAULT_FEATURES") ?? string.Empty)
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (wanted.Length == 0)
        {
            return;
        }

        AssemblyLoadContext.Default.Resolving += (context, name) =>
        {
            var candidate = Path.Combine(HookDirectory, name.Name + ".dll");
            return File.Exists(candidate) ? context.LoadFromAssemblyPath(candidate) : null;
        };
        AppDomain.CurrentDomain.AssemblyLoad += (_, args) =>
        {
            if (args.LoadedAssembly.GetName().Name == "Jellyfin.Plugin.ArchiveFolders")
            {
                Patcher.Apply(args.LoadedAssembly, wanted);
            }
        };
    }
}

internal static class Patcher
{
    // Feature -> (type, method or "<Enclosing>b__" lambda prefix). Every method listed runs only
    // inside that feature's FeatureGuard call, so the exception is the guard's to catch.
    private static readonly Dictionary<string, (string Type, string Method)[]> Targets = new()
    {
        ["Embedded images and screen grabs"] = [("Features.ArchiveImages", "ScreenGrabCore"), ("Features.ArchiveImages", "EmbeddedCore"), ("Features.ArchiveImages", "AudioCoverCore")],
        ["Local artwork"] = [("Features.ArchiveLocalImages", "Find")],
        ["Audio tags"] = [("Features.AudioTagsProvider", "Apply")],
        ["Episode numbers"] = [("Features.EpisodeNumbersProvider", "Fill")],
        ["NFO metadata"] = [("Features.ArchiveNfo", "ApplyInternal")],
        ["External subtitles and audio"] = [("Features.MediaInfoProvider", "FirstFrameDetails"), ("Features.MediaInfoProvider", "External")],
        ["Trickplay"] = [("Features.ArchiveTrickplay", "RefreshInternal")],
        ["Music artist and album folders"] = [("Library.ArchiveResolver", "<MusicFolder>b__")],
        ["Memory return after bursts"] = [("Features.MemoryReturn", "MallocTrim")],
    };

    public static void Apply(Assembly plugin, string[] wanted)
    {
        var report = new List<string>();
        var harmony = new Harmony("archivefolders.t17.faults");
        var prefix = new HarmonyMethod(typeof(Patcher).GetMethod(nameof(Fail), BindingFlags.NonPublic | BindingFlags.Static));
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        foreach (var feature in wanted)
        {
            if (!Targets.TryGetValue(feature, out var targets))
            {
                report.Add($"{feature}\tUNKNOWN FEATURE");
                continue;
            }

            foreach (var (typeName, method) in targets)
            {
                var type = plugin.GetType("Jellyfin.Plugin.ArchiveFolders." + typeName, throwOnError: true)!;
                IEnumerable<MethodInfo> methods = method.EndsWith("b__", StringComparison.Ordinal)
                    ? type.GetNestedTypes(BindingFlags.NonPublic).Prepend(type).SelectMany(t => t.GetMethods(all)).Where(m => m.Name.StartsWith(method, StringComparison.Ordinal))
                    : type.GetMethods(all).Where(m => m.Name == method);
                foreach (var m in methods.ToList())
                {
                    var target = m.IsGenericMethodDefinition ? m.MakeGenericMethod(Instantiation(m)) : m;
                    try
                    {
                        harmony.Patch(target, prefix: prefix);
                        report.Add($"{feature}\t{type.Name}.{target.Name}\tpatched");
                    }
                    catch (Exception ex)
                    {
                        report.Add($"{feature}\t{type.Name}.{target.Name}\tFAILED {ex.GetType().Name}: {ex.Message}");
                    }
                }
            }
        }

        var path = Environment.GetEnvironmentVariable("AF_FAULT_REPORT");
        if (!string.IsNullOrEmpty(path))
        {
            File.WriteAllLines(path, report);
        }
    }

    // A reference type that meets the constraints (BaseItem, new()): every reference-type
    // instantiation shares this code, so patching one breaks them all.
    private static Type[] Instantiation(MethodInfo m)
        => m.GetGenericArguments().Select(_ => Type.GetType("MediaBrowser.Controller.Entities.Movies.Movie, MediaBrowser.Controller", throwOnError: true)!).ToArray();

    private static bool Fail() => throw new MissingMethodException("injected by the T17 harness: the server interface this feature relies on is gone");
}
