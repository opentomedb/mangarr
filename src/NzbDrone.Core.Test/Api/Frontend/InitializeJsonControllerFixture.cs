using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using NzbDrone.Core.Analytics;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.Test.Framework;
using Readarr.Http.Frontend;

namespace NzbDrone.Core.Test.Api.Frontend
{
    // 2026-11-29: the frontend parses /initialize.json with JSON.parse on every page load. The values in it are
    // admin-set (instance name, URL base, theme, branch), and a quote or backslash in one of them used to break
    // the whole UI until config.xml was edited by hand, because the document was built by string interpolation.
    [TestFixture]
    public class InitializeJsonControllerFixture : CoreTest<InitializeJsonController>
    {
        private JObject Document()
        {
            Mocker.GetMock<IAnalyticsService>().Setup(s => s.IsEnabled).Returns(false);

            var result = Subject.Index().Should().BeOfType<ContentResult>().Subject;

            result.ContentType.Should().Be("application/json");

            return JObject.Parse(result.Content);
        }

        private void GivenConfig(string instanceName, string urlBase = "", string theme = "auto", string branch = "main")
        {
            var config = Mocker.GetMock<IConfigFileProvider>();

            config.Setup(c => c.ApiKey).Returns("0123456789abcdef0123456789abcdef");
            config.Setup(c => c.UrlBase).Returns(urlBase);
            config.Setup(c => c.InstanceName).Returns(instanceName);
            config.Setup(c => c.Theme).Returns(theme);
            config.Setup(c => c.Branch).Returns(branch);

            // the controller reads the two static fields from the provider in its constructor
            Mocker.SetConstant<IConfigFileProvider>(config.Object);
        }

        [Test]
        public void an_instance_name_with_a_quote_and_a_backslash_still_parses()
        {
            GivenConfig("Mangarr \"home\" \\ east");

            var doc = Document();

            doc["instanceName"].Value<string>().Should().Be("Mangarr \"home\" \\ east");
            doc["apiRoot"].Value<string>().Should().Be("/api/v1");
            doc["theme"].Value<string>().Should().Be("auto");
            doc["branch"].Value<string>().Should().Be("main");
            doc["analytics"].Value<bool>().Should().BeFalse();
            doc["isProduction"].Value<bool>().Should().BeFalse();
        }

        [Test]
        public void a_url_base_is_prefixed_to_the_api_root()
        {
            GivenConfig("Mangarr", urlBase: "/manga");

            var doc = Document();

            doc["apiRoot"].Value<string>().Should().Be("/manga/api/v1");
            doc["urlBase"].Value<string>().Should().Be("/manga");
        }
    }
}
