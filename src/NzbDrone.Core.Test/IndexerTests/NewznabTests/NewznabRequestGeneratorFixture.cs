using System.Linq;
using FluentAssertions;
using Moq;
using NUnit.Framework;
using NzbDrone.Core.Books;
using NzbDrone.Core.Indexers.Newznab;
using NzbDrone.Core.IndexerSearch.Definitions;
using NzbDrone.Core.Test.Framework;

namespace NzbDrone.Core.Test.IndexerTests.NewznabTests
{
    public class NewznabRequestGeneratorFixture : CoreTest<NewznabRequestGenerator>
    {
        private BookSearchCriteria _singleBookSearchCriteria;
        private NewznabCapabilities _capabilities;

        [SetUp]
        public void SetUp()
        {
            Subject.Settings = new NewznabSettings()
            {
                BaseUrl = "http://127.0.0.1:1234/",
                Categories = new[] { 1, 2 },
                ApiKey = "abcd",
            };

            _singleBookSearchCriteria = new BookSearchCriteria
            {
                Author = new Books.Author { Name = "Alien Ant Farm" },
                BookTitle = "TruANT"
            };

            _capabilities = new NewznabCapabilities();

            Mocker.GetMock<INewznabCapabilitiesProvider>()
                .Setup(v => v.GetCapabilities(It.IsAny<NewznabSettings>()))
                .Returns(_capabilities);
        }

        [Test]
        public void should_use_all_categories_for_feed()
        {
            var results = Subject.GetRecentRequests();

            results.GetAllTiers().Should().HaveCount(1);

            var page = results.GetAllTiers().First().First();

            page.Url.Query.Should().Contain("&cat=1,2&");
        }

        [Test]
        [Ignore("Disabled since no usenet indexers seem to support it")]
        public void should_search_by_author_and_book_if_supported()
        {
            _capabilities.SupportedBookSearchParameters = new[] { "q", "author", "title" };

            var results = Subject.GetSearchRequests(_singleBookSearchCriteria);
            results.GetTier(0).Should().HaveCount(1);

            var page = results.GetAllTiers().First().First();

            page.Url.Query.Should().Contain("author=Alien%20Ant%20Farm");
            page.Url.Query.Should().Contain("title=TruANT");
        }

        [Test]
        [Ignore("TODO: add raw search support")]
        public void should_encode_raw_title()
        {
            _capabilities.SupportedBookSearchParameters = new[] { "q", "author", "title" };

            // _capabilities.BookTextSearchEngine = "raw";
            _singleBookSearchCriteria.BookTitle = "Daisy Jones & The Six";

            var results = Subject.GetSearchRequests(_singleBookSearchCriteria);
            results.Tiers.Should().Be(1);

            var pageTier = results.GetTier(0).First().First();

            pageTier.Url.Query.Should().Contain("q=Daisy%20Jones%20%26%20The%20Six");
            pageTier.Url.Query.Should().NotContain(" & ");
            pageTier.Url.Query.Should().Contain("%26");
        }

        [Test]
        public void manga_search_should_add_recall_tier_with_bare_number_and_alias_variants()
        {
            var author = new Books.Author { Name = "Golem No. 8" };
            author.Metadata.Value.Aliases = new System.Collections.Generic.List<string> { "Kaijuu 8-gou" };

            var mangaCriteria = new BookSearchCriteria
            {
                Author = author,
                BookTitle = "Golem No. 8 Vol. 5",
                VolumeNumber = 5
            };

            var results = Subject.GetSearchRequests(mangaCriteria);

            // Beta readiness (2026-09-28, S1): the fork's tiers -- the primary q tier + the recall tier. A manga
            // search (VolumeNumber > 0) skips the upstream author-augmented tier (NewznabRequestGenerator).
            results.Tiers.Should().Be(2);

            var recallTier = results.GetTier(1).ToList();
            recallTier.Should().HaveCount(3);

            // bare padded number, no v token
            var bareQuery = recallTier[0].First().Url.Query;
            bareQuery.Should().Contain("05");
            bareQuery.Should().NotContain("v05");

            // alias variant with the v token
            var aliasQuery = recallTier[1].First().Url.Query;
            aliasQuery.Should().Contain("Kaijuu");
            aliasQuery.Should().Contain("v05");

            // Search spellings (2026-12-04): the bare series name, last -- finds a range pack
            recallTier[2].First().Url.Query.Should().EndWith("&q=Golem%20No%208");
        }

        // Search spellings (2026-12-04, goal 4): a one-volume gap must be able to find "Wedlocktoxin v01-11".
        [Test]
        public void volume_recall_tier_also_sends_the_bare_series_name()
        {
            var criteria = new BookSearchCriteria
            {
                Author = new Books.Author { Name = "Wedlocktoxin" },
                BookTitle = "Wedlocktoxin Vol. 9",
                VolumeNumber = 9,
                MediaType = MediaType.Archive
            };

            var recallTier = Subject.GetSearchRequests(criteria).GetTier(1).ToList();

            recallTier.Select(r => r.First().Url.Query).Should().Contain(q => q.EndsWith("&q=Wedlocktoxin"));
        }

        // Search spellings final fix (2026-12-04): the bare series name answers with the whole series, so it is paged
        // like a pack search (a few pages); the volume-specific recall queries keep the full paging.
        [Test]
        public void volume_recall_bare_series_name_is_paged_like_a_pack_search()
        {
            var criteria = new BookSearchCriteria
            {
                Author = new Books.Author { Name = "Wedlocktoxin" },
                BookTitle = "Wedlocktoxin Vol. 9",
                VolumeNumber = 9,
                MediaType = MediaType.Archive
            };

            var recallTier = Subject.GetSearchRequests(criteria).GetTier(1).Select(r => r.ToList()).ToList();

            recallTier.Single(r => r.First().Url.Query.EndsWith("&q=Wedlocktoxin")).Should().HaveCount(3);
            recallTier.Single(r => r.First().Url.Query.EndsWith("&q=Wedlocktoxin%2009")).Should().HaveCount(Subject.MaxPages);
        }

        // Search spellings final fix (2026-12-04): the bare series name is the name the search's volume queries use -- a
        // non-English series' light-novel audio search is for the English audiobook, so it sends the English name.
        [Test]
        public void volume_recall_bare_series_name_is_the_volume_queries_name()
        {
            Subject.Settings.Categories = new[] { 7030, 3030 };

            var author = new Books.Author { Name = "Lame Arc en Ligne" };
            author.Metadata.Value.EditionLanguage = "fr";
            author.Metadata.Value.AnchorName = "Blade Arc Online";

            var criteria = new BookSearchCriteria
            {
                Author = author,
                BookTitle = "Lame Arc en Ligne Vol. 21",
                VolumeNumber = 21,
                MediaType = MediaType.Audio
            };

            var results = Subject.GetSearchRequests(criteria);
            var queries = results.GetAllTiers().SelectMany(t => t).Select(r => r.Url.Query).ToList();

            queries.Should().Contain(q => q.EndsWith("&q=Blade%20Arc%20Online%20v21"));
            results.GetTier(results.Tiers - 1).Last().First().Url.Query.Should().EndWith("&q=Blade%20Arc%20Online");
            queries.Should().NotContain(q => q.Contains("Lame"));
        }

        // Light-novel audio (2026-09-18, D4/D7): the subtitle tier is gated on an Audio search, so a
        // manga search's tiers are byte-identical -- BookQuery + BookQueryAlt first, recall second.
        [Test]
        public void manga_search_tiers_are_unchanged_by_the_subtitle_tier()
        {
            var author = new Books.Author { Name = "Golem No. 8" };
            author.Metadata.Value.Aliases = new System.Collections.Generic.List<string> { "Kaijuu 8-gou" };

            var mangaCriteria = new BookSearchCriteria
            {
                Author = author,
                BookTitle = "Golem No. 8 Vol. 5",
                VolumeNumber = 5,
                MediaType = MediaType.Archive
            };

            var results = Subject.GetSearchRequests(mangaCriteria);

            results.Tiers.Should().Be(2);

            var primaryTier = results.GetTier(0).ToList();
            primaryTier.Should().HaveCount(2);
            primaryTier[0].First().Url.Query.Should().EndWith("&q=Golem%20No%208%20v05");
            primaryTier[1].First().Url.Query.Should().EndWith("&q=Golem%20No%208%20v5");

            var recallTier = results.GetTier(1).ToList();
            recallTier.Should().HaveCount(3);
            recallTier[0].First().Url.Query.Should().EndWith("&q=Golem%20No%208%2005");
            recallTier[1].First().Url.Query.Should().EndWith("&q=Kaijuu%208%20gou%20v05");
            recallTier[2].First().Url.Query.Should().EndWith("&q=Golem%20No%208");
        }

        // Light-novel audio (2026-09-18, D4): the subtitle tier comes first and demotes the v<NN>
        // tier to second; recall stays last. Tiers are fallbacks, so a subtitle hit ends the search.
        // 2026-09-21: Nyaa files audiobooks under Books; an indexer with no audio category used to get
        // no request at all for a light-novel audio search.
        [Test]
        public void light_novel_audio_search_on_an_indexer_without_an_audio_category_asks_its_book_categories()
        {
            Subject.Settings.Categories = new[] { 7000, 117084 };

            var criteria = new BookSearchCriteria
            {
                Author = new Books.Author { Metadata = new Books.AuthorMetadata { Name = "Scamp Does Not Sleep", ForeignAuthorId = "local-scamp-does-not-sleep~ln" } },
                BookTitle = "Scamp Does Not Sleep Vol. 16",
                VolumeNumber = 16,
                MediaType = MediaType.Audio
            };

            var results = Subject.GetSearchRequests(criteria);

            results.GetAllTiers().SelectMany(t => t).Should().NotBeEmpty();
            results.GetAllTiers().SelectMany(t => t).First().Url.Query.Should().Contain("&cat=7000,117084&");
        }

        [Test]
        public void a_manga_search_on_an_indexer_with_only_audio_categories_still_asks_nothing()
        {
            Subject.Settings.Categories = new[] { 3030 };

            var criteria = new BookSearchCriteria
            {
                Author = new Books.Author { Metadata = new Books.AuthorMetadata { Name = "Zanzazan", ForeignAuthorId = "local-zanzazan" } },
                BookTitle = "Zanzazan Vol. 5",
                VolumeNumber = 5,
                MediaType = MediaType.Archive
            };

            Subject.GetSearchRequests(criteria).GetAllTiers().SelectMany(t => t).Should().BeEmpty();
        }

        [Test]
        public void light_novel_audio_search_puts_the_subtitle_tier_before_the_volume_tier()
        {
            Subject.Settings.Categories = new[] { 7030, 3030 };

            var criteria = new BookSearchCriteria
            {
                Author = new Books.Author { Name = "Blade Arc Online" },
                BookTitle = "Blade Arc Online Vol. 21",
                VolumeNumber = 21,
                MediaType = MediaType.Audio,
                Subtitle = "Unital Ring I",
                AudiobookTitle = "Blade Arc Online 21"
            };

            var results = Subject.GetSearchRequests(criteria);

            results.Tiers.Should().Be(3);

            var subtitleTier = results.GetTier(0).ToList();
            subtitleTier.Should().HaveCount(1);
            subtitleTier[0].First().Url.Query.Should().Contain("&cat=3030&");
            subtitleTier[0].First().Url.Query.Should().EndWith("&q=Blade%20Arc%20Online%2021%20Unital%20Ring%20I");

            var volumeTier = results.GetTier(1).ToList();
            volumeTier.Should().HaveCount(1);
            volumeTier[0].First().Url.Query.Should().EndWith("&q=Blade%20Arc%20Online%20v21");

            var recallTier = results.GetTier(2).ToList();
            recallTier.Should().HaveCount(2);
            recallTier[0].First().Url.Query.Should().EndWith("&q=Blade%20Arc%20Online%2021");
            recallTier[1].First().Url.Query.Should().EndWith("&q=Blade%20Arc%20Online");
        }

        [Test]
        public void light_novel_audio_search_without_a_subtitle_keeps_the_volume_tier_first()
        {
            Subject.Settings.Categories = new[] { 7030, 3030 };

            var criteria = new BookSearchCriteria
            {
                Author = new Books.Author { Name = "Overlord" },
                BookTitle = "Overlord Vol. 5",
                VolumeNumber = 5,
                MediaType = MediaType.Audio
            };

            var results = Subject.GetSearchRequests(criteria);

            results.Tiers.Should().Be(2);
            results.GetTier(0).First().First().Url.Query.Should().EndWith("&q=Overlord%20v05");
            results.GetTier(1).First().First().Url.Query.Should().EndWith("&q=Overlord%2005");
        }

        [Test]
        public void non_manga_search_should_not_add_recall_tier()
        {
            var results = Subject.GetSearchRequests(_singleBookSearchCriteria);

            results.Tiers.Should().Be(2);
        }

        [Test]
        public void should_use_clean_title_and_encode()
        {
            _capabilities.SupportedBookSearchParameters = new[] { "q", "author", "title" };

            // _capabilities.BookTextSearchEngine = "sphinx";
            _singleBookSearchCriteria.BookTitle = "Daisy Jones & The Six";

            var results = Subject.GetSearchRequests(_singleBookSearchCriteria);
            results.Tiers.Should().Be(2);

            var pageTier = results.GetTier(0).First().First();

            pageTier.Url.Query.Should().Contain("q=Daisy%20Jones%20The%20Six");
            pageTier.Url.Query.Should().NotContain("and");
            pageTier.Url.Query.Should().NotContain(" & ");
            pageTier.Url.Query.Should().NotContain("%26");
        }

        // Light novels (2026-09): categories follow the searched edition class (D10).
        [Test]
        public void should_search_only_book_categories_for_an_archive_or_ebook_search()
        {
            Subject.Settings.Categories = new[] { 7000, 7020, 7030, 3030 };

            _singleBookSearchCriteria.MediaType = MediaType.Archive;
            Subject.GetSearchRequests(_singleBookSearchCriteria).GetAllTiers().First().First().Url.Query.Should().Contain("&cat=7000,7020,7030&");

            _singleBookSearchCriteria.MediaType = MediaType.Ebook;
            Subject.GetSearchRequests(_singleBookSearchCriteria).GetAllTiers().First().First().Url.Query.Should().Contain("&cat=7000,7020,7030&");
        }

        // The deploy expectation (D10, C7's pre-deploy category check): once 3030 is synced next to
        // 7030 on a live indexer, a manga (Archive) search sends the book category only -- the audio
        // category is deliberately excluded, never appended.
        [Test]
        public void manga_search_on_an_indexer_with_7030_and_3030_sends_7030_only()
        {
            Subject.Settings.Categories = new[] { 7030, 3030 };
            _singleBookSearchCriteria.MediaType = MediaType.Archive;

            var page = Subject.GetSearchRequests(_singleBookSearchCriteria).GetAllTiers().First().First();

            page.Url.Query.Should().Contain("&cat=7030&");
            page.Url.Query.Should().NotContain("3030");
        }

        [Test]
        public void should_search_only_audio_categories_for_an_audio_search()
        {
            Subject.Settings.Categories = new[] { 7000, 7020, 7030, 3030 };
            _singleBookSearchCriteria.MediaType = MediaType.Audio;

            var page = Subject.GetSearchRequests(_singleBookSearchCriteria).GetAllTiers().First().First();

            page.Url.Query.Should().Contain("&cat=3030&");
        }

        [Test]
        public void author_search_splits_the_same_way()
        {
            Subject.Settings.Categories = new[] { 7000, 7020, 7030, 3030 };

            var criteria = new AuthorSearchCriteria { Author = new Books.Author { Name = "Overlord" }, MediaType = MediaType.Audio };

            Subject.GetSearchRequests(criteria).GetAllTiers().First().First().Url.Query.Should().Contain("&cat=3030&");
        }

        // An indexer with no category of the searched class gets no request for that leg -- never
        // the other class's categories (Add wraps an empty page set, so assert on the requests).
        [Test]
        public void audio_search_sends_nothing_to_an_indexer_without_an_audio_category()
        {
            Subject.Settings.Categories = new[] { 7020, 7030 };
            _singleBookSearchCriteria.MediaType = MediaType.Audio;

            Subject.GetSearchRequests(_singleBookSearchCriteria).GetAllTiers().SelectMany(r => r).Should().BeEmpty();
        }

        [Test]
        public void ebook_search_sends_nothing_to_an_audio_only_indexer()
        {
            Subject.Settings.Categories = new[] { 3030 };
            _singleBookSearchCriteria.MediaType = MediaType.Ebook;

            Subject.GetSearchRequests(_singleBookSearchCriteria).GetAllTiers().SelectMany(r => r).Should().BeEmpty();
        }

        [Test]
        public void author_search_sends_nothing_to_an_indexer_without_an_audio_category()
        {
            Subject.Settings.Categories = new[] { 7020, 7030 };

            var criteria = new AuthorSearchCriteria { Author = new Books.Author { Name = "Overlord" }, MediaType = MediaType.Audio };

            Subject.GetSearchRequests(criteria).GetAllTiers().SelectMany(r => r).Should().BeEmpty();
        }

        [Test]
        public void pack_search_should_emit_one_series_independent_tier_of_three_pages()
        {
            Subject.Settings.Categories = new[] { 1, 2, 3030 };

            var results = Subject.GetPackSearchRequests(new PackSearchCriteria());

            results.Tiers.Should().Be(1);

            var pages = results.GetTier(0).SelectMany(r => r).ToList();

            pages.Should().HaveCount(3);
            pages.Select(p => p.Url.Query).Should().OnlyContain(q =>
                q.Contains("t=search") &&
                q.Contains("&q=Volumes%20Update") &&
                q.Contains("&cat=1,2&") &&
                q.Contains("&extended=1"));
            pages.Select(p => p.Url.Query).Should().Contain(q => q.Contains("&offset=0&limit=100"));
            pages.Select(p => p.Url.Query).Should().Contain(q => q.Contains("&offset=200&limit=100"));
        }

        // Series query only (2026-11-30): an indexer with a daily request cap sends one query per search leg --
        // the series name in the class's categories, the series search's own query -- instead of the fielded,
        // subtitle, volume and recall tiers; the parser maps the results to volumes and the decision engine keeps
        // the requested one. Off (the default), every tier above is as it was.
        [Test]
        public void series_query_only_sends_one_series_level_query_for_a_volume_search()
        {
            Subject.Settings.SeriesQueryOnly = true;
            Subject.Settings.Categories = new[] { 7030, 3030 };
            _capabilities.SupportedBookSearchParameters = new[] { "q", "author", "title" };

            var criteria = new BookSearchCriteria
            {
                Author = new Books.Author { Name = "Starlight Courier" },
                BookTitle = "Starlight Courier Vol. 21",
                VolumeNumber = 21,
                MediaType = MediaType.Audio,
                Subtitle = "The Fastest Freighter",
                AudiobookTitle = "Starlight Courier 21"
            };

            var results = Subject.GetSearchRequests(criteria);

            results.Tiers.Should().Be(1);

            var tier = results.GetTier(0).ToList();
            tier.Should().HaveCount(1);
            tier[0].First().Url.Query.Should().Contain("&cat=3030&");
            tier[0].First().Url.Query.Should().EndWith("&q=Starlight%20Courier");
        }

        [Test]
        public void series_query_only_sends_one_query_for_a_series_search_too()
        {
            Subject.Settings.SeriesQueryOnly = true;
            _capabilities.SupportedBookSearchParameters = new[] { "q", "author", "title" };

            var results = Subject.GetSearchRequests(new AuthorSearchCriteria { Author = new Books.Author { Name = "Starlight Courier" } });

            results.Tiers.Should().Be(1);
            results.GetTier(0).Should().HaveCount(1);
            results.GetTier(0).First().First().Url.Query.Should().EndWith("&q=Starlight%20Courier");
        }

        // Search spellings (2026-12-04): usenet indexers carry daily API allowances, so no alias query.
        [Test]
        public void series_search_sends_no_alias_query_on_newznab()
        {
            var results = Subject.GetSearchRequests(new AuthorSearchCriteria
            {
                Author = new Books.Author
                {
                    Name = "Wedlocktoxin",
                    Metadata = new Books.AuthorMetadata { Name = "Wedlocktoxin", Aliases = new System.Collections.Generic.List<string> { "Wedlock Toxin" } }
                }
            });

            results.GetAllTiers().SelectMany(r => r).Select(r => r.Url.Query).Select(u => u.Substring(u.IndexOf("&q="))).Distinct()
                .Should().ContainSingle().Which.Should().EndWith("&q=Wedlocktoxin");
        }

        // Short names (2026-12-29): releases of "Starlight: Tales of the Courier" are named "Starlight v01", which the
        // full name never finds. The part before the colon is sent too, but only when it is a stored name of THIS
        // series -- otherwise it is the parent series'.
        private static AuthorSearchCriteria SubtitledSeries(string alias)
        {
            const string name = "Starlight S: Tales of the Courier";

            return new AuthorSearchCriteria
            {
                Author = new Books.Author
                {
                    Name = name,
                    Metadata = new Books.AuthorMetadata { Name = name, Aliases = new System.Collections.Generic.List<string> { alias } }
                }
            };
        }

        private System.Collections.Generic.List<string> SeriesQueries(AuthorSearchCriteria criteria)
        {
            return Subject.GetSearchRequests(criteria).GetAllTiers().SelectMany(r => r).Select(r => r.Url.Query)
                .Where(u => u.Contains("&q=")).Select(u => u.Substring(u.IndexOf("&q="))).Distinct().ToList();
        }

        [Test]
        public void series_search_also_sends_the_name_before_the_colon_when_it_is_a_stored_name()
        {
            SeriesQueries(SubtitledSeries("STARLIGHT S")).Should().Equal("&q=Starlight%20S%20Tales%20of%20the%20Courier", "&q=Starlight%20S");
        }

        [Test]
        public void series_search_does_not_send_the_name_before_the_colon_when_it_is_not_a_stored_name()
        {
            SeriesQueries(SubtitledSeries("Hoshi no Haitatsu")).Should().Equal("&q=Starlight%20S%20Tales%20of%20the%20Courier");
        }

        [Test]
        public void series_query_only_never_sends_the_short_name()
        {
            Subject.Settings.SeriesQueryOnly = true;

            SeriesQueries(SubtitledSeries("STARLIGHT S")).Should().Equal("&q=Starlight%20S%20Tales%20of%20the%20Courier");
        }

        // Spin-off names (2026-12-29): its words are all in the full name, so the alias query leaves it out.
        [TestCase("The Moonlit Courier", 2)]
        [TestCase("Tsukiakari no Haitatsunin", 1)]
        public void series_search_also_sends_the_spin_off_named_in_parentheses_when_it_is_a_stored_name(string alias, int queries)
        {
            const string name = "Starlight (The Moonlit Courier)";

            var sent = SeriesQueries(new AuthorSearchCriteria
            {
                Author = new Books.Author { Name = name, Metadata = new Books.AuthorMetadata { Name = name, Aliases = new System.Collections.Generic.List<string> { alias } } }
            });

            sent.Should().HaveCount(queries);
            sent.Contains("&q=Moonlit%20Courier").Should().Be(queries == 2);
        }
    }
}
