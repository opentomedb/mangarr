using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using Moq;
using NUnit.Framework;
using NzbDrone.Core.Books;
using NzbDrone.Core.Indexers.Newznab;
using NzbDrone.Core.Indexers.Torznab;
using NzbDrone.Core.IndexerSearch.Definitions;
using NzbDrone.Core.Test.Framework;

namespace NzbDrone.Core.Test.IndexerTests.TorznabTests
{
    // Search spellings (2026-12-04): the series search sends one extra alias query on torrent indexers.
    public class TorznabRequestGeneratorFixture : CoreTest<TorznabRequestGenerator>
    {
        [SetUp]
        public void SetUp()
        {
            Subject.Settings = new TorznabSettings
            {
                BaseUrl = "http://127.0.0.1:1234/",
                Categories = new[] { 1, 2 },
                ApiKey = "abcd",
            };

            Mocker.GetMock<INewznabCapabilitiesProvider>()
                .Setup(v => v.GetCapabilities(It.IsAny<NewznabSettings>()))
                .Returns(new NewznabCapabilities { SupportedBookSearchParameters = new[] { "q" } });
        }

        private List<string> SeriesQueries(string name, params string[] aliases)
        {
            var criteria = new AuthorSearchCriteria
            {
                Author = new Author
                {
                    Name = name,
                    Metadata = new AuthorMetadata { Name = name, Aliases = aliases.ToList() }
                }
            };

            var results = Subject.GetSearchRequests(criteria);

            results.Tiers.Should().Be(1);

            // Each query is paged (many requests, one q); compare the distinct q values.
            return results.GetTier(0).SelectMany(r => r).Select(r => r.Url.Query).Select(u => u.Substring(u.IndexOf("&q="))).Distinct().ToList();
        }

        [Test]
        public void sends_name_and_one_alias_in_one_tier()
        {
            var q = SeriesQueries("Wedlocktoxin", "Wedlock Toxin");

            q.Should().HaveCount(2);
            q[0].Should().EndWith("&q=Wedlocktoxin");
            q[1].Should().EndWith("&q=Wedlock%20Toxin");
        }

        [Test]
        public void sends_no_alias_when_series_query_only()
        {
            Subject.Settings.SeriesQueryOnly = true;

            var q = SeriesQueries("Wedlocktoxin", "Wedlock Toxin");

            q.Should().ContainSingle().Which.Should().EndWith("&q=Wedlocktoxin");
        }

        [Test]
        public void sends_no_alias_that_is_a_subset_of_the_name()
        {
            SeriesQueries("Re:Dawn (Short story collections)", "Re:Dawn").Should().ContainSingle();
        }

        [Test]
        public void sends_only_the_first_qualifying_alias()
        {
            var q = SeriesQueries("Re:Dawn (Short story collections)", "Re:Dawn (Short Story Collection)", "Re:Dawn kara");

            q.Should().HaveCount(2);
            q[1].Should().EndWith("&q=Re%20Dawn%20Short%20Story%20Collection");
        }

        [Test]
        public void sends_no_alias_with_the_same_words_as_the_name()
        {
            SeriesQueries("Wedlocktoxin", "wedlocktoxin").Should().ContainSingle();
        }
    }
}
