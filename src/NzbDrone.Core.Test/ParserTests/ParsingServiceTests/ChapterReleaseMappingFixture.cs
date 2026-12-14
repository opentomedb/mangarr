using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using Moq;
using NUnit.Framework;
using NzbDrone.Core.Books;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.CustomFormats;
using NzbDrone.Core.DecisionEngine.Specifications;
using NzbDrone.Core.History;
using NzbDrone.Core.MediaFiles;
using NzbDrone.Core.Parser;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Qualities;
using NzbDrone.Core.Test.Framework;
using NzbDrone.Core.Test.Qualities;

namespace NzbDrone.Core.Test.ParserTests.ParsingServiceTests
{
    // Volumes built from chapter packs (2026-10-21): a chapter release maps to the volumes it
    // completes on its own -- from the search bridge, and from RSS where the series is only known
    // once the author is resolved.
    [TestFixture]
    public class ChapterReleaseMappingFixture : CoreTest<ParsingService>
    {
        private const string Title = "Weddingvenom c001-073 (Digital) (empyrealarrow)";

        // The pack with loose chapters (2026-12-08) its tests share, below: Vol. 9 = chapters 72-81.
        private const string PackWithChapters = "Weddingvenom v01-08 + 072-081 (2021-2026) (Digital) (group)";

        private static readonly (int Volume, int First, int Last)[] Layout =
        {
            (1, 1, 6), (2, 7, 15), (3, 16, 24), (4, 25, 33), (5, 34, 42),
            (6, 43, 52), (7, 53, 61), (8, 62, 71), (9, 72, 81)
        };

        private Author _author;
        private List<Book> _books;
        private List<Edition> _editions;

        [SetUp]
        public void Setup()
        {
            _author = new Author
            {
                Id = 1,
                AuthorMetadataId = 1,
                Metadata = new AuthorMetadata { Name = "Weddingvenom", ForeignAuthorId = "local-weddingvenom" }
            };

            var books = Layout.Select(v => new Book { Id = v.Volume, VolumeNumber = v.Volume, Title = $"Weddingvenom, Vol. {v.Volume}", AuthorMetadataId = 1, Monitored = true }).ToList();
            _books = books;
            var editions = _editions = Layout.Select(v => new Edition
            {
                Id = v.Volume,
                BookId = v.Volume,
                MediaType = MediaType.Archive,
                Monitored = true,
                Chapters = Enumerable.Range(v.First, v.Last - v.First + 1).Select(n => (double)n).ToList(),
                BookFiles = new List<BookFile>()
            }).ToList();

            Mocker.GetMock<IBookService>().Setup(s => s.GetBooksByAuthor(_author.Id)).Returns(books);
            Mocker.GetMock<IBookService>().Setup(s => s.GetCandidates(It.IsAny<int>(), It.IsAny<string>())).Returns(new List<Book>());
            Mocker.GetMock<IEditionService>().Setup(s => s.GetEditionsByAuthor(_author.Id)).Returns(editions);
            Mocker.GetMock<IEditionService>().Setup(s => s.GetCandidates(It.IsAny<int>(), It.IsAny<string>())).Returns(new List<Edition>());
            Mocker.GetMock<IAuthorService>().Setup(s => s.FindByName("Weddingvenom", LibraryType.Manga)).Returns(_author);
            Mocker.GetMock<IAuthorService>().Setup(s => s.GetReportCandidates(It.IsAny<string>())).Returns(new List<Author> { _author });

            Mocker.GetMock<IMediaFileService>().Setup(s => s.GetFilesByAuthor(_author.Id)).Returns(new List<BookFile>());
            Mocker.GetMock<IHistoryService>().Setup(s => s.GetByAuthor(_author.Id, null)).Returns(new List<EntityHistory>());

            GivenFeature(true);
        }

        // Volumes 1..last owned as CBZ (the archive edition has a file).
        private void GivenOwned(int last)
        {
            var files = _editions.Where(e => e.Id <= last).Select(e => new BookFile { EditionId = e.Id, Quality = new QualityModel(Quality.CBZ) }).ToList();

            foreach (var edition in _editions)
            {
                edition.BookFiles = files.Where(f => f.EditionId == edition.Id).ToList();
            }

            Mocker.GetMock<IMediaFileService>().Setup(s => s.GetFilesByAuthor(_author.Id)).Returns(files);
        }

        private void GivenFeature(bool on)
        {
            Mocker.GetMock<IConfigService>().SetupGet(c => c.BuildVolumesFromChapters).Returns(on);
        }

        // What DownloadDecisionMaker does with an RSS release: generic parse, else fuzzy, then Map.
        private RemoteBook MapRss(string title)
        {
            var parsed = Parser.Parser.ParseBookTitle(title) ?? Subject.ParseBookTitleFuzzy(title);

            parsed.Should().NotBeNull();

            return Subject.Map(parsed);
        }

        [Test]
        public void search_bridged_chapter_release_maps_to_the_volumes_it_completes()
        {
            var parsed = Parser.Parser.ParseBookTitleWithSearchCriteria(Title, _author, new List<Book>());

            var books = Subject.GetBooks(parsed, _author);

            books.Select(b => b.VolumeNumber).Should().Equal(1, 2, 3, 4, 5, 6, 7, 8);
        }

        [TestCase(Title)]
        [TestCase("Weddingvenom - c001-073 (Digital) (empyrealarrow)")]
        public void rss_chapter_release_maps_to_the_volumes_it_completes(string title)
        {
            var remoteBook = MapRss(title);

            remoteBook.Author.Should().Be(_author);
            remoteBook.Books.Select(b => b.VolumeNumber).Should().Equal(1, 2, 3, 4, 5, 6, 7, 8);
            remoteBook.ParsedBookInfo.ChapterRange.Start.Should().Be(1);
            remoteBook.ParsedBookInfo.ChapterRange.End.Should().Be(73);
            remoteBook.ParsedBookInfo.Quality.Quality.Should().Be(Quality.CbzChapters);
            remoteBook.MediaType.Should().Be(MediaType.Archive);
        }

        // Bare chapter ranges (2026-12-09): "Series 001-081 (Digital)" is chapters only where it cannot be
        // volumes: its end lies past the catalogue's highest volume (nine here).
        [Test]
        public void a_bare_range_past_the_last_volume_maps_to_the_volume_it_completes()
        {
            GivenOwned(8);

            var parsed = Parser.Parser.ParseBookTitleWithSearchCriteria("Weddingvenom 001-081 (2021-2026) (Digital) (empyrealarrow) [Completed]", _author, new List<Book>());

            Subject.GetBooks(parsed, _author).Select(b => b.VolumeNumber).Should().Equal(9);
            parsed.ChapterRange.Should().NotBeNull();
        }

        // "001-006" would complete Vol. 1 as chapters 1-6, and "001-009" too; both may as well be volumes.
        [TestCase("Weddingvenom 001-006 (2021) (Digital) (group)")]
        [TestCase("Weddingvenom 001-009 (2021-2026) (Digital) (group)")]
        public void a_bare_range_that_may_as_well_be_volumes_is_no_chapter_release(string title)
        {
            var parsed = Parser.Parser.ParseBookTitleWithSearchCriteria(title, _author, new List<Book>());

            Subject.GetBooks(parsed, _author).Should().BeEmpty();
            parsed.ChapterRange.Should().BeNull();

            // Final review: nor is it graded CBZ (chapters) any longer; the decision grades it from its title.
            parsed.Quality.Quality.Should().Be(Quality.Unknown);
        }

        // A catalogue with no numbered volume says nothing about what a bare range can be.
        [Test]
        public void a_bare_range_is_no_chapter_release_on_a_catalogue_without_numbered_volumes()
        {
            foreach (var book in _books)
            {
                book.VolumeNumber = 0;
            }

            var parsed = Parser.Parser.ParseBookTitleWithSearchCriteria("Weddingvenom 001-081 (2021-2026) (Digital) (empyrealarrow)", _author, new List<Book>());

            Subject.GetBooks(parsed, _author).Should().BeEmpty();
            parsed.ChapterRange.Should().BeNull();
        }

        // The floor is for bare ranges only: a tokened range below it is chapters as it always was.
        [Test]
        public void a_tokened_range_below_the_last_volume_still_maps()
        {
            var parsed = Parser.Parser.ParseBookTitleWithSearchCriteria("Weddingvenom c001-006 (Digital) (empyrealarrow)", _author, new List<Book>());

            Subject.GetBooks(parsed, _author).Select(b => b.VolumeNumber).Should().Equal(1);
        }

        // Final review: a title the generic parser already took (RSS) is read for a chapter range here. A bare
        // range refused here was never read -- the title lookup goes on as it did, with the parser's own quality.
        [Test]
        public void a_refused_bare_range_read_at_mapping_leaves_the_title_lookup_as_it_was()
        {
            var parsed = new ParsedBookInfo
            {
                AuthorName = "Weddingvenom",
                BookTitle = "Weddingvenom, Vol. 1",
                ReleaseTitle = "Weddingvenom 001-006 (2021) (Digital) (group)",
                Quality = new QualityModel(Quality.CBZ)
            };
            Mocker.GetMock<IBookService>().Setup(s => s.FindByTitle(_author.AuthorMetadataId, "Weddingvenom, Vol. 1")).Returns(_books[0]);

            Subject.GetBooks(parsed, _author).Select(b => b.VolumeNumber).Should().Equal(1);
            parsed.ChapterRange.Should().BeNull();
            parsed.Quality.Quality.Should().Be(Quality.CBZ);
        }

        // RSS (no search criteria) does not take a bare batch: the generic parser splits its title at the dash
        // ("Weddingvenom 001" / "081"), which names no series, and only a chapter token sends an unknown title
        // to the series' names (GetChapterReleaseAuthor). The searches read it; they run with the series known.
        [Test]
        public void rss_leaves_a_bare_range_batch_unknown()
        {
            GivenOwned(8);

            var remoteBook = MapRss("Weddingvenom 001-081 (2021-2026) (Digital) (group) [Completed]");

            remoteBook.Author.Should().BeNull();
            remoteBook.Books.Should().BeEmpty();
        }

        // Fan translations (2026-11-05): a volume holding only a fan copy is still missing an official one.
        [Test]
        public void chapter_release_maps_to_a_volume_whose_only_file_is_a_fan_translation()
        {
            var fan = new BookFile { EditionId = 1, Quality = new QualityModel(Quality.CbzFanTranslation) };
            Mocker.GetMock<IMediaFileService>().Setup(s => s.GetFilesByAuthor(_author.Id)).Returns(new List<BookFile> { fan });

            var parsed = Parser.Parser.ParseBookTitleWithSearchCriteria(Title, _author, new List<Book>());

            Subject.GetBooks(parsed, _author).Select(b => b.VolumeNumber).Should().Equal(1, 2, 3, 4, 5, 6, 7, 8);
        }

        [Test]
        public void chapter_range_maps_nothing_when_the_feature_is_off()
        {
            GivenFeature(false);

            var parsed = Parser.Parser.ParseBookTitleWithSearchCriteria(Title, _author, new List<Book>());

            Subject.GetBooks(parsed, _author).Should().BeEmpty();
        }

        [Test]
        public void hyphenated_rss_chapter_release_gets_no_chapter_range_when_the_feature_is_off()
        {
            GivenFeature(false);

            var parsed = Parser.Parser.ParseBookTitle("Weddingvenom - c001-073 (Digital) (empyrealarrow)");
            var remoteBook = Subject.Map(parsed);

            remoteBook.ParsedBookInfo.ChapterRange.Should().BeNull();
        }

        [Test]
        public void chapter_range_maps_nothing_for_a_light_novel()
        {
            _author.Metadata.Value.ForeignAuthorId = "local-weddingvenom~ln";

            var parsed = new ParsedBookInfo
            {
                AuthorName = "Weddingvenom",
                BookTitle = "Weddingvenom",
                ReleaseTitle = Title,
                Quality = new QualityModel(Quality.CBZ)
            };

            Subject.GetBooks(parsed, _author);

            parsed.ChapterRange.Should().BeNull();
        }

        [Test]
        public void partly_owned_series_maps_to_the_missing_volume_and_passes_the_spec_chain()
        {
            GivenOwned(7);
            _author.QualityProfile = new NzbDrone.Core.Profiles.Qualities.QualityProfile
            {
                UpgradeAllowed = true,
                Cutoff = Quality.CBZ.Id,
                Items = QualityFixture.GetDefaultQualities()
            };
            Mocker.GetMock<ICustomFormatCalculationService>().Setup(s => s.ParseCustomFormat(It.IsAny<BookFile>())).Returns(new List<CustomFormat>());

            var remoteBook = MapRss(Title);
            remoteBook.Release = new ReleaseInfo { Title = Title };
            remoteBook.CustomFormats = new List<CustomFormat>();

            remoteBook.Books.Select(b => b.VolumeNumber).Should().Equal(8);
            Mocker.Resolve<ChapterReleaseSpecification>().IsSatisfiedBy(remoteBook, null).Accepted.Should().BeTrue();
            Mocker.Resolve<NonVolumeContentSpecification>().IsSatisfiedBy(remoteBook, null).Accepted.Should().BeTrue();
            Mocker.Resolve<UpgradeDiskSpecification>().IsSatisfiedBy(remoteBook, null).Accepted.Should().BeTrue();
        }

        // Vol. 10 = chapters 82-90: a c001-090 pack searched for Vol. 10 with Vols. 1-9 unmonitored.
        private void GivenVolumeTen()
        {
            _books.Add(new Book { Id = 10, VolumeNumber = 10, Title = "Weddingvenom, Vol. 10", AuthorMetadataId = 1, Monitored = true });
            _editions.Add(new Edition
            {
                Id = 10,
                BookId = 10,
                MediaType = MediaType.Archive,
                Monitored = true,
                Chapters = Enumerable.Range(82, 9).Select(n => (double)n).ToList(),
                BookFiles = new List<BookFile>()
            });
        }

        [Test]
        public void search_maps_a_pack_to_the_monitored_volume_only()
        {
            GivenVolumeTen();
            _books.Where(b => b.VolumeNumber < 10).ToList().ForEach(b => b.Monitored = false);

            var parsed = Parser.Parser.ParseBookTitleWithSearchCriteria("Weddingvenom c001-090 (Digital) (empyrealarrow)", _author, new List<Book>());

            Subject.GetBooks(parsed, _author).Select(b => b.VolumeNumber).Should().Equal(10);
        }

        [Test]
        public void rss_pack_skips_an_unmonitored_volume_or_edition_and_maps_the_rest()
        {
            _books.Single(b => b.VolumeNumber == 3).Monitored = false;
            _editions.Single(e => e.BookId == 5).Monitored = false;

            var remoteBook = MapRss(Title);

            remoteBook.Books.Select(b => b.VolumeNumber).Should().Equal(1, 2, 4, 6, 7, 8);
        }

        // c001-081 promised Vol. 9, but its download lacked a chapter: Vols. 1-8 were built, Vol. 9 skipped.
        // The same release now maps to Vol. 9 alone and is rejected, never fetched again for it.
        [Test]
        public void a_partly_built_release_is_rejected_for_the_volume_it_skipped()
        {
            const string partial = "Weddingvenom c001-081 (Digital) (empyrealarrow)";
            GivenOwned(8);
            Mocker.GetMock<IHistoryService>().Setup(s => s.GetByAuthor(_author.Id, null)).Returns(new List<EntityHistory>
            {
                new EntityHistory { AuthorId = 1, BookId = 1, EventType = EntityHistoryEventType.Grabbed, DownloadId = "abc123", SourceTitle = partial },
                new EntityHistory { AuthorId = 1, BookId = 1, EventType = EntityHistoryEventType.BookFileImported, DownloadId = "abc123" }
            });

            var remoteBook = MapRss(partial);
            remoteBook.Release = new ReleaseInfo { Title = partial };

            remoteBook.Books.Select(b => b.VolumeNumber).Should().Equal(9);
            var decision = Mocker.Resolve<ChapterReleaseSpecification>().IsSatisfiedBy(remoteBook, null);
            decision.Accepted.Should().BeFalse();
            decision.Reason.Should().Be("Chapter release already built the volumes it completes");
        }

        [Test]
        public void fully_owned_series_maps_to_nothing_and_completes_no_volume()
        {
            GivenOwned(9);

            var remoteBook = MapRss(Title);
            remoteBook.Release = new ReleaseInfo { Title = Title };

            remoteBook.Books.Should().BeEmpty();
            var decision = Mocker.Resolve<ChapterReleaseSpecification>().IsSatisfiedBy(remoteBook, null);
            decision.Accepted.Should().BeFalse();
            decision.Reason.Should().Be("Chapter release completes no volume");
        }

        [Test]
        public void another_series_chapter_release_is_not_mapped_to_a_candidate()
        {
            var parsed = new ParsedBookInfo { AuthorName = "Golem No 8 c001", BookTitle = "073", ReleaseTitle = "Golem No 8 c001-073 (Digital) (empyrealarrow)", Quality = new QualityModel(Quality.CBZ) };
            var remoteBook = Subject.Map(parsed);

            remoteBook.Author.Should().BeNull();
            parsed.ChapterRange.Should().BeNull();
        }

        [Test]
        public void a_title_with_no_chapter_token_never_looks_up_candidates()
        {
            var parsed = new ParsedBookInfo { AuthorName = "Unknown", BookTitle = "Unknown", ReleaseTitle = "Weddingvenom (Digital) (empyrealarrow)", Quality = new QualityModel(Quality.CBZ) };

            Subject.Map(parsed).Author.Should().BeNull();

            Mocker.GetMock<IAuthorService>().Verify(s => s.GetReportCandidates(It.IsAny<string>()), Times.Never());
        }

        [Test]
        public void a_volume_release_never_looks_up_candidates()
        {
            var parsed = new ParsedBookInfo { AuthorName = "Unknown", BookTitle = "Unknown", ReleaseTitle = "Weddingvenom v01 (Digital) (empyrealarrow)", VolumeNumber = 1, Quality = new QualityModel(Quality.CBZ) };

            Subject.Map(parsed).Author.Should().BeNull();

            parsed.ChapterRange.Should().BeNull();
            Mocker.GetMock<IAuthorService>().Verify(s => s.GetReportCandidates(It.IsAny<string>()), Times.Never());
        }

        [Test]
        public void a_series_with_the_feature_off_is_skipped_as_a_candidate()
        {
            _author.BuildFromChapters = false;

            var parsed = new ParsedBookInfo { AuthorName = "Unknown", BookTitle = "Unknown", ReleaseTitle = Title, Quality = new QualityModel(Quality.CBZ) };
            var remoteBook = Subject.Map(parsed);

            remoteBook.Author.Should().BeNull();
            parsed.ChapterRange.Should().BeNull();
        }

        // Loose chapters in a pack (2026-12-08): a pack whose title announces loose chapters after its volume
        // range ("v01-08 + 072-081") is also a release of the missing volumes those chapters complete -- the
        // only copy of a new volume is often there, months before its own rip. Vol. 9 = chapters 72-81.
        private void GivenProfile(bool chaptersAllowed = true)
        {
            _author.QualityProfile = new NzbDrone.Core.Profiles.Qualities.QualityProfile
            {
                UpgradeAllowed = true,
                Cutoff = Quality.CBZ.Id,
                Items = new List<NzbDrone.Core.Profiles.Qualities.QualityProfileQualityItem>
                {
                    new NzbDrone.Core.Profiles.Qualities.QualityProfileQualityItem { Quality = Quality.CbzChapters, Allowed = chaptersAllowed },
                    new NzbDrone.Core.Profiles.Qualities.QualityProfileQualityItem { Quality = Quality.CBZ, Allowed = true }
                }
            };
        }

        private List<double> PackVolumes(string title)
        {
            var parsed = Parser.Parser.ParseBookTitleWithSearchCriteria(title, _author, new List<Book>());

            parsed.Should().NotBeNull();
            parsed.ChapterRange.Should().BeNull();
            parsed.Quality.Quality.Should().NotBe(Quality.CbzChapters);

            return Subject.GetBooks(parsed, _author).Select(b => b.VolumeNumber).ToList();
        }

        [Test]
        public void a_pack_announcing_loose_chapters_also_maps_to_the_missing_volume_they_complete()
        {
            GivenOwned(8);
            GivenProfile();

            PackVolumes(PackWithChapters).Should().Equal(1, 2, 3, 4, 5, 6, 7, 8, 9);
        }

        [Test]
        public void a_pack_announcing_loose_chapters_fills_a_missing_volume_as_far_as_the_pack_rule_is_concerned()
        {
            GivenOwned(8);
            GivenProfile();

            var parsed = Parser.Parser.ParseBookTitleWithSearchCriteria(PackWithChapters, _author, new List<Book>());
            var remoteBook = new RemoteBook { ParsedBookInfo = parsed, Author = _author, Books = Subject.GetBooks(parsed, _author), MediaType = MediaType.Archive };

            PackFillRule.FillsMissingVolume(remoteBook).Should().BeTrue();

            var plain = Parser.Parser.ParseBookTitleWithSearchCriteria("Weddingvenom v01-08 (2021-2026) (Digital) (group)", _author, new List<Book>());
            var plainBook = new RemoteBook { ParsedBookInfo = plain, Author = _author, Books = Subject.GetBooks(plain, _author), MediaType = MediaType.Archive };

            plainBook.Books.Select(b => b.VolumeNumber).Should().Equal(1, 2, 3, 4, 5, 6, 7, 8);
            PackFillRule.FillsMissingVolume(plainBook).Should().BeFalse();
        }

        [Test]
        public void rss_maps_a_pack_announcing_loose_chapters_the_same_way()
        {
            GivenOwned(8);
            GivenProfile();
            Mocker.GetMock<IAuthorService>().Setup(s => s.FindByName(It.IsAny<string>(), It.IsAny<LibraryType>())).Returns(_author);

            var remoteBook = MapRss(PackWithChapters);

            remoteBook.Author.Should().Be(_author);
            remoteBook.Books.Select(b => b.VolumeNumber).Should().Equal(1, 2, 3, 4, 5, 6, 7, 8, 9);
        }

        // 72-80 leaves chapter 81 out: Vol. 9 is not complete, so the pack is the volume pack it always was.
        [Test]
        public void loose_chapters_that_leave_the_volume_incomplete_map_nothing_more()
        {
            GivenOwned(8);
            GivenProfile();

            PackVolumes("Weddingvenom v01-08 + 072-080 (2021-2026) (Digital) (group)").Should().Equal(1, 2, 3, 4, 5, 6, 7, 8);
        }

        [Test]
        public void a_volume_already_on_disk_is_not_mapped_from_the_loose_chapters()
        {
            GivenOwned(9);
            GivenProfile();

            PackVolumes(PackWithChapters).Should().Equal(1, 2, 3, 4, 5, 6, 7, 8);
        }

        [Test]
        public void an_unmonitored_volume_is_not_mapped_from_the_loose_chapters()
        {
            GivenOwned(8);
            GivenProfile();
            _books.Single(b => b.VolumeNumber == 9).Monitored = false;

            PackVolumes(PackWithChapters).Should().Equal(1, 2, 3, 4, 5, 6, 7, 8);
        }

        // 62-81 also completes Vol. 8 (62-71), which the pack already carries as a volume file.
        [Test]
        public void a_volume_inside_the_packs_own_range_is_never_added_twice()
        {
            GivenOwned(7);
            GivenProfile();

            PackVolumes("Weddingvenom v01-08 + 062-081 (2021-2026) (Digital) (group)").Should().Equal(1, 2, 3, 4, 5, 6, 7, 8, 9);
        }

        [Test]
        public void loose_chapters_map_nothing_more_with_the_feature_off()
        {
            GivenOwned(8);
            GivenProfile();
            GivenFeature(false);

            PackVolumes(PackWithChapters).Should().Equal(1, 2, 3, 4, 5, 6, 7, 8);
        }

        [Test]
        public void loose_chapters_map_nothing_more_for_a_series_with_chapter_builds_off()
        {
            GivenOwned(8);
            GivenProfile();
            _author.BuildFromChapters = false;

            PackVolumes(PackWithChapters).Should().Equal(1, 2, 3, 4, 5, 6, 7, 8);
        }

        [Test]
        public void loose_chapters_map_nothing_more_when_the_profile_does_not_take_chapter_builds()
        {
            GivenOwned(8);
            GivenProfile(chaptersAllowed: false);

            PackVolumes(PackWithChapters).Should().Equal(1, 2, 3, 4, 5, 6, 7, 8);
        }

        [Test]
        public void loose_chapters_map_nothing_more_without_a_profile()
        {
            GivenOwned(8);

            PackVolumes(PackWithChapters).Should().Equal(1, 2, 3, 4, 5, 6, 7, 8);
        }

        // Fan scans and compilations are never built from: only "(Digital)" with no scan marker is official.
        [TestCase("Weddingvenom v01-08 + 072-081 (2021-2026) (group)")]
        [TestCase("Weddingvenom v01-08 + 072-081 (2021-2026) (Digital) (group scans)")]
        [TestCase("Weddingvenom v01-08 + 072-081 (Digital-Compilation) (group)")]
        public void loose_chapters_of_an_unofficial_pack_map_nothing_more(string title)
        {
            GivenOwned(8);
            GivenProfile();

            PackVolumes(title).Should().Equal(1, 2, 3, 4, 5, 6, 7, 8);
        }

        // "v01-05,07-09" lists volumes: a number a volume of the series could carry is never read as a chapter,
        // though chapters 7-9 sit inside Vol. 2's list.
        [Test]
        public void a_second_volume_range_is_not_read_as_chapters()
        {
            GivenOwned(1);
            GivenProfile();

            PackVolumes("Weddingvenom v01-05,07-09 (2021-2026) (Digital) (group)").Should().Equal(1, 2, 3, 4, 5);
        }

        // A tokenless batch names no chapters, whatever it holds: its mapping is unchanged.
        [Test]
        public void an_unbounded_batch_maps_as_before()
        {
            GivenOwned(8);
            GivenProfile();
            _books.ForEach(b => b.ReleaseDate = new System.DateTime(2020, 1, 1));

            var parsed = new ParsedBookInfo { AuthorName = "Weddingvenom", BookTitle = "Weddingvenom", VolumeStart = 1, VolumeEnd = 9999, Quality = new QualityModel(Quality.CBZ) };

            Subject.GetBooks(parsed, _author).Select(b => b.VolumeNumber).Should().Equal(1, 2, 3, 4, 5, 6, 7, 8, 9);
        }
    }
}
