using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using NUnit.Framework;
using NzbDrone.Common.Http;
using NzbDrone.Core.Books;
using NzbDrone.Core.Indexers;
using NzbDrone.Core.Indexers.Newznab;
using NzbDrone.Core.IndexerSearch.Definitions;
using NzbDrone.Core.Test.Framework;

namespace NzbDrone.Core.Test.IndexerTests.NewznabTests
{
    // A tier stops the search only when it found something (2026-12-01, the searching-fluke round's root): tiers are
    // fallbacks, and a tier whose every hit names ANOTHER volume found nothing -- one unrelated Vol. 7 hit for a Vol. 11
    // audio search kept the next tiers from ever running. A hit naming the wanted volume, or naming no volume at all (a
    // batch, a one-shot), still ends the search where it did.
    [TestFixture]
    public class NewznabTierStopFixture : CoreTest<Newznab>
    {
        private readonly List<string> _queries = new List<string>();
        private readonly Dictionary<string, string[]> _answers = new Dictionary<string, string[]>();

        [SetUp]
        public void Setup()
        {
            // Search spellings (2026-12-04): fixture state is shared across tests, so reset it.
            _queries.Clear();
            _answers.Clear();

            Subject.Definition = new IndexerDefinition
            {
                Id = 5,
                Name = "Newznab",
                Settings = new NewznabSettings { BaseUrl = "http://indexer.local/", Categories = new[] { 7030 } }
            };

            Mocker.GetMock<INewznabCapabilitiesProvider>()
                .Setup(v => v.GetCapabilities(It.IsAny<NewznabSettings>()))
                .Returns(new NewznabCapabilities { SupportedSearchParameters = new[] { "q" } });

            Mocker.GetMock<IHttpClient>()
                .Setup(o => o.ExecuteAsync(It.Is<HttpRequest>(v => v.Method == HttpMethod.Get)))
                .Returns<HttpRequest>(r =>
                {
                    var q = System.Web.HttpUtility.ParseQueryString(r.Url.Query)["q"];
                    _queries.Add(q);
                    return Task.FromResult(new HttpResponse(r, new HttpHeader(), Feed(_answers.TryGetValue(q ?? string.Empty, out var t) ? t : new string[0])));
                });
        }

        private static string Feed(string[] titles)
        {
            var items = string.Join("\n", titles.Select((t, i) => $@"<item><title>{t}</title><guid isPermaLink=""true"">http://indexer.local/details/{i}{t.Length}</guid>
<link>http://indexer.local/get/{i}{t.Length}</link><pubDate>Fri, 26 May 2017 05:54:51 +0000</pubDate>
<enclosure url=""http://indexer.local/get/{i}{t.Length}"" length=""50000000"" type=""application/x-nzb"" />
<newznab:attr name=""category"" value=""7030"" /><newznab:attr name=""size"" value=""50000000"" /></item>"));

            return $@"<?xml version=""1.0"" encoding=""utf-8""?><rss version=""2.0"" xmlns:newznab=""http://www.newznab.com/DTD/2010/feeds/attributes/""><channel>
<title>t</title>{items}</channel></rss>";
        }

        private static BookSearchCriteria Volume5()
        {
            return new BookSearchCriteria { Author = new Author { Name = "Starlight Courier" }, BookTitle = "Starlight Courier Vol. 5", VolumeNumber = 5, MediaType = MediaType.Archive };
        }

        [Test]
        public async Task a_tier_whose_every_hit_names_another_volume_does_not_end_the_search()
        {
            _answers["Starlight Courier v05"] = new[] { "Starlight Courier v07 (2024) (Digital)" };
            _answers["Starlight Courier 05"] = new[] { "Starlight Courier 05 (2024) (Digital)" };

            var releases = await Subject.Fetch(Volume5());

            _queries.Should().Contain("Starlight Courier 05");
            releases.Select(r => r.Title).Should().Contain("Starlight Courier 05 (2024) (Digital)");
        }

        [Test]
        public async Task a_hit_naming_the_wanted_volume_ends_the_search()
        {
            _answers["Starlight Courier v05"] = new[] { "Starlight Courier v05 (2024) (Digital)", "Starlight Courier v07 (2024) (Digital)" };

            await Subject.Fetch(Volume5());

            _queries.Should().NotContain("Starlight Courier 05");
        }

        [Test]
        public async Task a_hit_naming_a_range_that_holds_the_volume_ends_the_search()
        {
            _answers["Starlight Courier v05"] = new[] { "Starlight Courier v01-08 (2024) (Digital)" };

            await Subject.Fetch(Volume5());

            _queries.Should().NotContain("Starlight Courier 05");
        }

        [Test]
        public async Task a_hit_naming_no_volume_ends_the_search_as_before()
        {
            _answers["Starlight Courier v05"] = new[] { "Starlight Courier [Seven Seas] [Batch]" };

            await Subject.Fetch(Volume5());

            _queries.Should().NotContain("Starlight Courier 05");
        }

        // Search spellings (2026-12-04, goal 5): a chapter pack or another series' one-shot is not what the volume
        // search wants, so it no longer ends the search before the recall tier.
        private static BookSearchCriteria Wedlock9()
        {
            return new BookSearchCriteria { Author = new Author { Name = "Wedlocktoxin" }, BookTitle = "Wedlocktoxin Vol. 9", VolumeNumber = 9, MediaType = MediaType.Archive };
        }

        [Test]
        public async Task a_chapter_pack_does_not_end_the_search()
        {
            _answers["Wedlocktoxin v09"] = new[] { "Wedlocktoxin c001-073 (Digital)" };

            await Subject.Fetch(Wedlock9());

            _queries.Should().Contain("Wedlocktoxin 09");
        }

        [Test]
        public async Task a_one_shot_of_another_series_does_not_end_the_search()
        {
            _answers["Wedlocktoxin v09"] = new[] { "Other Series (One-shot) (Digital)" };

            await Subject.Fetch(Wedlock9());

            _queries.Should().Contain("Wedlocktoxin 09");
        }

        [Test]
        public async Task a_no_volume_hit_of_this_series_ends_the_search()
        {
            _answers["Wedlocktoxin v09"] = new[] { "Wedlocktoxin (Digital)" };

            await Subject.Fetch(Wedlock9());

            _queries.Should().NotContain("Wedlocktoxin 09");
        }

        [TestCase("Wedlocktoxin v09 (Digital)")]
        [TestCase("Wedlocktoxin v01-11 (Digital)")]
        public async Task a_hit_naming_the_wanted_volume_or_a_range_holding_it_ends_the_search(string title)
        {
            _answers["Wedlocktoxin v09"] = new[] { title };

            await Subject.Fetch(Wedlock9());

            _queries.Should().NotContain("Wedlocktoxin 09");
        }
    }
}
