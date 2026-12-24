using System;
using Jellyfin.Plugin.ArchiveFolders.Archives;
using Xunit;

namespace Jellyfin.Plugin.ArchiveFolders.Tests;

/// <summary>
/// Item paths of Basic mode reach the server's ffmpeg and ffprobe command lines between double
/// quotes, so no name may bring a character that ends the quoted text (or a URL).
/// </summary>
public sealed class VirtualPathsTests
{
    private const string Token = "0123456789abcdef0123456789abcdef";
    private static readonly VirtualPaths Paths = new(50000, Token);

    /// <summary>Names that would break out of a quoted argument, look like options, or break a URL.</summary>
    public static TheoryData<string> Names => new()
    {
        "Plain Name (2001).mkv",
        "Say \"Hi\" (2001).mkv",
        "x\" -y out.mkv \"y",
        "x\" -o out.txt -user_agent \"y.mkv",
        "-i.mkv",
        "Tail\\",
        "Tail\\\"",
        "Back\\slash\\\\twice.mkv",
        "Line\nBreak\r\tTab\u001b\u007f.mkv",
        "100% Real #1 What?.mkv",
        "%22 %5C %0A %25 %2522 %.mkv",
        "%",
        "%2",
        "Фильм 映画 🎬.mkv",
    };

    [Theory]
    [MemberData(nameof(Names))]
    public void Escape_LeavesNothingUnsafe_AndIsReversible(string name)
    {
        var segment = VirtualPaths.EscapeSegment(name);
        Assert.DoesNotContain(segment, c => c is '"' or '\\' or '#' or '?' || char.IsControl(c));
        Assert.Equal(name, VirtualPaths.UnescapeSegment(segment));
        Assert.Equal(name, Uri.UnescapeDataString(segment));
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void ItemPath_IsOneQuotedArgument_AndResolves(string name)
    {
        var path = VirtualPaths.Child(Paths.Root("/media/Movies/" + name + ".zip", name), name);
        Assert.True(VirtualPaths.IsWellFormed(path));

        // As the server builds it for a path that is not a file: "\"{0}\"" with no escaping.
        Assert.Equal(["-i", path, "-end"], Split($"-i \"{path}\" -end"));

        var fromItem = Paths.Parse(path);
        Assert.Equal("/media/Movies/" + name + ".zip", fromItem!.Value.ArchivePath);
        Assert.Equal([name, name], fromItem.Value.Names);

        // As the listener receives it, whether or not the client encoded the remaining characters.
        var target = new Uri(path).PathAndQuery;
        Assert.Equal([name, name], Paths.Parse(target, fromRequest: true)!.Value.Names);
        Assert.Equal([name, name], Paths.Parse(path[path.IndexOf(Paths.Marker, StringComparison.Ordinal)..], fromRequest: true)!.Value.Names);
    }

    [Theory]
    [InlineData("Say \"Hi\"", false)]
    [InlineData("Tail\\", false)]
    [InlineData("Line\nBreak", false)]
    [InlineData("Say %22Hi%22", true)]
    [InlineData("Plain", true)]
    public void PathsOfOlderVersions_AreRecognised(string segment, bool wellFormed)
        => Assert.Equal(wellFormed, VirtualPaths.IsWellFormed(Paths.Prefix + VirtualPaths.Key("/media/a.zip") + "/a/" + segment));

    [Theory]
    [InlineData("100% Real (2006)", "100%25 Real (2006)", "100% Real (2006)")]
    [InlineData("100% Real (2006)", "100%25 Real", "100% Real")]
    [InlineData("100% Real (2006)", "100% Real (2006)", null)]
    [InlineData("It's %22 Literal", "It's %2522 Literal", "It's %22 Literal")]
    [InlineData("It's %22 Literal", "It's %22 Literal", null)]
    [InlineData("Film", "Named %25 elsewhere", null)]
    [InlineData("Film", "Film", null)]
    public void Names_TakenFromThePath_BecomeReal(string entry, string given, string? expected)
        => Assert.Equal(expected, ItemNames.Real(VirtualPaths.Child(Paths.Root("/media/a.zip", entry), entry + ".mkv"), given));

    /// <summary>Splits a command line by the rules .NET applies to ProcessStartInfo.Arguments on Unix.</summary>
    private static string[] Split(string arguments)
    {
        var results = new System.Collections.Generic.List<string>();
        for (var i = 0; i < arguments.Length; i++)
        {
            while (i < arguments.Length && (arguments[i] == ' ' || arguments[i] == '\t'))
            {
                i++;
            }

            if (i == arguments.Length)
            {
                break;
            }

            var current = new System.Text.StringBuilder();
            var quoted = false;
            while (i < arguments.Length)
            {
                var backslashes = 0;
                while (i < arguments.Length && arguments[i] == '\\')
                {
                    i++;
                    backslashes++;
                }

                if (backslashes > 0)
                {
                    if (i >= arguments.Length || arguments[i] != '"')
                    {
                        current.Append('\\', backslashes);
                    }
                    else
                    {
                        current.Append('\\', backslashes / 2);
                        if (backslashes % 2 != 0)
                        {
                            current.Append('"');
                            i++;
                        }
                    }

                    continue;
                }

                var c = arguments[i];
                if (c == '"')
                {
                    quoted = !quoted;
                    i++;
                    continue;
                }

                if ((c == ' ' || c == '\t') && !quoted)
                {
                    break;
                }

                current.Append(c);
                i++;
            }

            results.Add(current.ToString());
        }

        return results.ToArray();
    }
}
