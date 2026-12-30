using System;
using System.Collections.Generic;
using FluentAssertions;
using NUnit.Framework;
using NzbDrone.Core.Books;
using NzbDrone.Core.Books.Chapters;
using NzbDrone.Core.Indexers;
using NzbDrone.Core.Indexers.Newznab;
using NzbDrone.Core.IndexerSearch.Definitions;

namespace NzbDrone.Core.Test.BookTests
{
    // Side volumes (2026-12-29): 4.5 is a volume of the series, but says nothing about the whole ones around it.
    [TestFixture]
    public class SideVolumeFixture
    {
        private static readonly DateTime Now = new DateTime(2026, 12, 29);

        private static Book Volume(double number, DateTime? date = null)
        {
            return new Book { VolumeNumber = number, ReleaseDate = date };
        }

        [Test]
        public void a_released_side_volume_does_not_make_the_undated_whole_one_before_it_released()
        {
            var third = Volume(3);
            var series = new List<Book> { Volume(1, Now.AddYears(-2)), Volume(2, Now.AddYears(-1)), third, Volume(3.1, Now.AddDays(-30)) };

            VolumeReleases.IsReleased(third, series, AuthorStatusType.Continuing, false, Now).Should().BeFalse();
            VolumeReleases.IsNotAnnounced(third, series, false).Should().BeTrue();
        }

        [Test]
        public void an_undated_side_volume_is_released_once_a_later_whole_one_is()
        {
            var side = Volume(2.5);

            VolumeReleases.IsReleased(side, new List<Book> { side, Volume(3, Now.AddDays(-1)) }, AuthorStatusType.Continuing, false, Now).Should().BeTrue();
        }

        [Test]
        public void a_dated_side_volume_does_not_date_an_ended_series()
        {
            var first = Volume(1);

            VolumeReleases.IsReleased(first, new List<Book> { first, Volume(1.5, Now.AddYears(-1)) }, AuthorStatusType.Ended, false, Now).Should().BeTrue();
        }

        [Test]
        public void the_highest_volume_is_a_whole_one()
        {
            ChapterVolumePlanner.HighestVolume(new[] { Volume(12), Volume(13), Volume(99.9) }).Should().Be(13);
        }

        [Test]
        public void a_new_whole_volume_is_new_beside_a_higher_numbered_side_volume()
        {
            var existing = new List<Book> { Volume(13), Volume(99.9) };

            new MonitorNewBookService(NLog.LogManager.GetCurrentClassLogger()).ShouldMonitorNewBook(Volume(14), existing, NewItemMonitorTypes.New).Should().BeTrue();
        }

        // The indexer tiers stop at the first one that answers: a set the decision will refuse is no answer.
        [TestCase("Blade Arc Online v01-11 (Digital)", false)]
        [TestCase("Blade Arc Online", false)]
        [TestCase("Blade Arc Online v04.5 (Digital)", true)]
        [TestCase("Blade Arc Online v04 (Digital)", false)]
        [TestCase("Blade Arc Online v01-4.5 (Digital)", true)]
        public void a_side_volume_search_goes_on_past_a_set_that_does_not_name_it(string title, bool expected)
        {
            var criteria = new BookSearchCriteria { Author = new Author { Metadata = new AuthorMetadata { Name = "Blade Arc Online" } }, VolumeNumber = 4.5 };

            HttpIndexerBase<NewznabSettings>.CountsForVolume(title, 4.5, criteria).Should().Be(expected);
        }

        [Test]
        public void a_whole_volume_search_still_stops_at_a_set()
        {
            var criteria = new BookSearchCriteria { Author = new Author { Metadata = new AuthorMetadata { Name = "Blade Arc Online" } }, VolumeNumber = 4 };

            HttpIndexerBase<NewznabSettings>.CountsForVolume("Blade Arc Online v01-11 (Digital)", 4, criteria).Should().BeTrue();
            HttpIndexerBase<NewznabSettings>.CountsForVolume("Blade Arc Online", 4, criteria).Should().BeTrue();
        }
    }
}
