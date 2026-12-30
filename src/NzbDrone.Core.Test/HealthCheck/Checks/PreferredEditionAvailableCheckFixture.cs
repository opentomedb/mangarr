using System.Collections.Generic;
using Moq;
using NUnit.Framework;
using NzbDrone.Core.Books;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.HealthCheck.Checks;
using NzbDrone.Core.Localization;
using NzbDrone.Core.MetadataSource.Gcd;
using NzbDrone.Core.MetadataSource.Manga;
using NzbDrone.Core.Test.Framework;

namespace NzbDrone.Core.Test.HealthCheck.Checks
{
    [TestFixture]
    public class PreferredEditionAvailableCheckFixture : CoreTest<PreferredEditionAvailableCheck>
    {
        private GcdSeries _line;

        [SetUp]
        public void Setup()
        {
            _line = new GcdSeries { GcdSeriesId = 1, Language = "ja", TomeWorkId = "w_1" };

            Mocker.GetMock<ILocalizationService>()
                  .Setup(s => s.GetLocalizedString(It.IsAny<string>()))
                  .Returns("Available: {0}");
            Mocker.GetMock<IConfigService>().SetupGet(s => s.PreferredEditionLanguages).Returns("en");
            Mocker.GetMock<IGcdMetadataService>().Setup(s => s.FindSeriesByTomeId("rl_1")).Returns(_line);
        }

        private void GivenSeries(bool fallback)
        {
            Mocker.GetMock<IAuthorService>()
                  .Setup(s => s.GetAllAuthors())
                  .Returns(new List<Author> { new Author { Id = 1, Metadata = new AuthorMetadata { Name = "Sample Series", TomeLineId = "rl_1", EditionLanguage = "ja", EditionFallback = fallback } } });
        }

        private void GivenEnglishLine(int volumes, int origin = 1)
        {
            Mocker.GetMock<IEditionResolver>()
                  .Setup(s => s.LineInWork(_line, "en"))
                  .Returns(new GcdSeries { GcdSeriesId = 2, Language = "en", TomeWorkId = "w_1", OrigSeriesId = origin, VolumeCount = volumes });
        }

        [Test]
        public void names_a_stand_in_series_whose_language_now_has_volumes()
        {
            GivenSeries(true);
            GivenEnglishLine(1);

            Subject.Check().ShouldBeNotice("Available: Sample Series");
        }

        [Test]
        public void silent_while_there_is_no_such_edition()
        {
            GivenSeries(true);

            Subject.Check().ShouldBeOk();
        }

        // A spin-off with no edition of its own is answered with the main series' line; that is another series.
        [Test]
        public void silent_when_the_edition_is_of_another_series_of_the_work()
        {
            GivenSeries(true);
            GivenEnglishLine(1, origin: 99);

            Subject.Check().ShouldBeOk();
        }

        [Test]
        public void silent_for_an_edition_without_volumes()
        {
            GivenSeries(true);
            GivenEnglishLine(0);

            Subject.Check().ShouldBeOk();
        }

        [Test]
        public void silent_for_a_dismissed_series()
        {
            GivenSeries(true);
            GivenEnglishLine(1);
            Mocker.GetMock<IConfigService>().SetupGet(s => s.DismissedEditionNotices).Returns("rl_0,rl_1");

            Subject.Check().ShouldBeOk();
        }

        // Only what the notice names now: a series that gains an edition later is still announced.
        [Test]
        public void dismissing_keeps_earlier_ones_and_adds_the_named_series()
        {
            GivenSeries(true);
            GivenEnglishLine(1);
            Mocker.GetMock<IConfigService>().SetupGet(s => s.DismissedEditionNotices).Returns("rl_0");

            Subject.Dismiss();

            Mocker.GetMock<IConfigService>().VerifySet(s => s.DismissedEditionNotices = "rl_0,rl_1");
        }

        [Test]
        public void silent_for_a_series_whose_edition_was_chosen()
        {
            GivenSeries(false);
            GivenEnglishLine(1);

            Subject.Check().ShouldBeOk();
        }
    }
}
