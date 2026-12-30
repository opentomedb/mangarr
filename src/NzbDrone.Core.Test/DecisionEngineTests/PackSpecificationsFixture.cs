using System;
using System.Collections.Generic;
using FizzWare.NBuilder;
using FluentAssertions;
using Moq;
using NUnit.Framework;
using NzbDrone.Core.Books;
using NzbDrone.Core.CustomFormats;
using NzbDrone.Core.DecisionEngine.Specifications;
using NzbDrone.Core.MediaFiles;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Profiles.Qualities;
using NzbDrone.Core.Qualities;
using NzbDrone.Core.Test.CustomFormats;
using NzbDrone.Core.Test.Framework;

namespace NzbDrone.Core.Test.DecisionEngineTests
{
    // A manga pack fans out to every volume in its range (a tokenless title maps to the whole
    // series). Grab decisions follow upstream Sonarr/Readarr semantics: the pack is rejected as
    // soon as ANY volume it maps to already has a file the release would not upgrade. Accepting
    // a pack because one mapped volume was still missing (the 2026-08 "any book wanted" rule)
    // re-grabbed the same packs forever once they turned out not to hold the missing volumes,
    // and two such packs then replaced each other's library files on every import pass.
    public abstract class PackSpecificationFixtureBase<TSpec> : CoreTest<TSpec>
        where TSpec : class
    {
        protected Author FakeAuthor;

        [SetUp]
        public void BaseSetup()
        {
            Mocker.Resolve<UpgradableSpecification>();
            CustomFormatsTestHelpers.GivenCustomFormats();

            // Test quality order is Unknown < CBZ < CBR < ZIP; cutoff ZIP so a CBZ file is
            // upgradable and a ZIP file is satisfied.
            FakeAuthor = Builder<Author>.CreateNew()
                .With(c => c.QualityProfile = new QualityProfile
                {
                    UpgradeAllowed = true,
                    Cutoff = Quality.ZIP.Id,
                    Items = Qualities.QualityFixture.GetDefaultQualities(),
                    FormatItems = CustomFormatsTestHelpers.GetSampleFormatItems("None"),
                    MinFormatScore = 0,
                })
                .Build();

            Mocker.GetMock<ICustomFormatCalculationService>()
                .Setup(x => x.ParseCustomFormat(It.IsAny<BookFile>()))
                .Returns(new List<CustomFormat>());
        }

        // Light novels (2026-09): the specs read the files of the release's edition (Archive for
        // a manga release), so the file sits on the volume's one Archive edition.
        protected static Book BookWithFile(Quality quality)
        {
            var book = new Book();
            book.WithEdition(MediaType.Archive, new List<BookFile> { new BookFile { Quality = new QualityModel(quality) } });

            return book;
        }

        protected static Book BookWithoutFiles()
        {
            var book = new Book();
            book.WithEdition(MediaType.Archive);

            return book;
        }

        protected RemoteBook ZipReleaseFor(params Book[] books)
        {
            return new RemoteBook
            {
                Author = FakeAuthor,
                ParsedBookInfo = new ParsedBookInfo { Quality = new QualityModel(Quality.ZIP) },
                Books = new List<Book>(books),
                CustomFormats = new List<CustomFormat>()
            };
        }

        // A pack that fills a missing volume (2026-11-30): a release whose title carries an explicit bounded
        // range ("v01-v03") maps to exactly those volumes; the tokenless whole-series mapping (1-9999) is not
        // a range anyone wrote down, and ZipReleaseFor above has none.
        protected RemoteBook RangedZipReleaseFor(params Book[] books)
        {
            var remote = ZipReleaseFor(books);
            remote.ParsedBookInfo.VolumeStart = 1;
            remote.ParsedBookInfo.VolumeEnd = books.Length;

            return remote;
        }

        // Full sets (2026-12-29): the tokenless whole-series mapping of a title that states its run of years.
        protected RemoteBook YearSpanZipReleaseFor(string title, params Book[] books)
        {
            var remote = ZipReleaseFor(books);
            remote.ParsedBookInfo.VolumeStart = 1;
            remote.ParsedBookInfo.VolumeEnd = 9999;
            remote.Release = new ReleaseInfo { Title = title };

            return remote;
        }

        protected static Book MissingBookReleasedIn(int year)
        {
            var book = MonitoredBookWithoutFiles();
            book.ReleaseDate = new DateTime(year, 6, 1, 0, 0, 0, DateTimeKind.Utc);

            return book;
        }

        protected static Book MonitoredBookWithoutFiles()
        {
            var book = BookWithoutFiles();
            book.Monitored = true;

            return book;
        }
    }

    [TestFixture]
    public class CutoffSpecificationPackFixture : PackSpecificationFixtureBase<CutoffSpecification>
    {
        [Test]
        public void pack_should_be_accepted_when_no_mapped_book_has_a_file()
        {
            var remote = ZipReleaseFor(BookWithoutFiles(), BookWithoutFiles(), BookWithoutFiles());

            Subject.IsSatisfiedBy(remote, null).Accepted.Should().BeTrue();
        }

        [Test]
        public void pack_should_be_accepted_when_owned_files_are_below_cutoff()
        {
            var remote = ZipReleaseFor(BookWithFile(Quality.CBZ), BookWithFile(Quality.CBZ), BookWithoutFiles());

            Subject.IsSatisfiedBy(remote, null).Accepted.Should().BeTrue();
        }

        [Test]
        public void pack_should_be_rejected_when_any_mapped_book_already_meets_cutoff()
        {
            var remote = ZipReleaseFor(BookWithFile(Quality.ZIP), BookWithoutFiles(), BookWithoutFiles());

            Subject.IsSatisfiedBy(remote, null).Accepted.Should().BeFalse();
        }

        [Test]
        public void single_book_at_cutoff_should_be_rejected()
        {
            var remote = ZipReleaseFor(BookWithFile(Quality.ZIP));

            Subject.IsSatisfiedBy(remote, null).Accepted.Should().BeFalse();
        }

        // A pack that fills a missing volume (2026-11-30): with an explicit bounded range, one monitored mapped
        // volume with no file for the edition makes the pack wanted -- the siblings at cutoff are kept at import
        // (UpgradeSpecification), never replaced. Without the range the 2026-08 rule's re-grab loop would be back
        // (a tokenless pack maps to the whole series), so that pack is rejected as before; so is one whose only
        // fileless volume is unmonitored, and one whose mapped volumes all have files.
        [Test]
        public void a_ranged_pack_that_fills_a_monitored_missing_volume_is_accepted_though_a_sibling_meets_cutoff()
        {
            var remote = RangedZipReleaseFor(BookWithFile(Quality.ZIP), BookWithFile(Quality.ZIP), MonitoredBookWithoutFiles());

            Subject.IsSatisfiedBy(remote, null).Accepted.Should().BeTrue();
        }

        [Test]
        public void a_pack_without_an_explicit_range_is_still_rejected_when_a_sibling_meets_cutoff()
        {
            var remote = ZipReleaseFor(BookWithFile(Quality.ZIP), MonitoredBookWithoutFiles(), MonitoredBookWithoutFiles());

            Subject.IsSatisfiedBy(remote, null).Accepted.Should().BeFalse();
        }

        [Test]
        public void a_ranged_pack_whose_only_fileless_volume_is_unmonitored_is_still_rejected()
        {
            var remote = RangedZipReleaseFor(BookWithFile(Quality.ZIP), BookWithoutFiles());

            Subject.IsSatisfiedBy(remote, null).Accepted.Should().BeFalse();
        }

        [Test]
        public void a_ranged_pack_whose_mapped_volumes_all_have_files_is_still_rejected_when_one_meets_cutoff()
        {
            var remote = RangedZipReleaseFor(BookWithFile(Quality.ZIP), BookWithFile(Quality.CBZ));

            Subject.IsSatisfiedBy(remote, null).Accepted.Should().BeFalse();
        }

        [Test]
        public void a_pack_whose_range_runs_backwards_is_still_rejected_when_a_sibling_meets_cutoff()
        {
            var remote = RangedZipReleaseFor(BookWithFile(Quality.ZIP), MonitoredBookWithoutFiles());
            remote.ParsedBookInfo.VolumeStart = 2;
            remote.ParsedBookInfo.VolumeEnd = 1;

            Subject.IsSatisfiedBy(remote, null).Accepted.Should().BeFalse();
        }

        // Full sets (2026-12-29): "Series (2019-2020)" states no volumes, but its years cover the missing one.
        [TestCase("Flame Brigade - City Tales (2019-2020) (Digital)", 2020, true)]
        [TestCase("Flame.Brigade.City.Tales.2019-2020.Digital", 2019, true)]
        [TestCase("Flame Brigade - City Tales (2019-2020) (Digital)", 2022, false)]
        [TestCase("Flame Brigade - City Tales (2019) (Digital)", 2019, false)]
        [TestCase("Flame Brigade - City Tales (2020-2019) (Digital)", 2020, false)]
        [TestCase("Flame Brigade - City Tales [Digital]", 2020, false)]
        public void a_full_set_fills_a_missing_volume_only_when_its_years_cover_that_volume(string title, int released, bool accepted)
        {
            var remote = YearSpanZipReleaseFor(title, BookWithFile(Quality.ZIP), MissingBookReleasedIn(released));

            Subject.IsSatisfiedBy(remote, null).Accepted.Should().Be(accepted);
        }

        // "Series (2025)" is a set, not volume 1, only when the series had several volumes out that year.
        [TestCase(2025, 2025, true)]
        [TestCase(2024, 2025, false)]
        [TestCase(2025, 2026, false)]
        public void a_one_year_set_fills_a_missing_volume_when_several_came_out_that_year(int ownedYear, int missingYear, bool accepted)
        {
            var owned = BookWithFile(Quality.ZIP);
            owned.ReleaseDate = new DateTime(ownedYear, 4, 1, 0, 0, 0, DateTimeKind.Utc);
            var remote = YearSpanZipReleaseFor("Flame Brigade - City Tales (2025) (Digital)", owned, MissingBookReleasedIn(missingYear));

            Subject.IsSatisfiedBy(remote, null).Accepted.Should().Be(accepted);
        }

        [Test]
        public void a_full_set_is_rejected_when_the_missing_volume_has_no_release_date()
        {
            var remote = YearSpanZipReleaseFor("Flame Brigade - City Tales (2019-2020)", BookWithFile(Quality.ZIP), MonitoredBookWithoutFiles());

            Subject.IsSatisfiedBy(remote, null).Accepted.Should().BeFalse();
        }
    }

    [TestFixture]
    public class UpgradeDiskSpecificationPackFixture : PackSpecificationFixtureBase<UpgradeDiskSpecification>
    {
        [Test]
        public void pack_should_be_accepted_when_no_mapped_book_has_a_file()
        {
            var remote = ZipReleaseFor(BookWithoutFiles(), BookWithoutFiles(), BookWithoutFiles());

            Subject.IsSatisfiedBy(remote, null).Accepted.Should().BeTrue();
        }

        [Test]
        public void pack_should_be_accepted_when_owned_files_are_upgradable()
        {
            var remote = ZipReleaseFor(BookWithFile(Quality.CBZ), BookWithFile(Quality.CBZ), BookWithoutFiles());

            Subject.IsSatisfiedBy(remote, null).Accepted.Should().BeTrue();
        }

        [Test]
        public void pack_should_be_rejected_when_any_mapped_book_has_an_equal_file()
        {
            var remote = ZipReleaseFor(BookWithFile(Quality.ZIP), BookWithoutFiles(), BookWithoutFiles());

            Subject.IsSatisfiedBy(remote, null).Accepted.Should().BeFalse();
        }

        [Test]
        public void single_book_with_equal_file_should_be_rejected()
        {
            var remote = ZipReleaseFor(BookWithFile(Quality.ZIP));

            Subject.IsSatisfiedBy(remote, null).Accepted.Should().BeFalse();
        }

        // A pack that fills a missing volume (2026-11-30), as the cutoff twin above. A pack graded by wording
        // alone fills the volume too: the file the missing volume gets is what a single guessed release gives it.
        [Test]
        public void a_ranged_pack_that_fills_a_monitored_missing_volume_is_accepted_though_a_sibling_has_an_equal_file()
        {
            var remote = RangedZipReleaseFor(BookWithFile(Quality.ZIP), BookWithFile(Quality.ZIP), MonitoredBookWithoutFiles());

            Subject.IsSatisfiedBy(remote, null).Accepted.Should().BeTrue();
        }

        [Test]
        public void a_ranged_guessed_pack_that_fills_a_monitored_missing_volume_is_accepted()
        {
            var remote = RangedZipReleaseFor(BookWithFile(Quality.ZIP), MonitoredBookWithoutFiles());
            remote.ParsedBookInfo.Quality.QualityDetectionSource = QualityDetectionSource.Guess;

            Subject.IsSatisfiedBy(remote, null).Accepted.Should().BeTrue();
        }

        [Test]
        public void a_pack_without_an_explicit_range_is_still_rejected_when_a_sibling_has_an_equal_file()
        {
            var remote = ZipReleaseFor(BookWithFile(Quality.ZIP), MonitoredBookWithoutFiles());

            Subject.IsSatisfiedBy(remote, null).Accepted.Should().BeFalse();
        }

        // Full sets (2026-12-29): "Series (2019-2020)" states no volumes, but its years cover the missing one.
        [TestCase("Flame Brigade - City Tales (2019-2020) (Digital)", 2020, true)]
        [TestCase("Flame.Brigade.City.Tales.2019-2020.Digital", 2019, true)]
        [TestCase("Flame Brigade - City Tales (2019-2020) (Digital)", 2022, false)]
        [TestCase("Flame Brigade - City Tales (2019) (Digital)", 2019, false)]
        [TestCase("Flame Brigade - City Tales (2020-2019) (Digital)", 2020, false)]
        [TestCase("Flame Brigade - City Tales [Digital]", 2020, false)]
        public void a_full_set_fills_a_missing_volume_only_when_its_years_cover_that_volume(string title, int released, bool accepted)
        {
            var remote = YearSpanZipReleaseFor(title, BookWithFile(Quality.ZIP), MissingBookReleasedIn(released));

            Subject.IsSatisfiedBy(remote, null).Accepted.Should().Be(accepted);
        }

        // "Series (2025)" is a set, not volume 1, only when the series had several volumes out that year.
        [TestCase(2025, 2025, true)]
        [TestCase(2024, 2025, false)]
        [TestCase(2025, 2026, false)]
        public void a_one_year_set_fills_a_missing_volume_when_several_came_out_that_year(int ownedYear, int missingYear, bool accepted)
        {
            var owned = BookWithFile(Quality.ZIP);
            owned.ReleaseDate = new DateTime(ownedYear, 4, 1, 0, 0, 0, DateTimeKind.Utc);
            var remote = YearSpanZipReleaseFor("Flame Brigade - City Tales (2025) (Digital)", owned, MissingBookReleasedIn(missingYear));

            Subject.IsSatisfiedBy(remote, null).Accepted.Should().Be(accepted);
        }

        [Test]
        public void a_full_set_is_rejected_when_the_missing_volume_has_no_release_date()
        {
            var remote = YearSpanZipReleaseFor("Flame Brigade - City Tales (2019-2020)", BookWithFile(Quality.ZIP), MonitoredBookWithoutFiles());

            Subject.IsSatisfiedBy(remote, null).Accepted.Should().BeFalse();
        }
    }
}
