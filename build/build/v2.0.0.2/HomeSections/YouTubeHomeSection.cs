
using System;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using Jellyfin.Data.Dto;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Querying;
using Newtonsoft.Json.Linq;

namespace Jellyfin.Plugin.MsxYouTube.HomeSections
{
    public static class YouTubeHomeSection
    {
        private const string SectionId =
            "b18e5f67-9e83-4f20-a2d1-7c85f5c2a911";

        private const string SectionName = "YouTube";

        private const string SectionRoute =
            "/msx/youtube/webui";

        /// <summary>
        /// Register the YouTube section with Home Screen Sections.
        /// </summary>
        public static bool Register()
        {
            try
            {
                Assembly? hssAssembly =
                    AssemblyLoadContext.All
                        .SelectMany(x => x.Assemblies)
                        .FirstOrDefault(x =>
                            x.GetName().Name ==
                            "Jellyfin.Plugin.HomeScreenSections");

                if (hssAssembly == null)
                {
                    return false;
                }

                Type? interfaceType = hssAssembly.GetType(
                    "Jellyfin.Plugin.HomeScreenSections.PluginInterface");

                if (interfaceType == null)
                {
                    return false;
                }

                MethodInfo? registerMethod = interfaceType.GetMethod(
                    "RegisterSection",
                    BindingFlags.Public | BindingFlags.Static);

                if (registerMethod == null)
                {
                    return false;
                }

                JObject payload = new JObject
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

                object? result = registerMethod.Invoke(
                    null,
                    new object?[] { payload });

                return result is bool registered
                    ? registered
                    : true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Results handler required by Home Screen Sections.
        /// </summary>
        public static QueryResult<BaseItemDto> GetResults()
        {
            return new QueryResult<BaseItemDto>
            {
                Items = Array.Empty<BaseItemDto>(),
                TotalRecordCount = 0
            };
        }
    }
}
