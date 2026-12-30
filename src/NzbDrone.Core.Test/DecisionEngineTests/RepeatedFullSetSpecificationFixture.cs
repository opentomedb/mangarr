using System;
using System.Collections.Generic;
using FluentAssertions;
using NUnit.Framework;
using NzbDrone.Core.Books;
using NzbDrone.Core.DecisionEngine.Specifications;
using NzbDrone.Core.History;
using NzbDrone.Core.Indexers;
using NzbDrone.Core.MediaFiles;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Qualities;
using NzbDrone.Core.Test.Framework;

namespace NzbDrone.Core.Test.DecisionEngineTests
{
    // Full sets (2026-12-29): a set that names no volumes is tried once. If it did not hold the missing volume,
    // grabbing it again never will.
    [TestFixture]
    public class RepeatedFullSetSpecificationFixture : CoreTest<RepeatedFullSetSpecification>
    {
        private const string Title = "Flame Brigade - City Tales (2019-2020) (Digital)";

        private RemoteBook _set;
        private List<EntityHistory> _grabs;

        [SetUp]
        public void Setup()
        {
            var owned = new Book { Id = 1, Monitored = true, VolumeNumber = 1 };
            owned.WithEdition(MediaType.Archive, new List<BookFile> { new BookFile { Quality = new QualityModel(Quality.CBZ) } });
            var missing = new Book { Id = 2, Monitored = true, VolumeNumber = 2, ReleaseDate = new DateTime(2020, 6, 1, 0, 0, 0, DateTimeKind.Utc) };
            missing.WithEdition(MediaType.Archive);

            _set = new RemoteBook
            {
                Author = new Author { Id = 7 },
                Books = new List<Book> { owned, missing },
                ParsedBookInfo = new ParsedBookInfo { Quality = new QualityModel(Quality.CBZ), VolumeStart = 1, VolumeEnd = 9999 },
                Release = new TorrentInfo { Title = Title, InfoHash = "abcdef", DownloadProtocol = DownloadProtocol.Torrent }
            };

            _grabs = new List<EntityHistory>();
            Mocker.GetMock<IHistoryService>().Setup(s => s.GetByAuthor(7, null)).Returns(_grabs);
        }

        private void GivenGrab(string sourceTitle, string downloadId, EntityHistoryEventType? outcome, Quality quality = null)
        {
            var model = new QualityModel(quality ?? Quality.CBZ);
            _grabs.Add(new EntityHistory { EventType = EntityHistoryEventType.Grabbed, SourceTitle = sourceTitle, DownloadId = downloadId, Quality = model });

            if (outcome.HasValue)
            {
                _grabs.Add(new EntityHistory { EventType = outcome.Value, SourceTitle = sourceTitle, DownloadId = downloadId, Quality = model });
            }
        }

        private bool Accepted => Subject.IsSatisfiedBy(_set, null).Accepted;

        [Test]
        public void a_set_never_grabbed_is_accepted()
        {
            GivenGrab("Flame Brigade - City Tales v01 (2019)", "111", EntityHistoryEventType.BookFileImported);

            Accepted.Should().BeTrue();
        }

        [Test]
        public void a_set_grabbed_before_under_the_same_name_is_rejected()
        {
            GivenGrab("Flame.Brigade.City.Tales.2019-2020.Digital", "111", EntityHistoryEventType.BookFileImported);

            Accepted.Should().BeFalse();
        }

        [Test]
        public void a_set_grabbed_before_as_the_same_torrent_is_rejected()
        {
            GivenGrab("City Tales complete", "ABCDEF", EntityHistoryEventType.BookFileImported);

            Accepted.Should().BeFalse();
        }

        [Test]
        public void a_pack_that_names_its_volumes_is_left_to_the_other_rules()
        {
            _set.ParsedBookInfo.VolumeEnd = 2;
            GivenGrab(Title, "ABCDEF", EntityHistoryEventType.BookFileImported);

            Accepted.Should().BeTrue();
        }

        [Test]
        public void a_set_for_a_series_without_any_file_is_left_to_the_other_rules()
        {
            _set.Books[0].Editions.Value[0].BookFiles = new List<BookFile>();
            GivenGrab(Title, "ABCDEF", EntityHistoryEventType.BookFileImported);

            Accepted.Should().BeTrue();
        }

        [Test]
        public void a_set_whose_files_were_all_turned_away_is_rejected()
        {
            GivenGrab(Title, "111", EntityHistoryEventType.BookImportIncomplete);

            Accepted.Should().BeFalse();
        }

        // A dead post says nothing about what the set holds: another copy of it may be tried.
        [TestCase(EntityHistoryEventType.DownloadFailed)]
        [TestCase(null)]
        public void a_set_whose_download_never_finished_is_accepted(EntityHistoryEventType? outcome)
        {
            GivenGrab(Title, "111", outcome);

            Accepted.Should().BeTrue();
        }

        [Test]
        public void an_audiobook_set_of_the_same_name_does_not_count()
        {
            GivenGrab(Title, "111", EntityHistoryEventType.BookFileImported, Quality.M4B);

            Accepted.Should().BeTrue();
        }
    }
}
