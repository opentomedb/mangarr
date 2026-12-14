using System.Collections.Generic;
using FizzWare.NBuilder;
using FluentAssertions;
using Moq;
using NUnit.Framework;
using NzbDrone.Core.Books;
using NzbDrone.Core.IndexerSearch.Definitions;
using NzbDrone.Core.Parser;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Qualities;
using NzbDrone.Core.Test.Framework;

namespace NzbDrone.Core.Test.ParserTests.ParsingServiceTests
{
    [TestFixture]
    public class GetAuthorFixture : CoreTest<ParsingService>
    {
        [Test]
        public void should_use_passed_in_title_when_it_cannot_be_parsed()
        {
            const string title = "30 Rock";

            Subject.GetAuthor(title);

            Mocker.GetMock<IAuthorService>()
                  .Verify(s => s.FindByName(title), Times.Once());
        }

        [Test]
        public void should_use_parsed_author_title()
        {
            const string title = "30 Rock - Get Some [FLAC]";

            Subject.GetAuthor(title);

            Mocker.GetMock<IAuthorService>()
                  .Verify(s => s.FindByName(Parser.Parser.ParseBookTitle(title).AuthorName), Times.Once());
        }

        // Search spellings (2026-12-04): RSS reads the series from the title and matches entry names and aliases exactly.
        private Author LibraryEntry(string name, string cleanName, params string[] aliases)
        {
            return Builder<Author>.CreateNew()
                                  .With(a => a.Metadata = new AuthorMetadata { Name = name, ForeignAuthorId = "local-" + cleanName, Aliases = new List<string>(aliases) })
                                  .With(a => a.CleanName = cleanName)
                                  .Build();
        }

        private Author MapRss(string title, string genericAuthorName, params Author[] library)
        {
            Mocker.GetMock<IAuthorService>().Setup(s => s.GetAllAuthors()).Returns(new List<Author>(library));
            Mocker.GetMock<IBookService>().Setup(s => s.GetBooksByAuthor(It.IsAny<int>())).Returns(new List<Book>());

            return Subject.Map(new ParsedBookInfo { ReleaseTitle = title, AuthorName = genericAuthorName, Quality = new QualityModel() }, null).Author;
        }

        [Test]
        public void rss_title_series_reading_matches_a_shorter_stored_name()
        {
            var entry = LibraryEntry("Wedlocktoxin", "wedlocktoxin");

            MapRss("Wedlock Toxin v01-11 (2024-2026) (Digital) (Grp)", "Wedlock Toxin v01", entry).Should().Be(entry);
        }

        [Test]
        public void rss_title_series_reading_matches_an_alias()
        {
            var entry = LibraryEntry("Re:Dawn (Short story collections)", "redawnshortstorycollections", "Re:Dawn (Short Story Collection)");

            MapRss("Re:DAWN Short Story Collection v01-06 [Pub]", "Re:DAWN Short Story Collection v01", entry).Should().Be(entry);
        }

        [Test]
        public void rss_title_reading_does_not_match_an_entry_by_its_parenthetical_stripped_name()
        {
            var entry = LibraryEntry("Re:Dawn (Short story collections)", "redawnshortstorycollections", "Re:Dawn");

            MapRss("Re:Dawn v05 (Digital)", "Re:Dawn v05", entry).Should().BeNull();
        }

        [Test]
        public void rss_alias_that_adds_no_word_to_the_entry_name_is_not_a_match()
        {
            var entry = LibraryEntry("Hollow Crown: Second Reign", "hollowcrownsecondreign", "Hollow Crown");

            MapRss("Hollow Crown v01-20 (Digital)", "Hollow Crown v01", entry).Should().BeNull();
        }

        [Test]
        public void rss_title_that_matches_two_entries_falls_back_to_the_name_lookup()
        {
            var a = LibraryEntry("Wedlocktoxin", "wedlocktoxin");
            var b = LibraryEntry("Other Series", "otherseries", "Wedlock Toxin");
            Mocker.GetMock<IAuthorService>().Setup(s => s.FindByName("Wedlock Toxin v01", LibraryType.Manga)).Returns(a);

            MapRss("Wedlock Toxin v01-11 (2024-2026) (Digital) (Grp)", "Wedlock Toxin v01", a, b).Should().Be(a);
        }

        [Test]
        public void rss_title_the_generic_parse_already_resolves_still_resolves()
        {
            var entry = LibraryEntry("Ember Vale", "embervale");
            var other = LibraryEntry("Unrelated Tale", "unrelatedtale");
            Mocker.GetMock<IAuthorService>().Setup(s => s.FindByName("Ember Vale", LibraryType.Manga)).Returns(entry);

            MapRss("Ember Vale v01 (2003) (Digital) (Grp)", "Ember Vale", other).Should().Be(entry);
        }

        [Test]
        public void rss_light_novel_wording_goes_to_the_light_novel_twin_and_a_bare_title_to_the_manga_twin()
        {
            var manga = LibraryEntry("Tidewalker", "tidewalker");
            var ln = LibraryEntry("Tidewalker", "tidewalker~ln");

            MapRss("Tidewalker (Light Novel) v03 [EPUB]", "Tidewalker", manga, ln).Should().Be(ln);
            MapRss("Tidewalker v03 (Digital) (Grp)", "Tidewalker", manga, ln).Should().Be(manga);
        }

        // Search spellings final fix (2026-12-04): only a year or a format word is dropped from the title's series reading.
        // "(3-in-1 Edition)" names an omnibus line, not the main one, so its packs never map onto "Wedlocktoxin".
        [Test]
        public void rss_title_reading_keeps_an_edition_parenthetical()
        {
            var entry = LibraryEntry("Wedlocktoxin", "wedlocktoxin");

            MapRss("Wedlocktoxin (3-in-1 Edition) v01-03 (Digital)", "Wedlocktoxin (3-in-1 Edition) v01", entry).Should().BeNull();
        }

        [TestCase("Ember Vale (2019) v01-04 (Digital) (Grp)")]
        [TestCase("Ember Vale (Manga) v01-04 (Digital) (Grp)")]
        public void rss_title_reading_drops_a_year_or_format_parenthetical(string title)
        {
            var entry = LibraryEntry("Ember Vale", "embervale");

            MapRss(title, "Unparsed Name", entry).Should().Be(entry);
        }

        [Test]
        public void should_attribute_manga_volume_pack_to_searched_series_despite_mangaka_in_title()
        {
            // Manga releases credit the mangaka ("by Junji Ito"), but Author=Series. When we
            // searched for the series and the release's own series matches, it must resolve to
            // the searched series instead of failing with "Unknown Author".
            var author = Builder<Author>.CreateNew()
                                        .With(a => a.CleanName = "gyo")
                                        .Build();

            var searchCriteria = new AuthorSearchCriteria { Author = author };

            var parsed = new ParsedBookInfo
            {
                ReleaseTitle = "Gyo Vol.1 - Vol.2 (2003-2004) (VIZ Media LLC) by Junji Ito [ENG / CBZ]",
                AuthorName = "Junji Ito",
                VolumeStart = 1,
                VolumeEnd = 2,
                Quality = new QualityModel()
            };

            Mocker.GetMock<IBookService>()
                  .Setup(s => s.GetBooksByAuthor(It.IsAny<int>()))
                  .Returns(new List<Book>());

            var remoteBook = Subject.Map(parsed, searchCriteria);

            remoteBook.Author.Should().Be(author);
        }

        [Test]
        public void should_attribute_manga_volume_to_searched_series_despite_format_suffix()
        {
            // "(Light Novel)" / "(Digital)" / "(Omnibus)" in the release's series name must not
            // block attribution — the parenthetical is stripped before the clean-name compare.
            var author = Builder<Author>.CreateNew()
                                        .With(a => a.CleanName = "rokushintensajoblessreincarnation")
                                        .Build();

            var searchCriteria = new AuthorSearchCriteria { Author = author };

            var parsed = new ParsedBookInfo
            {
                ReleaseTitle = "Rokushin Tensa: Jobless Reincarnation (Light Novel) Vol. 21 by Rifujin na Magonote [ENG / EPUB]",
                AuthorName = "Rifujin na Magonote",
                VolumeNumber = 21,
                Quality = new QualityModel()
            };

            Mocker.GetMock<IBookService>()
                  .Setup(s => s.GetBooksByAuthor(It.IsAny<int>()))
                  .Returns(new List<Book> { new Book { Id = 21, VolumeNumber = 21, AuthorMetadataId = author.AuthorMetadataId } });

            var remoteBook = Subject.Map(parsed, searchCriteria);

            remoteBook.Author.Should().Be(author);
        }

        // Beta polish (2026-09-28): a light novel's stored CleanName carries "~ln" (and, before the
        // refresh fix, could keep interior articles), so it never equalled a parsed name. A release whose
        // parsed series name is the searched entry's own name now resolves to it without a name lookup.
        [TestCase("stuckinaromancesimtheworldofotomegamesistoughformobs~ln")]
        [TestCase("stuckinromancesimworldotomegamesistoughformobs~ln")]
        public void light_novel_release_named_as_the_searched_series_resolves_to_it(string storedCleanName)
        {
            const string name = "Stuck in a Romance Sim: The World of Otome Games Is Tough for Mobs";

            var author = Builder<Author>.CreateNew()
                                        .With(a => a.Metadata = new AuthorMetadata { Name = name, ForeignAuthorId = "local-stuck-in-a-romance-sim~ln" })
                                        .With(a => a.CleanName = storedCleanName)
                                        .Build();

            var parsed = new ParsedBookInfo
            {
                AuthorName = name,
                VolumeStart = 1,
                VolumeEnd = 11,
                Quality = new QualityModel()
            };

            Mocker.GetMock<IBookService>()
                  .Setup(s => s.GetBooksByAuthor(It.IsAny<int>()))
                  .Returns(new List<Book>());

            var remoteBook = Subject.Map(parsed, new BookSearchCriteria { Author = author });

            remoteBook.Author.Should().Be(author);
            Mocker.GetMock<IAuthorService>().Verify(s => s.FindByName(It.IsAny<string>(), It.IsAny<LibraryType>()), Times.Never());
            Mocker.GetMock<IAuthorService>().Verify(s => s.FindByNameInexact(It.IsAny<string>()), Times.Never());
        }

        [Test]
        public void a_release_of_another_name_still_goes_to_the_name_lookup()
        {
            var author = Builder<Author>.CreateNew()
                                        .With(a => a.Metadata = new AuthorMetadata { Name = "Academy of the Chosen", ForeignAuthorId = "local-academy-of-the-chosen~ln" })
                                        .With(a => a.CleanName = "classroomofelite~ln")
                                        .Build();

            var parsed = new ParsedBookInfo { AuthorName = "Syougo Kinugasa", Quality = new QualityModel() };

            Subject.Map(parsed, new BookSearchCriteria { Author = author });

            Mocker.GetMock<IAuthorService>().Verify(s => s.FindByName("Syougo Kinugasa", It.IsAny<LibraryType>()), Times.AtLeastOnce());
        }

        // Rokushin Tensa (2026-10-17): the entry is stored as "Rokushin Tensa", and the English pack names the
        // series "Rokushin Tensa - Jobless Reincarnation" -- longer than the stored name, so it read as a sequel.
        // A release series that is one of the searched series' own aliases is that series.
        [Test]
        public void should_attribute_release_whose_series_is_an_alias_of_the_searched_author()
        {
            var author = Builder<Author>.CreateNew()
                                        .With(a => a.CleanName = "rokushintensa")
                                        .With(a => a.Metadata = new AuthorMetadata { Name = "Rokushin Tensa", Aliases = new List<string> { "Rokushin Tensa: Jobless Reincarnation" } })
                                        .Build();

            var parsed = new ParsedBookInfo
            {
                ReleaseTitle = "Rokushin Tensa - Jobless Reincarnation v01-23 (2015-2026) (Digital) (danke-Empire)",
                AuthorName = "Rokushin Tensa",
                VolumeStart = 1,
                VolumeEnd = 23,
                Quality = new QualityModel()
            };

            Mocker.GetMock<IBookService>()
                  .Setup(s => s.GetBooksByAuthor(It.IsAny<int>()))
                  .Returns(new List<Book>());

            var remoteBook = Subject.Map(parsed, new AuthorSearchCriteria { Author = author });

            remoteBook.Author.Should().Be(author);
        }

        [Test]
        public void should_reject_sequel_release_whose_series_extends_the_searched_author()
        {
            // The generic ParseBookTitle mis-splits "Kyoto Wraith - re v01" into AuthorName "Kyoto
            // Wraith" (the searched author). But the release's own series is "Kyoto Wraith - re" = the
            // searched author PLUS extra tokens, i.e. the DIFFERENT ":re" sequel. It must resolve to
            // no author (rejected), not silently grab the wrong series via the mis-parsed AuthorName.
            var author = Builder<Author>.CreateNew()
                                        .With(a => a.CleanName = "kyotowraith")
                                        .Build();

            var searchCriteria = new AuthorSearchCriteria { Author = author };

            var parsed = new ParsedBookInfo
            {
                ReleaseTitle = "Kyoto Wraith - re v01 (2017) (Digital) (danke-Empire)",
                AuthorName = "Kyoto Wraith",
                VolumeNumber = 1,
                Quality = new QualityModel()
            };

            Mocker.GetMock<IBookService>()
                  .Setup(s => s.GetBooksByAuthor(It.IsAny<int>()))
                  .Returns(new List<Book>());

            var remoteBook = Subject.Map(parsed, searchCriteria);

            remoteBook.Author.Should().BeNull();
        }

        // Light novels (2026-09, final review I4): RSS has no search criteria, so the entry comes
        // from the name alone -- and the manga and the light novel of one name are different entries
        // (CleanName "<clean>" / "<clean>~ln"). A release whose class is already ebook / audio tries
        // the light-novel entry first; a tokenless (archive-default) one tries the manga entry first,
        // the lookup it always was; the inexact fallback is untouched.
        private Author _manga;
        private Author _lightNovel;

        private void GivenBothLibrariesHave(string name)
        {
            _manga = Builder<Author>.CreateNew().With(a => a.Id = 1).With(a => a.CleanName = "overlord").Build();
            _lightNovel = Builder<Author>.CreateNew().With(a => a.Id = 2).With(a => a.CleanName = "overlord~ln").Build();

            Mocker.GetMock<IAuthorService>().Setup(s => s.FindByName(name)).Returns(_manga);
            Mocker.GetMock<IAuthorService>().Setup(s => s.FindByName(name, LibraryType.Manga)).Returns(_manga);
            Mocker.GetMock<IAuthorService>().Setup(s => s.FindByName(name, LibraryType.LightNovel)).Returns(_lightNovel);

            Mocker.GetMock<IBookService>()
                  .Setup(s => s.GetBooksByAuthor(It.IsAny<int>()))
                  .Returns(new List<Book>());
        }

        // The RSS shape: ParseBookTitleFuzzy picks a candidate entry and ParseBookTitleWithSearchCriteria
        // hands back its Name as AuthorName (the same "Overlord" for both entries) and the real grade.
        private RemoteBook MapRss(string title)
        {
            var parsed = new ParsedBookInfo
            {
                ReleaseTitle = title,
                AuthorName = "Overlord",
                VolumeNumber = 5,
                Quality = QualityParser.ParseQuality(title)
            };

            return Subject.Map(parsed);
        }

        [Test]
        public void rss_light_novel_ebook_release_resolves_to_the_light_novel_entry_when_both_libraries_have_the_name()
        {
            GivenBothLibrariesHave("Overlord");

            MapRss("Overlord Vol. 5 (Light Novel) [Yen On]").Author.Should().BeSameAs(_lightNovel);
        }

        [Test]
        public void rss_audiobook_release_resolves_to_the_light_novel_entry_when_both_libraries_have_the_name()
        {
            GivenBothLibrariesHave("Overlord");

            MapRss("Overlord Vol. 5 Audiobook M4B").Author.Should().BeSameAs(_lightNovel);
        }

        [Test]
        public void rss_tokenless_release_resolves_to_the_manga_entry_when_both_libraries_have_the_name()
        {
            GivenBothLibrariesHave("Overlord");

            MapRss("Overlord v05 (Digital)").Author.Should().BeSameAs(_manga);

            Mocker.GetMock<IAuthorService>().Verify(s => s.FindByName(It.IsAny<string>(), LibraryType.LightNovel), Times.Never());
        }

        [Test]
        public void rss_light_novel_release_of_a_manga_only_name_still_resolves_to_the_manga_entry()
        {
            GivenBothLibrariesHave("Overlord");
            Mocker.GetMock<IAuthorService>().Setup(s => s.FindByName("Overlord", LibraryType.LightNovel)).Returns((Author)null);

            MapRss("Overlord Vol. 5 (Light Novel) [Yen On]").Author.Should().BeSameAs(_manga);

            Mocker.GetMock<IAuthorService>().Verify(s => s.FindByNameInexact(It.IsAny<string>()), Times.Never());
        }

        [Test]
        public void rss_tokenless_release_of_a_light_novel_only_name_resolves_to_the_light_novel_entry_exactly()
        {
            GivenBothLibrariesHave("Overlord");
            Mocker.GetMock<IAuthorService>().Setup(s => s.FindByName("Overlord")).Returns((Author)null);
            Mocker.GetMock<IAuthorService>().Setup(s => s.FindByName("Overlord", LibraryType.Manga)).Returns((Author)null);

            MapRss("Overlord v05 (Digital)").Author.Should().BeSameAs(_lightNovel);

            Mocker.GetMock<IAuthorService>().Verify(s => s.FindByNameInexact(It.IsAny<string>()), Times.Never());
        }
    }
}
