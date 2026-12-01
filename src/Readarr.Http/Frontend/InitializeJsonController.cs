using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NzbDrone.Common;
using NzbDrone.Common.EnvironmentInfo;
using NzbDrone.Common.Serializer;
using NzbDrone.Core.Analytics;
using NzbDrone.Core.Configuration;

namespace Readarr.Http.Frontend
{
    [Authorize(Policy = "UI")]
    [ApiController]
    [ApiExplorerSettings(IgnoreApi = true)]
    public class InitializeJsonController : Controller
    {
        private readonly IConfigFileProvider _configFileProvider;
        private readonly IAnalyticsService _analyticsService;

        private static string _apiKey;
        private static string _urlBase;
        private string _generatedContent;

        public InitializeJsonController(IConfigFileProvider configFileProvider,
                                      IAnalyticsService analyticsService)
        {
            _configFileProvider = configFileProvider;
            _analyticsService = analyticsService;

            _apiKey = configFileProvider.ApiKey;
            _urlBase = configFileProvider.UrlBase;
        }

        [HttpGet("/initialize.json")]
        public IActionResult Index()
        {
            return Content(GetContent(), "application/json");
        }

        private string GetContent()
        {
            if (RuntimeInfo.IsProduction && _generatedContent != null)
            {
                return _generatedContent;
            }

            // Serialised, not interpolated (2026-11-29): the frontend parses this document on every page load, and the
            // instance name, URL base, theme and branch are admin-set text. A quote in the instance name used to
            // produce invalid JSON and a blank UI until config.xml was edited by hand.
            var document = new
            {
                ApiRoot = _urlBase + "/api/v1",
                ApiKey = _apiKey,
                Release = BuildInfo.Release,
                Version = BuildInfo.Version.ToString(),
                InstanceName = _configFileProvider.InstanceName,
                Theme = _configFileProvider.Theme,
                Branch = _configFileProvider.Branch.ToLower(),
                Analytics = _analyticsService.IsEnabled,
                UserHash = HashUtil.AnonymousToken(),
                UrlBase = _urlBase,
                IsProduction = RuntimeInfo.IsProduction
            };

            _generatedContent = document.ToJson();

            return _generatedContent;
        }
    }
}
