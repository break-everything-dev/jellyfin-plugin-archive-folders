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
        // The plugin's own dependencies load after it: targets whose signatures need them are
        // tried again on every later load until each is patched.
        AppDomain.CurrentDomain.AssemblyLoad += (_, args) => Patcher.OnLoad(args.LoadedAssembly, wanted);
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
        ["Memory return after bursts"] = [("Features.MemoryReturn", "calls:MallocTrim")],
    };

    private static readonly object Gate = new();
    private static readonly Dictionary<string, string> Report = new();
    private static Assembly? _plugin;
    private static Harmony? _harmony;

    [ThreadStatic]
    private static bool _busy;

    public static void OnLoad(Assembly loaded, string[] wanted)
    {
        // Patching itself loads assemblies, which raises this event again on the same thread.
        if (_busy)
        {
            return;
        }

        lock (Gate)
        {
            _busy = true;
            try
            {
                OnLoadCore(loaded, wanted);
            }
            finally
            {
                _busy = false;
            }
        }
    }

    private static void OnLoadCore(Assembly loaded, string[] wanted)
    {
        {
            if (loaded.GetName().Name == "Jellyfin.Plugin.ArchiveFolders")
            {
                _plugin = loaded;
                _harmony = new Harmony("archivefolders.t17.faults");
            }

            if (_plugin is null || _harmony is null || (Report.Count > 0 && Report.Values.All(v => v == "patched")))
            {
                return;
            }

            Apply(_plugin, _harmony, wanted);
        }
    }

    private static void Apply(Assembly plugin, Harmony harmony, string[] wanted)
    {
        var prefix = new HarmonyMethod(typeof(Patcher).GetMethod(nameof(Fail), BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new InvalidOperationException("prefix not found"));
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        foreach (var feature in wanted)
        {
            if (!Targets.TryGetValue(feature, out var targets))
            {
                Report[feature] = "UNKNOWN FEATURE";
                continue;
            }

            foreach (var (typeName, method) in targets)
            {
                var type = plugin.GetType("Jellyfin.Plugin.ArchiveFolders." + typeName, throwOnError: true)!;
                var nested = type.GetNestedTypes(BindingFlags.NonPublic).Prepend(type).SelectMany(t => t.GetMethods(all));
                IEnumerable<MethodInfo> methods = method.StartsWith("calls:", StringComparison.Ordinal)
                    ? nested.Where(m => m.Name.Contains("b__", StringComparison.Ordinal) && Calls(m, method["calls:".Length..]))
                    : method.EndsWith("b__", StringComparison.Ordinal)
                        ? nested.Where(m => m.Name.StartsWith(method, StringComparison.Ordinal))
                        : type.GetMethods(all).Where(m => m.Name == method);
                foreach (var m in methods.ToList())
                {
                    var key = $"{feature}\t{type.Name}.{m.Name}";
                    if (Report.TryGetValue(key, out var done) && done == "patched")
                    {
                        continue;
                    }

                    try
                    {
                        harmony.Patch(m.IsGenericMethodDefinition ? m.MakeGenericMethod(Instantiation(m)) : m, prefix: prefix);
                        Report[key] = "patched";
                    }
                    catch (Exception ex)
                    {
                        Report[key] = $"FAILED {ex.GetType().Name}: {ex.Message}";
                    }
                }
            }
        }

        var path = Environment.GetEnvironmentVariable("AF_FAULT_REPORT");
        if (!string.IsNullOrEmpty(path))
        {
            File.WriteAllLines(path, Report.Select(r => $"{r.Key}\t{r.Value}"));
        }
    }

    /// <summary>Whether a method's IL calls a method of the given name (call/callvirt tokens).</summary>
    private static bool Calls(MethodInfo m, string name)
    {
        var il = m.GetMethodBody()?.GetILAsByteArray();
        if (il is null)
        {
            return false;
        }

        for (var i = 0; i + 4 < il.Length; i++)
        {
            if (il[i] is 0x28 or 0x6F)
            {
                try
                {
                    if (m.Module.ResolveMethod(BitConverter.ToInt32(il, i + 1))?.Name == name)
                    {
                        return true;
                    }
                }
                catch (ArgumentException)
                {
                }
            }
        }

        return false;
    }

    // A reference type that meets the constraints (BaseItem, new()): every reference-type
    // instantiation shares this code, so patching one breaks them all.
    private static Type[] Instantiation(MethodInfo m)
        => m.GetGenericArguments().Select(_ => Type.GetType("MediaBrowser.Controller.Entities.Movies.Movie, MediaBrowser.Controller", throwOnError: true)!).ToArray();

    private static bool Fail() => throw new MissingMethodException("injected by the T17 harness: the server interface this feature relies on is gone");
}
