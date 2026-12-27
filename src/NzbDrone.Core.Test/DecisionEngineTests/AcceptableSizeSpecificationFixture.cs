using FluentAssertions;
using NUnit.Framework;
using NzbDrone.Core.DecisionEngine.Specifications;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Qualities;
using NzbDrone.Core.Test.Framework;

namespace NzbDrone.Core.Test.DecisionEngineTests
{
    // The size floor (2026-11-14): a release is measured against its quality definition's
    // MinSize / MaxSize (MB, the Quality Definitions sliders). A 5 MB "volume" is a post with
    // nothing in it, never a book.
    [TestFixture]
    public class AcceptableSizeSpecificationFixture : CoreTest<AcceptableSizeSpecification>
    {
        private RemoteBook _remoteBook;

        [SetUp]
        public void Setup()
        {
            _remoteBook = new RemoteBook
            {
                Release = new ReleaseInfo(),
                ParsedBookInfo = new ParsedBookInfo { Quality = new QualityModel(Quality.CBZ) }
            };
        }

        private void WithDefinition(double? minSize, double? maxSize)
        {
            Mocker.GetMock<IQualityDefinitionService>()
                  .Setup(s => s.Get(Quality.CBZ))
                  .Returns(new QualityDefinition(Quality.CBZ) { MinSize = minSize, MaxSize = maxSize });
        }

        private void WithSizeMb(double megabytes)
        {
            _remoteBook.Release.Size = (long)(megabytes * 1024 * 1024);
        }

        [Test]
        public void should_accept_when_the_size_is_unknown()
        {
            WithDefinition(10, null);
            WithSizeMb(0);

            Subject.IsSatisfiedBy(_remoteBook, null).Accepted.Should().BeTrue();
        }

        [Test]
        public void should_accept_when_no_minimum_is_set()
        {
            WithDefinition(null, null);
            WithSizeMb(1);

            Subject.IsSatisfiedBy(_remoteBook, null).Accepted.Should().BeTrue();
        }

        [Test]
        public void should_accept_when_the_minimum_is_zero()
        {
            WithDefinition(0, null);
            WithSizeMb(1);

            Subject.IsSatisfiedBy(_remoteBook, null).Accepted.Should().BeTrue();
        }

        [Test]
        public void should_reject_a_release_under_the_minimum()
        {
            WithDefinition(10, null);
            WithSizeMb(5);

            var decision = Subject.IsSatisfiedBy(_remoteBook, null);

            decision.Accepted.Should().BeFalse();
            decision.Reason.Should().Contain("smaller than the minimum");
        }

        [Test]
        public void should_accept_a_release_at_the_minimum()
        {
            WithDefinition(10, null);
            WithSizeMb(10);

            Subject.IsSatisfiedBy(_remoteBook, null).Accepted.Should().BeTrue();
        }

        [Test]
        public void should_accept_a_release_above_the_minimum()
        {
            WithDefinition(10, null);
            WithSizeMb(227);

            Subject.IsSatisfiedBy(_remoteBook, null).Accepted.Should().BeTrue();
        }

        [Test]
        public void should_reject_a_release_over_the_maximum()
        {
            WithDefinition(10, 500);
            WithSizeMb(501);

            var decision = Subject.IsSatisfiedBy(_remoteBook, null);

            decision.Accepted.Should().BeFalse();
            decision.Reason.Should().Contain("larger than the maximum");
        }

        [Test]
        public void should_accept_a_release_at_the_maximum()
        {
            WithDefinition(10, 500);
            WithSizeMb(500);

            Subject.IsSatisfiedBy(_remoteBook, null).Accepted.Should().BeTrue();
        }

        [Test]
        public void should_treat_a_zero_maximum_as_unlimited()
        {
            WithDefinition(10, 0);
            WithSizeMb(5000);

            Subject.IsSatisfiedBy(_remoteBook, null).Accepted.Should().BeTrue();
        }

        // Light-novel packs (2026-12-25): "Series v01-17 [Publisher] [Stick]" names no format, so it
        // graded CBZ, and its 140 MB passed a floor meant for one volume. A pack whose title states no
        // format is measured per volume; an ebook group's square-bracketed tag asks for three times that.
        private void WithPack(string title, double start, double end)
        {
            _remoteBook.Release.Title = title;
            _remoteBook.ParsedBookInfo.VolumeStart = start;
            _remoteBook.ParsedBookInfo.VolumeEnd = end;
        }

        [TestCase("Sample Series v01-17 [Seven Seas]", 1, 17, 140)]
        [TestCase("Sample Series v01-17 [Seven Seas] [Stick]", 1, 17, 140)]
        [TestCase("Sample Series v01-07 [Seven Seas] [LuCaZ]", 1, 7, 70)]
        [TestCase("Sample Series v01-08 [Yen Press] [LuCaZ]", 1, 8, 133)]
        public void should_reject_a_pack_of_unstated_format_too_small_per_volume(string title, double start, double end, double size)
        {
            WithDefinition(10, null);
            WithPack(title, start, end);
            WithSizeMb(size);

            var decision = Subject.IsSatisfiedBy(_remoteBook, null);

            decision.Accepted.Should().BeFalse();
            decision.Reason.Should().Contain("per volume");
        }

        [TestCase("Sample Series v01-17 [Seven Seas]", 1, 17, 170)]
        [TestCase("Sample Series v01-08 [Yen Press]", 1, 8, 133)]
        [TestCase("Sample Series Vol. 1-34 (Kodansha) [Stick]", 1, 34, 1020)]
        [TestCase("Sample Series - Vol. 1-25 [PDF]", 1, 25, 70)]
        [TestCase("Sample Series v01-25 [CBZ] [Stick]", 1, 25, 70)]
        [TestCase("Sample Series v01-25 (Manga)", 1, 25, 70)]
        [TestCase("Sample Series v01-25 (2020) (Digital) (Group)", 1, 25, 70)]
        [TestCase("Sample Series (Complete)", 1, 9999, 70)]
        public void should_accept_a_pack_that_can_be_manga(string title, double start, double end, double size)
        {
            WithDefinition(10, null);
            WithPack(title, start, end);
            WithSizeMb(size);

            Subject.IsSatisfiedBy(_remoteBook, null).Accepted.Should().BeTrue();
        }

        // The tag's higher bar never follows a raised minimum past 30 MB; the user's own minimum still holds.
        [TestCase(30, 75, true)]
        [TestCase(30, 29, false)]
        [TestCase(50, 49, false)]
        [TestCase(50, 51, true)]
        [TestCase(5, 14, false)]
        [TestCase(5, 16, true)]
        public void should_cap_the_higher_bar_of_an_ebook_group_tag(double minimum, double perVolume, bool accepted)
        {
            WithDefinition(minimum, null);
            WithPack("Sample Series Vol. 1-34 (Kodansha) [Stick]", 1, 34);
            WithSizeMb(perVolume * 34);

            Subject.IsSatisfiedBy(_remoteBook, null).Accepted.Should().Be(accepted);
        }

        [Test]
        public void should_not_measure_a_pack_per_volume_when_no_minimum_is_set()
        {
            WithDefinition(0, null);
            WithPack("Sample Series v01-17 [Seven Seas] [Stick]", 1, 17);
            WithSizeMb(140);

            Subject.IsSatisfiedBy(_remoteBook, null).Accepted.Should().BeTrue();
        }

        [Test]
        public void should_keep_the_plain_minimum_for_a_single_volume_with_a_group_tag()
        {
            WithDefinition(10, null);
            _remoteBook.Release.Title = "Sample Series v05 [Seven Seas] [Stick]";
            _remoteBook.ParsedBookInfo.VolumeNumber = 5;
            WithSizeMb(16);

            Subject.IsSatisfiedBy(_remoteBook, null).Accepted.Should().BeTrue();
        }
    }
}
