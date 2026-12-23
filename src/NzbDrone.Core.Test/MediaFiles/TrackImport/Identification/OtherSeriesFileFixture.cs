using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using Moq;
using NUnit.Framework;
using NzbDrone.Core.Books;
using NzbDrone.Core.MediaFiles.BookImport;
using NzbDrone.Core.MediaFiles.BookImport.Identification;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Test.Framework;

namespace NzbDrone.Core.Test.MediaFiles.BookImport.Identification
{
    // Another series' file in a download (2026-12-22): a pack of several series was imported for one of them,
    // and "Sawblade Man v22" was filed as Zanzazan Vol. 22 on its volume number alone.
    [TestFixture]
    public class OtherSeriesFileFixture : CoreTest<IdentificationService>
    {
        private Author _zanzazan;
        private Author _sawblade;
        private List<Edition> _editions;

        [SetUp]
        public void Setup()
        {
            _zanzazan = Series(1, "Zanzazan");
            _sawblade = Series(2, "Sawblade Man");
            _editions = new List<Edition> { Volume(21), Volume(22) };

            Mocker.GetMock<ICandidateService>()
                .Setup(s => s.GetDbCandidatesFromTags(It.IsAny<LocalEdition>(), It.IsAny<IdentificationOverrides>(), It.IsAny<bool>()))
                .Returns(() => _editions.Select(e => new CandidateEdition(e)).ToList());
            Mocker.GetMock<ICandidateService>()
                .Setup(s => s.GetRemoteCandidates(It.IsAny<LocalEdition>(), It.IsAny<IdentificationOverrides>()))
                .Returns(new List<CandidateEdition>());

            Mocker.SetConstant<ITrackGroupingService>(Mocker.Resolve<TrackGroupingService>());
            GivenLibrary(_zanzazan, _sawblade);
        }

        private void GivenLibrary(params Author[] authors)
        {
            Mocker.GetMock<IAuthorService>().Setup(s => s.GetAllAuthors()).Returns(authors.ToList());
        }

        private static Author Series(int id, string name, bool lightNovel = false)
        {
            var metadata = new AuthorMetadata { Id = id, Name = name, ForeignAuthorId = $"local-{id}{(lightNovel ? "~ln" : string.Empty)}" };

            return new Author { Id = id, Name = name, AuthorMetadataId = id, Metadata = metadata };
        }

        private Edition Volume(int number)
        {
            var book = new Book
            {
                Id = number,
                Title = $"Zanzazan Vol. {number}",
                VolumeNumber = number,
                AuthorMetadataId = 1,
                AuthorMetadata = _zanzazan.Metadata.Value,
                Author = _zanzazan,
                SeriesLinks = new List<SeriesBookLink>()
            };
            var edition = book.WithEdition(MediaType.Archive, id: 100 + number);
            edition.Title = book.Title;
            edition.Language = "eng";

            return edition;
        }

        private List<LocalEdition> Identify(bool newDownload, IdentificationOverrides overrides, params string[] names)
        {
            var tracks = names.Select(n => new LocalBook
            {
                Path = "/downloads/Monthly Volumes (Digital)/" + n,
                FileTrackInfo = new ParsedTrackInfo { Authors = new List<string> { "Monthly Volumes" }, BookTitle = System.IO.Path.GetFileNameWithoutExtension(n) }
            }).ToList();
            var config = new ImportDecisionMakerConfig { SingleRelease = false, KeepAllEditions = true, NewDownload = newDownload };

            return Subject.Identify(tracks, overrides, config);
        }

        private LocalEdition Of(List<LocalEdition> releases, string name) => releases.Single(r => r.LocalBooks.Any(b => b.Path.EndsWith("/" + name)));

        private IdentificationOverrides Scoped => new IdentificationOverrides { Author = _zanzazan };

        [Test]
        public void a_file_named_for_another_followed_series_is_not_filed_by_its_volume_number()
        {
            var release = Identify(true, Scoped, "Sawblade Man v22 (2026) (Digital).cbz").Single();

            release.Edition.Should().BeNull();
            release.LocalBooks.Single().NamesAnotherSeries.Should().BeTrue();
        }

        [Test]
        public void a_file_beside_the_series_own_file_that_names_another_series_is_not_filed()
        {
            GivenLibrary(_zanzazan);

            var releases = Identify(true, Scoped, "Zanzazan v21 (2026) (Digital).cbz", "Sawblade Man v22 (2026) (Digital).cbz");

            Of(releases, "Zanzazan v21 (2026) (Digital).cbz").Edition.Should().BeSameAs(_editions[0]);
            Of(releases, "Sawblade Man v22 (2026) (Digital).cbz").Edition.Should().BeNull();
        }

        [Test]
        public void a_lone_file_under_a_spelling_nobody_knows_is_still_filed_by_its_number()
        {
            var release = Identify(true, Scoped, "Zan Za Zaan v22 (Digital).cbz").Single();

            release.Edition.Should().BeSameAs(_editions[1]);
            release.LocalBooks.Single().NamesAnotherSeries.Should().BeFalse();
        }

        [TestCase("Zanzazan v22 (Digital).cbz")]
        [TestCase("Publisher - Zanzazan v22 (Digital).cbz")]
        [TestCase("Zan-Alias v22 (Digital).cbz")]
        public void the_series_own_names_are_filed(string name)
        {
            _zanzazan.Metadata.Value.Aliases = new List<string> { "Zan-Alias" };

            var releases = Identify(true, Scoped, "Zanzazan v21 (Digital).cbz", name);

            Of(releases, name).Edition.Should().BeSameAs(_editions[1]);
        }

        [Test]
        public void a_followed_spin_off_whose_name_holds_the_series_name_is_another_series()
        {
            GivenLibrary(_zanzazan, Series(3, "Zanzazan Gaiden"));

            Identify(true, Scoped, "Zanzazan Gaiden v22 (Digital).cbz").Single().Edition.Should().BeNull();
        }

        // Review fixes: a series' own volumes may come under the short form of its name, a spin-off's lone volume
        // under the parent's; and only a file that names a FOLLOWED series is certain enough to be forgiven.
        [Test]
        public void a_shortened_own_name_beside_the_full_one_is_filed()
        {
            _zanzazan.Name = "Zanzazan: Jobless Days";
            _zanzazan.Metadata.Value.Name = "Zanzazan: Jobless Days";

            var releases = Identify(true, Scoped, "Zanzazan - Jobless Days v21 (Digital).cbz", "Zanzazan v22 (Digital).cbz");

            Of(releases, "Zanzazan v22 (Digital).cbz").Edition.Should().BeSameAs(_editions[1]);
        }

        [Test]
        public void a_lone_spin_off_volume_under_its_parent_series_name_is_filed_where_it_was_grabbed_for()
        {
            var gaiden = Series(3, "Zanzazan Gaiden");
            GivenLibrary(_zanzazan, gaiden);

            Identify(true, new IdentificationOverrides { Author = gaiden }, "Zanzazan v22 (Digital).cbz").Single().Edition.Should().BeSameAs(_editions[1]);
        }

        [Test]
        public void in_a_pack_the_parent_series_volume_is_not_filed_under_the_spin_off()
        {
            var gaiden = Series(3, "Zanzazan Gaiden");
            GivenLibrary(_zanzazan, gaiden);

            var releases = Identify(true, new IdentificationOverrides { Author = gaiden }, "Zanzazan Gaiden v21 (Digital).cbz", "Zanzazan v22 (Digital).cbz");

            Of(releases, "Zanzazan v22 (Digital).cbz").Edition.Should().BeNull();
        }

        [Test]
        public void a_refused_file_under_an_unknown_name_is_not_marked_as_another_series()
        {
            var releases = Identify(true, Scoped, "Zanzazan v21 (Digital).cbz", "Unheard Of v22 (Digital).cbz");
            var refused = Of(releases, "Unheard Of v22 (Digital).cbz");

            refused.Edition.Should().BeNull();
            refused.LocalBooks.Single().NamesAnotherSeries.Should().BeFalse("it may be a spelling nobody told Mangarr about, so the download stays in the queue");
        }

        [Test]
        public void the_same_name_in_the_other_library_is_not_another_series()
        {
            GivenLibrary(_zanzazan, Series(3, "Zanzazan", lightNovel: true));

            Identify(true, Scoped, "Zanzazan v22 (Digital).cbz").Single().Edition.Should().BeSameAs(_editions[1]);
        }

        [Test]
        public void a_rescan_of_the_series_own_folder_still_goes_by_folder()
        {
            Identify(false, Scoped, "Sawblade Man v22.cbz").Single().Edition.Should().BeSameAs(_editions[1]);
        }

        [Test]
        public void a_volume_chosen_by_hand_is_not_questioned()
        {
            var overrides = new IdentificationOverrides { Author = _zanzazan, Book = _editions[1].Book.Value };

            Identify(true, overrides, "Sawblade Man v22.cbz").Single().Edition.Should().BeSameAs(_editions[1]);
        }
    }
}
