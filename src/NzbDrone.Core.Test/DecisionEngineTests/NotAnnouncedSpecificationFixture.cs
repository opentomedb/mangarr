using System;
using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using NUnit.Framework;
using NzbDrone.Core.Books;
using NzbDrone.Core.DecisionEngine.Specifications;
using NzbDrone.Core.IndexerSearch.Definitions;
using NzbDrone.Core.MediaFiles;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Qualities;
using NzbDrone.Core.Test.Framework;

namespace NzbDrone.Core.Test.DecisionEngineTests
{
    [TestFixture]
    public class NotAnnouncedSpecificationFixture : CoreTest<NotAnnouncedSpecification>
    {
        private List<Book> _volumes;

        [SetUp]
        public void Setup()
        {
            // Volume 1 is out, 2 is undated, 3 is due, 4 and 5 are not announced.
            var dates = new DateTime?[] { DateTime.UtcNow.AddDays(-90), null, DateTime.UtcNow.AddDays(90), null, null };
            _volumes = dates.Select((d, i) => new Book { Id = i + 1, VolumeNumber = i + 1, ReleaseDate = d }).ToList();
            _volumes.ForEach(v => v.WithEdition(MediaType.Archive));

            Mocker.GetMock<IBookService>().Setup(s => s.GetBooksByAuthor(7)).Returns(_volumes);
        }

        private bool Accepted(SearchCriteriaBase criteria, params int[] numbers)
        {
            var release = new RemoteBook { Author = new Author { Id = 7 }, Books = _volumes.Where(v => numbers.Contains(v.Id)).ToList() };

            return Subject.IsSatisfiedBy(release, criteria).Accepted;
        }

        [Test]
        public void an_unannounced_volume_is_not_taken_from_a_feed_or_a_scheduled_search()
        {
            Accepted(null, 4).Should().BeFalse();
            Accepted(null, 4, 5).Should().BeFalse();
            Accepted(new AuthorSearchCriteria { UserInvokedSearch = false }, 4).Should().BeFalse();
        }

        [Test]
        public void a_search_the_user_started_may_take_it()
        {
            Accepted(new AuthorSearchCriteria { UserInvokedSearch = true }, 4).Should().BeTrue();
        }

        [Test]
        public void other_volumes_are_untouched()
        {
            Accepted(null, 1).Should().BeTrue();
            Accepted(null, 2).Should().BeTrue();
            Accepted(null, 3).Should().BeTrue();
            Accepted(null, 1, 2, 3, 4).Should().BeTrue();
        }

        [Test]
        public void a_volume_on_disk_can_still_be_upgraded()
        {
            _volumes[3].Editions.Value[0].BookFiles = new List<BookFile> { new BookFile { Quality = new QualityModel(Quality.CBZ) } };

            Accepted(null, 4).Should().BeTrue();
        }

        [Test]
        public void a_series_without_any_dates_is_untouched()
        {
            _volumes.ForEach(v => v.ReleaseDate = null);

            Accepted(null, 4).Should().BeTrue();
        }
    }
}
