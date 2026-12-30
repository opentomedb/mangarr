using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FluentAssertions;
using Moq;
using NUnit.Framework;
using NzbDrone.Common.Disk;
using NzbDrone.Common.Serializer;
using NzbDrone.Core.Books;
using NzbDrone.Core.Books.Events;
using NzbDrone.Core.Datastore;
using NzbDrone.Core.Download;
using NzbDrone.Core.Download.History;
using NzbDrone.Core.Download.TrackedDownloads;
using NzbDrone.Core.History;
using NzbDrone.Core.Indexers;
using NzbDrone.Core.IndexerSearch.Definitions;
using NzbDrone.Core.MediaFiles;
using NzbDrone.Core.MediaFiles.BookImport;
using NzbDrone.Core.MediaFiles.TorrentInfo;
using NzbDrone.Core.Parser;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Test.Framework;
using NzbDrone.Test.Common;

namespace NzbDrone.Core.Test.Download.TrackedDownloads
{
    [TestFixture]
    public class TrackedDownloadServiceFixture : CoreTest<TrackedDownloadService>
    {
        private void GivenDownloadHistory()
        {
            Mocker.GetMock<IHistoryService>()
                .Setup(s => s.FindByDownloadId(It.Is<string>(sr => sr == "35238")))
                .Returns(new List<EntityHistory>()
                {
                    new EntityHistory()
                    {
                         DownloadId = "35238",
                         SourceTitle = "Audio Author - Audio Book [2018 - FLAC]",
                         AuthorId = 5,
                         BookId = 4,
                    }
                });
        }

        [Test]
        public void should_track_downloads_using_the_source_title_if_it_cannot_be_found_using_the_download_title()
        {
            GivenDownloadHistory();

            var remoteBook = new RemoteBook
            {
                Author = new Author() { Id = 5 },
                Books = new List<Book> { new Book { Id = 4 } },
                ParsedBookInfo = new ParsedBookInfo()
                {
                    BookTitle = "Audio Book",
                    AuthorName = "Audio Author"
                }
            };

            Mocker.GetMock<IParsingService>()
                  .Setup(s => s.Map(It.Is<ParsedBookInfo>(i => i.BookTitle == "Audio Book" && i.AuthorName == "Audio Author"), It.IsAny<int>(), It.IsAny<IEnumerable<int>>()))
                  .Returns(remoteBook);

            var client = new DownloadClientDefinition()
            {
                Id = 1,
                Protocol = DownloadProtocol.Torrent
            };

            var item = new DownloadClientItem()
            {
                Title = "The torrent release folder",
                DownloadId = "35238",
                DownloadClientInfo = new DownloadClientItemClientInfo
                {
                    Protocol = client.Protocol,
                    Id = client.Id,
                    Name = client.Name
                }
            };

            var trackedDownload = Subject.TrackDownload(client, item);

            trackedDownload.Should().NotBeNull();
            trackedDownload.RemoteBook.Should().NotBeNull();
            trackedDownload.RemoteBook.Author.Should().NotBeNull();
            trackedDownload.RemoteBook.Author.Id.Should().Be(5);
            trackedDownload.RemoteBook.Books.First().Id.Should().Be(4);
        }

        // 2026-12-29: "Series, Vol. 12.5" has nothing the generic parser can split.
        [Test]
        public void a_download_added_by_hand_under_a_plain_title_is_mapped_by_its_series_name()
        {
            const string title = "Ember Vale Year 2, Vol. 12.5";
            var mapped = new RemoteBook { Author = new Author { Id = 5 }, Books = new List<Book> { new Book { Id = 4 } }, ParsedBookInfo = new ParsedBookInfo() };
            Mocker.GetMock<IHistoryService>().Setup(s => s.FindByDownloadId(It.IsAny<string>())).Returns(new List<EntityHistory>());
            Mocker.GetMock<IParsingService>().Setup(s => s.MapPlainTitle(title)).Returns(mapped);

            var client = new DownloadClientDefinition { Id = 1, Protocol = DownloadProtocol.Torrent };
            var item = new DownloadClientItem
            {
                Title = title,
                DownloadId = "777",
                DownloadClientInfo = new DownloadClientItemClientInfo { Protocol = client.Protocol, Id = client.Id, Name = "client" }
            };

            Subject.TrackDownload(client, item).RemoteBook.Should().Be(mapped);

            // A removed volume maps it again the same way.
            Subject.Handle(new BookInfoRefreshedEvent(mapped.Author, new List<Book>(), new List<Book>(), mapped.Books));
            Subject.Find("777").RemoteBook.Should().Be(mapped);
        }

        [Test]
        public void should_unmap_tracked_download_if_book_deleted()
        {
            GivenDownloadHistory();

            var remoteBook = new RemoteBook
            {
                Author = new Author() { Id = 5 },
                Books = new List<Book> { new Book { Id = 4 } },
                ParsedBookInfo = new ParsedBookInfo()
                {
                    BookTitle = "Audio Book",
                    AuthorName = "Audio Author"
                }
            };

            Mocker.GetMock<IParsingService>()
                  .Setup(s => s.Map(It.Is<ParsedBookInfo>(i => i.BookTitle == "Audio Book" && i.AuthorName == "Audio Author"), It.IsAny<int>(), It.IsAny<IEnumerable<int>>()))
                  .Returns(remoteBook);

            var client = new DownloadClientDefinition()
            {
                Id = 1,
                Protocol = DownloadProtocol.Torrent
            };

            var item = new DownloadClientItem()
            {
                Title = "Audio Author - Audio Book [2018 - FLAC]",
                DownloadId = "35238",
                DownloadClientInfo = new DownloadClientItemClientInfo
                {
                    Protocol = client.Protocol,
                    Id = client.Id,
                    Name = client.Name
                }
            };

            // get a tracked download in place
            var trackedDownload = Subject.TrackDownload(client, item);
            Subject.GetTrackedDownloads().Should().HaveCount(1);

            // simulate deletion - book no longer maps
            Mocker.GetMock<IParsingService>()
                .Setup(s => s.Map(It.Is<ParsedBookInfo>(i => i.BookTitle == "Audio Book" && i.AuthorName == "Audio Author"), It.IsAny<int>(), It.IsAny<IEnumerable<int>>()))
                .Returns(default(RemoteBook));

            // handle deletion event
            Subject.Handle(new BookInfoRefreshedEvent(remoteBook.Author, new List<Book>(), new List<Book>(), remoteBook.Books));

            // verify download has null remote book
            var trackedDownloads = Subject.GetTrackedDownloads();
            trackedDownloads.Should().HaveCount(1);
            trackedDownloads.First().RemoteBook.Should().BeNull();
        }

        [Test]
        public void should_not_throw_when_processing_deleted_episodes()
        {
            GivenDownloadHistory();

            var remoteEpisode = new RemoteBook
            {
                Author = new Author() { Id = 5 },
                Books = new List<Book> { new Book { Id = 4 } },
                ParsedBookInfo = new ParsedBookInfo()
                {
                    BookTitle = "TV Series"
                }
            };

            Mocker.GetMock<IParsingService>()
                  .Setup(s => s.Map(It.IsAny<ParsedBookInfo>(), It.IsAny<int>(), It.IsAny<List<int>>()))
                  .Returns(default(RemoteBook));

            Mocker.GetMock<IHistoryService>()
                  .Setup(s => s.FindByDownloadId(It.IsAny<string>()))
                  .Returns(new List<EntityHistory>());

            var client = new DownloadClientDefinition()
            {
                Id = 1,
                Protocol = DownloadProtocol.Torrent
            };

            var item = new DownloadClientItem()
            {
                Title = "TV Series - S01E01",
                DownloadId = "12345",
                DownloadClientInfo = new DownloadClientItemClientInfo
                {
                    Id = 1,
                    Type = "Blackhole",
                    Name = "Blackhole Client",
                    Protocol = DownloadProtocol.Torrent
                }
            };

            Subject.TrackDownload(client, item);
            Subject.GetTrackedDownloads().Should().HaveCount(1);

            Mocker.GetMock<IParsingService>()
                  .Setup(s => s.Map(It.IsAny<ParsedBookInfo>(), It.IsAny<int>(), It.IsAny<List<int>>()))
                  .Returns(default(RemoteBook));

            Subject.Handle(new BookInfoRefreshedEvent(remoteEpisode.Author, new List<Book>(), new List<Book>(), remoteEpisode.Books));

            var trackedDownloads = Subject.GetTrackedDownloads();
            trackedDownloads.Should().HaveCount(1);
            trackedDownloads.First().RemoteBook.Should().BeNull();
        }

        [Test]
        public void should_not_throw_when_processing_deleted_series()
        {
            GivenDownloadHistory();

            var remoteEpisode = new RemoteBook
            {
                Author = new Author() { Id = 5 },
                Books = new List<Book> { new Book { Id = 4 } },
                ParsedBookInfo = new ParsedBookInfo()
                {
                    BookTitle = "TV Series",
                }
            };

            Mocker.GetMock<IParsingService>()
                  .Setup(s => s.Map(It.IsAny<ParsedBookInfo>(), It.IsAny<int>(), It.IsAny<List<int>>()))
                  .Returns(default(RemoteBook));

            Mocker.GetMock<IHistoryService>()
                  .Setup(s => s.FindByDownloadId(It.IsAny<string>()))
                  .Returns(new List<EntityHistory>());

            var client = new DownloadClientDefinition()
            {
                Id = 1,
                Protocol = DownloadProtocol.Torrent
            };

            var item = new DownloadClientItem()
            {
                Title = "TV Series - S01E01",
                DownloadId = "12345",
                DownloadClientInfo = new DownloadClientItemClientInfo
                {
                    Id = 1,
                    Type = "Blackhole",
                    Name = "Blackhole Client",
                    Protocol = DownloadProtocol.Torrent
                }
            };

            Subject.TrackDownload(client, item);
            Subject.GetTrackedDownloads().Should().HaveCount(1);

            Mocker.GetMock<IParsingService>()
                  .Setup(s => s.Map(It.IsAny<ParsedBookInfo>(), It.IsAny<int>(), It.IsAny<List<int>>()))
                  .Returns(default(RemoteBook));

            Subject.Handle(new AuthorDeletedEvent(remoteEpisode.Author, true, true));

            var trackedDownloads = Subject.GetTrackedDownloads();
            trackedDownloads.Should().HaveCount(1);
            trackedDownloads.First().RemoteBook.Should().BeNull();
        }

        private static DownloadClientItem LightNovelItem(string title)
        {
            return new DownloadClientItem
            {
                Title = title,
                DownloadId = "35238",
                DownloadClientInfo = new DownloadClientItemClientInfo { Protocol = DownloadProtocol.Torrent, Id = 1, Name = "client" }
            };
        }

        private static RemoteBook LightNovelRemoteBook(MediaType mediaType)
        {
            return new RemoteBook
            {
                Author = new Author { Id = 5 },
                Books = new List<Book> { new Book { Id = 4 } },
                ParsedBookInfo = new ParsedBookInfo { BookTitle = "Overlord Vol. 5", AuthorName = "Kugane Maruyama" },
                MediaType = mediaType
            };
        }

        private void GivenMapsTo(RemoteBook remoteBook)
        {
            Mocker.GetMock<IParsingService>()
                  .Setup(s => s.Map(It.IsAny<ParsedBookInfo>(), It.IsAny<SearchCriteriaBase>()))
                  .Returns(remoteBook);

            Mocker.GetMock<IParsingService>()
                  .Setup(s => s.Map(It.IsAny<ParsedBookInfo>(), It.IsAny<int>(), It.IsAny<IEnumerable<int>>()))
                  .Returns(remoteBook);
        }

        [Test]
        public void should_type_the_queue_item_from_the_grab_history_row_not_the_client_title()
        {
            // A tokenless light-novel title maps Archive from the client's title (no author, no
            // regrade); the grab row carries the class the decision maker actually chose.
            Mocker.GetMock<IHistoryService>()
                .Setup(s => s.FindByDownloadId("35238"))
                .Returns(new List<EntityHistory>
                {
                    new EntityHistory
                    {
                        DownloadId = "35238",
                        SourceTitle = "Overlord Vol. 5",
                        AuthorId = 5,
                        BookId = 4,
                        EventType = EntityHistoryEventType.Grabbed,
                        Data = new Dictionary<string, string> { { EntityHistory.MEDIA_TYPE, "ebook" } }
                    }
                });

            GivenMapsTo(LightNovelRemoteBook(MediaType.Archive));

            var client = new DownloadClientDefinition { Id = 1, Protocol = DownloadProtocol.Torrent };
            var trackedDownload = Subject.TrackDownload(client, LightNovelItem("Kugane Maruyama - Overlord Vol. 5 [2019]"));

            trackedDownload.RemoteBook.Should().NotBeNull();
            trackedDownload.RemoteBook.MediaType.Should().Be(MediaType.Ebook);
        }

        [Test]
        public void should_keep_the_title_derived_media_type_when_there_is_no_history()
        {
            Mocker.GetMock<IHistoryService>()
                .Setup(s => s.FindByDownloadId(It.IsAny<string>()))
                .Returns(new List<EntityHistory>());

            GivenMapsTo(LightNovelRemoteBook(MediaType.Audio));

            var client = new DownloadClientDefinition { Id = 1, Protocol = DownloadProtocol.Torrent };
            var trackedDownload = Subject.TrackDownload(client, LightNovelItem("Kugane Maruyama - Overlord Vol. 5 [2019] [M4B]"));

            trackedDownload.RemoteBook.MediaType.Should().Be(MediaType.Audio);
        }

        // Light-novel audio (2026-09-18, D4): the history-path re-parse gets the grab row's media type,
        // so an Audible-named release the generic parser cannot read is bridged to the grabbed volume
        // and the queue item carries its RemoteBook. The parser is static, so the pin sits at the seam
        // the fixture sees: Map receives the bridge's ParsedBookInfo (the series by name, the volume by
        // number, ReleaseTitle set) for an audio grab row and never for an ebook one -- the bridge
        // stays Audio-only.
        //
        // The title is "<Series>: <Audible title>" (final review, 2026-09-20): T2's ebook bridge keys
        // "<Subtitle> (<Series> <N>)", the shape this case used before, so an ebook grab of THAT title
        // bridged too and the case stopped pinning anything. The series in front of the product name
        // is an audiobook key ("<Series> <Audible title>") and no ebook key: every ebook key either
        // ends in the volume number or is a stored name alone. A colon rather than " - " keeps the
        // generic parser off it (it reads "<Author> - <Book>", and then no bridge runs at all), and
        // rather than a parenthetical, whose dropped reading would be the bare series name -- which
        // the whole-series batch bridge claims before either volume bridge is reached.
        private static Author LightNovelSeries()
        {
            return new Author
            {
                Id = 1,
                CleanName = "bladearconline~ln",
                AuthorMetadataId = 1,
                Metadata = new AuthorMetadata { Name = "Blade Arc Online", ForeignAuthorId = "local-blade-arc-online~ln", Aliases = new List<string> { "SAO" } }
            };
        }

        private static Book LightNovelVolume(double number, string subtitle, string audiobookTitle)
        {
            var book = new Book
            {
                Id = (int)number,
                Title = $"Blade Arc Online Vol. {number}",
                ForeignBookId = $"local-blade-arc-online~ln-v{number}",
                VolumeNumber = number,
                Subtitle = subtitle,
                AuthorMetadataId = 1
            };

            book.Editions = new List<Edition>
            {
                new Edition { BookId = book.Id, MediaType = MediaType.Ebook, Title = book.Title, Monitored = true },
                new Edition { BookId = book.Id, MediaType = MediaType.Audio, Title = book.Title, AudiobookTitle = audiobookTitle, Monitored = true }
            };

            return book;
        }

        [TestCase("audio", true)]
        [TestCase("ebook", false)]
        public void should_bridge_an_audible_named_history_title_for_an_audio_grab_only(string grabbedMediaType, bool bridged)
        {
            const string title = "Blade Arc Online: Blade Arc Online 21: Unital Ring I [M4B]";
            var sao = LightNovelSeries();
            var vol21 = LightNovelVolume(21, "Unital Ring I", "Blade Arc Online 21: Unital Ring I");

            Mocker.GetMock<IHistoryService>()
                .Setup(s => s.FindByDownloadId("35238"))
                .Returns(new List<EntityHistory>
                {
                    new EntityHistory
                    {
                        DownloadId = "35238",
                        SourceTitle = title,
                        AuthorId = sao.Id,
                        BookId = vol21.Id,
                        Author = sao,
                        Book = vol21,
                        EventType = EntityHistoryEventType.Grabbed,
                        Data = new Dictionary<string, string> { { EntityHistory.MEDIA_TYPE, grabbedMediaType } }
                    }
                });

            // Only the bridge parses this title to this shape; nothing else reaches Map.
            Mocker.GetMock<IParsingService>()
                  .Setup(s => s.Map(It.Is<ParsedBookInfo>(i => i.AuthorName == "Blade Arc Online" && i.VolumeNumber == 21 && i.ReleaseTitle == title), sao.Id, It.IsAny<IEnumerable<int>>()))
                  .Returns(new RemoteBook { Author = sao, Books = new List<Book> { vol21 }, ParsedBookInfo = new ParsedBookInfo { AuthorName = "Blade Arc Online", VolumeNumber = 21 } });

            var client = new DownloadClientDefinition { Id = 1, Protocol = DownloadProtocol.Torrent };
            var trackedDownload = Subject.TrackDownload(client, LightNovelItem(title));

            trackedDownload.Should().NotBeNull();

            if (bridged)
            {
                trackedDownload.RemoteBook.Should().NotBeNull();
                trackedDownload.RemoteBook.Books.Should().ContainSingle().Which.Should().BeSameAs(vol21);
                trackedDownload.RemoteBook.MediaType.Should().Be(MediaType.Audio);
            }
            else
            {
                trackedDownload.RemoteBook.Should().BeNull();
            }
        }

        // Grab-trusted mapping (2026-09-20): the client's title alone is ambiguous between
        // look-alike series -- "Blade Arc Online Progressive - Canon of the Golden Rule v01 [2024]"
        // parses as Blade Arc Online Progressive v1 -- so a grabbed download is mapped from its
        // own grab row. The first two cases are the proof as a pair: the SAME download title maps
        // to the look-alike when there is no grab, and to the grabbed series when there is one.
        private const string LookAlikeTitle = "Blade Arc Online Progressive - Canon of the Golden Rule v01 [2024]";

        private static RemoteBook LookAlikeRemoteBook()
        {
            return new RemoteBook
            {
                Author = new Author { Id = 24 },
                Books = new List<Book> { new Book { Id = 100 } },
                ParsedBookInfo = new ParsedBookInfo { BookTitle = "Blade Arc Online Progressive" }
            };
        }

        private static RemoteBook GrabbedRemoteBook()
        {
            return new RemoteBook
            {
                Author = new Author { Id = 92 },
                Books = new List<Book> { new Book { Id = 500 } },
                ParsedBookInfo = new ParsedBookInfo { BookTitle = "Canon of the Golden Rule" }
            };
        }

        private void GivenGrabbedHistory(string sourceTitle)
        {
            Mocker.GetMock<IHistoryService>()
                .Setup(s => s.FindByDownloadId("35238"))
                .Returns(new List<EntityHistory>
                {
                    new EntityHistory
                    {
                        DownloadId = "35238",
                        SourceTitle = sourceTitle,
                        AuthorId = 92,
                        BookId = 500,
                        EventType = EntityHistoryEventType.Grabbed
                    }
                });
        }

        [Test]
        public void should_map_from_the_grab_history_before_the_download_title()
        {
            GivenGrabbedHistory(LookAlikeTitle);

            Mocker.GetMock<IParsingService>()
                  .Setup(s => s.Map(It.IsAny<ParsedBookInfo>(), It.IsAny<SearchCriteriaBase>()))
                  .Returns(LookAlikeRemoteBook());

            Mocker.GetMock<IParsingService>()
                  .Setup(s => s.Map(It.IsAny<ParsedBookInfo>(), 92, It.IsAny<IEnumerable<int>>()))
                  .Returns(GrabbedRemoteBook());

            var client = new DownloadClientDefinition { Id = 1, Protocol = DownloadProtocol.Torrent };
            var trackedDownload = Subject.TrackDownload(client, LightNovelItem(LookAlikeTitle));

            trackedDownload.RemoteBook.Should().NotBeNull();
            trackedDownload.RemoteBook.Author.Id.Should().Be(92);
            trackedDownload.RemoteBook.Books.Select(b => b.Id).Should().BeEquivalentTo(new[] { 500 });

            Mocker.GetMock<IParsingService>()
                  .Verify(s => s.Map(It.IsAny<ParsedBookInfo>(), 92, It.Is<IEnumerable<int>>(ids => ids.SequenceEqual(new[] { 500 }))), Times.Once());

            Mocker.GetMock<IParsingService>()
                  .Verify(s => s.Map(It.IsAny<ParsedBookInfo>(), It.IsAny<SearchCriteriaBase>()), Times.Never());
        }

        [Test]
        public void should_map_from_the_download_title_when_there_is_no_history()
        {
            Mocker.GetMock<IHistoryService>()
                .Setup(s => s.FindByDownloadId(It.IsAny<string>()))
                .Returns(new List<EntityHistory>());

            Mocker.GetMock<IParsingService>()
                  .Setup(s => s.Map(It.IsAny<ParsedBookInfo>(), It.IsAny<SearchCriteriaBase>()))
                  .Returns(LookAlikeRemoteBook());

            var client = new DownloadClientDefinition { Id = 1, Protocol = DownloadProtocol.Torrent };
            var trackedDownload = Subject.TrackDownload(client, LightNovelItem(LookAlikeTitle));

            trackedDownload.RemoteBook.Should().NotBeNull();
            trackedDownload.RemoteBook.Author.Id.Should().Be(24);
            trackedDownload.RemoteBook.Books.Select(b => b.Id).Should().BeEquivalentTo(new[] { 100 });

            Mocker.GetMock<IParsingService>()
                  .Verify(s => s.Map(It.IsAny<ParsedBookInfo>(), It.IsAny<SearchCriteriaBase>()), Times.Once());
        }

        // Final review M1 (2026-09-20): an orphan grab row -- a grabbed book deleted while its
        // author remains, until the housekeeper runs -- makes the book lookup throw on the
        // repository's row-count check. The download must stay in the queue, mapped from its
        // title, not vanish from it.
        [Test]
        public void should_map_from_the_download_title_when_the_grab_row_no_longer_resolves()
        {
            GivenGrabbedHistory(LookAlikeTitle);

            Mocker.GetMock<IParsingService>()
                  .Setup(s => s.Map(It.IsAny<ParsedBookInfo>(), 92, It.IsAny<IEnumerable<int>>()))
                  .Throws(new InvalidOperationException("Expected query to return 1 rows but returned 0"));

            Mocker.GetMock<IParsingService>()
                  .Setup(s => s.Map(It.IsAny<ParsedBookInfo>(), It.IsAny<SearchCriteriaBase>()))
                  .Returns(LookAlikeRemoteBook());

            var client = new DownloadClientDefinition { Id = 1, Protocol = DownloadProtocol.Torrent };
            var trackedDownload = Subject.TrackDownload(client, LightNovelItem(LookAlikeTitle));

            trackedDownload.Should().NotBeNull();
            trackedDownload.RemoteBook.Should().NotBeNull();
            trackedDownload.RemoteBook.Author.Id.Should().Be(24);
            trackedDownload.RemoteBook.Books.Select(b => b.Id).Should().BeEquivalentTo(new[] { 100 });

            Mocker.GetMock<IParsingService>()
                  .Verify(s => s.Map(It.IsAny<ParsedBookInfo>(), It.IsAny<SearchCriteriaBase>()), Times.Once());
        }

        [Test]
        public void should_fall_back_to_the_source_title_when_the_download_title_does_not_parse()
        {
            // A hash-named torrent folder: ParseBookTitle rejects it, so the mapping is built from
            // the grab row's own source title. The row carries no lazy-loaded Author/Book, so the
            // Audible bridge cannot stand in for the source-title parse here.
            GivenGrabbedHistory(LookAlikeTitle);

            Mocker.GetMock<IParsingService>()
                  .Setup(s => s.Map(It.Is<ParsedBookInfo>(i => i.ReleaseTitle == LookAlikeTitle), 92, It.IsAny<IEnumerable<int>>()))
                  .Returns(GrabbedRemoteBook());

            var client = new DownloadClientDefinition { Id = 1, Protocol = DownloadProtocol.Torrent };
            var trackedDownload = Subject.TrackDownload(client, LightNovelItem("3fa9bd2e7c1148d0a6b5e4f70921cc83"));

            trackedDownload.RemoteBook.Should().NotBeNull();
            trackedDownload.RemoteBook.Author.Id.Should().Be(92);
            trackedDownload.RemoteBook.Books.Select(b => b.Id).Should().BeEquivalentTo(new[] { 500 });
        }

        // Monthly packs: one torrent, one Grabbed row per volume across several series, each naming its file.
        private static EntityHistory PackGrab(int authorId, int bookId, string file, int index)
        {
            return new EntityHistory
            {
                DownloadId = "PACKHASH",
                SourceTitle = "Viz Manga Volumes Update 2026-10 (Digital)",
                AuthorId = authorId,
                BookId = bookId,
                EventType = EntityHistoryEventType.Grabbed,
                Data = new Dictionary<string, string>
                {
                    { EntityHistory.MEDIA_TYPE, "archive" },
                    { "PackFile", file },
                    { "PackFileIndex", index.ToString() }
                }
            };
        }

        private List<EntityHistory> GivenPackGrabs(params EntityHistory[] rows)
        {
            var history = rows.ToList();

            Mocker.GetMock<IHistoryService>()
                .Setup(s => s.FindByDownloadId("PACKHASH"))
                .Returns(() => history.ToList());

            Mocker.GetMock<IParsingService>()
                .Setup(s => s.Map(It.IsAny<ParsedBookInfo>(), It.IsAny<int>(), It.IsAny<IEnumerable<int>>()))
                .Returns<ParsedBookInfo, int, IEnumerable<int>>((info, authorId, bookIds) => new RemoteBook
                {
                    ParsedBookInfo = info,
                    Author = new Author { Id = authorId },
                    Books = bookIds.Select(id => new Book { Id = id }).ToList()
                });

            return history;
        }

        private static DownloadClientItem PackItem()
        {
            return new DownloadClientItem
            {
                Title = "Viz Manga Volumes Update 2026-10 (Digital)",
                DownloadId = "PACKHASH",
                DownloadClientInfo = new DownloadClientItemClientInfo { Protocol = DownloadProtocol.Torrent, Id = 1, Name = "qBittorrent" }
            };
        }

        [Test]
        public void should_rebuild_the_pack_files_of_a_pack_download_from_its_grab_rows()
        {
            GivenPackGrabs(PackGrab(1, 11, "Golem No. 8 - Relax v02 (2026) (Digital) (Rillant).cbz", 4),
                           PackGrab(2, 21, "Majutsu Kaiten v28 (2026) (Digital) (Rillant).cbz", 9),
                           PackGrab(1, 12, "Golem No. 8 v15 (2026) (Digital) (Rillant).cbz", 5));

            var client = new DownloadClientDefinition { Id = 1, Protocol = DownloadProtocol.Torrent };
            var trackedDownload = Subject.TrackDownload(client, PackItem());

            trackedDownload.RemoteBook.Books.Select(b => b.Id).Should().BeEquivalentTo(new[] { 11, 12, 21 });
            trackedDownload.RemoteBook.PackFiles.Should().BeEquivalentTo(new Dictionary<int, TorrentFileEntry>
            {
                { 11, new TorrentFileEntry(4, "Golem No. 8 - Relax v02 (2026) (Digital) (Rillant).cbz", 0) },
                { 12, new TorrentFileEntry(5, "Golem No. 8 v15 (2026) (Digital) (Rillant).cbz", 0) },
                { 21, new TorrentFileEntry(9, "Majutsu Kaiten v28 (2026) (Digital) (Rillant).cbz", 0) }
            });
        }

        [Test]
        public void should_not_set_pack_files_for_a_normal_grab()
        {
            Mocker.GetMock<IHistoryService>()
                .Setup(s => s.FindByDownloadId("35238"))
                .Returns(new List<EntityHistory>
                {
                    new EntityHistory { DownloadId = "35238", SourceTitle = "Audio Author - Audio Book [2018 - FLAC]", AuthorId = 5, BookId = 4, EventType = EntityHistoryEventType.Grabbed }
                });

            GivenMapsTo(new RemoteBook { Author = new Author { Id = 5 }, Books = new List<Book> { new Book { Id = 4 } }, ParsedBookInfo = new ParsedBookInfo() });

            var client = new DownloadClientDefinition { Id = 1, Protocol = DownloadProtocol.Torrent };
            var trackedDownload = Subject.TrackDownload(client, LightNovelItem("Audio Author - Audio Book [2018 - FLAC]"));

            trackedDownload.RemoteBook.PackFiles.Should().BeNull();
        }

        [Test]
        public void should_track_an_imported_pack_again_when_another_of_its_volumes_is_grabbed()
        {
            var history = GivenPackGrabs(PackGrab(1, 11, "Golem No. 8 - Relax v02 (2026) (Digital) (Rillant).cbz", 4));

            Mocker.GetMock<IDownloadHistoryService>()
                .Setup(s => s.GetLatestDownloadHistoryItem("PACKHASH"))
                .Returns(new DownloadHistory { EventType = DownloadHistoryEventType.DownloadImported });

            var client = new DownloadClientDefinition { Id = 1, Protocol = DownloadProtocol.Torrent };
            Subject.TrackDownload(client, PackItem()).State.Should().Be(TrackedDownloadState.Imported);

            // Another volume's file in the same, already-loaded torrent is selected (a later pack grab).
            history.Insert(0, PackGrab(2, 21, "Majutsu Kaiten v28 (2026) (Digital) (Rillant).cbz", 9));

            Mocker.GetMock<IDownloadHistoryService>()
                .Setup(s => s.GetLatestDownloadHistoryItem("PACKHASH"))
                .Returns(new DownloadHistory { EventType = DownloadHistoryEventType.DownloadGrabbed });

            var grab = new RemoteBook
            {
                Books = new List<Book> { new Book { Id = 21 } },
                PackFiles = new Dictionary<int, TorrentFileEntry> { { 21, new TorrentFileEntry(9, "Majutsu Kaiten v28 (2026) (Digital) (Rillant).cbz", 1000) } }
            };

            Subject.Handle(new BookGrabbedEvent(grab) { DownloadId = "PACKHASH" });

            var trackedDownload = Subject.TrackDownload(client, PackItem());

            trackedDownload.State.Should().Be(TrackedDownloadState.Downloading);
            trackedDownload.RemoteBook.PackFiles.Keys.Should().BeEquivalentTo(new[] { 11, 21 });
        }

        private void GivenPackImport(DownloadClientItem item)
        {
            var root = item.OutputPath.FullPath;
            Mocker.GetMock<IHistoryService>().Setup(s => s.MostRecentForDownloadId("PACKHASH")).Returns(new EntityHistory { DownloadId = "PACKHASH", EventType = EntityHistoryEventType.Grabbed });
            Mocker.GetMock<IProvideImportItemService>()
                .Setup(s => s.ProvideImportItem(It.IsAny<DownloadClientItem>(), It.IsAny<DownloadClientItem>()))
                .Returns<DownloadClientItem, DownloadClientItem>((i, p) => i);
            Mocker.GetMock<IDiskProvider>().Setup(s => s.FolderExists(root)).Returns(true);
            Mocker.GetMock<IDiskProvider>().Setup(s => s.FileExists(It.IsAny<string>())).Returns(true);
            Mocker.GetMock<IDownloadedBooksImportService>()
                .Setup(v => v.ProcessPath(It.IsAny<string>(), It.IsAny<ImportMode>(), It.IsAny<Author>(), It.IsAny<DownloadClientItem>(), It.IsAny<Book>()))
                .Returns<string, ImportMode, Author, DownloadClientItem, Book>((path, mode, author, i, book) => new List<ImportResult>
                {
                    new ImportResult(new ImportDecision<LocalBook>(new LocalBook { Path = path, Author = author, Book = book }))
                });
        }

        private static DownloadClientItem CompletedPackItem()
        {
            var item = PackItem();
            item.Status = DownloadItemStatus.Completed;
            item.OutputPath = new OsPath(@"C:\Downloads\Viz Pack".AsOsAgnostic());
            return item;
        }

        [Test]
        public void a_pack_with_a_deleted_volume_still_tracks_and_imports_the_others()
        {
            const string kaijuFile = "Golem No. 8 - Relax v02 (2026) (Digital) (Rillant).cbz";
            const string jujutsuFile = "Majutsu Kaiten v28 (2026) (Digital) (Rillant).cbz";
            GivenPackGrabs(PackGrab(2, 21, jujutsuFile, 9), PackGrab(1, 11, kaijuFile, 4));

            // Book 21 was deleted (its series remains): loading it with the others throws, as BasicRepository.Get does.
            Mocker.GetMock<IParsingService>()
                .Setup(s => s.Map(It.IsAny<ParsedBookInfo>(), It.IsAny<int>(), It.Is<IEnumerable<int>>(ids => ids.Contains(21))))
                .Throws(new ApplicationException("Expected query to return 2 rows but returned 1"));
            Mocker.GetMock<IBookService>().Setup(s => s.GetBook(11)).Returns(new Book { Id = 11 });
            Mocker.GetMock<IBookService>().Setup(s => s.GetBook(21)).Throws(new ModelNotFoundException(typeof(Book), 21));

            var client = new DownloadClientDefinition { Id = 1, Protocol = DownloadProtocol.Torrent };
            var item = CompletedPackItem();
            var trackedDownload = Subject.TrackDownload(client, item);

            trackedDownload.RemoteBook.Should().NotBeNull();
            trackedDownload.RemoteBook.Books.Select(b => b.Id).Should().Equal(11);
            trackedDownload.RemoteBook.PackFiles.Keys.Should().Equal(11);

            GivenPackImport(item);
            var completed = Mocker.Resolve<CompletedDownloadService>();
            completed.Check(trackedDownload);
            completed.Import(trackedDownload);

            Mocker.GetMock<IDownloadedBooksImportService>()
                .Verify(v => v.ProcessPath(Path.Combine(item.OutputPath.FullPath, kaijuFile), ImportMode.Copy, It.IsAny<Author>(), item, It.Is<Book>(b => b.Id == 11)), Times.Once());
            Mocker.GetMock<IDownloadedBooksImportService>()
                .Verify(v => v.ProcessPath(Path.Combine(item.OutputPath.FullPath, jujutsuFile), It.IsAny<ImportMode>(), It.IsAny<Author>(), It.IsAny<DownloadClientItem>(), It.IsAny<Book>()), Times.Never());
            trackedDownload.State.Should().Be(TrackedDownloadState.Imported);
        }

        [Test]
        public void a_pack_leaves_its_already_imported_volumes_out_of_the_mapping()
        {
            var history = GivenPackGrabs(PackGrab(2, 21, "Majutsu Kaiten v28 (2026) (Digital) (Rillant).cbz", 9),
                                         PackGrab(1, 11, "Golem No. 8 - Relax v02 (2026) (Digital) (Rillant).cbz", 4));
            history.Add(new EntityHistory { DownloadId = "PACKHASH", BookId = 11, AuthorId = 1, EventType = EntityHistoryEventType.BookFileImported });

            var client = new DownloadClientDefinition { Id = 1, Protocol = DownloadProtocol.Torrent };
            var trackedDownload = Subject.TrackDownload(client, PackItem());

            trackedDownload.RemoteBook.Books.Select(b => b.Id).Should().Equal(21);
            trackedDownload.RemoteBook.PackFiles.Keys.Should().Equal(21);
        }

        [Test]
        public void a_pack_with_every_volume_imported_settles_without_a_folder_import()
        {
            const string kaijuFile = "Golem No. 8 - Relax v02 (2026) (Digital) (Rillant).cbz";
            var history = GivenPackGrabs(PackGrab(1, 11, kaijuFile, 4));
            history.Add(new EntityHistory { DownloadId = "PACKHASH", BookId = 11, AuthorId = 1, EventType = EntityHistoryEventType.BookFileImported });

            var client = new DownloadClientDefinition { Id = 1, Protocol = DownloadProtocol.Torrent };
            var item = CompletedPackItem();
            var trackedDownload = Subject.TrackDownload(client, item);

            trackedDownload.RemoteBook.Books.Should().BeEmpty();
            trackedDownload.RemoteBook.PackFiles.Should().BeEmpty();

            GivenPackImport(item);
            trackedDownload.State = TrackedDownloadState.ImportPending;
            Mocker.Resolve<CompletedDownloadService>().Import(trackedDownload);

            Mocker.GetMock<IDownloadedBooksImportService>()
                .Verify(v => v.ProcessPath(It.IsAny<string>(), It.IsAny<ImportMode>(), It.IsAny<Author>(), It.IsAny<DownloadClientItem>(), It.IsAny<Book>()), Times.Never());
            trackedDownload.State.Should().Be(TrackedDownloadState.Imported);
        }

        // A completed two-series pack waiting to import; the event under test then changes its mapping.
        private TrackedDownload GivenImportPendingPack(List<EntityHistory> history, DownloadClientItem item)
        {
            Mocker.GetMock<IDownloadHistoryService>()
                .Setup(s => s.GetLatestDownloadHistoryItem("PACKHASH"))
                .Returns(new DownloadHistory { EventType = DownloadHistoryEventType.DownloadGrabbed });
            GivenPackImport(item);

            var client = new DownloadClientDefinition { Id = 1, Protocol = DownloadProtocol.Torrent };
            var trackedDownload = Subject.TrackDownload(client, item);
            Mocker.Resolve<CompletedDownloadService>().Check(trackedDownload);
            trackedDownload.State.Should().Be(TrackedDownloadState.ImportPending);

            return trackedDownload;
        }

        private void ImportRetrackedPack(DownloadClientItem item, string remainingFile, int remainingBookId)
        {
            var client = new DownloadClientDefinition { Id = 1, Protocol = DownloadProtocol.Torrent };
            var trackedDownload = Subject.TrackDownload(client, item);
            var completed = Mocker.Resolve<CompletedDownloadService>();
            completed.Check(trackedDownload);
            completed.Import(trackedDownload);

            var root = item.OutputPath.FullPath;
            Mocker.GetMock<IDownloadedBooksImportService>()
                .Verify(v => v.ProcessPath(Path.Combine(root, remainingFile), ImportMode.Copy, It.IsAny<Author>(), item, It.Is<Book>(b => b.Id == remainingBookId)), Times.Once());
            Mocker.GetMock<IDownloadedBooksImportService>()
                .Verify(v => v.ProcessPath(It.IsAny<string>(), It.IsAny<ImportMode>(), It.IsAny<Author>(), It.IsAny<DownloadClientItem>(), It.IsAny<Book>()), Times.Once());
            Mocker.GetMock<IDownloadedBooksImportService>()
                .Verify(v => v.ProcessPath(root, It.IsAny<ImportMode>(), It.IsAny<Author>(), It.IsAny<DownloadClientItem>(), It.IsAny<Book>()), Times.Never());
        }

        [Test]
        public void a_pack_with_a_volume_removed_by_a_refresh_is_retracked_from_its_grab_rows()
        {
            const string kaijuFile = "Golem No. 8 - Relax v02 (2026) (Digital) (Rillant).cbz";
            const string jujutsuFile = "Majutsu Kaiten v28 (2026) (Digital) (Rillant).cbz";
            var history = GivenPackGrabs(PackGrab(2, 21, jujutsuFile, 9), PackGrab(1, 11, kaijuFile, 4));
            var item = CompletedPackItem();
            GivenImportPendingPack(history, item);

            // The refresh removes Jujutsu's volume; its grab row goes with the book (history joins Books).
            history.RemoveAll(h => h.BookId == 21);
            Subject.Handle(new BookInfoRefreshedEvent(new Author { Id = 2 }, new List<Book>(), new List<Book>(), new List<Book> { new Book { Id = 21 } }));

            ImportRetrackedPack(item, kaijuFile, 11);
        }

        [Test]
        public void a_pack_whose_series_is_deleted_is_retracked_from_its_grab_rows()
        {
            const string kaijuFile = "Golem No. 8 - Relax v02 (2026) (Digital) (Rillant).cbz";
            const string jujutsuFile = "Majutsu Kaiten v28 (2026) (Digital) (Rillant).cbz";
            var history = GivenPackGrabs(PackGrab(2, 21, jujutsuFile, 9), PackGrab(1, 11, kaijuFile, 4));
            var item = CompletedPackItem();
            var trackedDownload = GivenImportPendingPack(history, item);
            trackedDownload.RemoteBook.Author.Id.Should().Be(2);

            // Deleting the pack's mapped series deletes its history rows too.
            history.RemoveAll(h => h.AuthorId == 2);
            Subject.Handle(new AuthorDeletedEvent(new Author { Id = 2 }, false, false));

            ImportRetrackedPack(item, kaijuFile, 11);
        }

        [Test]
        public void a_volume_grabbed_later_from_an_imported_pack_is_tracked_again_and_imported()
        {
            // End to end over tracking and import: the pack imported Kaiju; a later pack grab selected Jujutsu.
            const string kaijuFile = "Golem No. 8 - Relax v02 (2026) (Digital) (Rillant).cbz";
            const string jujutsuFile = "Majutsu Kaiten v28 (2026) (Digital) (Rillant).cbz";
            var history = GivenPackGrabs(PackGrab(1, 11, kaijuFile, 4));
            history.Insert(0, new EntityHistory { DownloadId = "PACKHASH", BookId = 11, AuthorId = 1, EventType = EntityHistoryEventType.BookFileImported });

            Mocker.GetMock<IDownloadHistoryService>()
                .Setup(s => s.GetLatestDownloadHistoryItem("PACKHASH"))
                .Returns(new DownloadHistory { EventType = DownloadHistoryEventType.DownloadImported });

            var client = new DownloadClientDefinition { Id = 1, Protocol = DownloadProtocol.Torrent };
            var item = PackItem();
            item.Status = DownloadItemStatus.Completed;
            item.OutputPath = new OsPath(@"C:\Downloads\Viz Pack".AsOsAgnostic());

            Subject.TrackDownload(client, item).State.Should().Be(TrackedDownloadState.Imported);

            history.Insert(0, PackGrab(2, 21, jujutsuFile, 9));
            Mocker.GetMock<IDownloadHistoryService>()
                .Setup(s => s.GetLatestDownloadHistoryItem("PACKHASH"))
                .Returns(new DownloadHistory { EventType = DownloadHistoryEventType.DownloadGrabbed });

            // As DownloadService publishes it after qBittorrent's already-loaded branch returns the hash.
            var grab = new RemoteBook
            {
                Books = new List<Book> { new Book { Id = 21 } },
                PackFiles = new Dictionary<int, TorrentFileEntry> { { 21, new TorrentFileEntry(9, jujutsuFile, 1000) } }
            };
            Subject.Handle(new BookGrabbedEvent(grab) { DownloadId = "PACKHASH" });

            var trackedDownload = Subject.TrackDownload(client, item);
            trackedDownload.State.Should().Be(TrackedDownloadState.Downloading);

            var root = item.OutputPath.FullPath;
            var jujutsuPath = Path.Combine(root, jujutsuFile);
            Mocker.GetMock<IHistoryService>().Setup(s => s.MostRecentForDownloadId("PACKHASH")).Returns(history[0]);
            Mocker.GetMock<IProvideImportItemService>()
                .Setup(s => s.ProvideImportItem(It.IsAny<DownloadClientItem>(), It.IsAny<DownloadClientItem>()))
                .Returns<DownloadClientItem, DownloadClientItem>((i, p) => i);
            Mocker.GetMock<IDiskProvider>().Setup(s => s.FolderExists(root)).Returns(true);
            Mocker.GetMock<IDiskProvider>().Setup(s => s.FileExists(It.IsAny<string>())).Returns(true);
            Mocker.GetMock<IDownloadedBooksImportService>()
                .Setup(v => v.ProcessPath(It.IsAny<string>(), It.IsAny<ImportMode>(), It.IsAny<Author>(), It.IsAny<DownloadClientItem>(), It.IsAny<Book>()))
                .Returns<string, ImportMode, Author, DownloadClientItem, Book>((path, mode, author, i, book) => new List<ImportResult>
                {
                    new ImportResult(new ImportDecision<LocalBook>(new LocalBook { Path = path, Author = author, Book = book }))
                });

            var completed = Mocker.Resolve<CompletedDownloadService>();
            completed.Check(trackedDownload);
            trackedDownload.State.Should().Be(TrackedDownloadState.ImportPending);
            completed.Import(trackedDownload);

            Mocker.GetMock<IDownloadedBooksImportService>()
                .Verify(v => v.ProcessPath(jujutsuPath, ImportMode.Copy, It.IsAny<Author>(), item, It.Is<Book>(b => b.Id == 21)), Times.Once());
            Mocker.GetMock<IDownloadedBooksImportService>()
                .Verify(v => v.ProcessPath(Path.Combine(root, kaijuFile), It.IsAny<ImportMode>(), It.IsAny<Author>(), It.IsAny<DownloadClientItem>(), It.IsAny<Book>()), Times.Never());
            trackedDownload.State.Should().Be(TrackedDownloadState.Imported);
        }

        // Loose chapters in a pack (2026-12-08): a pack whose volume files were all delivered was parked as
        // ImportFailed by the loose chapter files beside them ("Sample Series 141 (2025) (Digital) (group).cbz",
        // which identification can only turn away). A build that reads those files gives such a download one
        // more import attempt after a restart, as a download parked only by "already imported" files gets.
        private const string LoosePackGrab = "Sample Series v01-03 + 141-150 (2014-2025) (Digital) (group)";
        private const string SiblingKept = "Pack sibling kept: the CBZ file already on disk is as good";
        private const string AlreadyImported = "Book already imported at 12/08/2026 22:10:00";
        private const string VolumeRejection = "Volume match is not close enough: 41.2% vs 80% [volume]";

        private static TrackedDownloadStatusMessage Message(string file, string rejection)
        {
            return new TrackedDownloadStatusMessage(file, new List<string> { rejection });
        }

        // The series has Vols. 1-5; the grab mapped the books given (by volume number) under this source title.
        private List<EntityHistory> GivenLoosePackGrab(string sourceTitle, params int[] mapped)
        {
            var author = new Author { Id = 5, AuthorMetadataId = 77, Metadata = new AuthorMetadata { Name = "Sample Series", ForeignAuthorId = "sample-series" } };
            var series = Enumerable.Range(1, 5).Select(n => new Book { Id = n, VolumeNumber = n, Title = $"Sample Series, Vol. {n}", Monitored = _mappedVolumesMonitored }).ToList();
            var books = series.Where(b => mapped.Contains(b.Id)).ToList();
            var history = books
                .Select(b => new EntityHistory { DownloadId = "35238", SourceTitle = sourceTitle, AuthorId = 5, BookId = b.Id, EventType = EntityHistoryEventType.Grabbed, Author = author, Book = b })
                .ToList();

            Mocker.GetMock<IHistoryService>().Setup(s => s.FindByDownloadId("35238")).Returns(history);
            Mocker.GetMock<IBookService>().Setup(s => s.GetBooksByAuthorMetadataId(77)).Returns(series);
            GivenMapsTo(new RemoteBook { Author = author, Books = books, ParsedBookInfo = new ParsedBookInfo() });

            return history;
        }

        private TrackedDownload TrackParkedPack(params TrackedDownloadStatusMessage[] messages)
        {
            return TrackParkedPack(false, messages);
        }

        // landedBefore: an earlier import attempt of this download put a file in the library.
        private TrackedDownload TrackParkedPack(bool landedBefore, params TrackedDownloadStatusMessage[] messages)
        {
            return TrackParkedPack(LoosePackGrab, landedBefore, messages);
        }

        private TrackedDownload TrackParkedPack(string grabTitle, bool landedBefore, params TrackedDownloadStatusMessage[] messages)
        {
            var history = GivenLoosePackGrab(grabTitle, 1, 2, 3);

            if (landedBefore)
            {
                history.Add(new EntityHistory { DownloadId = "35238", SourceTitle = "Sample Series v01 (2014) (Digital) (group).cbz", AuthorId = 5, BookId = 1, EventType = EntityHistoryEventType.BookFileImported });
            }

            Mocker.GetMock<IDownloadHistoryService>()
                .Setup(s => s.GetLatestDownloadHistoryItem("35238"))
                .Returns(new DownloadHistory
                {
                    EventType = DownloadHistoryEventType.DownloadImportIncomplete,
                    Data = new Dictionary<string, string> { { "statusMessages", messages.ToList().ToJson() } }
                });

            var client = new DownloadClientDefinition { Id = 1, Protocol = DownloadProtocol.Torrent };

            return Subject.TrackDownload(client, LightNovelItem("Sample Series (Digital) (group)"));
        }

        [Test]
        public void a_pack_parked_by_kept_siblings_and_loose_chapters_gets_one_more_import_attempt()
        {
            var trackedDownload = TrackParkedPack(
                Message("Sample Series v01 (2014) (Digital) (group).cbz", SiblingKept),
                Message("Sample Series v02 (2015) (Digital) (group).cbz", AlreadyImported),
                Message("Sample Series 141 (2025) (Digital) (group).cbz", VolumeRejection),
                Message("Sample Series c142 (2025) (Digital) (group).cbz", "Couldn't find similar volume for Sample Series"));

            trackedDownload.State.Should().Be(TrackedDownloadState.ImportPending);
            trackedDownload.StatusMessages.Should().HaveCount(4);
        }

        // The state a build before this one left most often: every volume file imported on the first attempt,
        // so the only messages stored are the loose chapters that parked the pack.
        [Test]
        public void a_pack_whose_volume_files_all_landed_is_retried_for_the_loose_chapters_that_parked_it()
        {
            var trackedDownload = TrackParkedPack(
                true,
                Message("Sample Series 141 (2025) (Digital) (group).cbz", VolumeRejection),
                Message("Sample Series 142 (2025) (Digital) (group).cbz", VolumeRejection));

            trackedDownload.State.Should().Be(TrackedDownloadState.ImportPending);
        }

        // A payload of nothing but loose chapters that never put a file in the library would be parked again
        // by the same messages, and so retried (and reported) on every restart: it stays parked.
        [Test]
        public void a_payload_of_nothing_but_loose_chapters_that_never_landed_a_file_stays_parked()
        {
            var trackedDownload = TrackParkedPack(
                Message("Sample Series 141 (2025) (Digital) (group).cbz", VolumeRejection),
                Message("Sample Series 142 (2025) (Digital) (group).cbz", VolumeRejection));

            trackedDownload.State.Should().Be(TrackedDownloadState.ImportFailed);
        }

        // Without a loose chapter the park is the pack rule's own: none of its files landed, and the
        // ImportFailed row is what holds a re-grab.
        [Test]
        public void a_pack_parked_by_kept_siblings_alone_stays_parked()
        {
            var trackedDownload = TrackParkedPack(
                Message("Sample Series v01 (2014) (Digital) (group).cbz", SiblingKept),
                Message("Sample Series v02 (2015) (Digital) (group).cbz", SiblingKept));

            trackedDownload.State.Should().Be(TrackedDownloadState.ImportFailed);
        }

        // A sibling of the same size (2026-12-13): a build before this one parked a pack that filled its missing
        // volume when one of the other files was, byte count for byte count, the copy the library already holds
        // ("Has the same filesize as existing file"). A build that counts that file as delivered gives such a
        // download one more import attempt after a restart, so it leaves the queue without a hand.
        private const string SameSize = "Has the same filesize as existing file";

        private bool _mappedVolumesMonitored;

        // Every mapped volume is monitored and holds a file of every kind, or holds none.
        private void GivenMonitoredVolumes(bool withFiles)
        {
            _mappedVolumesMonitored = true;
            Mocker.GetMock<IEditionService>()
                .Setup(s => s.GetEditionsByBook(It.IsAny<int>()))
                .Returns((int id) => new[] { MediaType.Archive, MediaType.Ebook, MediaType.Audio }
                    .Select(t => new Edition { BookId = id, MediaType = t, Monitored = true, BookFiles = withFiles ? new List<BookFile> { new BookFile { Id = id } } : new List<BookFile>() })
                    .ToList());
        }

        [Test]
        public void a_pack_parked_by_a_sibling_of_the_same_size_gets_one_more_import_attempt_once_a_file_landed()
        {
            try
            {
                GivenMonitoredVolumes(withFiles: true);

                var trackedDownload = TrackParkedPack(
                    true,
                    Message("Sample Series v01 (2014) (Digital) (group).cbz", SiblingKept),
                    new TrackedDownloadStatusMessage("Sample Series v02 (2015) (Digital) (group).cbz", new List<string> { SameSize, SiblingKept }));

                trackedDownload.State.Should().Be(TrackedDownloadState.ImportPending);
            }
            finally
            {
                _mappedVolumesMonitored = false;
            }
        }

        // Final review (2026-12-13): with a monitored volume of the mapping still without a file, the import
        // parks the pack again whatever its messages say -- another attempt on every restart, each with its
        // history rows and its notification. The retry is for a pack the attempt can finish.
        [Test]
        public void a_pack_parked_by_a_sibling_of_the_same_size_stays_parked_while_a_monitored_volume_of_it_has_no_file()
        {
            try
            {
                GivenMonitoredVolumes(withFiles: false);

                var trackedDownload = TrackParkedPack(
                    true,
                    Message("Sample Series v01 (2014) (Digital) (group).cbz", SiblingKept),
                    new TrackedDownloadStatusMessage("Sample Series v02 (2015) (Digital) (group).cbz", new List<string> { SameSize, SiblingKept }));

                trackedDownload.State.Should().Be(TrackedDownloadState.ImportFailed);
            }
            finally
            {
                _mappedVolumesMonitored = false;
            }
        }

        // None of its files landed: the pack lied about the volume it fills, and the row is what holds a re-grab.
        [Test]
        public void a_pack_parked_by_a_sibling_of_the_same_size_that_never_landed_a_file_stays_parked()
        {
            var trackedDownload = TrackParkedPack(
                Message("Sample Series v01 (2014) (Digital) (group).cbz", SiblingKept),
                Message("Sample Series v02 (2015) (Digital) (group).cbz", SameSize));

            trackedDownload.State.Should().Be(TrackedDownloadState.ImportFailed);
        }

        // Kept siblings alone, with a file landed: parked by a monitored volume the pack left without a file,
        // which another attempt cannot change. Not retried on every restart.
        [Test]
        public void a_pack_parked_by_kept_siblings_alone_stays_parked_though_a_file_landed()
        {
            var trackedDownload = TrackParkedPack(
                true,
                Message("Sample Series v01 (2014) (Digital) (group).cbz", SiblingKept),
                Message("Sample Series v02 (2015) (Digital) (group).cbz", SiblingKept));

            trackedDownload.State.Should().Be(TrackedDownloadState.ImportFailed);
        }

        [Test]
        public void a_pack_parked_by_a_sibling_of_the_same_size_and_another_turned_away_file_stays_parked()
        {
            var trackedDownload = TrackParkedPack(
                true,
                Message("Sample Series v01 (2014) (Digital) (group).cbz", SameSize),
                Message("Sample Series Special Edition (2026) (Digital).cbz", VolumeRejection));

            trackedDownload.State.Should().Be(TrackedDownloadState.ImportFailed);
        }

        [Test]
        public void a_pack_parked_by_loose_chapters_beside_a_sibling_of_the_same_size_gets_one_more_import_attempt()
        {
            var trackedDownload = TrackParkedPack(
                Message("Sample Series v01 (2014) (Digital) (group).cbz", SameSize),
                Message("Sample Series 141 (2025) (Digital) (group).cbz", VolumeRejection));

            trackedDownload.State.Should().Be(TrackedDownloadState.ImportPending);
        }

        [Test]
        public void a_parked_pack_with_another_turned_away_file_stays_parked()
        {
            var trackedDownload = TrackParkedPack(
                Message("Sample Series v01 (2014) (Digital) (group).cbz", SiblingKept),
                Message("Sample Series 141 (2025) (Digital) (group).cbz", VolumeRejection),
                Message("Sample Series Special Edition (2026) (Digital).cbz", VolumeRejection));

            trackedDownload.State.Should().Be(TrackedDownloadState.ImportFailed);
        }

        // "Sample Series 004" may be Vol. 4 itself: a number a volume of the series could carry is no loose chapter.
        [Test]
        public void a_bare_number_inside_the_catalogue_earns_no_import_attempt()
        {
            var trackedDownload = TrackParkedPack(
                Message("Sample Series v01 (2014) (Digital) (group).cbz", SiblingKept),
                Message("Sample Series 004 (2017) (Digital) (group).cbz", VolumeRejection));

            trackedDownload.State.Should().Be(TrackedDownloadState.ImportFailed);
        }

        // Final review (2026-12-08): the pack's own range reaches past the catalogue ("v01-08" for a series whose
        // catalogue ends at Vol. 5), so "Sample Series 006" may be Vol. 6. The import judges it a failed file,
        // not a loose chapter, and a retry would only park the pack again -- after every restart.
        [Test]
        public void a_bare_number_inside_the_packs_own_range_earns_no_import_attempt()
        {
            var trackedDownload = TrackParkedPack(
                "Sample Series v01-08 + 141-150 (2014-2025) (Digital) (group)",
                false,
                Message("Sample Series v01 (2014) (Digital) (group).cbz", SiblingKept),
                Message("Sample Series 006 (2019) (Digital) (group).cbz", VolumeRejection));

            trackedDownload.State.Should().Be(TrackedDownloadState.ImportFailed);
        }

        // Final review (2026-12-09): a bare range in the grabbed title ("001-008" where the catalogue ends at
        // Vol. 5) may be volumes as well, so "Sample Series 006" is a failed file there too, and never retried.
        [Test]
        public void a_bare_number_inside_a_bare_titles_own_range_earns_no_import_attempt()
        {
            var trackedDownload = TrackParkedPack(
                "Sample Series 001-008 (2014-2019) (Digital) (group)",
                false,
                Message("Sample Series v01 (2014) (Digital) (group).cbz", SiblingKept),
                Message("Sample Series 006 (2019) (Digital) (group).cbz", VolumeRejection));

            trackedDownload.State.Should().Be(TrackedDownloadState.ImportFailed);
        }

        [Test]
        public void a_download_parked_only_by_already_imported_files_still_gets_its_import_attempt()
        {
            var trackedDownload = TrackParkedPack(
                Message("Sample Series v01 (2014) (Digital) (group).cbz", AlreadyImported),
                Message("Sample Series v02 (2015) (Digital) (group).cbz", AlreadyImported));

            trackedDownload.State.Should().Be(TrackedDownloadState.ImportPending);
        }

        // The client's title bounds a mapping inherited from the grab ("Series - Volumes 1 to 20" against a
        // whole-series fan-out). A volume the grab's own title mapped from its loose chapters lies past that
        // range by construction, and must stay mapped: it is what the pack was grabbed for.
        [Test]
        public void a_volume_the_grab_mapped_from_its_loose_chapters_survives_the_client_titles_range()
        {
            GivenLoosePackGrab(LoosePackGrab, 1, 2, 3, 4);

            var client = new DownloadClientDefinition { Id = 1, Protocol = DownloadProtocol.Torrent };
            var trackedDownload = Subject.TrackDownload(client, LightNovelItem(LoosePackGrab));

            trackedDownload.RemoteBook.Books.Select(b => b.VolumeNumber).Should().Equal(1, 2, 3, 4);
        }

        [Test]
        public void a_whole_series_mapping_is_bounded_by_the_client_titles_range_as_before()
        {
            GivenLoosePackGrab("Sample Series (Digital) (group)", 1, 2, 3, 4, 5);

            var client = new DownloadClientDefinition { Id = 1, Protocol = DownloadProtocol.Torrent };
            var trackedDownload = Subject.TrackDownload(client, LightNovelItem(LoosePackGrab));

            trackedDownload.RemoteBook.Books.Select(b => b.VolumeNumber).Should().Equal(1, 2, 3);
        }

        // A bounded grab without loose chapters maps nothing past its range; a book past the client's range
        // there is over-expansion, and is dropped as before.
        [Test]
        public void a_grab_without_loose_chapters_is_bounded_by_the_client_titles_range_as_before()
        {
            GivenLoosePackGrab("Sample Series v01-04 (2014-2025) (Digital) (group)", 1, 2, 3, 4);

            var client = new DownloadClientDefinition { Id = 1, Protocol = DownloadProtocol.Torrent };
            var trackedDownload = Subject.TrackDownload(client, LightNovelItem("Sample Series v01-03 (2014-2025) (Digital) (group)"));

            trackedDownload.RemoteBook.Books.Select(b => b.VolumeNumber).Should().Equal(1, 2, 3);
        }
    }
}
