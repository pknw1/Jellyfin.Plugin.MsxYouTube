
using System;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json.Nodes;

using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Querying;

namespace Jellyfin.Plugin.MsxYouTube.HomeSections;

public static class YouTubeHomeSection
{
    private const string SectionId =
        "b18e5f67-9e83-4f20-a2d1-7c85f5c2a911";

    private const string SectionName = "YouTube";

    private const string SectionRoute =
        "/msx/youtube/webui";

    public static bool Register()
    {
        try
        {
            var assembly = AssemblyLoadContext.All
                .SelectMany(context => context.Assemblies)
                .FirstOrDefault(assembly =>
                    assembly.GetName().Name ==
                    "Jellyfin.Plugin.HomeScreenSections");

            if (assembly == null)
                return false;

            var interfaceType = assembly.GetType(
                "Jellyfin.Plugin.HomeScreenSections.PluginInterface");

            if (interfaceType == null)
                return false;

            var method = interfaceType.GetMethod(
                "RegisterSection",
                BindingFlags.Public | BindingFlags.Static);

            if (method == null)
                return false;

            var payload = new JsonObject
            {
                ["id"] = SectionId,
                ["displayText"] = SectionName,
                ["limit"] = 1,
                ["route"] = SectionRoute,
                ["additionalData"] = "",
                ["resultsAssembly"] =
                    typeof(YouTubeHomeSection).Assembly.GetName().Name,
                ["resultsClass"] =
                    typeof(YouTubeHomeSection).FullName,
                ["resultsMethod"] = nameof(GetResults)
            };

            // This is a placeholder until the target plugin's
            // actual registration API is verified.
            var parameterType = method.GetParameters()[0].ParameterType;

            if (parameterType.FullName !=
                "Newtonsoft.Json.Linq.JObject")
            {
                return false;
            }

            var jsonAssembly = parameterType.Assembly;

            var jobject = jsonAssembly.GetType(
                "Newtonsoft.Json.Linq.JObject");

            if (jobject == null)
                return false;

            var parse = jobject.GetMethod(
                "Parse",
                new[] { typeof(string) });

            if (parse == null)
                return false;

            var json = payload.ToJsonString();

            var argument = parse.Invoke(null, new object[] { json });

            var result = method.Invoke(null, new[] { argument });

            return result is not bool registered || registered;
        }
        catch (Exception ex)
        {
            Console.WriteLine(
                $"[MSX YouTube] Registration failed: {ex}");
            return false;
        }
    }

    public static QueryResult<BaseItemDto> GetResults()
    {
        return new QueryResult<BaseItemDto>
        {
            Items = Array.Empty<BaseItemDto>(),
            TotalRecordCount = 0
        };
    }
}
