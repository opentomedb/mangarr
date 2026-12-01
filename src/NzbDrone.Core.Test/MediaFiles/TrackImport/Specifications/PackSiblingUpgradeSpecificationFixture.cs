using System.Collections.Generic;
using FizzWare.NBuilder;
using FluentAssertions;
using Moq;
using NUnit.Framework;
using NzbDrone.Common.Localization;
using NzbDrone.Core.Books;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.CustomFormats;
using NzbDrone.Core.DecisionEngine.Specifications;
using NzbDrone.Core.MediaFiles;
using NzbDrone.Core.MediaFiles.BookImport.Specifications;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Profiles.Qualities;
using NzbDrone.Core.Qualities;
using NzbDrone.Core.Test.CustomFormats;
using NzbDrone.Core.Test.Framework;

namespace NzbDrone.Core.Test.MediaFiles.BookImport.Specifications
{
    // A pack that fills a missing volume (2026-11-30): a file from a download that resolved to several volumes
    // never replaces a library file of equal quality -- the pack was grabbed for the volume it fills, and the
    // siblings it also holds are kept as they are (the 2026-08 pack rule had two packs replacing each other's
    // files on every pass). A single-volume download of equal quality replaces the file as before; a higher
    // quality upgrades from a pack too; a volume without a file takes the pack's file.
    [TestFixture]
    public class PackSiblingUpgradeSpecificationFixture : CoreTest<UpgradeSpecification>
    {
        private LocalBook _file;

        private Author _author;

        [SetUp]
        public void Setup()
        {
            Mocker.Resolve<UpgradableSpecification>();
            CustomFormatsTestHelpers.GivenCustomFormats();

            _author = Builder<Author>.CreateNew()
                .With(a => a.QualityProfile = new QualityProfile
                {
                    Cutoff = Quality.ZIP.Id,
                    Items = Qualities.QualityFixture.GetDefaultQualities(),
                    FormatItems = CustomFormatsTestHelpers.GetSampleFormatItems("None"),
                    MinFormatScore = 0,
                    UpgradeAllowed = true
                })
                .Build();
            var author = _author;

            Mocker.GetMock<ICustomFormatCalculationService>()
                .Setup(x => x.ParseCustomFormat(It.IsAny<BookFile>()))
                .Returns(new List<CustomFormat>());
            Mocker.GetMock<ICustomFormatCalculationService>()
                .Setup(x => x.ParseCustomFormat(It.IsAny<LocalBook>()))
                .Returns(new List<CustomFormat>());

            var book = new Book { Id = 7, Monitored = true };
            var edition = book.WithEdition(MediaType.Archive, new List<BookFile> { new BookFile { Quality = new QualityModel(Quality.CBZ) } });

            _file = new LocalBook
            {
                Path = "/downloads/Series v01-v03/Series v02.cbz",
                Author = author,
                Book = book,
                Edition = edition,
                Quality = new QualityModel(Quality.CBZ)
            };

            Mocker.GetMock<IConfigService>()
                .SetupGet(c => c.DownloadPropersAndRepacks)
                .Returns(ProperDownloadTypes.PreferAndUpgrade);
        }

        [Test]
        public void a_pack_file_for_a_volume_whose_edition_holds_an_equal_file_is_kept()
        {
            _file.FromPack = true;

            var decision = Subject.IsSatisfiedBy(_file, null);

            decision.Accepted.Should().BeFalse();
            UpgradeSpecification.IsPackSiblingKeptRejection(decision.Reason).Should().BeTrue();
        }

        [Test]
        public void a_single_volume_download_of_equal_quality_still_replaces_the_file()
        {
            Subject.IsSatisfiedBy(_file, null).Accepted.Should().BeTrue();
        }

        [Test]
        public void a_pack_file_of_higher_quality_still_upgrades()
        {
            _file.FromPack = true;
            _file.Quality = new QualityModel(Quality.ZIP);

            Subject.IsSatisfiedBy(_file, null).Accepted.Should().BeTrue();
        }

        [Test]
        public void a_pack_file_for_a_volume_without_a_file_is_imported()
        {
            _file.FromPack = true;
            _file.Edition.BookFiles = new List<BookFile>();

            Subject.IsSatisfiedBy(_file, null).Accepted.Should().BeTrue();
        }

        [Test]
        public void a_pack_file_below_the_existing_quality_is_kept_too()
        {
            _file.FromPack = true;
            _file.Edition.BookFiles = new List<BookFile> { new BookFile { Quality = new QualityModel(Quality.ZIP) } };

            var decision = Subject.IsSatisfiedBy(_file, null);

            decision.Accepted.Should().BeFalse();
            UpgradeSpecification.IsPackSiblingKeptRejection(decision.Reason).Should().BeTrue();
        }

        [Test]
        public void a_pack_file_of_higher_quality_is_kept_when_the_profile_forbids_upgrades()
        {
            _author.QualityProfile.Value.UpgradeAllowed = false;
            _file.FromPack = true;
            _file.Quality = new QualityModel(Quality.ZIP);

            var decision = Subject.IsSatisfiedBy(_file, null);

            decision.Accepted.Should().BeFalse();
            UpgradeSpecification.IsPackSiblingKeptRejection(decision.Reason).Should().BeTrue();
        }

        [Test]
        public void a_single_volume_download_below_the_existing_quality_is_still_not_an_upgrade()
        {
            _file.Edition.BookFiles = new List<BookFile> { new BookFile { Quality = new QualityModel(Quality.ZIP) } };

            var decision = Subject.IsSatisfiedBy(_file, null);

            decision.Accepted.Should().BeFalse();
            UpgradeSpecification.IsPackSiblingKeptRejection(decision.Reason).Should().BeFalse();
        }

        // The rendered English is what reaches CompletedDownloadService (ImportResult.Errors), so the
        // prefix test must match the template's English with its argument filled in.
        [Test]
        public void the_kept_rejection_is_recognised_from_its_rendered_english()
        {
            var english = new ServerText("Pack sibling kept: the {0} file already on disk is as good", "CBZ").English;

            english.Should().Be("Pack sibling kept: the CBZ file already on disk is as good");
            UpgradeSpecification.IsPackSiblingKeptRejection(english).Should().BeTrue();
            UpgradeSpecification.IsPackSiblingKeptRejection("Not an upgrade for existing book file(s)").Should().BeFalse();
            UpgradeSpecification.IsPackSiblingKeptRejection(null).Should().BeFalse();
        }
    }
}
