using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using FizzWare.NBuilder;
using FluentAssertions;
using Moq;
using NUnit.Framework;
using NzbDrone.Common.Disk;
using NzbDrone.Core.Books;
using NzbDrone.Core.DecisionEngine;
using NzbDrone.Core.Download;
using NzbDrone.Core.Download.TrackedDownloads;
using NzbDrone.Core.History;
using NzbDrone.Core.Indexers;
using NzbDrone.Core.MediaFiles;
using NzbDrone.Core.MediaFiles.BookImport;
using NzbDrone.Core.MediaFiles.Chapters;
using NzbDrone.Core.MediaFiles.TorrentInfo;
using NzbDrone.Core.Messaging.Events;
using NzbDrone.Core.Parser;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Profiles.Qualities;
using NzbDrone.Core.Qualities;
using NzbDrone.Core.Test.Framework;
using NzbDrone.Test.Common;

namespace NzbDrone.Core.Test.Download.CompletedDownloadServiceTests
{
    [TestFixture]
    public class ImportFixture : CoreTest<CompletedDownloadService>
    {
        // The chapter-pack grab (2026-10-21) and the monthly pack with its two files that the tests below share.
        private const string ChapterGrab = "Sample Series c072-090 (Digital)";
        private const string FanPages = "Ch.0061 - Flexibility (en) [Sample Fanclub]";
        private const string PackTitle = "Viz Manga Volumes Update 2026-10 (Digital)";
        private const string KaijuFile = "Golem No. 8 - Relax v02 (2026) (Digital) (Rillant).cbz";
        private const string VolumeRejection = "Volume match is not close enough: 41.2% vs 80% [volume]";
        private const string JujutsuFile = "Majutsu Kaiten/Majutsu Kaiten v28 (2026) (Digital) (Rillant).cbz";

        // The pack with loose chapters (2026-12-08) its tests share, far below.
        private const string LooseGrab = "Sample Series v01-03 + 141-150 (2014-2025) (Digital) (group)";
        private const string KeptRejection = "Pack sibling kept: the CBZ file already on disk is as good";

        private TrackedDownload _trackedDownload;
        private Author _author;

        [SetUp]
        public void Setup()
        {
            var completed = Builder<DownloadClientItem>.CreateNew()
                                                    .With(h => h.Status = DownloadItemStatus.Completed)
                                                    .With(h => h.OutputPath = new OsPath(@"C:\DropFolder\MyDownload".AsOsAgnostic()))
                                                    .With(h => h.Title = "Drone.S01E01.HDTV")
                                                    .Build();

            var remoteBook = BuildRemoteBook();

            _trackedDownload = Builder<TrackedDownload>.CreateNew()
                    .With(c => c.State = TrackedDownloadState.Downloading)
                    .With(c => c.DownloadItem = completed)
                    .With(c => c.RemoteBook = remoteBook)
                    .Build();

            _author = Builder<Author>.CreateNew()
                .Build();

            Mocker.GetMock<IDownloadClient>()
              .SetupGet(c => c.Definition)
              .Returns(new DownloadClientDefinition { Id = 1, Name = "testClient" });

            Mocker.GetMock<IProvideDownloadClient>()
                  .Setup(c => c.Get(It.IsAny<int>()))
                  .Returns(Mocker.GetMock<IDownloadClient>().Object);

            Mocker.GetMock<IHistoryService>()
                  .Setup(s => s.MostRecentForDownloadId(_trackedDownload.DownloadItem.DownloadId))
                  .Returns(new EntityHistory());

            Mocker.GetMock<IParsingService>()
                  .Setup(s => s.GetAuthor("Drone.S01E01.HDTV"))
                  .Returns(remoteBook.Author);

            Mocker.GetMock<IHistoryService>()
                .Setup(s => s.FindByDownloadId(It.IsAny<string>()))
                .Returns(new List<EntityHistory>());

            Mocker.GetMock<IProvideImportItemService>()
                .Setup(s => s.ProvideImportItem(It.IsAny<DownloadClientItem>(), It.IsAny<DownloadClientItem>()))
                .Returns<DownloadClientItem, DownloadClientItem>((i, p) => i);
        }

        private Book CreateBook(int id)
        {
            var book = new Book { Id = id };
            book.WithEdition(MediaType.Archive);

            return book;
        }

        private void GivenGrabbedHistory(string sourceTitle = null)
        {
            Mocker.GetMock<IHistoryService>()
                .Setup(s => s.FindByDownloadId(It.IsAny<string>()))
                .Returns(new List<EntityHistory> { new EntityHistory { EventType = EntityHistoryEventType.Grabbed, SourceTitle = sourceTitle } });
        }

        private void GivenPayloadFiles(params string[] files)
        {
            var outputPath = _trackedDownload.DownloadItem.OutputPath.FullPath;

            Mocker.GetMock<IDiskProvider>()
                .Setup(s => s.FolderExists(outputPath))
                .Returns(true);

            Mocker.GetMock<IDiskProvider>()
                .Setup(s => s.GetFiles(outputPath, true))
                .Returns(files.Select(f => Path.Combine(outputPath, f)).ToArray());
        }

        private void GivenNothingImportedFrom(params string[] files)
        {
            GivenPayloadFiles(files);

            Mocker.GetMock<IDownloadedBooksImportService>()
                .Setup(v => v.ProcessPath(It.IsAny<string>(), It.IsAny<ImportMode>(), It.IsAny<Author>(), It.IsAny<DownloadClientItem>(), It.IsAny<Book>()))
                .Returns(new List<ImportResult>());
        }

        // Since .epub and audio became importable (2026-09) every payload file gets a decision, so a
        // wrong-class payload comes back as one REJECTED result per file, never as an empty list.
        private void GivenEveryFileRejectedFrom(params string[] files)
        {
            GivenPayloadFiles(files);

            var outputPath = _trackedDownload.DownloadItem.OutputPath.FullPath;

            Mocker.GetMock<IDownloadedBooksImportService>()
                .Setup(v => v.ProcessPath(It.IsAny<string>(), It.IsAny<ImportMode>(), It.IsAny<Author>(), It.IsAny<DownloadClientItem>(), It.IsAny<Book>()))
                .Returns(files.Select(f => new ImportResult(
                    new ImportDecision<LocalBook>(new LocalBook { Path = Path.Combine(outputPath, f) }, new Rejection("Wrong media type for the edition")),
                    "Wrong media type for the edition")).ToList());
        }

        private void GivenLightNovelGrab(bool audioMonitored = true)
        {
            var volume = new Book { Id = 5 };
            volume.WithEdition(MediaType.Ebook);
            volume.WithEdition(MediaType.Audio, monitored: audioMonitored);

            _trackedDownload.RemoteBook.Author.Metadata.Value.ForeignAuthorId = "local-overlord~ln";
            _trackedDownload.RemoteBook.Books = new List<Book> { volume };
        }

        // 2026-12-29: a set added by hand and matched to the manga by name, whose files are the light novel's.
        private RemoteBook GivenLightNovelTwin()
        {
            var volume = new Book { Id = 50, VolumeNumber = 1 };
            volume.WithEdition(MediaType.Ebook);
            volume.WithEdition(MediaType.Audio);

            var twin = new RemoteBook
            {
                Author = new Author { Id = 99, Metadata = new AuthorMetadata { Name = "Ember Vale", ForeignAuthorId = "local-ember-vale~ln" } },
                Books = new List<Book> { volume },
                ParsedBookInfo = new ParsedBookInfo(),
                MediaType = MediaType.Ebook
            };

            _trackedDownload.RemoteBook.Books = new List<Book> { CreateBook(1) };
            Mocker.GetMock<IParsingService>().Setup(s => s.MapToTwin(It.IsAny<RemoteBook>(), MediaType.Ebook)).Returns(twin);

            return twin;
        }

        [Test]
        public void an_ebook_set_added_by_hand_goes_to_the_light_novel_of_the_same_name()
        {
            var twin = GivenLightNovelTwin();
            GivenNothingImportedFrom("Ember Vale v01.epub");

            Subject.Import(_trackedDownload);

            Mocker.GetMock<IDownloadedBooksImportService>()
                .Verify(v => v.ProcessPath(It.IsAny<string>(), It.IsAny<ImportMode>(), twin.Author, It.IsAny<DownloadClientItem>(), twin.Books[0]), Times.Once());
            _trackedDownload.RemoteBook.Should().Be(twin);
        }

        [Test]
        public void an_ebook_payload_grabbed_for_the_manga_still_fails()
        {
            GivenLightNovelTwin();
            GivenGrabbedHistory();
            GivenNothingImportedFrom("Ember Vale v01.epub");

            Subject.Import(_trackedDownload);

            _trackedDownload.State.Should().Be(TrackedDownloadState.DownloadFailed);
            Mocker.GetMock<IParsingService>().Verify(s => s.MapToTwin(It.IsAny<RemoteBook>(), It.IsAny<MediaType>()), Times.Never());
        }

        [Test]
        public void an_ebook_set_without_a_light_novel_entry_is_parked_as_before()
        {
            _trackedDownload.RemoteBook.Books = new List<Book> { CreateBook(1) };
            GivenNothingImportedFrom("Ember Vale v01.epub");

            Subject.Import(_trackedDownload);

            _trackedDownload.State.Should().Be(TrackedDownloadState.ImportFailed);
        }

        // Covered volumes (2026-09-17, D4): an audio release of a light-novel entry mapped to two volumes.
        private (Book Vol1, Book Vol2) GivenSpanningAudioGrab(MediaType mediaType = MediaType.Audio)
        {
            var vol1 = new Book { Id = 1, VolumeNumber = 1, AuthorMetadataId = 3, Title = "TBATE Vol. 1" };
            vol1.WithEdition(MediaType.Ebook);
            vol1.WithEdition(MediaType.Audio);

            var vol2 = new Book { Id = 2, VolumeNumber = 2, AuthorMetadataId = 3, Title = "TBATE Vol. 2" };
            vol2.WithEdition(MediaType.Ebook);
            vol2.WithEdition(MediaType.Audio);

            _trackedDownload.RemoteBook.Author.Metadata.Value.ForeignAuthorId = "local-the-dawn-after-the-dusk~ln";
            _trackedDownload.RemoteBook.Books = new List<Book> { vol1, vol2 };
            _trackedDownload.RemoteBook.MediaType = mediaType;
            _trackedDownload.DownloadItem.Title = "The Dawn After the Dusk Vol. 01-02 [M4B]";

            // VerifyImport reads the marks back through the edition service: the books' own editions.
            Mocker.GetMock<IEditionService>()
                .Setup(s => s.GetEditionsByBook(It.IsAny<int>()))
                .Returns<int>(id => _trackedDownload.RemoteBook.Books.Single(b => b.Id == id).Editions.Value);

            return (vol1, vol2);
        }

        // The real service marks the covered volumes' Audio editions; the mock does the same so the
        // verification that follows the marks sees them.
        private void GivenMarksAreWritten()
        {
            Mocker.GetMock<ICoveredVolumeService>()
                .Setup(s => s.MarkCoveredByImport(It.IsAny<Book>(), It.IsAny<IEnumerable<Book>>(), It.IsAny<string>()))
                .Returns<Book, IEnumerable<Book>, string>((carrier, covered, reason) =>
                {
                    var marked = covered.Select(b => b.EditionOf(MediaType.Audio)).ToList();
                    marked.ForEach(e => e.CoveredByVolume = carrier.VolumeNumber);
                    return marked;
                });
        }

        private List<ImportResult> GivenImported(string[] files, params Book[] books)
        {
            GivenPayloadFiles(files);

            var outputPath = _trackedDownload.DownloadItem.OutputPath.FullPath;
            var results = files.Zip(books, (file, book) => new ImportResult(
                    new ImportDecision<LocalBook>(new LocalBook { Path = Path.Combine(outputPath, file), Author = _author, Book = book })))
                .ToList();

            Mocker.GetMock<IDownloadedBooksImportService>()
                .Setup(v => v.ProcessPath(It.IsAny<string>(), It.IsAny<ImportMode>(), It.IsAny<Author>(), It.IsAny<DownloadClientItem>(), It.IsAny<Book>()))
                .Returns(results);

            return results;
        }

        private RemoteBook BuildRemoteBook()
        {
            return new RemoteBook
            {
                Author = new Author(),
                Books = new List<Book> { CreateBook(1) }
            };
        }

        private void GivenABadlyNamedDownload()
        {
            _trackedDownload.DownloadItem.DownloadId = "1234";
            _trackedDownload.DownloadItem.Title = "Droned Pilot"; // Set a badly named download
            Mocker.GetMock<IHistoryService>()
               .Setup(s => s.MostRecentForDownloadId(It.Is<string>(i => i == "1234")))
               .Returns(new EntityHistory() { SourceTitle = "Droned S01E01" });

            Mocker.GetMock<IParsingService>()
               .Setup(s => s.GetAuthor(It.IsAny<string>()))
               .Returns((Author)null);

            Mocker.GetMock<IParsingService>()
                .Setup(s => s.GetAuthor("Droned S01E01"))
                .Returns(BuildRemoteBook().Author);
        }

        private void GivenAuthorMatch()
        {
            Mocker.GetMock<IParsingService>()
                  .Setup(s => s.GetAuthor(It.IsAny<string>()))
                  .Returns(_trackedDownload.RemoteBook.Author);
        }

        [Test]
        public void should_not_mark_as_imported_if_all_files_were_rejected()
        {
            Mocker.GetMock<IDownloadedBooksImportService>()
                  .Setup(v => v.ProcessPath(It.IsAny<string>(), It.IsAny<ImportMode>(), It.IsAny<Author>(), It.IsAny<DownloadClientItem>(), It.IsAny<Book>()))
                  .Returns(new List<ImportResult>
                           {
                               new ImportResult(
                                   new ImportDecision<LocalBook>(
                                       new LocalBook { Path = @"C:\TestPath\Droned.S01E01.mkv".AsOsAgnostic() }, new Rejection("Rejected!")),
                                   "Test Failure"),

                               new ImportResult(
                                   new ImportDecision<LocalBook>(
                                       new LocalBook { Path = @"C:\TestPath\Droned.S01E02.mkv".AsOsAgnostic() }, new Rejection("Rejected!")),
                                   "Test Failure")
                           });

            Subject.Import(_trackedDownload);

            Mocker.GetMock<IEventAggregator>()
                .Verify(v => v.PublishEvent<DownloadCompletedEvent>(It.IsAny<DownloadCompletedEvent>()), Times.Never());

            AssertNotImported();
        }

        [Test]
        public void should_not_mark_as_imported_if_no_tracks_were_parsed()
        {
            Mocker.GetMock<IDownloadedBooksImportService>()
                  .Setup(v => v.ProcessPath(It.IsAny<string>(), It.IsAny<ImportMode>(), It.IsAny<Author>(), It.IsAny<DownloadClientItem>(), It.IsAny<Book>()))
                  .Returns(new List<ImportResult>
                           {
                               new ImportResult(
                                   new ImportDecision<LocalBook>(
                                       new LocalBook { Path = @"C:\TestPath\Droned.S01E01.mkv".AsOsAgnostic() }, new Rejection("Rejected!")),
                                   "Test Failure"),

                               new ImportResult(
                                   new ImportDecision<LocalBook>(
                                       new LocalBook { Path = @"C:\TestPath\Droned.S01E02.mkv".AsOsAgnostic() }, new Rejection("Rejected!")),
                                   "Test Failure")
                           });

            _trackedDownload.RemoteBook.Books.Clear();

            Subject.Import(_trackedDownload);

            AssertNotImported();
        }

        // Rokushin Tensa Vol. 23 (2026-10-17, the maintainer: "clear the grab if it is wrong language or wrong type"): a
        // Japanese release force-grabbed for the English edition finished as loose page images and sat in the
        // client. A grab in a language the series does not take is failed like a wrong-class one.
        [TestCase(DownloadProtocol.Usenet)]
        [TestCase(DownloadProtocol.Torrent)]
        public void a_grab_in_a_language_the_series_does_not_take_is_failed(DownloadProtocol protocol)
        {
            _trackedDownload.Protocol = protocol;
            GivenGrabbedHistory("(一般小説) [フジカワユカ] 無職転生 ～異世界行ったら本気だす～ 第23巻 [Rokushin Tensa Isekai Ittara Honki dasu vol 23]");
            GivenNothingImportedFrom("001.jpg", "002.jpg", "003.jpg");

            Mocker.GetMock<IDownloadClient>()
                  .SetupGet(c => c.Definition)
                  .Returns(new DownloadClientDefinition { Id = 1, Name = "testClient", RemoveFailedDownloads = true });

            Subject.Import(_trackedDownload);

            Mocker.GetMock<IFailedDownloadService>().Verify(v => v.MarkAsFailed(_trackedDownload.DownloadItem.DownloadId, false, "Release is Japanese, the series is the English edition"), Times.Once());
            AssertOnlyATorrentIsKept(protocol);
            _trackedDownload.State.Should().Be(TrackedDownloadState.DownloadFailed);
            Mocker.GetMock<IDownloadedBooksImportService>().Verify(v => v.ProcessPath(It.IsAny<string>(), It.IsAny<ImportMode>(), It.IsAny<Author>(), It.IsAny<DownloadClientItem>(), It.IsAny<Book>()), Times.Never());

            ExceptionVerification.IgnoreWarns();
        }

        [Test]
        public void an_approved_grab_held_under_a_native_name_is_imported_as_before()
        {
            GivenGrabbedHistory("Rokushin Tensa - Jobless Reincarnation v23 (2026) (Digital) (danke-Empire)");
            GivenNothingImportedFrom("Rokushin Tensa v23.cbz");

            // The client holds it under its native name; the grabbed title is what is judged.
            _trackedDownload.DownloadItem.Title = "無職転生 ～異世界行ったら本気だす～ 第23巻";

            Subject.Import(_trackedDownload);

            Mocker.GetMock<IFailedDownloadService>().Verify(v => v.MarkAsFailed(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<string>()), Times.Never());
            Mocker.GetMock<IDownloadedBooksImportService>().Verify(v => v.ProcessPath(It.IsAny<string>(), It.IsAny<ImportMode>(), It.IsAny<Author>(), It.IsAny<DownloadClientItem>(), It.IsAny<Book>()), Times.Once());

            ExceptionVerification.IgnoreWarns();
        }

        [Test]
        public void should_not_mark_as_failed_if_nothing_found_to_import()
        {
            Mocker.GetMock<IDownloadedBooksImportService>()
                .Setup(v => v.ProcessPath(It.IsAny<string>(), It.IsAny<ImportMode>(), It.IsAny<Author>(), It.IsAny<DownloadClientItem>(), It.IsAny<Book>()))
                .Returns(new List<ImportResult>());

            Subject.Import(_trackedDownload);

            _trackedDownload.State.Should().Be(TrackedDownloadState.ImportPending);
        }

        [Test]
        public void should_mark_as_failed_if_nothing_to_import_and_payload_is_ebook_only()
        {
            GivenGrabbedHistory();

            var outputPath = _trackedDownload.DownloadItem.OutputPath.FullPath;

            Mocker.GetMock<IDownloadedBooksImportService>()
                .Setup(v => v.ProcessPath(It.IsAny<string>(), It.IsAny<ImportMode>(), It.IsAny<Author>(), It.IsAny<DownloadClientItem>(), It.IsAny<Book>()))
                .Returns(new List<ImportResult>());

            Mocker.GetMock<IDiskProvider>()
                .Setup(s => s.FolderExists(outputPath))
                .Returns(true);

            Mocker.GetMock<IDiskProvider>()
                .Setup(s => s.GetFiles(outputPath, true))
                .Returns(new[]
                {
                    @"C:\DropFolder\MyDownload\Book v01.epub".AsOsAgnostic(),
                    @"C:\DropFolder\MyDownload\Book v02.epub".AsOsAgnostic(),
                    @"C:\DropFolder\MyDownload\cover.jpg".AsOsAgnostic()
                });

            Subject.Import(_trackedDownload);

            Mocker.GetMock<IFailedDownloadService>()
                .Verify(v => v.MarkAsFailed(_trackedDownload.DownloadItem.DownloadId, false, It.IsAny<string>()), Times.Once());

            _trackedDownload.State.Should().Be(TrackedDownloadState.DownloadFailed);

            // Not ExpectedWarns(1): the first test in a run loses NLog capture (config is wiped
            // once per process and only repaired by the next test's InitLogging), and this test
            // sorts first in the fixture. IgnoreWarns keeps teardown clean at any position.
            ExceptionVerification.IgnoreWarns();
        }

        [Test]
        public void should_not_mark_as_failed_if_nothing_to_import_and_payload_has_no_ebooks()
        {
            var outputPath = _trackedDownload.DownloadItem.OutputPath.FullPath;

            Mocker.GetMock<IDownloadedBooksImportService>()
                .Setup(v => v.ProcessPath(It.IsAny<string>(), It.IsAny<ImportMode>(), It.IsAny<Author>(), It.IsAny<DownloadClientItem>(), It.IsAny<Book>()))
                .Returns(new List<ImportResult>());

            Mocker.GetMock<IDiskProvider>()
                .Setup(s => s.FolderExists(outputPath))
                .Returns(true);

            Mocker.GetMock<IDiskProvider>()
                .Setup(s => s.GetFiles(outputPath, true))
                .Returns(new[]
                {
                    @"C:\DropFolder\MyDownload\release.nfo".AsOsAgnostic()
                });

            Subject.Import(_trackedDownload);

            Mocker.GetMock<IFailedDownloadService>()
                .Verify(v => v.MarkAsFailed(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<string>()), Times.Never());

            _trackedDownload.State.Should().Be(TrackedDownloadState.ImportPending);
        }

        [Test]
        public void should_mark_as_failed_if_single_file_download_is_an_ebook()
        {
            GivenGrabbedHistory();

            _trackedDownload.DownloadItem.OutputPath = new OsPath(@"C:\DropFolder\Book v01.epub".AsOsAgnostic());
            var outputPath = _trackedDownload.DownloadItem.OutputPath.FullPath;

            Mocker.GetMock<IDownloadedBooksImportService>()
                .Setup(v => v.ProcessPath(It.IsAny<string>(), It.IsAny<ImportMode>(), It.IsAny<Author>(), It.IsAny<DownloadClientItem>(), It.IsAny<Book>()))
                .Returns(new List<ImportResult>());

            Mocker.GetMock<IDiskProvider>()
                .Setup(s => s.FileExists(outputPath))
                .Returns(true);

            Subject.Import(_trackedDownload);

            Mocker.GetMock<IFailedDownloadService>()
                .Verify(v => v.MarkAsFailed(_trackedDownload.DownloadItem.DownloadId, false, It.IsAny<string>()), Times.Once());

            _trackedDownload.State.Should().Be(TrackedDownloadState.DownloadFailed);

            ExceptionVerification.IgnoreWarns();
        }

        [Test]
        public void should_not_mark_as_imported_if_all_files_were_skipped()
        {
            Mocker.GetMock<IDownloadedBooksImportService>()
                  .Setup(v => v.ProcessPath(It.IsAny<string>(), It.IsAny<ImportMode>(), It.IsAny<Author>(), It.IsAny<DownloadClientItem>(), It.IsAny<Book>()))
                  .Returns(new List<ImportResult>
                           {
                               new ImportResult(new ImportDecision<LocalBook>(new LocalBook { Path = @"C:\TestPath\Droned.S01E01.mkv".AsOsAgnostic() }), "Test Failure"),
                               new ImportResult(new ImportDecision<LocalBook>(new LocalBook { Path = @"C:\TestPath\Droned.S01E01.mkv".AsOsAgnostic() }), "Test Failure")
                           });

            Subject.Import(_trackedDownload);

            AssertNotImported();
        }

        [Test]
        public void should_mark_as_imported_if_all_tracks_were_imported_but_extra_files_were_not()
        {
            GivenAuthorMatch();

            _trackedDownload.RemoteBook.Books = new List<Book>
            {
                CreateBook(1)
            };

            Mocker.GetMock<IDownloadedBooksImportService>()
                  .Setup(v => v.ProcessPath(It.IsAny<string>(), It.IsAny<ImportMode>(), It.IsAny<Author>(), It.IsAny<DownloadClientItem>(), It.IsAny<Book>()))
                  .Returns(new List<ImportResult>
                           {
                               new ImportResult(new ImportDecision<LocalBook>(new LocalBook { Path = @"C:\TestPath\Droned.S01E01.mkv".AsOsAgnostic(), Author = _author })),
                               new ImportResult(new ImportDecision<LocalBook>(new LocalBook { Path = @"C:\TestPath\Droned.S01E01.mkv".AsOsAgnostic(), Author = _author }), "Test Failure")
                           });

            Mocker.GetMock<IHistoryService>()
                  .Setup(s => s.FindByDownloadId(It.IsAny<string>()))
                  .Returns(new List<EntityHistory>());

            Subject.Import(_trackedDownload);

            AssertImported();
        }

        [Test]
        public void should_not_mark_as_imported_if_some_tracks_were_not_imported()
        {
            _trackedDownload.RemoteBook.Books = new List<Book>
            {
                CreateBook(1),
                CreateBook(1),
                CreateBook(1)
            };

            Mocker.GetMock<IDownloadedBooksImportService>()
                  .Setup(v => v.ProcessPath(It.IsAny<string>(), It.IsAny<ImportMode>(), It.IsAny<Author>(), It.IsAny<DownloadClientItem>(), It.IsAny<Book>()))
                  .Returns(new List<ImportResult>
                           {
                               new ImportResult(new ImportDecision<LocalBook>(new LocalBook { Path = @"C:\TestPath\Droned.S01E01.mkv".AsOsAgnostic() })),
                               new ImportResult(new ImportDecision<LocalBook>(new LocalBook { Path = @"C:\TestPath\Droned.S01E01.mkv".AsOsAgnostic() })),
                               new ImportResult(new ImportDecision<LocalBook>(new LocalBook { Path = @"C:\TestPath\Droned.S01E01.mkv".AsOsAgnostic() }), "Test Failure"),
                               new ImportResult(new ImportDecision<LocalBook>(new LocalBook { Path = @"C:\TestPath\Droned.S01E01.mkv".AsOsAgnostic() }), "Test Failure"),
                               new ImportResult(new ImportDecision<LocalBook>(new LocalBook { Path = @"C:\TestPath\Droned.S01E01.mkv".AsOsAgnostic() }), "Test Failure")
                           });

            var history = Builder<EntityHistory>.CreateListOfSize(2)
                                                  .BuildList();

            Mocker.GetMock<IHistoryService>()
                  .Setup(s => s.FindByDownloadId(It.IsAny<string>()))
                  .Returns(history);

            Mocker.GetMock<ITrackedDownloadAlreadyImported>()
                  .Setup(s => s.IsImported(_trackedDownload, history))
                  .Returns(true);

            Subject.Import(_trackedDownload);

            AssertNotImported();
        }

        [Test]
        public void should_not_mark_as_imported_if_some_of_episodes_were_not_imported_including_history()
        {
            var books = Builder<Book>.CreateListOfSize(3).BuildList();

            _trackedDownload.RemoteBook.Books = books;

            Mocker.GetMock<IDownloadedBooksImportService>()
                .Setup(v => v.ProcessPath(It.IsAny<string>(), It.IsAny<ImportMode>(), It.IsAny<Author>(), It.IsAny<DownloadClientItem>(), It.IsAny<Book>()))
                .Returns(new List<ImportResult>
                {
                    new ImportResult(new ImportDecision<LocalBook>(new LocalBook { Path = @"C:\TestPath\Droned.S01E01.mkv" })),
                    new ImportResult(new ImportDecision<LocalBook>(new LocalBook { Path = @"C:\TestPath\Droned.S01E01.mkv" }), "Test Failure"),
                    new ImportResult(new ImportDecision<LocalBook>(new LocalBook { Path = @"C:\TestPath\Droned.S01E01.mkv" }), "Test Failure")
                });

            var history = Builder<EntityHistory>.CreateListOfSize(2)
                                                  .BuildList();

            Mocker.GetMock<IHistoryService>()
                  .Setup(s => s.FindByDownloadId(It.IsAny<string>()))
                  .Returns(history);

            Mocker.GetMock<ITrackedDownloadAlreadyImported>()
                  .Setup(s => s.IsImported(It.IsAny<TrackedDownload>(), It.IsAny<List<EntityHistory>>()))
                  .Returns(false);

            Subject.Import(_trackedDownload);

            AssertNotImported();
        }

        [Test]
        public void should_mark_as_imported_if_all_tracks_were_imported()
        {
            _trackedDownload.RemoteBook.Books = new List<Book>
            {
                CreateBook(1)
            };

            Mocker.GetMock<IDownloadedBooksImportService>()
                  .Setup(v => v.ProcessPath(It.IsAny<string>(), It.IsAny<ImportMode>(), It.IsAny<Author>(), It.IsAny<DownloadClientItem>(), It.IsAny<Book>()))
                  .Returns(new List<ImportResult>
                           {
                               new ImportResult(
                                   new ImportDecision<LocalBook>(
                                       new LocalBook { Path = @"C:\TestPath\Droned.S01E01.mkv".AsOsAgnostic(), Author = _author })),

                               new ImportResult(
                                   new ImportDecision<LocalBook>(
                                       new LocalBook { Path = @"C:\TestPath\Droned.S01E02.mkv".AsOsAgnostic(), Author = _author }))
                           });

            Subject.Import(_trackedDownload);

            AssertImported();
        }

        [Test]
        public void should_mark_as_imported_if_all_episodes_were_imported_including_history()
        {
            var books = Builder<Book>.CreateListOfSize(2).BuildList();

            _trackedDownload.RemoteBook.Books = books;

            Mocker.GetMock<IDownloadedBooksImportService>()
                .Setup(v => v.ProcessPath(It.IsAny<string>(), It.IsAny<ImportMode>(), It.IsAny<Author>(), It.IsAny<DownloadClientItem>(), It.IsAny<Book>()))
                .Returns(new List<ImportResult>
                {
                    new ImportResult(
                        new ImportDecision<LocalBook>(
                            new LocalBook { Path = @"C:\TestPath\Droned.S01E01.mkv", Book = books[0], Author = _author })),

                    new ImportResult(
                        new ImportDecision<LocalBook>(
                            new LocalBook { Path = @"C:\TestPath\Droned.S01E02.mkv", Book = books[1], Author = _author }),
                        "Test Failure")
                });

            var history = Builder<EntityHistory>.CreateListOfSize(2)
                .All()
                .With(x => x.EventType = EntityHistoryEventType.BookFileImported)
                .With(x => x.AuthorId = 1)
                .BuildList();

            Mocker.GetMock<IHistoryService>()
                  .Setup(s => s.FindByDownloadId(It.IsAny<string>()))
                  .Returns(history);

            Mocker.GetMock<ITrackedDownloadAlreadyImported>()
                  .Setup(s => s.IsImported(It.IsAny<TrackedDownload>(), It.IsAny<List<EntityHistory>>()))
                  .Returns(true);

            Subject.Import(_trackedDownload);

            AssertImported();
        }

        [Test]
        public void should_mark_as_imported_if_the_download_can_be_tracked_using_the_source_seriesid()
        {
            GivenABadlyNamedDownload();

            Mocker.GetMock<IDownloadedBooksImportService>()
                  .Setup(v => v.ProcessPath(It.IsAny<string>(), It.IsAny<ImportMode>(), It.IsAny<Author>(), It.IsAny<DownloadClientItem>(), It.IsAny<Book>()))
                  .Returns(new List<ImportResult>
                           {
                               new ImportResult(new ImportDecision<LocalBook>(new LocalBook { Path = @"C:\TestPath\Droned.S01E01.mkv".AsOsAgnostic(), Author = _author }))
                           });

            Subject.Import(_trackedDownload);

            AssertImported();
        }

        [Test]
        public void should_mark_as_imported_when_every_file_imported_but_mapping_expected_more_books()
        {
            // A tokenless pack maps to the whole series (3 books) but only holds 2 volumes.
            _trackedDownload.RemoteBook.Books = new List<Book>
            {
                CreateBook(1),
                CreateBook(2),
                CreateBook(3)
            };

            Mocker.GetMock<IDownloadedBooksImportService>()
                  .Setup(v => v.ProcessPath(It.IsAny<string>(), It.IsAny<ImportMode>(), It.IsAny<Author>(), It.IsAny<DownloadClientItem>(), It.IsAny<Book>()))
                  .Returns(new List<ImportResult>
                           {
                               new ImportResult(
                                   new ImportDecision<LocalBook>(
                                       new LocalBook { Path = @"C:\TestPath\Series v01.cbz".AsOsAgnostic(), Author = _author, Book = CreateBook(1) })),

                               new ImportResult(
                                   new ImportDecision<LocalBook>(
                                       new LocalBook { Path = @"C:\TestPath\Series v02.cbz".AsOsAgnostic(), Author = _author, Book = CreateBook(2) }))
                           });

            Mocker.GetMock<ITrackedDownloadAlreadyImported>()
                  .Setup(v => v.IsImported(It.IsAny<TrackedDownload>(), It.IsAny<List<EntityHistory>>()))
                  .Returns(false);

            Subject.Import(_trackedDownload);

            AssertImported();
        }

        private void GivenArchivesInPayload(DownloadProtocol protocol, bool fanAllowed, params string[] folders)
        {
            GivenGrabbedHistory("Sample Series");
            Directory.CreateDirectory(TempFolder);

            var files = folders.Select((folder, i) =>
            {
                var path = Path.Combine(TempFolder, $"Sample Series v0{i + 1}.cbz");

                using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
                {
                    using var entry = zip.CreateEntry($"{folder}/001.jpg").Open();
                    entry.WriteByte(1);
                }

                return path;
            }).ToArray();

            var outputPath = _trackedDownload.DownloadItem.OutputPath.FullPath;
            Mocker.GetMock<IDiskProvider>().Setup(s => s.FolderExists(outputPath)).Returns(true);
            Mocker.GetMock<IDiskProvider>().Setup(s => s.GetFiles(outputPath, true)).Returns(files);

            Mocker.GetMock<IDownloadedBooksImportService>()
                .Setup(v => v.ProcessPath(It.IsAny<string>(), It.IsAny<ImportMode>(), It.IsAny<Author>(), It.IsAny<DownloadClientItem>(), It.IsAny<Book>()))
                .Returns(new List<ImportResult>());

            Mocker.GetMock<IDownloadClient>()
                  .SetupGet(c => c.Definition)
                  .Returns(new DownloadClientDefinition { Id = 1, Name = "testClient", RemoveFailedDownloads = true });

            _trackedDownload.Protocol = protocol;
            _trackedDownload.DownloadItem.CanBeRemoved = true;
            _trackedDownload.RemoteBook.Author.QualityProfile = new QualityProfile
            {
                Items = new List<QualityProfileQualityItem>
                {
                    new QualityProfileQualityItem { Quality = Quality.CbzFanTranslation, Allowed = fanAllowed },
                    new QualityProfileQualityItem { Quality = Quality.CBZ, Allowed = true }
                }
            };
        }

        // An unlabelled fan copy (2026-12-29): blocklisted and searched again, but its torrent is a good one that
        // others are still taking pieces from -- it is handed on to seed, never removed.
        [Test]
        public void a_fan_translation_the_profile_does_not_take_is_failed_and_its_torrent_kept()
        {
            GivenArchivesInPayload(DownloadProtocol.Torrent, false, FanPages, FanPages);

            Subject.Import(_trackedDownload);

            Mocker.GetMock<IFailedDownloadService>().Verify(v => v.MarkAsFailed(_trackedDownload.DownloadItem.DownloadId, false, "The files inside are a fan translation, which the quality profile does not allow"), Times.Once());
            Mocker.GetMock<IDownloadClient>().Verify(v => v.MarkItemAsImported(_trackedDownload.DownloadItem), Times.Once());
            Mocker.GetMock<IDownloadClient>().Verify(v => v.RemoveItem(It.IsAny<DownloadClientItem>(), It.IsAny<bool>()), Times.Never());
            _trackedDownload.KeepInClient.Should().BeTrue();
            _trackedDownload.State.Should().Be(TrackedDownloadState.DownloadFailed);
            Mocker.GetMock<IDownloadedBooksImportService>().Verify(v => v.ProcessPath(It.IsAny<string>(), It.IsAny<ImportMode>(), It.IsAny<Author>(), It.IsAny<DownloadClientItem>(), It.IsAny<Book>()), Times.Never());

            ExceptionVerification.IgnoreWarns();
        }

        // The profile takes fan copies, but the volumes have files and a fan copy replaces none: parked in the queue
        // it would hold off the official release it was taken for.
        [Test]
        public void an_allowed_fan_translation_of_volumes_that_have_files_is_failed_too()
        {
            GivenArchivesInPayload(DownloadProtocol.Torrent, true, FanPages);

            foreach (var book in _trackedDownload.RemoteBook.Books)
            {
                book.Editions = new List<Edition>();
                book.WithEdition(MediaType.Archive, new List<BookFile> { new BookFile { Quality = new QualityModel(Quality.CbzFanTranslation) } });
            }

            Subject.Import(_trackedDownload);

            Mocker.GetMock<IFailedDownloadService>().Verify(v => v.MarkAsFailed(_trackedDownload.DownloadItem.DownloadId, false, "The files inside are a fan translation, which never replaces an existing file"), Times.Once());
            _trackedDownload.KeepInClient.Should().BeTrue();

            ExceptionVerification.IgnoreWarns();
        }

        // Settled, not parked: in the queue the pack would hold off every official copy of the volume it lacks.
        [TestCase("The files inside are a fan translation, which the quality profile does not allow")]
        [TestCase("A fan translation never replaces an existing file")]
        public void a_mixed_pack_whose_only_failure_is_a_fan_copy_is_settled(string rejection)
        {
            var results = GivenPackResults(missingVolumeLanded: true, anotherMonitoredHoleLeft: true);
            results[0] = new ImportResult(new ImportDecision<LocalBook>(results[0].ImportDecision.Item, new Rejection(rejection)), rejection);

            Subject.Import(_trackedDownload);

            _trackedDownload.State.Should().Be(TrackedDownloadState.Imported);
        }

        [Test]
        public void a_usenet_fan_translation_is_removed_like_any_failed_download()
        {
            GivenArchivesInPayload(DownloadProtocol.Usenet, false, FanPages);

            Subject.Import(_trackedDownload);

            Mocker.GetMock<IDownloadClient>().Verify(v => v.RemoveItem(_trackedDownload.DownloadItem, true), Times.Once());
            _trackedDownload.State.Should().Be(TrackedDownloadState.DownloadFailed);

            ExceptionVerification.IgnoreWarns();
        }

        // Allowed by the profile, or only some of the files: the import decides file by file.
        [TestCase(true, FanPages, FanPages)]
        [TestCase(false, FanPages, "Sample Series v02 (Digital) (group)")]
        [TestCase(false, "Sample Series v01 (Digital) (group)", "Sample Series v02 (Digital) (group)")]
        public void any_other_payload_goes_to_the_import(bool allowed, string first, string second)
        {
            GivenArchivesInPayload(DownloadProtocol.Torrent, allowed, first, second);

            Subject.Import(_trackedDownload);

            Mocker.GetMock<IFailedDownloadService>().Verify(v => v.MarkAsFailed(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<string>()), Times.Never());
            Mocker.GetMock<IDownloadedBooksImportService>().Verify(v => v.ProcessPath(It.IsAny<string>(), It.IsAny<ImportMode>(), It.IsAny<Author>(), It.IsAny<DownloadClientItem>(), It.IsAny<Book>()), Times.Once());
        }

        // A rejected torrent keeps seeding (2026-12-29, the maintainer: "keep those seeding too"): the user owes its tracker a
        // ratio whatever Mangarr thinks of the files. A usenet download has nothing to seed and is removed.
        private void AssertOnlyATorrentIsKept(DownloadProtocol protocol)
        {
            var torrent = protocol == DownloadProtocol.Torrent;

            Mocker.GetMock<IDownloadClient>().Verify(v => v.RemoveItem(It.IsAny<DownloadClientItem>(), true), Times.Exactly(torrent ? 0 : 1));
            Mocker.GetMock<IDownloadClient>().Verify(v => v.MarkItemAsImported(It.IsAny<DownloadClientItem>()), Times.Exactly(torrent ? 1 : 0));
            _trackedDownload.KeepInClient.Should().Be(torrent);
        }

        [TestCase(DownloadProtocol.Usenet)]
        [TestCase(DownloadProtocol.Torrent)]
        public void an_ebook_only_download_is_removed_from_the_client_unless_it_is_a_torrent(DownloadProtocol protocol)
        {
            GivenGrabbedHistory();
            _trackedDownload.Protocol = protocol;

            var outputPath = _trackedDownload.DownloadItem.OutputPath.FullPath;

            Mocker.GetMock<IDownloadClient>()
              .SetupGet(c => c.Definition)
              .Returns(new DownloadClientDefinition { Id = 1, Name = "testClient", RemoveFailedDownloads = true });

            Mocker.GetMock<IDownloadedBooksImportService>()
                .Setup(v => v.ProcessPath(It.IsAny<string>(), It.IsAny<ImportMode>(), It.IsAny<Author>(), It.IsAny<DownloadClientItem>(), It.IsAny<Book>()))
                .Returns(new List<ImportResult>());

            Mocker.GetMock<IDiskProvider>()
                .Setup(s => s.FolderExists(outputPath))
                .Returns(true);

            Mocker.GetMock<IDiskProvider>()
                .Setup(s => s.GetFiles(outputPath, true))
                .Returns(new[]
                {
                    @"C:\DropFolder\MyDownload\Book v01.epub".AsOsAgnostic(),
                    @"C:\DropFolder\MyDownload\Book v02.epub".AsOsAgnostic()
                });

            Subject.Import(_trackedDownload);

            AssertOnlyATorrentIsKept(protocol);
            _trackedDownload.DownloadItem.Removed.Should().Be(protocol == DownloadProtocol.Usenet);
            _trackedDownload.State.Should().Be(TrackedDownloadState.DownloadFailed);

            ExceptionVerification.IgnoreWarns();
        }

        [Test]
        public void should_not_remove_ebook_only_download_from_client_when_remove_failed_downloads_is_disabled()
        {
            GivenGrabbedHistory();

            var outputPath = _trackedDownload.DownloadItem.OutputPath.FullPath;

            Mocker.GetMock<IDownloadClient>()
              .SetupGet(c => c.Definition)
              .Returns(new DownloadClientDefinition { Id = 1, Name = "testClient", RemoveFailedDownloads = false });

            Mocker.GetMock<IDownloadedBooksImportService>()
                .Setup(v => v.ProcessPath(It.IsAny<string>(), It.IsAny<ImportMode>(), It.IsAny<Author>(), It.IsAny<DownloadClientItem>(), It.IsAny<Book>()))
                .Returns(new List<ImportResult>());

            Mocker.GetMock<IDiskProvider>()
                .Setup(s => s.FolderExists(outputPath))
                .Returns(true);

            Mocker.GetMock<IDiskProvider>()
                .Setup(s => s.GetFiles(outputPath, true))
                .Returns(new[]
                {
                    @"C:\DropFolder\MyDownload\Book v01.epub".AsOsAgnostic()
                });

            Subject.Import(_trackedDownload);

            Mocker.GetMock<IDownloadClient>()
                .Verify(v => v.RemoveItem(It.IsAny<DownloadClientItem>(), It.IsAny<bool>()), Times.Never());

            _trackedDownload.State.Should().Be(TrackedDownloadState.DownloadFailed);

            ExceptionVerification.IgnoreWarns();
        }

        // Light novels (2026-09): the payload's class against the grabbed volume's editions (D9).
        [Test]
        public void should_not_fail_an_epub_only_payload_for_a_light_novel_volume()
        {
            GivenLightNovelGrab();
            GivenGrabbedHistory();
            GivenNothingImportedFrom("Overlord v05.epub", "cover.jpg");

            Subject.Import(_trackedDownload);

            Mocker.GetMock<IFailedDownloadService>().Verify(v => v.MarkAsFailed(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<string>()), Times.Never());
            _trackedDownload.State.Should().Be(TrackedDownloadState.ImportPending);
        }

        [Test]
        public void should_not_fail_an_audio_only_payload_for_a_light_novel_volume()
        {
            GivenLightNovelGrab();
            GivenGrabbedHistory();
            GivenNothingImportedFrom("Overlord v05 - 01.mp3", "Overlord v05 - 02.mp3");

            Subject.Import(_trackedDownload);

            Mocker.GetMock<IFailedDownloadService>().Verify(v => v.MarkAsFailed(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<string>()), Times.Never());
            _trackedDownload.State.Should().Be(TrackedDownloadState.ImportPending);
        }

        [Test]
        public void should_fail_an_archive_only_payload_for_a_light_novel_volume()
        {
            GivenLightNovelGrab();
            GivenGrabbedHistory();
            GivenNothingImportedFrom("Overlord v05.cbz");

            Subject.Import(_trackedDownload);

            Mocker.GetMock<IFailedDownloadService>().Verify(v => v.MarkAsFailed(_trackedDownload.DownloadItem.DownloadId, false, It.IsAny<string>()), Times.Once());
            _trackedDownload.State.Should().Be(TrackedDownloadState.DownloadFailed);

            ExceptionVerification.IgnoreWarns();
        }

        // LN PDF fix round 1 (2026-09-22): the ebook profile's Ebook PDF item, so the payload check
        // only reads .pdf-is-ebook when id 8 is actually ticked -- the maintainer's default profiles ship it
        // unticked, so with nothing to opt in an LN PDF-only payload keeps failing.
        private void GivenEbookPdfAllowed(bool allowed)
        {
            _trackedDownload.RemoteBook.Author.QualityProfile = new QualityProfile
            {
                Items = new List<QualityProfileQualityItem> { new QualityProfileQualityItem { Quality = Quality.EbookPdf, Allowed = allowed } }
            };
        }

        // LN PDF (2026-09-22): a light novel's PDF is its ebook, so a .pdf-only payload for a
        // light-novel volume goes on to the import instead of being failed and blocklisted as
        // "only archive files"; a .cbz payload still fails (above). Fix round 1 (2026-09-22): only
        // when the ebook profile actually wants Ebook PDF (id 8) -- the maintainer's default profiles ship it
        // unticked, so this needs an explicit opt-in.
        [Test]
        public void should_not_fail_a_pdf_only_payload_for_a_light_novel_volume_when_ebook_pdf_is_allowed()
        {
            GivenLightNovelGrab();
            GivenEbookPdfAllowed(true);
            GivenGrabbedHistory();
            GivenNothingImportedFrom("Overlord v05.pdf");

            Subject.Import(_trackedDownload);

            Mocker.GetMock<IFailedDownloadService>().Verify(v => v.MarkAsFailed(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<string>()), Times.Never());
            _trackedDownload.State.Should().Be(TrackedDownloadState.ImportPending);
        }

        // Fix round 1 (2026-09-22): the unticked twin -- the maintainer's default. Without the opt-in, a
        // .pdf-only light-novel payload fails + blocklists exactly as it did before the LN-PDF round.
        [Test]
        public void should_fail_a_pdf_only_payload_for_a_light_novel_volume_when_ebook_pdf_is_not_allowed()
        {
            GivenLightNovelGrab();
            GivenEbookPdfAllowed(false);
            GivenGrabbedHistory();
            GivenNothingImportedFrom("Overlord v05.pdf");

            Subject.Import(_trackedDownload);

            Mocker.GetMock<IFailedDownloadService>().Verify(v => v.MarkAsFailed(_trackedDownload.DownloadItem.DownloadId, false, It.IsAny<string>()), Times.Once());
            _trackedDownload.State.Should().Be(TrackedDownloadState.DownloadFailed);

            ExceptionVerification.IgnoreWarns();
        }

        [Test]
        public void should_fail_an_audio_only_payload_when_the_audio_edition_is_unmonitored()
        {
            GivenLightNovelGrab(audioMonitored: false);
            GivenGrabbedHistory();
            GivenNothingImportedFrom("Overlord v05.m4b");

            Subject.Import(_trackedDownload);

            _trackedDownload.State.Should().Be(TrackedDownloadState.DownloadFailed);

            ExceptionVerification.IgnoreWarns();
        }

        [Test]
        public void should_fail_an_audio_only_payload_for_a_manga_volume()
        {
            GivenGrabbedHistory();
            GivenNothingImportedFrom("Series v01.m4b");

            Subject.Import(_trackedDownload);

            _trackedDownload.State.Should().Be(TrackedDownloadState.DownloadFailed);

            ExceptionVerification.IgnoreWarns();
        }

        // Server messages (2026-09-26): each payload class has its own sentence; an audiobook payload warns (and
        // fails) with the audiobook one, word for word the English the old Describe(...) template gave.
        [Test]
        public void should_warn_with_the_audiobook_sentence_for_an_audio_only_payload()
        {
            const string english = "Download contains only audiobook files, which no monitored edition of the grabbed volume(s) can hold";

            GivenGrabbedHistory();
            GivenNothingImportedFrom("Series v01.m4b");

            Subject.Import(_trackedDownload);

            var warning = _trackedDownload.StatusMessages.Single();
            warning.Messages.Should().Equal(english);
            warning.MessageTexts.Single().Template.Should().Be(english);
            Mocker.GetMock<IFailedDownloadService>().Verify(v => v.MarkAsFailed(It.IsAny<string>(), false, english), Times.Once());

            ExceptionVerification.IgnoreWarns();
        }

        [Test]
        public void mixed_class_payload_keeps_the_manual_intervention_warning()
        {
            GivenGrabbedHistory();
            GivenNothingImportedFrom("Series v01.cbz", "Series v01.epub");

            Subject.Import(_trackedDownload);

            Mocker.GetMock<IFailedDownloadService>().Verify(v => v.MarkAsFailed(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<string>()), Times.Never());
            _trackedDownload.State.Should().Be(TrackedDownloadState.ImportPending);
        }

        // C1 (final review): the class check must not hide behind an empty import result. With
        // .epub / audio importable, the pipeline REJECTS each wrong-class file instead of ignoring
        // it, and the grab must still fail (blocklist + re-search) rather than sit ImportPending.
        [Test]
        public void should_fail_an_epub_only_payload_for_a_manga_volume_even_when_the_import_rejected_it()
        {
            GivenGrabbedHistory();
            GivenEveryFileRejectedFrom("Series v01.epub");

            Subject.Import(_trackedDownload);

            Mocker.GetMock<IFailedDownloadService>().Verify(v => v.MarkAsFailed(_trackedDownload.DownloadItem.DownloadId, false, It.IsAny<string>()), Times.Once());
            _trackedDownload.State.Should().Be(TrackedDownloadState.DownloadFailed);

            ExceptionVerification.IgnoreWarns();
        }

        [Test]
        public void should_fail_an_archive_only_payload_for_a_light_novel_volume_even_when_the_import_rejected_it()
        {
            GivenLightNovelGrab();
            GivenGrabbedHistory();
            GivenEveryFileRejectedFrom("Series v01.cbz");

            Subject.Import(_trackedDownload);

            Mocker.GetMock<IFailedDownloadService>().Verify(v => v.MarkAsFailed(_trackedDownload.DownloadItem.DownloadId, false, It.IsAny<string>()), Times.Once());
            _trackedDownload.State.Should().Be(TrackedDownloadState.DownloadFailed);

            ExceptionVerification.IgnoreWarns();
        }

        // NB1 (re-review): a pack maps to several volumes; the class check must fail the grab only
        // when NO grabbed volume can hold the payload's class. One volume with that edition
        // unmonitored (the per-edition toggle) must not blocklist the whole pack.
        [Test]
        public void should_not_fail_a_light_novel_pack_when_one_mapped_volume_has_that_edition_unmonitored()
        {
            var vol5 = new Book { Id = 5 };
            vol5.WithEdition(MediaType.Ebook);
            vol5.WithEdition(MediaType.Audio);

            var vol6 = new Book { Id = 6 };
            vol6.WithEdition(MediaType.Ebook, monitored: false);
            vol6.WithEdition(MediaType.Audio);

            _trackedDownload.RemoteBook.Author.Metadata.Value.ForeignAuthorId = "local-overlord~ln";
            _trackedDownload.RemoteBook.Books = new List<Book> { vol5, vol6 };

            GivenGrabbedHistory();
            GivenNothingImportedFrom("Overlord v05.epub", "Overlord v06.epub");

            Subject.Import(_trackedDownload);

            Mocker.GetMock<IDownloadedBooksImportService>()
                .Verify(v => v.ProcessPath(It.IsAny<string>(), It.IsAny<ImportMode>(), It.IsAny<Author>(), It.IsAny<DownloadClientItem>(), It.IsAny<Book>()), Times.Once());

            Mocker.GetMock<IFailedDownloadService>().Verify(v => v.MarkAsFailed(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<string>()), Times.Never());
            _trackedDownload.State.Should().Be(TrackedDownloadState.ImportPending);
        }

        // Line safety (2026-09-28): a pack the sibling-line guard rejects (SiblingLineReleaseSpecification) is
        // an import rejection like any other: the grab is parked as Import Failed with the reason for Manual
        // Import -- never failed, blocklisted or removed from the client the way an unusable payload is.
        [Test]
        public void a_sibling_line_rejection_is_parked_for_manual_import_not_failed()
        {
            const string reason = "Release covers volumes 1-13; this series' line has 6 — it may belong to Main";

            GivenLightNovelGrab();
            GivenGrabbedHistory();
            GivenPayloadFiles("Otome v01.epub", "Otome v02.epub");

            var outputPath = _trackedDownload.DownloadItem.OutputPath.FullPath;
            Mocker.GetMock<IDownloadedBooksImportService>()
                .Setup(v => v.ProcessPath(It.IsAny<string>(), It.IsAny<ImportMode>(), It.IsAny<Author>(), It.IsAny<DownloadClientItem>(), It.IsAny<Book>()))
                .Returns(new[] { "Otome v01.epub", "Otome v02.epub" }.Select(f => new ImportResult(
                    new ImportDecision<LocalBook>(new LocalBook { Path = Path.Combine(outputPath, f) }, new Rejection(reason)), reason)).ToList());

            Subject.Import(_trackedDownload);

            Mocker.GetMock<IFailedDownloadService>().Verify(v => v.MarkAsFailed(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<string>()), Times.Never());
            Mocker.GetMock<IDownloadClient>().Verify(v => v.RemoveItem(It.IsAny<DownloadClientItem>(), It.IsAny<bool>()), Times.Never());
            _trackedDownload.State.Should().Be(TrackedDownloadState.ImportFailed);
            _trackedDownload.StatusMessages.SelectMany(m => m.Messages).Should().Contain(reason);
        }

        // Beta polish (2026-09-28): a download Mangarr did not grab can't be marked as failed (no
        // Grabbed row), so it is parked as ImportFailed with the warning. It used to go back to
        // ImportPending and loop (the 2026-09-25 EPUB: 202 "marking as failed" warnings in two hours).
        [Test]
        public void wrong_class_payload_without_grabbed_history_is_parked_as_import_failed()
        {
            GivenNothingImportedFrom("Series v01.epub");

            Subject.Import(_trackedDownload);

            Mocker.GetMock<IFailedDownloadService>().Verify(v => v.MarkAsFailed(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<string>()), Times.Never());
            Mocker.GetMock<IDownloadClient>().Verify(v => v.RemoveItem(It.IsAny<DownloadClientItem>(), It.IsAny<bool>()), Times.Never());
            _trackedDownload.State.Should().Be(TrackedDownloadState.ImportFailed);
            _trackedDownload.Status.Should().Be(TrackedDownloadStatus.Warning);

            ExceptionVerification.IgnoreWarns();
        }

        // Two consecutive queue refreshes through the real DownloadProcessingService, which runs Import
        // only for ImportPending: the unusable payload is judged, and failed, exactly once.
        private void ProcessMonitoredDownloadsTwice()
        {
            Mocker.GetMock<NzbDrone.Core.Configuration.IConfigService>()
                .SetupGet(c => c.EnableCompletedDownloadHandling)
                .Returns(true);

            Mocker.GetMock<ITrackedDownloadService>()
                .Setup(s => s.GetTrackedDownloads())
                .Returns(new List<TrackedDownload> { _trackedDownload });

            _trackedDownload.IsTrackable = true;
            _trackedDownload.State = TrackedDownloadState.ImportPending;

            var processor = new DownloadProcessingService(Mocker.GetMock<NzbDrone.Core.Configuration.IConfigService>().Object,
                                                          Subject,
                                                          Mocker.GetMock<IFailedDownloadService>().Object,
                                                          Mocker.GetMock<ITrackedDownloadService>().Object,
                                                          Mocker.GetMock<IEventAggregator>().Object,
                                                          TestLogger);

            processor.Execute(new ProcessMonitoredDownloadsCommand());
            processor.Execute(new ProcessMonitoredDownloadsCommand());
        }

        private static readonly object[] UnusablePayloads =
        {
            new object[] { new[] { "Series v01.epub" } },
            new object[] { new[] { "Series v01 - v03.m4b" } },
            new object[] { new[] { "Wedding Venom Chapter 1.cbz", "Wedding Venom Chapter 2.cbz", "Wedding Venom Chapter 3.cbz" } }
        };

        [TestCaseSource(nameof(UnusablePayloads))]
        public void unusable_payload_without_grabbed_history_is_judged_once_over_two_refreshes(string[] files)
        {
            GivenNothingImportedFrom(files);

            ProcessMonitoredDownloadsTwice();

            var outputPath = _trackedDownload.DownloadItem.OutputPath.FullPath;
            Mocker.GetMock<IDiskProvider>().Verify(v => v.GetFiles(outputPath, true), Times.Once());
            Mocker.GetMock<IFailedDownloadService>().Verify(v => v.MarkAsFailed(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<string>()), Times.Never());
            _trackedDownload.State.Should().Be(TrackedDownloadState.ImportFailed);

            ExceptionVerification.IgnoreWarns();
        }

        [TestCaseSource(nameof(UnusablePayloads))]
        public void an_unusable_grabbed_torrent_is_failed_once_and_kept_over_two_refreshes(string[] files)
        {
            GivenGrabbedHistory();
            GivenNothingImportedFrom(files);
            _trackedDownload.Protocol = DownloadProtocol.Torrent;

            Mocker.GetMock<IDownloadClient>()
                  .SetupGet(c => c.Definition)
                  .Returns(new DownloadClientDefinition { Id = 1, Name = "testClient", RemoveFailedDownloads = true });

            ProcessMonitoredDownloadsTwice();

            Mocker.GetMock<IFailedDownloadService>().Verify(v => v.MarkAsFailed(_trackedDownload.DownloadItem.DownloadId, false, It.IsAny<string>()), Times.Once());
            AssertOnlyATorrentIsKept(DownloadProtocol.Torrent);
            _trackedDownload.State.Should().Be(TrackedDownloadState.DownloadFailed);

            ExceptionVerification.IgnoreWarns();
        }

        [TestCaseSource(nameof(UnusablePayloads))]
        public void unusable_grabbed_payload_is_failed_and_removed_once_over_two_refreshes(string[] files)
        {
            _trackedDownload.Protocol = DownloadProtocol.Usenet;
            GivenGrabbedHistory();
            GivenNothingImportedFrom(files);

            Mocker.GetMock<IDownloadClient>()
                  .SetupGet(c => c.Definition)
                  .Returns(new DownloadClientDefinition { Id = 1, Name = "testClient", RemoveFailedDownloads = true });

            ProcessMonitoredDownloadsTwice();

            Mocker.GetMock<IFailedDownloadService>().Verify(v => v.MarkAsFailed(_trackedDownload.DownloadItem.DownloadId, false, It.IsAny<string>()), Times.Once());
            Mocker.GetMock<IDownloadClient>().Verify(v => v.RemoveItem(It.IsAny<DownloadClientItem>(), true), Times.Once());
            _trackedDownload.State.Should().Be(TrackedDownloadState.DownloadFailed);

            ExceptionVerification.IgnoreWarns();
        }

        // Covered volumes (2026-09-17, D4): a spanning audiobook -- one audio release mapped to several
        // volumes whose files all landed on one of them -- covers the others, and the covered volumes
        // count as imported. Manga and ebook releases never enter.
        [Test]
        public void a_spanning_audio_import_marks_the_other_volumes_covered_and_completes()
        {
            var (vol1, vol2) = GivenSpanningAudioGrab();
            GivenMarksAreWritten();
            GivenImported(new[] { "The Dawn After the Dusk Vol. 01-02.m4b" }, vol1);

            Subject.Import(_trackedDownload);

            Mocker.GetMock<ICoveredVolumeService>()
                .Verify(v => v.MarkCoveredByImport(vol1, It.Is<IEnumerable<Book>>(c => c.Single() == vol2), "The Dawn After the Dusk Vol. 01-02 [M4B]"), Times.Once());

            AssertImported();
        }

        // "Covered by Vol. c" means inside that volume's file, whichever way identification landed the pack.
        [Test]
        public void a_spanning_audio_import_landing_on_the_higher_volume_covers_the_lower_one()
        {
            var (vol1, vol2) = GivenSpanningAudioGrab();
            GivenMarksAreWritten();
            GivenImported(new[] { "The Dawn After the Dusk Vol. 01-02.m4b" }, vol2);

            Subject.Import(_trackedDownload);

            Mocker.GetMock<ICoveredVolumeService>()
                .Verify(v => v.MarkCoveredByImport(vol2, It.Is<IEnumerable<Book>>(c => c.Single() == vol1), "The Dawn After the Dusk Vol. 01-02 [M4B]"), Times.Once());

            AssertImported();
        }

        [Test]
        public void an_import_with_one_file_per_volume_marks_nothing()
        {
            var (vol1, vol2) = GivenSpanningAudioGrab();
            GivenImported(new[] { "The Dawn After the Dusk Vol. 01.m4b", "The Dawn After the Dusk Vol. 02.m4b" }, vol1, vol2);

            Subject.Import(_trackedDownload);

            Mocker.GetMock<ICoveredVolumeService>()
                .Verify(v => v.MarkCoveredByImport(It.IsAny<Book>(), It.IsAny<IEnumerable<Book>>(), It.IsAny<string>()), Times.Never());

            AssertImported();
        }

        [Test]
        public void an_ebook_spanning_import_marks_nothing()
        {
            var (vol1, _) = GivenSpanningAudioGrab(MediaType.Ebook);
            var results = GivenImported(new[] { "The Dawn After the Dusk Vol. 01-02.epub" }, vol1);

            Subject.Import(_trackedDownload);

            Mocker.GetMock<ICoveredVolumeService>()
                .Verify(v => v.MarkCoveredByImport(It.IsAny<Book>(), It.IsAny<IEnumerable<Book>>(), It.IsAny<string>()), Times.Never());

            // one of two mapped books imported: not verified, as today
            Subject.VerifyImport(_trackedDownload, results).Should().BeFalse();
            Mocker.GetMock<IEditionService>().Verify(v => v.GetEditionsByBook(It.IsAny<int>()), Times.Never());
        }

        // Side volumes (2026-12-29): a set's title does not claim 2.5, so its file is extra; it must not stand in for
        // the mapped volume that failed, or that one stays missing with nothing in the queue to say so.
        [Test]
        public void an_unmapped_side_volume_does_not_make_up_for_a_mapped_one()
        {
            var vol1 = CreateBook(1);
            var vol2 = CreateBook(2);
            var side = CreateBook(3);
            side.VolumeNumber = 2.5;
            _trackedDownload.RemoteBook.Books = new List<Book> { vol1, vol2 };
            _trackedDownload.RemoteBook.MediaType = MediaType.Archive;
            _trackedDownload.DownloadItem.Title = "Series v01-02";

            var results = GivenImported(new[] { "Series v01.cbz", "Series v02.5.cbz" }, vol1, side);

            Subject.VerifyImport(_trackedDownload, results).Should().BeFalse();
        }

        [Test]
        public void a_manga_pack_marks_nothing()
        {
            var vol1 = CreateBook(1);
            var vol2 = CreateBook(2);
            _trackedDownload.RemoteBook.Books = new List<Book> { vol1, vol2 };
            _trackedDownload.RemoteBook.MediaType = MediaType.Archive;
            _trackedDownload.DownloadItem.Title = "Series v01-02";

            var results = GivenImported(new[] { "Series v01-02.cbz" }, vol1);

            Subject.Import(_trackedDownload);

            Mocker.GetMock<ICoveredVolumeService>()
                .Verify(v => v.MarkCoveredByImport(It.IsAny<Book>(), It.IsAny<IEnumerable<Book>>(), It.IsAny<string>()), Times.Never());

            Subject.VerifyImport(_trackedDownload, results).Should().BeFalse();
            Mocker.GetMock<IEditionService>().Verify(v => v.GetEditionsByBook(It.IsAny<int>()), Times.Never());
        }

        // The release must SAY it spans (review I1): a tokenless title maps to every released volume,
        // and a single Book 1 audiobook must not cover the series. The download completes as today.
        [Test]
        public void a_tokenless_spanning_audio_grab_marks_nothing()
        {
            var (vol1, _) = GivenSpanningAudioGrab();
            _trackedDownload.DownloadItem.Title = "The Dawn After the Dusk - TurtleMe [M4B]";
            Mocker.GetMock<IHistoryService>()
                .Setup(s => s.FindByDownloadId(It.IsAny<string>()))
                .Returns(new List<EntityHistory> { new EntityHistory { EventType = EntityHistoryEventType.Grabbed, SourceTitle = "The Dawn After the Dusk - TurtleMe [M4B]" } });

            GivenImported(new[] { "The Dawn After the Dusk - TurtleMe.m4b" }, vol1);

            Subject.Import(_trackedDownload);

            Mocker.GetMock<ICoveredVolumeService>()
                .Verify(v => v.MarkCoveredByImport(It.IsAny<Book>(), It.IsAny<IEnumerable<Book>>(), It.IsAny<string>()), Times.Never());

            // the existing all-files-imported branch, the other volume still wanted
            _trackedDownload.State.Should().Be(TrackedDownloadState.Imported);
        }

        [Test]
        public void a_range_in_the_grab_source_title_counts_when_the_client_title_is_tokenless()
        {
            var (vol1, vol2) = GivenSpanningAudioGrab();
            GivenMarksAreWritten();
            _trackedDownload.DownloadItem.Title = "tbate-pack";
            Mocker.GetMock<IHistoryService>()
                .Setup(s => s.FindByDownloadId(It.IsAny<string>()))
                .Returns(new List<EntityHistory> { new EntityHistory { EventType = EntityHistoryEventType.Grabbed, SourceTitle = "The Dawn After the Dusk Vol. 01-02 [M4B]" } });

            GivenImported(new[] { "tbate-pack.m4b" }, vol1);

            Subject.Import(_trackedDownload);

            Mocker.GetMock<ICoveredVolumeService>()
                .Verify(v => v.MarkCoveredByImport(vol1, It.Is<IEnumerable<Book>>(c => c.Single() == vol2), "tbate-pack"), Times.Once());

            AssertImported();
        }

        // The mark set is bounded by the parsed range, not the mapping (T5 re-review 1): a mapping
        // wider than what the title says — a re-grab under one download id whose older Grabbed row
        // was ranged, say — marks only the volumes inside the range, as the copy-in does.
        [Test]
        public void a_mapping_wider_than_the_parsed_range_marks_only_the_range()
        {
            var (vol1, vol2) = GivenSpanningAudioGrab();
            GivenMarksAreWritten();
            var vol3 = new Book { Id = 3, VolumeNumber = 3, AuthorMetadataId = 3, Title = "TBATE Vol. 3" };
            vol3.WithEdition(MediaType.Ebook);
            vol3.WithEdition(MediaType.Audio);
            _trackedDownload.RemoteBook.Books.Add(vol3);

            GivenImported(new[] { "The Dawn After the Dusk Vol. 01-02.m4b" }, vol1);

            Subject.Import(_trackedDownload);

            Mocker.GetMock<ICoveredVolumeService>()
                .Verify(v => v.MarkCoveredByImport(vol1, It.Is<IEnumerable<Book>>(c => c.SequenceEqual(new[] { vol2 })), "The Dawn After the Dusk Vol. 01-02 [M4B]"), Times.Once());
        }

        // Every file must have imported (review I2): a rejected second file's volume is inside nothing,
        // and a mark on it would hide the rejection. The download fails as it did before marks.
        [Test]
        public void a_partly_rejected_spanning_import_marks_nothing_and_fails_as_before()
        {
            var (vol1, _) = GivenSpanningAudioGrab();
            GivenPayloadFiles("The Dawn After the Dusk Vol. 01.m4b", "The Dawn After the Dusk Vol. 02.m4b");

            var outputPath = _trackedDownload.DownloadItem.OutputPath.FullPath;
            var results = new List<ImportResult>
            {
                new ImportResult(new ImportDecision<LocalBook>(new LocalBook { Path = Path.Combine(outputPath, "The Dawn After the Dusk Vol. 01.m4b"), Author = _author, Book = vol1 })),
                new ImportResult(new ImportDecision<LocalBook>(new LocalBook { Path = Path.Combine(outputPath, "The Dawn After the Dusk Vol. 02.m4b"), Author = _author }, new Rejection("Unable to identify")), "Unable to identify")
            };

            Mocker.GetMock<IDownloadedBooksImportService>()
                .Setup(v => v.ProcessPath(It.IsAny<string>(), It.IsAny<ImportMode>(), It.IsAny<Author>(), It.IsAny<DownloadClientItem>(), It.IsAny<Book>()))
                .Returns(results);

            Subject.Import(_trackedDownload);

            Mocker.GetMock<ICoveredVolumeService>()
                .Verify(v => v.MarkCoveredByImport(It.IsAny<Book>(), It.IsAny<IEnumerable<Book>>(), It.IsAny<string>()), Times.Never());

            Subject.VerifyImport(_trackedDownload, results).Should().BeFalse();
            AssertNotImported();
        }

        [Test]
        public void verify_import_counts_a_covered_volume_as_imported()
        {
            var (vol1, vol2) = GivenSpanningAudioGrab();
            vol2.EditionOf(MediaType.Audio).CoveredByVolume = 1;

            var results = GivenImported(new[] { "The Dawn After the Dusk Vol. 01-02.m4b" }, vol1);

            Subject.VerifyImport(_trackedDownload, results).Should().BeTrue();

            _trackedDownload.State.Should().Be(TrackedDownloadState.Imported);
            Mocker.GetMock<IEventAggregator>().Verify(v => v.PublishEvent(It.IsAny<DownloadCompletedEvent>()), Times.Once());
        }

        [Test]
        public void verify_import_ignores_a_mark_by_a_volume_this_download_did_not_import()
        {
            var (vol1, vol2) = GivenSpanningAudioGrab();
            vol2.EditionOf(MediaType.Audio).CoveredByVolume = 3;

            var results = GivenImported(new[] { "The Dawn After the Dusk Vol. 01-02.m4b" }, vol1);

            Subject.VerifyImport(_trackedDownload, results).Should().BeFalse();
        }

        // Release-trusted import (2026-09-18, B3b): the grab's book reaches the import as the known
        // book. One mapped book: that book (as before). Several mapped books of an Audio, light-novel
        // download: the one whose volume the download title names -- or, with one payload file, the
        // file name -- else null. A range is a pack, not a volume; manga packs stay null.
        private List<Book> GivenLightNovelAudioGrab(params int[] volumes)
        {
            var books = volumes.Select(n =>
            {
                var book = new Book { Id = n, VolumeNumber = n, AuthorMetadataId = 3, Title = $"TBATE Vol. {n}" };
                book.WithEdition(MediaType.Ebook);
                book.WithEdition(MediaType.Audio);
                return book;
            }).ToList();

            _trackedDownload.RemoteBook.Author.Metadata.Value.ForeignAuthorId = "local-the-dawn-after-the-dusk~ln";
            _trackedDownload.RemoteBook.Books = books;
            _trackedDownload.RemoteBook.MediaType = MediaType.Audio;

            return books;
        }

        private void VerifyKnownBook(Book expected)
        {
            Mocker.GetMock<IDownloadedBooksImportService>()
                .Verify(v => v.ProcessPath(It.IsAny<string>(), It.IsAny<ImportMode>(), It.IsAny<Author>(), It.IsAny<DownloadClientItem>(), It.Is<Book>(b => (expected == null && b == null) || (expected != null && b != null && b.Id == expected.Id))), Times.Once());
        }

        [Test]
        public void a_single_book_grab_still_passes_that_book_as_the_known_book()
        {
            GivenNothingImportedFrom("Series v01.cbz");

            Subject.Import(_trackedDownload);

            VerifyKnownBook(_trackedDownload.RemoteBook.Books.Single());
        }

        [Test]
        public void a_multi_volume_audio_grab_passes_the_volume_the_title_names_as_the_known_book()
        {
            var books = GivenLightNovelAudioGrab(6, 7, 8, 9);
            _trackedDownload.DownloadItem.Title = "The Dawn After the Dusk Vol 6 [M4B]";
            GivenNothingImportedFrom("The Dawn After the Dusk Vol 6.mp4", "cover.jpg");

            Subject.Import(_trackedDownload);

            VerifyKnownBook(books.Single(b => b.VolumeNumber == 6));
        }

        [Test]
        public void a_multi_volume_audio_grab_with_no_parsable_volume_passes_no_known_book()
        {
            GivenLightNovelAudioGrab(6, 7, 8, 9);
            _trackedDownload.DownloadItem.Title = "The Dawn After the Dusk - TurtleMe [M4B]";
            GivenNothingImportedFrom("The Dawn After the Dusk - TurtleMe.m4b", "The Dawn After the Dusk - TurtleMe (2).m4b");

            Subject.Import(_trackedDownload);

            VerifyKnownBook(null);
        }

        [Test]
        public void a_single_audio_file_names_the_volume_when_the_title_does_not()
        {
            var books = GivenLightNovelAudioGrab(6, 7, 8, 9);
            _trackedDownload.DownloadItem.Title = "tbate-6";
            GivenNothingImportedFrom("The Dawn After the Dusk Vol 6.m4b");

            Subject.Import(_trackedDownload);

            VerifyKnownBook(books.Single(b => b.VolumeNumber == 6));
        }

        [Test]
        public void a_single_audio_file_beside_cover_art_names_the_volume_when_the_title_does_not()
        {
            // The ordinary audiobook payload: one media file plus cover art.
            var books = GivenLightNovelAudioGrab(6, 7, 8, 9);
            _trackedDownload.DownloadItem.Title = "tbate-6";
            GivenNothingImportedFrom("The Dawn After the Dusk Vol 6.m4b", "cover.jpg");

            Subject.Import(_trackedDownload);

            VerifyKnownBook(books.Single(b => b.VolumeNumber == 6));
        }

        [Test]
        public void two_audio_files_under_a_tokenless_title_pass_no_known_book()
        {
            GivenLightNovelAudioGrab(6, 7, 8, 9);
            _trackedDownload.DownloadItem.Title = "tbate-pack";
            GivenNothingImportedFrom("The Dawn After the Dusk Vol 6.m4b", "The Dawn After the Dusk Vol 7.m4b", "cover.jpg");

            Subject.Import(_trackedDownload);

            VerifyKnownBook(null);
        }

        [Test]
        public void a_ranged_title_passes_no_known_book_even_with_one_file()
        {
            // A title that says it spans is a pack; the file name is not consulted (the B2 marks own it).
            GivenLightNovelAudioGrab(1, 2);
            _trackedDownload.DownloadItem.Title = "The Dawn After the Dusk Vol 1-2 [M4B]";
            GivenNothingImportedFrom("The Dawn After the Dusk Vol 1.m4b");

            Subject.Import(_trackedDownload);

            VerifyKnownBook(null);
        }

        [Test]
        public void a_title_naming_a_volume_outside_the_mapping_passes_no_known_book()
        {
            GivenLightNovelAudioGrab(6, 7, 8, 9);
            _trackedDownload.DownloadItem.Title = "The Dawn After the Dusk Vol 3 [M4B]";
            GivenNothingImportedFrom("The Dawn After the Dusk Vol 3.m4b");

            Subject.Import(_trackedDownload);

            VerifyKnownBook(null);
        }

        [Test]
        public void a_title_naming_a_volume_two_mapped_books_carry_passes_no_known_book()
        {
            var books = GivenLightNovelAudioGrab(6, 7);
            books[1].VolumeNumber = 6;
            _trackedDownload.DownloadItem.Title = "The Dawn After the Dusk Vol 6 [M4B]";
            GivenNothingImportedFrom("The Dawn After the Dusk Vol 6.m4b");

            Subject.Import(_trackedDownload);

            VerifyKnownBook(null);
        }

        [Test]
        public void an_ebook_multi_volume_grab_passes_no_known_book()
        {
            GivenLightNovelAudioGrab(6, 7, 8, 9);
            _trackedDownload.RemoteBook.MediaType = MediaType.Ebook;
            _trackedDownload.DownloadItem.Title = "The Dawn After the Dusk Vol 6 [EPUB]";
            GivenNothingImportedFrom("The Dawn After the Dusk Vol 6.epub");

            Subject.Import(_trackedDownload);

            VerifyKnownBook(null);
        }

        [Test]
        public void a_manga_pack_passes_no_known_book_whatever_the_title_says()
        {
            _trackedDownload.RemoteBook.Books = new List<Book> { CreateBook(1), CreateBook(2) };
            _trackedDownload.RemoteBook.Books[0].VolumeNumber = 1;
            _trackedDownload.RemoteBook.Books[1].VolumeNumber = 2;
            _trackedDownload.RemoteBook.MediaType = MediaType.Archive;
            _trackedDownload.DownloadItem.Title = "Series v01";
            GivenNothingImportedFrom("Series v01.cbz");

            Subject.Import(_trackedDownload);

            VerifyKnownBook(null);
        }

        // Volumes built from chapter packs (2026-10-21): a chapter pack is assembled into the volumes its
        // files complete, each built CBZ imported from a work folder; the download folder is never imported.
        private static readonly string WorkRoot = @"C:\AppData".AsOsAgnostic();

        private (Book Vol9, Book Vol10) GivenChapterPack(bool enabled = true)
        {
            var vol9 = new Book { Id = 9, VolumeNumber = 9 };
            vol9.WithEdition(MediaType.Archive);
            var vol10 = new Book { Id = 10, VolumeNumber = 10 };
            vol10.WithEdition(MediaType.Archive);

            _trackedDownload.RemoteBook.Author = new Author { Id = 3, Metadata = new AuthorMetadata { Name = "Sample Series", ForeignAuthorId = "sample-series" } };
            _trackedDownload.RemoteBook.Books = new List<Book> { vol9, vol10 };
            _trackedDownload.DownloadItem.Title = ChapterGrab;
            _trackedDownload.DownloadItem.DownloadId = "abc123";

            Mocker.GetMock<NzbDrone.Core.Configuration.IConfigService>().SetupGet(s => s.BuildVolumesFromChapters).Returns(enabled);
            Mocker.GetMock<IChapterWorkFolder>().Setup(s => s.For("abc123")).Returns(WorkFolder);

            GivenPayloadFiles(Enumerable.Range(72, 19).Select(c => $"Sample Series c{c:000} (Digital).cbz").ToArray());

            return (vol9, vol10);
        }

        private string WorkFolder => Path.Combine(WorkRoot, "chapter-work", "abc123");

        private AssembledVolume GivenAssembled(Book book, double first, double last, params (Book Book, string Reason)[] skipped)
        {
            return GivenAssembledVolumes(new[] { (book, first, last) }, skipped).Single();
        }

        private List<AssembledVolume> GivenAssembledVolumes((Book Book, double First, double Last)[] volumes, params (Book Book, string Reason)[] skipped)
        {
            var assembled = volumes.Select(v => new AssembledVolume
            {
                Book = v.Book,
                First = v.First,
                Last = v.Last,
                CbzPath = Path.Combine(WorkFolder, $"Sample Series Vol. {v.Book.VolumeNumber:00} (Built from chapters {v.First}–{v.Last}).cbz")
            }).ToList();

            Mocker.GetMock<IChapterVolumeAssembler>()
                .Setup(s => s.Assemble(It.IsAny<string>(), It.IsAny<Author>(), It.IsAny<List<Book>>(), It.IsAny<string>(), It.IsAny<double>()))
                .Returns(new ChapterAssemblyResult
                {
                    Volumes = assembled,
                    Skipped = skipped.Select(s => s.Reason).ToList(),
                    SkippedTexts = skipped.Select(s => new NzbDrone.Common.Localization.ServerText(s.Reason)).ToList(),
                    SkippedBooks = skipped.Select(s => s.Book).ToList()
                });

            foreach (var volume in assembled)
            {
                Mocker.GetMock<IDownloadedBooksImportService>()
                    .Setup(v => v.ProcessPath(volume.CbzPath, It.IsAny<ImportMode>(), It.IsAny<Author>(), It.IsAny<DownloadClientItem>(), It.IsAny<Book>()))
                    .Returns(new List<ImportResult>
                    {
                        new ImportResult(new ImportDecision<LocalBook>(new LocalBook { Path = volume.CbzPath, Author = _trackedDownload.RemoteBook.Author, Book = volume.Book }))
                    });
            }

            return assembled;
        }

        [Test]
        public void a_chapter_grab_imports_each_built_volume_from_the_work_folder()
        {
            var (vol9, vol10) = GivenChapterPack();
            GivenGrabbedHistory(ChapterGrab);
            var built = GivenAssembledVolumes(new[] { (vol9, 72.0, 81.0), (vol10, 82.0, 90.0) });

            Subject.Import(_trackedDownload);

            var outputPath = _trackedDownload.DownloadItem.OutputPath.FullPath;
            Mocker.GetMock<IChapterVolumeAssembler>()
                .Verify(s => s.Assemble(outputPath, _trackedDownload.RemoteBook.Author, It.Is<List<Book>>(b => b.Count == 2), WorkFolder, 0), Times.Once());

            foreach (var volume in built)
            {
                Mocker.GetMock<IDownloadedBooksImportService>()
                    .Verify(v => v.ProcessPath(volume.CbzPath, ImportMode.Move, _trackedDownload.RemoteBook.Author, _trackedDownload.DownloadItem, volume.Book), Times.Once());
            }

            Mocker.GetMock<IDownloadedBooksImportService>()
                .Verify(v => v.ProcessPath(outputPath, It.IsAny<ImportMode>(), It.IsAny<Author>(), It.IsAny<DownloadClientItem>(), It.IsAny<Book>()), Times.Never());
            Mocker.GetMock<IFailedDownloadService>()
                .Verify(v => v.MarkAsFailed(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<string>()), Times.Never());
            Mocker.GetMock<IChapterWorkFolder>().Verify(v => v.Remove(WorkFolder), Times.AtLeastOnce());

            _trackedDownload.State.Should().Be(TrackedDownloadState.Imported);
        }

        [Test]
        public void a_chapter_grab_with_the_feature_off_is_still_a_failed_chapter_rip()
        {
            GivenChapterPack(enabled: false);
            GivenGrabbedHistory(ChapterGrab);

            Subject.Import(_trackedDownload);

            Mocker.GetMock<IChapterVolumeAssembler>()
                .Verify(s => s.Assemble(It.IsAny<string>(), It.IsAny<Author>(), It.IsAny<List<Book>>(), It.IsAny<string>(), It.IsAny<double>()), Times.Never());
            Mocker.GetMock<IFailedDownloadService>()
                .Verify(v => v.MarkAsFailed(_trackedDownload.DownloadItem.DownloadId, false, It.Is<string>(r => r.StartsWith("Chapter-numbered rip: "))), Times.Once());

            ExceptionVerification.IgnoreWarns();
        }

        [Test]
        public void a_series_with_chapter_builds_off_is_still_a_failed_chapter_rip()
        {
            GivenChapterPack();
            _trackedDownload.RemoteBook.Author.BuildFromChapters = false;
            GivenGrabbedHistory(ChapterGrab);

            Subject.Import(_trackedDownload);

            Mocker.GetMock<IChapterVolumeAssembler>()
                .Verify(s => s.Assemble(It.IsAny<string>(), It.IsAny<Author>(), It.IsAny<List<Book>>(), It.IsAny<string>(), It.IsAny<double>()), Times.Never());
            Mocker.GetMock<IFailedDownloadService>()
                .Verify(v => v.MarkAsFailed(_trackedDownload.DownloadItem.DownloadId, false, It.Is<string>(r => r.StartsWith("Chapter-numbered rip: "))), Times.Once());

            ExceptionVerification.IgnoreWarns();
        }

        // A whole official set whose title names neither chapters nor volumes (2026-12-29): the files say what it is.
        private (Book Vol9, Book Vol10) GivenChapterSetTitled(string title)
        {
            var books = GivenChapterPack();
            var author = _trackedDownload.RemoteBook.Author;
            author.QualityProfile = new QualityProfile { Items = Qualities.QualityFixture.GetDefaultQualities(Quality.CbzChapters, Quality.CBZ) };
            _trackedDownload.DownloadItem.Title = title;
            GivenGrabbedHistory(title);
            GivenOnDisk(books.Vol9, null);
            GivenOnDisk(books.Vol10, null);

            return books;
        }

        private void GivenOnDisk(Book book, Quality quality)
        {
            book.Monitored = true;
            var edition = book.Editions.Value.Single();
            edition.BookId = book.Id;
            edition.Monitored = true;
            edition.BookFiles = quality == null ? new List<BookFile>() : new List<BookFile> { new BookFile { Quality = new QualityModel(quality) } };

            var books = _trackedDownload.RemoteBook.Books.ToList();
            Mocker.GetMock<IBookService>().Setup(s => s.GetBooksByAuthor(3)).Returns(books);
            Mocker.GetMock<IEditionService>().Setup(s => s.GetEditionsByAuthor(3)).Returns(books.SelectMany(b => b.Editions.Value).ToList());
        }

        // Such a title maps to every volume of the series; only the ones without a file are built.
        [Test]
        public void a_plain_titled_chapter_set_builds_only_the_volumes_without_a_file()
        {
            var (vol9, vol10) = GivenChapterSetTitled("Sample Series (2026) (Digital) (group)");
            GivenOnDisk(vol9, Quality.CBZ);
            GivenAssembledVolumes(new[] { (vol10, 82.0, 90.0) });

            Subject.Import(_trackedDownload);

            Mocker.GetMock<IChapterVolumeAssembler>()
                .Verify(s => s.Assemble(It.IsAny<string>(), It.IsAny<Author>(), It.Is<List<Book>>(b => b.Single().Id == 10), WorkFolder, 0), Times.Once());
            _trackedDownload.State.Should().Be(TrackedDownloadState.Imported);
        }

        [Test]
        public void an_official_set_of_chapter_files_under_a_plain_title_is_built_into_volumes()
        {
            var (vol9, vol10) = GivenChapterSetTitled("Sample Series (2026) (Digital) (group)");
            GivenAssembledVolumes(new[] { (vol9, 72.0, 81.0), (vol10, 82.0, 90.0) });

            Subject.Import(_trackedDownload);

            Mocker.GetMock<IFailedDownloadService>()
                .Verify(v => v.MarkAsFailed(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<string>()), Times.Never());
            _trackedDownload.State.Should().Be(TrackedDownloadState.Imported);
        }

        [TestCase("Sample Series (2026) (group)")]
        [TestCase("Sample Series (2026) (Digital) (scanlation)")]
        [TestCase("Sample Series v09-10 (2026) (Digital) (group)")]
        [TestCase("Sample Series Other Arc c001-019 (2026) (Digital) (group)")]
        [TestCase("Sample Series Other Arc (2026) (Digital) (group)")]
        [TestCase("Sample Series Other Arc 001-019 (Digital) (group)")]
        [TestCase("Sample Series 01-10 (Digital) (group)")]
        public void a_chapter_set_that_is_not_official_or_names_volumes_is_still_a_failed_chapter_rip(string title)
        {
            GivenChapterSetTitled(title);

            Subject.Import(_trackedDownload);

            Mocker.GetMock<IFailedDownloadService>()
                .Verify(v => v.MarkAsFailed(_trackedDownload.DownloadItem.DownloadId, false, It.Is<string>(r => r.StartsWith("Chapter-numbered rip: "))), Times.Once());

            ExceptionVerification.IgnoreWarns();
        }

        // Bare chapter ranges, final review (2026-12-09). The catalogue's last volume for the two tests below.
        private void GivenCatalogueEndsAt(int lastVolume)
        {
            Mocker.GetMock<IBookService>()
                .Setup(s => s.GetBooksByAuthorMetadataId(It.IsAny<int>()))
                .Returns(Enumerable.Range(1, lastVolume).Select(n => new Book { Id = n, VolumeNumber = n }).ToList());
        }

        // A grab whose title is a bare range that may as well be volumes (a pack named "Sample Series 001-010",
        // taken by hand from a rejected search result) is no chapter release at import either: it is not handed
        // to the chapter builder, which would find no chapters, fail it and have it removed.
        [Test]
        public void a_bare_range_grab_that_may_as_well_be_volumes_is_not_built_from_chapters()
        {
            GivenChapterPack();
            GivenCatalogueEndsAt(10);
            GivenGrabbedHistory("Sample Series 001-010 (2021-2026) (Digital) (group)");
            _trackedDownload.RemoteBook.ParsedBookInfo = new ParsedBookInfo { ChapterRange = new ChapterRange { Start = 1, End = 10, IsDigital = true, Bare = true } };

            Subject.Import(_trackedDownload);

            Mocker.GetMock<IChapterVolumeAssembler>()
                .Verify(s => s.Assemble(It.IsAny<string>(), It.IsAny<Author>(), It.IsAny<List<Book>>(), It.IsAny<string>(), It.IsAny<double>()), Times.Never());

            ExceptionVerification.IgnoreWarns();
        }

        // A bare range past the catalogue's last volume is built, and a bare-numbered file inside the title's own
        // range is never one of its chapters: the range end goes to the builder as the floor, so only files that
        // carry a chapter token count ("Sample Series 01-15" with files 01..15 is fifteen volumes, never Vol. 3).
        [Test]
        public void a_bare_range_grab_hands_its_range_end_to_the_builder_as_the_floor()
        {
            var (vol9, vol10) = GivenChapterPack();
            GivenCatalogueEndsAt(10);
            GivenGrabbedHistory("Sample Series 001-090 (2021-2026) (Digital) (group)");
            GivenAssembledVolumes(new[] { (vol9, 72.0, 81.0), (vol10, 82.0, 90.0) });

            Subject.Import(_trackedDownload);

            Mocker.GetMock<IChapterVolumeAssembler>()
                .Verify(s => s.Assemble(It.IsAny<string>(), It.IsAny<Author>(), It.IsAny<List<Book>>(), It.IsAny<string>(), 90), Times.Once());

            ExceptionVerification.IgnoreWarns();
        }

        // The files settle what a bare range left open (2026-12-09). A bare-range grab whose files name volumes,
        // none of them a chapter, is a pack of volumes on a catalogue that is behind ("Sample Series 001-015"
        // holding v01..v15): it takes the ordinary import, and is never failed as a chapter release that completes
        // nothing.
        [Test]
        public void a_bare_range_grab_whose_files_name_volumes_takes_the_ordinary_import()
        {
            GivenChapterPack();
            GivenCatalogueEndsAt(10);
            GivenGrabbedHistory("Sample Series 001-015 (2021-2026) (Digital) (group)");
            GivenNothingImportedFrom(Enumerable.Range(1, 15).Select(v => $"Sample Series v{v:00} (2021) (Digital) (group).cbz").ToArray());
            GivenAssembledVolumes(new (Book, double, double)[0]);

            Subject.Import(_trackedDownload);

            Mocker.GetMock<IChapterVolumeAssembler>()
                .Verify(s => s.Assemble(It.IsAny<string>(), It.IsAny<Author>(), It.IsAny<List<Book>>(), It.IsAny<string>(), It.IsAny<double>()), Times.Never());
            Mocker.GetMock<IDownloadedBooksImportService>()
                .Verify(v => v.ProcessPath(_trackedDownload.DownloadItem.OutputPath.FullPath, ImportMode.Auto, It.IsAny<Author>(), It.IsAny<DownloadClientItem>(), It.IsAny<Book>()), Times.Once());
            Mocker.GetMock<IFailedDownloadService>()
                .Verify(v => v.MarkAsFailed(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<string>()), Times.Never());

            ExceptionVerification.IgnoreWarns();
        }

        // Final review (2026-12-09): bare numbers say nothing either way -- "Sample Series 001-015" holding
        // 001..015 may be fifteen chapters as well as fifteen volumes. With no file that names a volume it is not
        // taken for a pack: it stays the chapter release its title may be, and none of its files reaches the
        // folder import, where a chapter under a bare number could be filed as the volume of that number.
        [Test]
        public void a_bare_range_grab_of_bare_numbered_files_is_not_taken_for_a_pack_of_volumes()
        {
            var (vol9, vol10) = GivenChapterPack();
            GivenCatalogueEndsAt(10);
            GivenGrabbedHistory("Sample Series 001-015 (2021-2026) (Digital) (group)");
            GivenNothingImportedFrom(Enumerable.Range(1, 15).Select(v => $"Sample Series {v:000} (Digital).cbz").ToArray());
            GivenAssembledVolumes(new (Book, double, double)[0], (vol9, "Vol. 9: chapter 72 missing"), (vol10, "Vol. 10: chapter 82 missing"));

            Subject.Import(_trackedDownload);

            Mocker.GetMock<IChapterVolumeAssembler>()
                .Verify(s => s.Assemble(It.IsAny<string>(), It.IsAny<Author>(), It.IsAny<List<Book>>(), It.IsAny<string>(), 15), Times.Once());
            Mocker.GetMock<IDownloadedBooksImportService>()
                .Verify(v => v.ProcessPath(It.IsAny<string>(), It.IsAny<ImportMode>(), It.IsAny<Author>(), It.IsAny<DownloadClientItem>(), It.IsAny<Book>()), Times.Never());
            Mocker.GetMock<IFailedDownloadService>()
                .Verify(v => v.MarkAsFailed(_trackedDownload.DownloadItem.DownloadId, false, It.Is<string>(r => r.StartsWith("Chapter release completes no volume"))), Times.Once());

            ExceptionVerification.IgnoreWarns();
        }

        // Final review (2026-12-09): the volumes a bare-range grab maps are a chapter plan -- the ones its range
        // could complete -- not what its title names. A lone volume file under such a title is judged by its own
        // name, never forced onto the plan's one volume as the file of a single-volume grab is.
        [Test]
        public void a_lone_volume_file_under_a_bare_range_is_not_forced_onto_the_mapped_volume()
        {
            var (vol9, _) = GivenChapterPack();
            _trackedDownload.RemoteBook.Books = new List<Book> { vol9 };
            GivenCatalogueEndsAt(10);
            GivenGrabbedHistory("Sample Series 001-090 (2021-2026) (Digital) (group)");
            GivenNothingImportedFrom("Sample Series v03 (2021) (Digital) (group).cbz");

            Subject.Import(_trackedDownload);

            Mocker.GetMock<IDownloadedBooksImportService>()
                .Verify(v => v.ProcessPath(_trackedDownload.DownloadItem.OutputPath.FullPath, ImportMode.Auto, It.IsAny<Author>(), It.IsAny<DownloadClientItem>(), null), Times.Once());
            Mocker.GetMock<IDownloadedBooksImportService>()
                .Verify(v => v.ProcessPath(It.IsAny<string>(), It.IsAny<ImportMode>(), It.IsAny<Author>(), It.IsAny<DownloadClientItem>(), It.IsNotNull<Book>()), Times.Never());

            ExceptionVerification.IgnoreWarns();
        }

        // ... while one that does hold chapter files and completes no volume is the chapter release its title
        // says it is, and fails as one.
        [Test]
        public void a_bare_range_grab_with_chapter_files_that_builds_nothing_is_still_failed()
        {
            var (vol9, vol10) = GivenChapterPack();
            GivenCatalogueEndsAt(10);
            GivenGrabbedHistory("Sample Series 001-090 (2021-2026) (Digital) (group)");
            GivenAssembledVolumes(new (Book, double, double)[0], (vol9, "Vol. 9: chapter 75 missing"), (vol10, "Vol. 10: chapter 85 missing"));

            Subject.Import(_trackedDownload);

            Mocker.GetMock<IDownloadedBooksImportService>()
                .Verify(v => v.ProcessPath(It.IsAny<string>(), It.IsAny<ImportMode>(), It.IsAny<Author>(), It.IsAny<DownloadClientItem>(), It.IsAny<Book>()), Times.Never());
            Mocker.GetMock<IFailedDownloadService>()
                .Verify(v => v.MarkAsFailed(_trackedDownload.DownloadItem.DownloadId, false, It.Is<string>(r => r.StartsWith("Chapter release completes no volume"))), Times.Once());

            ExceptionVerification.IgnoreWarns();
        }

        // A title with a chapter token leaves nothing open: it goes to the builder whatever its files are called.
        [Test]
        public void a_tokened_chapter_grab_goes_to_the_builder_whatever_its_files_are_called()
        {
            var (vol9, vol10) = GivenChapterPack();
            GivenCatalogueEndsAt(10);
            GivenGrabbedHistory(ChapterGrab);
            GivenPayloadFiles("sample-a.cbz", "sample-b.cbz", "sample-c.cbz");
            GivenAssembledVolumes(new (Book, double, double)[0], (vol9, "Vol. 9: chapter 72 missing"), (vol10, "Vol. 10: chapter 82 missing"));

            Subject.Import(_trackedDownload);

            Mocker.GetMock<IChapterVolumeAssembler>()
                .Verify(s => s.Assemble(It.IsAny<string>(), It.IsAny<Author>(), It.IsAny<List<Book>>(), It.IsAny<string>(), It.IsAny<double>()), Times.Once());
            Mocker.GetMock<IDownloadedBooksImportService>()
                .Verify(v => v.ProcessPath(It.IsAny<string>(), It.IsAny<ImportMode>(), It.IsAny<Author>(), It.IsAny<DownloadClientItem>(), It.IsAny<Book>()), Times.Never());

            ExceptionVerification.IgnoreWarns();
        }

        [Test]
        public void the_grabbed_title_decides_not_the_client_name()
        {
            var (vol9, _) = GivenChapterPack();
            GivenGrabbedHistory("Sample Series v09 (Digital)");
            _trackedDownload.RemoteBook.ParsedBookInfo = new ParsedBookInfo { ChapterRange = new ChapterRange { Start = 72, End = 90, IsDigital = true } };
            GivenAssembled(vol9, 72, 81);

            Subject.Import(_trackedDownload);

            Mocker.GetMock<IChapterVolumeAssembler>()
                .Verify(s => s.Assemble(It.IsAny<string>(), It.IsAny<Author>(), It.IsAny<List<Book>>(), It.IsAny<string>(), It.IsAny<double>()), Times.Never());

            ExceptionVerification.IgnoreWarns();
        }

        [Test]
        public void an_untracked_chapter_pack_mapped_to_a_series_is_built()
        {
            var (vol9, _) = GivenChapterPack();
            _trackedDownload.RemoteBook.ParsedBookInfo = new ParsedBookInfo { ChapterRange = new ChapterRange { Start = 72, End = 90, IsDigital = true } };
            var built = GivenAssembled(vol9, 72, 81);

            Subject.Import(_trackedDownload);

            Mocker.GetMock<IDownloadedBooksImportService>()
                .Verify(v => v.ProcessPath(built.CbzPath, ImportMode.Move, _trackedDownload.RemoteBook.Author, _trackedDownload.DownloadItem, vol9), Times.Once());
            Mocker.GetMock<IFailedDownloadService>()
                .Verify(v => v.MarkAsFailed(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<string>()), Times.Never());
        }

        [Test]
        public void an_untracked_chapter_pack_with_the_feature_off_is_parked_as_before()
        {
            GivenChapterPack(enabled: false);
            _trackedDownload.RemoteBook.ParsedBookInfo = new ParsedBookInfo { ChapterRange = new ChapterRange { Start = 72, End = 90, IsDigital = true } };

            Subject.Import(_trackedDownload);

            Mocker.GetMock<IChapterVolumeAssembler>()
                .Verify(s => s.Assemble(It.IsAny<string>(), It.IsAny<Author>(), It.IsAny<List<Book>>(), It.IsAny<string>(), It.IsAny<double>()), Times.Never());
            _trackedDownload.State.Should().Be(TrackedDownloadState.ImportFailed);
            _trackedDownload.StatusMessages.SelectMany(m => m.Messages).Should().Contain(m => m.StartsWith("Chapter-numbered rip: "));

            ExceptionVerification.IgnoreWarns();
        }

        [Test]
        public void an_untracked_scanlation_chapter_pack_is_never_built()
        {
            GivenChapterPack();
            _trackedDownload.RemoteBook.ParsedBookInfo = new ParsedBookInfo { ChapterRange = new ChapterRange { Start = 72, End = 90, IsDigital = true, IsScanlation = true } };

            Subject.Import(_trackedDownload);

            Mocker.GetMock<IChapterVolumeAssembler>()
                .Verify(s => s.Assemble(It.IsAny<string>(), It.IsAny<Author>(), It.IsAny<List<Book>>(), It.IsAny<string>(), It.IsAny<double>()), Times.Never());
            _trackedDownload.State.Should().Be(TrackedDownloadState.ImportFailed);

            ExceptionVerification.IgnoreWarns();
        }

        [Test]
        public void a_skipped_volume_is_reported_in_the_status_messages()
        {
            var (vol9, vol10) = GivenChapterPack();
            GivenGrabbedHistory(ChapterGrab);
            GivenAssembled(vol9, 72, 81, (vol10, "Vol. 10: chapter 85 missing"));

            Subject.Import(_trackedDownload);

            _trackedDownload.State.Should().Be(TrackedDownloadState.Imported);
            _trackedDownload.StatusMessages.SelectMany(m => m.Messages).Should().Contain("Vol. 10: chapter 85 missing");
            _trackedDownload.StatusMessages.SelectMany(m => m.MessageTexts ?? new List<NzbDrone.Common.Localization.ServerText>()).Select(t => t.English).Should().Contain("Vol. 10: chapter 85 missing");
        }

        // The skipped volume's own history says why it was not built.
        [Test]
        public void a_skipped_volume_gets_a_history_row_with_its_reason()
        {
            var (vol9, vol10) = GivenChapterPack();
            GivenGrabbedHistory(ChapterGrab);
            GivenAssembled(vol9, 72, 81, (vol10, "Vol. 10: chapter 85 missing"));

            Subject.Import(_trackedDownload);

            Mocker.GetMock<IEventAggregator>()
                .Verify(v => v.PublishEvent(It.Is<ChapterVolumeSkippedEvent>(e => e.Book == vol10 && e.Reason.English == "Vol. 10: chapter 85 missing" && e.TrackedDownload == _trackedDownload)), Times.Once());
            Mocker.GetMock<IEventAggregator>()
                .Verify(v => v.PublishEvent(It.Is<ChapterVolumeSkippedEvent>(e => e.Book == vol9)), Times.Never());
        }

        [Test]
        public void a_chapter_pack_that_builds_nothing_is_failed_with_its_reasons()
        {
            var (vol9, vol10) = GivenChapterPack();
            GivenGrabbedHistory(ChapterGrab);
            GivenAssembledVolumes(new (Book, double, double)[0], (vol9, "Vol. 9: chapter 75 missing"), (vol10, "Vol. 10: chapter 85 missing"));

            Subject.Import(_trackedDownload);

            Mocker.GetMock<IDownloadedBooksImportService>()
                .Verify(v => v.ProcessPath(It.IsAny<string>(), It.IsAny<ImportMode>(), It.IsAny<Author>(), It.IsAny<DownloadClientItem>(), It.IsAny<Book>()), Times.Never());
            Mocker.GetMock<IFailedDownloadService>()
                .Verify(v => v.MarkAsFailed(_trackedDownload.DownloadItem.DownloadId, false, "Chapter release completes no volume (Vol. 9: chapter 75 missing; Vol. 10: chapter 85 missing)"), Times.Once());
            Mocker.GetMock<IEventAggregator>()
                .Verify(v => v.PublishEvent(It.IsAny<ChapterVolumeSkippedEvent>()), Times.Never());
            _trackedDownload.StatusMessages.SelectMany(m => m.Messages).Should().Contain("Vol. 9: chapter 75 missing");
            Mocker.GetMock<IChapterWorkFolder>().Verify(v => v.Remove(WorkFolder), Times.AtLeastOnce());

            ExceptionVerification.IgnoreWarns();
        }

        [Test]
        public void the_work_folder_is_deleted_when_the_import_throws()
        {
            var (vol9, _) = GivenChapterPack();
            GivenGrabbedHistory(ChapterGrab);
            var built = GivenAssembled(vol9, 72, 81);

            Mocker.GetMock<IDownloadedBooksImportService>()
                .Setup(v => v.ProcessPath(built.CbzPath, It.IsAny<ImportMode>(), It.IsAny<Author>(), It.IsAny<DownloadClientItem>(), It.IsAny<Book>()))
                .Throws(new IOException("disk full"));

            Assert.Throws<IOException>(() => Subject.Import(_trackedDownload));

            Mocker.GetMock<IChapterWorkFolder>().Verify(v => v.Remove(WorkFolder), Times.AtLeastOnce());
        }

        [Test]
        public void a_normal_volume_grab_never_assembles()
        {
            GivenChapterPack();
            GivenGrabbedHistory("Sample Series v09 (Digital)");
            GivenImported(new[] { "Sample Series v09 (Digital).cbz" }, _trackedDownload.RemoteBook.Books[0]);
            _trackedDownload.RemoteBook.Books = new List<Book> { _trackedDownload.RemoteBook.Books[0] };

            Subject.Import(_trackedDownload);

            Mocker.GetMock<IChapterVolumeAssembler>()
                .Verify(s => s.Assemble(It.IsAny<string>(), It.IsAny<Author>(), It.IsAny<List<Book>>(), It.IsAny<string>(), It.IsAny<double>()), Times.Never());
            AssertImported();
        }

        // Monthly packs (2026-10-21): one torrent holding volumes of several series, only the matched files
        // selected. Each file is copied onto its own volume; the rest of the download is never read.
        private (Book Kaiju, Book Jujutsu) GivenPack()
        {
            var kaijuSeries = new Author { Id = 1, Metadata = new AuthorMetadata { Name = "Golem No. 8 - Relax", ForeignAuthorId = "kaiju-relax" } };
            var jujutsuSeries = new Author { Id = 2, Metadata = new AuthorMetadata { Name = "Majutsu Kaiten", ForeignAuthorId = "majutsu-kaiten" } };

            var kaiju = new Book { Id = 11, VolumeNumber = 2, Author = kaijuSeries };
            kaiju.WithEdition(MediaType.Archive);
            var jujutsu = new Book { Id = 21, VolumeNumber = 28, Author = jujutsuSeries };
            jujutsu.WithEdition(MediaType.Archive);

            _trackedDownload.RemoteBook.Author = kaijuSeries;
            _trackedDownload.RemoteBook.Books = new List<Book> { kaiju, jujutsu };
            _trackedDownload.RemoteBook.PackFiles = new Dictionary<int, TorrentFileEntry>
            {
                { 11, new TorrentFileEntry(4, KaijuFile, 0) },
                { 21, new TorrentFileEntry(9, JujutsuFile, 0) }
            };
            _trackedDownload.DownloadItem.Title = PackTitle;
            _trackedDownload.DownloadItem.DownloadId = "PACKHASH";

            GivenGrabbedHistory(PackTitle);

            return (kaiju, jujutsu);
        }

        private string PackPath(string root, string file)
        {
            return Path.Combine(new[] { root }.Concat(file.Split('/')).ToArray());
        }

        private void GivenPackFile(string path, Book book, params string[] rejections)
        {
            Mocker.GetMock<IDiskProvider>().Setup(s => s.FileExists(path)).Returns(true);

            var decision = rejections.Any()
                ? new ImportDecision<LocalBook>(new LocalBook { Path = path, Author = book.Author.Value, Book = book }, rejections.Select(r => new Rejection(r)).ToArray())
                : new ImportDecision<LocalBook>(new LocalBook { Path = path, Author = book.Author.Value, Book = book });

            Mocker.GetMock<IDownloadedBooksImportService>()
                .Setup(v => v.ProcessPath(path, It.IsAny<ImportMode>(), It.IsAny<Author>(), It.IsAny<DownloadClientItem>(), It.IsAny<Book>()))
                .Returns(new List<ImportResult> { new ImportResult(decision, rejections) });
        }

        private void VerifyPackFileImported(string path, Book book)
        {
            Mocker.GetMock<IDownloadedBooksImportService>()
                .Verify(v => v.ProcessPath(path, ImportMode.Copy, book.Author.Value, _trackedDownload.DownloadItem, book), Times.Once());
        }

        private void VerifyNoFolderImport(string folder)
        {
            Mocker.GetMock<IDownloadedBooksImportService>()
                .Verify(v => v.ProcessPath(folder, It.IsAny<ImportMode>(), It.IsAny<Author>(), It.IsAny<DownloadClientItem>(), It.IsAny<Book>()), Times.Never());
            Mocker.GetMock<IDownloadedBooksImportService>()
                .Verify(v => v.ProcessPath(It.IsAny<string>(), It.IsNotIn(ImportMode.Copy), It.IsAny<Author>(), It.IsAny<DownloadClientItem>(), It.IsAny<Book>()), Times.Never());
        }

        [Test]
        public void a_pack_with_a_top_folder_copies_each_matched_file_onto_its_own_volume()
        {
            var (kaiju, jujutsu) = GivenPack();
            var root = _trackedDownload.DownloadItem.OutputPath.FullPath;
            Mocker.GetMock<IDiskProvider>().Setup(s => s.FolderExists(root)).Returns(true);
            GivenPackFile(PackPath(root, KaijuFile), kaiju);
            GivenPackFile(PackPath(root, JujutsuFile), jujutsu);

            Subject.Import(_trackedDownload);

            VerifyPackFileImported(PackPath(root, KaijuFile), kaiju);
            VerifyPackFileImported(PackPath(root, JujutsuFile), jujutsu);
            VerifyNoFolderImport(root);
            Mocker.GetMock<IDiskProvider>().Verify(s => s.GetFiles(It.IsAny<string>(), It.IsAny<bool>()), Times.Never());
            Mocker.GetMock<IEventAggregator>().Verify(v => v.PublishEvent(It.IsAny<DownloadCompletedEvent>()), Times.Once());

            _trackedDownload.State.Should().Be(TrackedDownloadState.Imported);
        }

        [Test]
        public void a_pack_with_root_level_files_imports_from_the_folder_its_output_file_is_in()
        {
            // No top folder: the client reports one of the pack's files as the download's path.
            var (kaiju, jujutsu) = GivenPack();
            var root = @"C:\DropFolder".AsOsAgnostic();
            _trackedDownload.DownloadItem.OutputPath = new OsPath(PackPath(root, KaijuFile));
            GivenPackFile(PackPath(root, KaijuFile), kaiju);
            GivenPackFile(PackPath(root, JujutsuFile), jujutsu);

            Subject.Import(_trackedDownload);

            VerifyPackFileImported(PackPath(root, KaijuFile), kaiju);
            VerifyPackFileImported(PackPath(root, JujutsuFile), jujutsu);
            VerifyNoFolderImport(root);

            _trackedDownload.State.Should().Be(TrackedDownloadState.Imported);
        }

        [TestCase("Chapter 001.cbz", "Chapter 002.cbz", "Chapter 003.cbz", "Chapter 004.cbz")]
        [TestCase("Some Novel Vol. 1.epub", "Some Novel Vol. 2.epub")]
        public void a_pack_skips_the_chapter_rip_and_wrong_payload_checks(params string[] otherFiles)
        {
            var (kaiju, jujutsu) = GivenPack();
            GivenPayloadFiles(otherFiles);
            var root = _trackedDownload.DownloadItem.OutputPath.FullPath;
            GivenPackFile(PackPath(root, KaijuFile), kaiju);
            GivenPackFile(PackPath(root, JujutsuFile), jujutsu);

            Subject.Import(_trackedDownload);

            Mocker.GetMock<IFailedDownloadService>()
                .Verify(v => v.MarkAsFailed(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<string>()), Times.Never());
            VerifyPackFileImported(PackPath(root, KaijuFile), kaiju);
            VerifyPackFileImported(PackPath(root, JujutsuFile), jujutsu);

            _trackedDownload.State.Should().Be(TrackedDownloadState.Imported);
        }

        [Test]
        public void a_missing_pack_file_leaves_only_its_own_volume_unimported()
        {
            var (kaiju, jujutsu) = GivenPack();
            var root = _trackedDownload.DownloadItem.OutputPath.FullPath;
            Mocker.GetMock<IDiskProvider>().Setup(s => s.FolderExists(root)).Returns(true);
            GivenPackFile(PackPath(root, KaijuFile), kaiju);

            Subject.Import(_trackedDownload);

            VerifyPackFileImported(PackPath(root, KaijuFile), kaiju);
            Mocker.GetMock<IDownloadedBooksImportService>()
                .Verify(v => v.ProcessPath(PackPath(root, JujutsuFile), It.IsAny<ImportMode>(), It.IsAny<Author>(), It.IsAny<DownloadClientItem>(), It.IsAny<Book>()), Times.Never());
            Mocker.GetMock<IEventAggregator>()
                .Verify(v => v.PublishEvent(It.Is<ChapterVolumeSkippedEvent>(e => e.Book == jujutsu && e.Reason.English.Contains(JujutsuFile))), Times.Once());
            Mocker.GetMock<IEventAggregator>()
                .Verify(v => v.PublishEvent(It.Is<ChapterVolumeSkippedEvent>(e => e.Book == kaiju)), Times.Never());
            Mocker.GetMock<IEventAggregator>().Verify(v => v.PublishEvent(It.IsAny<DownloadCompletedEvent>()), Times.Once());

            _trackedDownload.State.Should().Be(TrackedDownloadState.Imported);
            ExceptionVerification.IgnoreWarns();
        }

        [Test]
        public void an_unimportable_pack_file_leaves_only_its_own_volume_unimported()
        {
            var (kaiju, jujutsu) = GivenPack();
            var root = _trackedDownload.DownloadItem.OutputPath.FullPath;
            Mocker.GetMock<IDiskProvider>().Setup(s => s.FolderExists(root)).Returns(true);
            GivenPackFile(PackPath(root, KaijuFile), kaiju, "Not an upgrade for existing book file(s)");
            GivenPackFile(PackPath(root, JujutsuFile), jujutsu);

            Subject.Import(_trackedDownload);

            VerifyPackFileImported(PackPath(root, JujutsuFile), jujutsu);
            Mocker.GetMock<IEventAggregator>()
                .Verify(v => v.PublishEvent(It.Is<ChapterVolumeSkippedEvent>(e => e.Book == kaiju &&
                                                                                 e.Reason.English.Contains(KaijuFile) &&
                                                                                 e.Reason.English.Contains("Not an upgrade for existing book file(s)"))),
                                                                                 Times.Once());
            Mocker.GetMock<IEventAggregator>()
                .Verify(v => v.PublishEvent(It.Is<ChapterVolumeSkippedEvent>(e => e.Book == jujutsu)), Times.Never());
            Mocker.GetMock<IEventAggregator>().Verify(v => v.PublishEvent(It.IsAny<DownloadCompletedEvent>()), Times.Once());

            _trackedDownload.State.Should().Be(TrackedDownloadState.Imported);
            ExceptionVerification.IgnoreWarns();
        }

        [Test]
        public void a_pack_none_of_whose_files_are_there_waits_instead_of_completing()
        {
            // Every file missing is a path problem (a remote path mapping), not a bad volume: retried, never settled.
            GivenPack();

            Subject.Import(_trackedDownload);

            Mocker.GetMock<IEventAggregator>().Verify(v => v.PublishEvent(It.IsAny<DownloadCompletedEvent>()), Times.Never());
            Mocker.GetMock<IEventAggregator>().Verify(v => v.PublishEvent(It.IsAny<ChapterVolumeSkippedEvent>()), Times.Never());

            _trackedDownload.State.Should().Be(TrackedDownloadState.ImportPending);
            ExceptionVerification.IgnoreWarns();
        }

        [Test]
        public void a_pack_imports_only_the_volumes_this_download_has_not_imported_yet()
        {
            // An imported pack later had another volume's file selected (a later grab from the same torrent).
            var (kaiju, jujutsu) = GivenPack();
            var root = _trackedDownload.DownloadItem.OutputPath.FullPath;
            Mocker.GetMock<IDiskProvider>().Setup(s => s.FolderExists(root)).Returns(true);
            GivenPackFile(PackPath(root, KaijuFile), kaiju);
            GivenPackFile(PackPath(root, JujutsuFile), jujutsu);

            Mocker.GetMock<IHistoryService>()
                .Setup(s => s.FindByDownloadId("PACKHASH"))
                .Returns(new List<EntityHistory>
                {
                    new EntityHistory { EventType = EntityHistoryEventType.Grabbed, BookId = 21, DownloadId = "PACKHASH", SourceTitle = PackTitle },
                    new EntityHistory { EventType = EntityHistoryEventType.BookFileImported, BookId = 11, DownloadId = "PACKHASH" },
                    new EntityHistory { EventType = EntityHistoryEventType.Grabbed, BookId = 11, DownloadId = "PACKHASH", SourceTitle = PackTitle }
                });

            Subject.Import(_trackedDownload);

            VerifyPackFileImported(PackPath(root, JujutsuFile), jujutsu);
            Mocker.GetMock<IDownloadedBooksImportService>()
                .Verify(v => v.ProcessPath(PackPath(root, KaijuFile), It.IsAny<ImportMode>(), It.IsAny<Author>(), It.IsAny<DownloadClientItem>(), It.IsAny<Book>()), Times.Never());
            Mocker.GetMock<IEventAggregator>().Verify(v => v.PublishEvent(It.IsAny<DownloadCompletedEvent>()), Times.Once());

            _trackedDownload.State.Should().Be(TrackedDownloadState.Imported);
        }

        private void AssertNotImported()
        {
            Mocker.GetMock<IEventAggregator>()
                  .Verify(v => v.PublishEvent(It.IsAny<DownloadCompletedEvent>()), Times.Never());

            _trackedDownload.State.Should().Be(TrackedDownloadState.ImportFailed);
        }

        private void AssertImported()
        {
            Mocker.GetMock<IDownloadedBooksImportService>()
                .Verify(v => v.ProcessPath(_trackedDownload.DownloadItem.OutputPath.FullPath, ImportMode.Auto, _trackedDownload.RemoteBook.Author, _trackedDownload.DownloadItem, It.IsAny<Book>()), Times.Once());

            Mocker.GetMock<IEventAggregator>()
                  .Verify(v => v.PublishEvent(It.IsAny<DownloadCompletedEvent>()), Times.Once());

            _trackedDownload.State.Should().Be(TrackedDownloadState.Imported);
        }

        // A pack that fills a missing volume (2026-11-30): the siblings UpgradeSpecification kept, and the
        // adopted ones AdoptedEditionSpecification refused, are not failures -- the pack delivered what it was
        // grabbed for -- so the download is Imported and leaves the queue (the torrent keeps seeding). A pack
        // none of whose files landed is not: its range lied about the missing volume, and the ImportFailed row
        // in the queue is what stops the next search from grabbing it again.
        private List<ImportResult> GivenPackResults(bool missingVolumeLanded, bool anotherMonitoredHoleLeft = false)
        {
            _trackedDownload.RemoteBook.MediaType = MediaType.Archive;
            _trackedDownload.RemoteBook.Books = new List<Book> { CreateBook(1), CreateBook(2), CreateBook(3) };
            _trackedDownload.RemoteBook.Books.ForEach(b => b.Monitored = true);

            if (anotherMonitoredHoleLeft)
            {
                var hole = CreateBook(4);
                hole.Monitored = true;
                _trackedDownload.RemoteBook.Books.Add(hole);
            }

            // The store after the import: 1 and 2 held their files, 3 holds the pack's if it landed, 4 never got one.
            Mocker.GetMock<IEditionService>()
                .Setup(s => s.GetEditionsByBook(It.IsAny<int>()))
                .Returns((int id) => new List<Edition>
                {
                    new Edition
                    {
                        BookId = id,
                        MediaType = MediaType.Archive,
                        Monitored = true,
                        BookFiles = id <= 2 || (id == 3 && missingVolumeLanded) ? new List<BookFile> { new BookFile { Id = id } } : new List<BookFile>()
                    }
                });

            GivenPayloadFiles("v01.cbz", "v02.cbz", "v03.cbz");

            var outputPath = _trackedDownload.DownloadItem.OutputPath.FullPath;
            const string kept = "Pack sibling kept: the CBZ file already on disk is as good";
            const string adopted = "Adopted original — manage it outside Mangarr";

            var results = new List<ImportResult>
            {
                new ImportResult(new ImportDecision<LocalBook>(new LocalBook { Path = Path.Combine(outputPath, "v01.cbz"), Author = _author, Book = CreateBook(1) }, new Rejection(kept)), kept),
                new ImportResult(new ImportDecision<LocalBook>(new LocalBook { Path = Path.Combine(outputPath, "v02.cbz"), Author = _author, Book = CreateBook(2) }, new Rejection(adopted)), adopted),
                missingVolumeLanded
                    ? new ImportResult(new ImportDecision<LocalBook>(new LocalBook { Path = Path.Combine(outputPath, "v03.cbz"), Author = _author, Book = CreateBook(3) }))
                    : new ImportResult(new ImportDecision<LocalBook>(new LocalBook { Path = Path.Combine(outputPath, "v03.cbz"), Author = _author, Book = CreateBook(3) }, new Rejection(kept)), kept)
            };

            Mocker.GetMock<IDownloadedBooksImportService>()
                .Setup(v => v.ProcessPath(It.IsAny<string>(), It.IsAny<ImportMode>(), It.IsAny<Author>(), It.IsAny<DownloadClientItem>(), It.IsAny<Book>()))
                .Returns(results);

            return results;
        }

        [Test]
        public void a_pack_whose_only_rejections_were_kept_or_adopted_siblings_is_imported_once_the_missing_volume_landed()
        {
            GivenPackResults(missingVolumeLanded: true);

            Subject.Import(_trackedDownload);

            _trackedDownload.State.Should().Be(TrackedDownloadState.Imported);
        }

        // A sibling of the same size (2026-12-13): a pack carrying, byte count for byte count, the file the library
        // already holds is turned away by SameFileSpecification -- alone, or beside the kept-sibling message. That
        // file is delivered like any kept sibling: a pack that filled the missing volume is not parked by it.
        [TestCase(false)]
        [TestCase(true)]
        public void a_pack_with_a_sibling_of_the_same_size_as_the_library_file_is_imported_once_the_missing_volume_landed(bool keptToo)
        {
            const string sameSize = "Has the same filesize as existing file";
            const string kept = "Pack sibling kept: the CBZ file already on disk is as good";
            var results = GivenPackResults(missingVolumeLanded: true);
            var item = results[0].ImportDecision.Item;

            results[0] = keptToo
                ? new ImportResult(new ImportDecision<LocalBook>(item, new Rejection(sameSize), new Rejection(kept)), sameSize, kept)
                : new ImportResult(new ImportDecision<LocalBook>(item, new Rejection(sameSize)), sameSize);

            Subject.Import(_trackedDownload);

            _trackedDownload.State.Should().Be(TrackedDownloadState.Imported);
        }

        // The attempt a restart gives a pack an earlier build parked that way (TrackedDownloadService): the volume
        // it filled is the library's file by now and nothing lands, but this download did land a file before.
        [Test]
        public void a_retried_pack_parked_by_a_sibling_of_the_same_size_is_imported()
        {
            const string sameSize = "Has the same filesize as existing file";
            const string kept = "Pack sibling kept: the CBZ file already on disk is as good";
            var results = GivenPackResults(missingVolumeLanded: true);

            results[0] = new ImportResult(new ImportDecision<LocalBook>(results[0].ImportDecision.Item, new Rejection(sameSize), new Rejection(kept)), sameSize, kept);
            results[2] = new ImportResult(new ImportDecision<LocalBook>(results[2].ImportDecision.Item, new Rejection(sameSize)), sameSize);
            GivenLandedBefore();

            Subject.Import(_trackedDownload);

            _trackedDownload.State.Should().Be(TrackedDownloadState.Imported);
        }

        [Test]
        public void a_pack_with_a_sibling_of_the_same_size_stays_parked_while_another_monitored_volume_has_no_file()
        {
            const string sameSize = "Has the same filesize as existing file";
            var results = GivenPackResults(missingVolumeLanded: true, anotherMonitoredHoleLeft: true);

            results[0] = new ImportResult(new ImportDecision<LocalBook>(results[0].ImportDecision.Item, new Rejection(sameSize)), sameSize);

            Subject.Import(_trackedDownload);

            _trackedDownload.State.Should().Be(TrackedDownloadState.ImportFailed);
        }

        [Test]
        public void a_pack_none_of_whose_files_landed_is_parked_as_import_failed_though_every_rejection_was_a_kept_sibling()
        {
            GivenPackResults(missingVolumeLanded: false);

            Subject.Import(_trackedDownload);

            _trackedDownload.State.Should().Be(TrackedDownloadState.ImportFailed);
        }

        [Test]
        public void a_pack_that_landed_one_volume_but_left_another_monitored_hole_is_parked_as_import_failed()
        {
            GivenPackResults(missingVolumeLanded: true, anotherMonitoredHoleLeft: true);

            Subject.Import(_trackedDownload);

            _trackedDownload.State.Should().Be(TrackedDownloadState.ImportFailed);
        }

        // Full sets (2026-12-29): "Series (2019-2020)" maps to the whole series but only claims those years, so a
        // volume it never held does not hold it back once something landed. One none of whose files landed is parked.
        [TestCase("Wedlocktoxin (2019-2020) (Digital)", true, TrackedDownloadState.Imported)]
        [TestCase("Wedlocktoxin (2019-2020) (Digital)", false, TrackedDownloadState.ImportFailed)]
        [TestCase("Wedlocktoxin (2020) (Digital)", true, TrackedDownloadState.Imported)]
        [TestCase("Wedlocktoxin v01-04 (2019-2020) (Digital)", true, TrackedDownloadState.ImportFailed)]
        public void a_full_set_that_names_only_its_years_is_done_once_a_volume_landed(string title, bool landed, TrackedDownloadState expected)
        {
            GivenPackResults(missingVolumeLanded: landed, anotherMonitoredHoleLeft: true);
            _trackedDownload.DownloadItem.Title = title;

            Subject.Import(_trackedDownload);

            _trackedDownload.State.Should().Be(expected);
        }

        // Search spellings (2026-12-04, goal 6): the pack "Wedlocktoxin v12-15" grabbed for a series whose catalogue ends
        // at v14 maps 12-14; 12 and 13 import (14 is held), and the v15 file has no volume row, so identification
        // rejects it on its volume number. That file is past the catalogue, not a failure; a leftover inside the
        // catalogue's range, or a monitored volume still without a file, is as before.
        private void GivenPastTheCataloguePack(string leftoverFile, string leftoverRejection, bool v14HasFile = true, bool numberedCatalogue = true, bool leftoverNamesAnotherSeries = false)
        {
            _trackedDownload.RemoteBook.MediaType = MediaType.Archive;
            _trackedDownload.RemoteBook.Author = new Author { AuthorMetadataId = 77 };
            _trackedDownload.RemoteBook.Books = new List<Book> { CreateBook(12), CreateBook(13), CreateBook(14) };
            _trackedDownload.RemoteBook.Books.ForEach(b => b.Monitored = true);

            Mocker.GetMock<IBookService>()
                .Setup(s => s.GetBooksByAuthorMetadataId(77))
                .Returns(new List<Book>
                {
                    new Book { Id = 12, VolumeNumber = numberedCatalogue ? 12 : 0 },
                    new Book { Id = 13, VolumeNumber = numberedCatalogue ? 13 : 0 },
                    new Book { Id = 14, VolumeNumber = numberedCatalogue ? 14 : 0 }
                });

            Mocker.GetMock<IEditionService>()
                .Setup(s => s.GetEditionsByBook(It.IsAny<int>()))
                .Returns((int id) => new List<Edition>
                {
                    new Edition
                    {
                        BookId = id,
                        MediaType = MediaType.Archive,
                        Monitored = true,
                        BookFiles = id != 14 || v14HasFile ? new List<BookFile> { new BookFile { Id = id } } : new List<BookFile>()
                    }
                });

            GivenPayloadFiles("Wedlocktoxin v12 (2026) (Digital).cbz", "Wedlocktoxin v13 (2026) (Digital).cbz", leftoverFile);

            var outputPath = _trackedDownload.DownloadItem.OutputPath.FullPath;

            Mocker.GetMock<IDownloadedBooksImportService>()
                .Setup(v => v.ProcessPath(It.IsAny<string>(), It.IsAny<ImportMode>(), It.IsAny<Author>(), It.IsAny<DownloadClientItem>(), It.IsAny<Book>()))
                .Returns(new List<ImportResult>
                {
                    new ImportResult(new ImportDecision<LocalBook>(new LocalBook { Path = Path.Combine(outputPath, "Wedlocktoxin v12 (2026) (Digital).cbz"), Author = _author, Book = CreateBook(12) })),
                    new ImportResult(new ImportDecision<LocalBook>(new LocalBook { Path = Path.Combine(outputPath, "Wedlocktoxin v13 (2026) (Digital).cbz"), Author = _author, Book = CreateBook(13) })),
                    new ImportResult(new ImportDecision<LocalBook>(new LocalBook { Path = Path.Combine(outputPath, leftoverFile), Author = _author, NamesAnotherSeries = leftoverNamesAnotherSeries }, new Rejection(leftoverRejection)), leftoverRejection)
                });
        }

        [TestCase(VolumeRejection)]
        [TestCase("Couldn't find similar volume for Wedlocktoxin")]
        public void a_pack_file_past_the_catalogue_counts_as_delivered(string rejection)
        {
            GivenPastTheCataloguePack("Wedlocktoxin v15 (2026) (Digital).cbz", rejection);

            Subject.Import(_trackedDownload);

            _trackedDownload.State.Should().Be(TrackedDownloadState.Imported);
        }

        // Search spellings final fix (2026-12-04): each forgiven file is logged at Info with its own volume and the
        // catalogue's last, so a "delivered" pack that left a file behind can be traced.
        [Test]
        public void a_pack_file_past_the_catalogue_is_logged_with_its_volume_and_the_catalogues_last()
        {
            var log = new NLog.Targets.MemoryTarget("pastcatalogue") { Layout = "${level}|${message}" };
            NLog.LogManager.Configuration.AddTarget(log.Name, log);
            NLog.LogManager.Configuration.LoggingRules.Add(new NLog.Config.LoggingRule("*", NLog.LogLevel.Info, log));
            NLog.LogManager.ReconfigExistingLoggers();

            try
            {
                GivenPastTheCataloguePack("Wedlocktoxin v15 (2026) (Digital).cbz", VolumeRejection);

                Subject.Import(_trackedDownload);

                log.Logs.Should().Contain(l => l.StartsWith("Info|") && l.Contains("Wedlocktoxin v15 (2026) (Digital).cbz") &&
                                               l.Contains("volume 15") && l.Contains("last volume 14"));
            }
            finally
            {
                foreach (var rule in NLog.LogManager.Configuration.LoggingRules.Where(r => r.Targets.Contains(log)).ToList())
                {
                    NLog.LogManager.Configuration.LoggingRules.Remove(rule);
                }

                NLog.LogManager.Configuration.RemoveTarget(log.Name);
                NLog.LogManager.ReconfigExistingLoggers();
            }
        }

        [Test]
        public void a_pack_file_inside_the_catalogue_is_still_parked_as_import_failed()
        {
            GivenPastTheCataloguePack("Wedlocktoxin v13 (2026) (Digital) (Rillant).cbz", VolumeRejection);

            Subject.Import(_trackedDownload);

            _trackedDownload.State.Should().Be(TrackedDownloadState.ImportFailed);
        }

        // Another series' file in a download (2026-12-22): it was never this series' volume, so a pack that
        // delivered what it was grabbed for is done with it left behind.
        [TestCase(true, true, TrackedDownloadState.Imported)]
        [TestCase(false, true, TrackedDownloadState.ImportFailed)]
        [TestCase(true, false, TrackedDownloadState.ImportFailed)]
        public void another_series_file_does_not_hold_a_delivered_pack(bool namesAnotherSeries, bool v14HasFile, TrackedDownloadState expected)
        {
            GivenPastTheCataloguePack("Sawblade Man v13 (2026) (Digital).cbz", "Couldn't find similar volume for Sawblade Man", v14HasFile, leftoverNamesAnotherSeries: namesAnotherSeries);

            Subject.Import(_trackedDownload);

            _trackedDownload.State.Should().Be(expected);
        }

        [Test]
        public void a_pack_file_past_the_catalogue_does_not_hide_a_monitored_volume_without_a_file()
        {
            GivenPastTheCataloguePack("Wedlocktoxin v15 (2026) (Digital).cbz", VolumeRejection, v14HasFile: false);

            Subject.Import(_trackedDownload);

            _trackedDownload.State.Should().Be(TrackedDownloadState.ImportFailed);
        }

        [Test]
        public void a_catalogue_with_no_numbered_volume_never_forgives_a_leftover()
        {
            GivenPastTheCataloguePack("Wedlocktoxin v15 (2026) (Digital).cbz", VolumeRejection, numberedCatalogue: false);

            Subject.Import(_trackedDownload);

            _trackedDownload.State.Should().Be(TrackedDownloadState.ImportFailed);
        }

        [Test]
        public void a_leftover_with_no_parsable_volume_is_still_parked_as_import_failed()
        {
            GivenPastTheCataloguePack("Wedlocktoxin Special Edition (2026) (Digital).cbz", VolumeRejection);

            Subject.Import(_trackedDownload);

            _trackedDownload.State.Should().Be(TrackedDownloadState.ImportFailed);
        }

        // Loose chapters in a pack (2026-12-08): the release groups put the chapters of the newest, not yet
        // collected volumes beside a pack's volume files, named with a bare number ("Sample Series 141 (2025)
        // (Digital) (group).cbz"). Identification turns each one away, which used to park a pack with kept
        // siblings as ImportFailed for good, and the volumes those chapters complete were never built.
        // The series here: Vols. 1-5, of which the pack carries 1-3 as volume files and chapters 141-150,
        // which are Vols. 4 and 5 (the assembler is a mock: what completes what is its own fixture's).
        private static readonly string[] VolumeFiles = { "Sample Series v01 (2014) (Digital) (group).cbz", "Sample Series v02 (2015) (Digital) (group).cbz", "Sample Series v03 (2016) (Digital) (group).cbz" };
        private static readonly string[] LooseFiles = Enumerable.Range(141, 10).Select(c => $"Sample Series {c} (2025) (Digital) (group).cbz").ToArray();

        private List<Book> _looseSeries;
        private HashSet<int> _looseFileless;
        private HashSet<int> _looseFanOnly;

        // Returns the series' Vols. 4 and 5. What the folder import reports per file is set by ImportResult
        // helpers below; by default v01 and v02 are kept siblings, v03 lands, every loose chapter is turned away.
        private (Book Vol4, Book Vol5) GivenPackWithLooseChapters(bool enabled = true, string grabTitle = LooseGrab, bool chaptersAllowed = true, bool v03Lands = true, string[] payload = null)
        {
            var author = new Author
            {
                Id = 3,
                AuthorMetadataId = 77,
                Metadata = new AuthorMetadata { Name = "Sample Series", ForeignAuthorId = "sample-series" },
                QualityProfile = new QualityProfile
                {
                    Items = new List<QualityProfileQualityItem>
                    {
                        new QualityProfileQualityItem { Quality = Quality.CbzChapters, Allowed = chaptersAllowed },
                        new QualityProfileQualityItem { Quality = Quality.CBZ, Allowed = true }
                    }
                }
            };

            _looseSeries = Enumerable.Range(1, 5).Select(n =>
            {
                var book = new Book { Id = n, VolumeNumber = n, Monitored = true };
                book.WithEdition(MediaType.Archive);
                return book;
            }).ToList();
            _looseFileless = new HashSet<int> { 4, 5 };
            _looseFanOnly = new HashSet<int>();

            if (!v03Lands)
            {
                _looseFileless.Add(3);
            }

            _trackedDownload.RemoteBook.Author = author;
            _trackedDownload.RemoteBook.MediaType = MediaType.Archive;
            _trackedDownload.RemoteBook.Books = _looseSeries.Take(3).ToList();
            _trackedDownload.DownloadItem.Title = "Sample Series (Digital) (group)";
            _trackedDownload.DownloadItem.DownloadId = "abc123";

            GivenGrabbedHistory(grabTitle);
            Mocker.GetMock<NzbDrone.Core.Configuration.IConfigService>().SetupGet(s => s.BuildVolumesFromChapters).Returns(enabled);
            Mocker.GetMock<IChapterWorkFolder>().Setup(s => s.For("abc123")).Returns(WorkFolder);

            Mocker.GetMock<IBookService>().Setup(s => s.GetBooksByAuthorMetadataId(77)).Returns(() => _looseSeries);
            Mocker.GetMock<IBookService>().Setup(s => s.GetBooksByAuthor(3)).Returns(() => _looseSeries);
            Mocker.GetMock<IEditionService>().Setup(s => s.GetEditionsByAuthor(3)).Returns(() => _looseSeries.Select(b => LooseEdition(b.Id)).ToList());
            Mocker.GetMock<IEditionService>().Setup(s => s.GetEditionsByBook(It.IsAny<int>())).Returns((int id) => new List<Edition> { LooseEdition(id) });

            GivenPayloadFiles(payload ?? VolumeFiles.Concat(LooseFiles).ToArray());
            GivenFolderImport(Kept(VolumeFiles[0], 1), Kept(VolumeFiles[1], 2), v03Lands ? Landed(VolumeFiles[2], 3) : Kept(VolumeFiles[2], 3));

            return (_looseSeries[3], _looseSeries[4]);
        }

        // The store as the import leaves it: a volume in _looseFileless has no file, one in _looseFanOnly only a fan copy.
        private Edition LooseEdition(int bookId)
        {
            var files = new List<BookFile>();

            if (_looseFanOnly.Contains(bookId))
            {
                files.Add(new BookFile { Id = 100 + bookId, Quality = new QualityModel(Quality.CbzFanTranslation) });
            }
            else if (!_looseFileless.Contains(bookId))
            {
                files.Add(new BookFile { Id = bookId, Quality = new QualityModel(Quality.CBZ) });
            }

            return new Edition { Id = 200 + bookId, BookId = bookId, MediaType = MediaType.Archive, Monitored = _looseSeries.Single(b => b.Id == bookId).Monitored, BookFiles = files };
        }

        private ImportResult Landed(string file, int bookId)
        {
            var path = Path.Combine(_trackedDownload.DownloadItem.OutputPath.FullPath, file);

            return new ImportResult(new ImportDecision<LocalBook>(new LocalBook { Path = path, Author = _trackedDownload.RemoteBook.Author, Book = _looseSeries.Single(b => b.Id == bookId) }));
        }

        private ImportResult Kept(string file, int bookId)
        {
            return TurnedAway(file, KeptRejection, bookId);
        }

        private ImportResult TurnedAway(string file, string rejection, int? bookId = null)
        {
            var path = Path.Combine(_trackedDownload.DownloadItem.OutputPath.FullPath, file);
            var book = bookId.HasValue ? _looseSeries.Single(b => b.Id == bookId.Value) : null;

            return new ImportResult(new ImportDecision<LocalBook>(new LocalBook { Path = path, Author = _trackedDownload.RemoteBook.Author, Book = book }, new Rejection(rejection)), rejection);
        }

        // What the folder import reports: these results, then every loose chapter in the payload turned away.
        private void GivenFolderImport(params ImportResult[] volumeResults)
        {
            var outputPath = _trackedDownload.DownloadItem.OutputPath.FullPath;
            var payload = Mocker.GetMock<IDiskProvider>().Object.GetFiles(outputPath, true).Select(Path.GetFileName).ToList();
            var results = volumeResults.Concat(LooseFiles.Where(payload.Contains).Select(f => TurnedAway(f, VolumeRejection))).ToList();

            Mocker.GetMock<IDownloadedBooksImportService>()
                .Setup(v => v.ProcessPath(outputPath, It.IsAny<ImportMode>(), It.IsAny<Author>(), It.IsAny<DownloadClientItem>(), It.IsAny<Book>()))
                .Returns(results);
        }

        private void GivenNothingBuilt(params (Book Book, string Reason)[] skipped)
        {
            GivenAssembledVolumes(new (Book Book, double First, double Last)[0], skipped);
        }

        private void VerifyNeverAssembled()
        {
            Mocker.GetMock<IChapterVolumeAssembler>()
                .Verify(s => s.Assemble(It.IsAny<string>(), It.IsAny<Author>(), It.IsAny<List<Book>>(), It.IsAny<string>(), It.IsAny<double>()), Times.Never());
        }

        private void VerifyAssembledFor(params int[] volumes)
        {
            Mocker.GetMock<IChapterVolumeAssembler>()
                .Verify(s => s.Assemble(_trackedDownload.DownloadItem.OutputPath.FullPath,
                        _trackedDownload.RemoteBook.Author,
                        It.Is<List<Book>>(b => b.Select(x => x.Id).SequenceEqual(volumes)),
                        WorkFolder,
                        It.IsAny<double>()),
                    Times.Once());
        }

        [Test]
        public void loose_chapters_in_a_pack_build_the_missing_volumes_they_complete()
        {
            var (vol4, vol5) = GivenPackWithLooseChapters();
            var built = GivenAssembledVolumes(new[] { (vol4, 141.0, 145.0), (vol5, 146.0, 150.0) });

            Subject.Import(_trackedDownload);

            VerifyAssembledFor(4, 5);

            foreach (var volume in built)
            {
                Mocker.GetMock<IDownloadedBooksImportService>()
                    .Verify(v => v.ProcessPath(volume.CbzPath, ImportMode.Move, _trackedDownload.RemoteBook.Author, _trackedDownload.DownloadItem, volume.Book), Times.Once());
            }

            Mocker.GetMock<IDownloadedBooksImportService>()
                .Verify(v => v.ProcessPath(_trackedDownload.DownloadItem.OutputPath.FullPath, ImportMode.Auto, _trackedDownload.RemoteBook.Author, _trackedDownload.DownloadItem, It.IsAny<Book>()), Times.Once());
            Mocker.GetMock<IChapterWorkFolder>().Verify(v => v.Remove(WorkFolder), Times.AtLeastOnce());
            Mocker.GetMock<IFailedDownloadService>()
                .Verify(v => v.MarkAsFailed(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<string>()), Times.Never());

            _trackedDownload.State.Should().Be(TrackedDownloadState.Imported);
        }

        // The volumes are built after the folder import, so a volume the pack delivered as a file is not built too.
        [Test]
        public void the_folder_is_imported_before_any_volume_is_built()
        {
            var (vol4, _) = GivenPackWithLooseChapters();
            var order = new List<string>();
            GivenAssembled(vol4, 141, 145);

            Mocker.GetMock<IDownloadedBooksImportService>()
                .Setup(v => v.ProcessPath(_trackedDownload.DownloadItem.OutputPath.FullPath, It.IsAny<ImportMode>(), It.IsAny<Author>(), It.IsAny<DownloadClientItem>(), It.IsAny<Book>()))
                .Callback(() => order.Add("folder"))
                .Returns(new List<ImportResult> { Kept(VolumeFiles[0], 1), Kept(VolumeFiles[1], 2), Landed(VolumeFiles[2], 3) });
            Mocker.GetMock<IEditionService>()
                .Setup(s => s.GetEditionsByAuthor(3))
                .Callback(() => order.Add("missing volumes read"))
                .Returns(() => _looseSeries.Select(b => LooseEdition(b.Id)).ToList());

            Subject.Import(_trackedDownload);

            order.Should().Equal("folder", "missing volumes read");
        }

        [Test]
        public void only_the_series_missing_monitored_volumes_are_offered_to_the_builder()
        {
            GivenPackWithLooseChapters();
            _looseSeries.Add(new Book { Id = 6, VolumeNumber = 6, Monitored = true });
            _looseSeries.Add(new Book { Id = 7, VolumeNumber = 7, Monitored = true });
            _looseSeries.Single(b => b.Id == 4).Monitored = false;
            _looseFileless.Add(6);
            _looseFanOnly.Add(7);
            GivenNothingBuilt();

            Subject.Import(_trackedDownload);

            // Vol. 4 is unmonitored; 5 and 6 have no file; 7 holds only a fan copy, which an official chapter replaces.
            VerifyAssembledFor(5, 6, 7);
        }

        [Test]
        public void loose_chapters_that_complete_no_volume_do_not_fail_the_pack()
        {
            GivenPackWithLooseChapters();
            GivenNothingBuilt();

            Subject.Import(_trackedDownload);

            _trackedDownload.State.Should().Be(TrackedDownloadState.Imported);
            Mocker.GetMock<IFailedDownloadService>()
                .Verify(v => v.MarkAsFailed(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<string>()), Times.Never());
        }

        [Test]
        public void with_the_feature_off_loose_chapters_are_not_built_and_do_not_fail_the_pack()
        {
            GivenPackWithLooseChapters(enabled: false);

            Subject.Import(_trackedDownload);

            VerifyNeverAssembled();
            _trackedDownload.State.Should().Be(TrackedDownloadState.Imported);
        }

        [Test]
        public void a_series_with_chapter_builds_off_builds_nothing_from_loose_chapters()
        {
            GivenPackWithLooseChapters();
            _trackedDownload.RemoteBook.Author.BuildFromChapters = false;

            Subject.Import(_trackedDownload);

            VerifyNeverAssembled();
            _trackedDownload.State.Should().Be(TrackedDownloadState.Imported);
        }

        [TestCase("Sample Series v01-03 + 141-150 (2014-2025) (group)")]
        [TestCase("Sample Series v01-03 + 141-150 (2014-2025) (Digital) (group scans)")]
        public void loose_chapters_of_an_unofficial_release_are_not_built(string grabTitle)
        {
            GivenPackWithLooseChapters(grabTitle: grabTitle);

            Subject.Import(_trackedDownload);

            VerifyNeverAssembled();
            _trackedDownload.State.Should().Be(TrackedDownloadState.Imported);
        }

        [Test]
        public void loose_chapters_are_not_built_when_the_profile_does_not_take_chapter_builds()
        {
            GivenPackWithLooseChapters(chaptersAllowed: false);

            Subject.Import(_trackedDownload);

            VerifyNeverAssembled();
            _trackedDownload.State.Should().Be(TrackedDownloadState.Imported);
        }

        [Test]
        public void a_series_with_no_missing_volume_never_assembles()
        {
            GivenPackWithLooseChapters();
            _looseFileless.Clear();

            Subject.Import(_trackedDownload);

            VerifyNeverAssembled();
            Mocker.GetMock<IChapterWorkFolder>().Verify(v => v.For(It.IsAny<string>()), Times.Never());
            _trackedDownload.State.Should().Be(TrackedDownloadState.Imported);
        }

        [Test]
        public void a_pack_without_loose_chapters_never_assembles()
        {
            GivenPackWithLooseChapters(payload: VolumeFiles);

            Subject.Import(_trackedDownload);

            VerifyNeverAssembled();
            _trackedDownload.State.Should().Be(TrackedDownloadState.Imported);
        }

        // The grab's own title is what says the release is official; the client's folder name need not.
        [Test]
        public void a_download_added_by_hand_is_judged_by_the_clients_title()
        {
            var (vol4, _) = GivenPackWithLooseChapters();
            Mocker.GetMock<IHistoryService>().Setup(s => s.FindByDownloadId(It.IsAny<string>())).Returns(new List<EntityHistory>());
            GivenAssembled(vol4, 141, 145);

            Subject.Import(_trackedDownload);

            VerifyAssembledFor(4, 5);

            _trackedDownload.DownloadItem.Title = "Sample Series (group)";
            Mocker.GetMock<IChapterVolumeAssembler>().Invocations.Clear();

            Subject.Import(_trackedDownload);

            VerifyNeverAssembled();
        }

        // A tokenless batch maps to every released volume; its volume files all landed, and the loose chapters
        // beside them used to be the only thing between it and "done".
        [Test]
        public void a_batch_whose_volume_files_all_landed_is_done_despite_its_loose_chapters()
        {
            GivenPackWithLooseChapters(enabled: false);
            _trackedDownload.RemoteBook.Books = _looseSeries.ToList();
            GivenFolderImport(Landed(VolumeFiles[0], 1), Landed(VolumeFiles[1], 2), Landed(VolumeFiles[2], 3));

            Subject.Import(_trackedDownload);

            _trackedDownload.State.Should().Be(TrackedDownloadState.Imported);
        }

        [Test]
        public void a_payload_of_nothing_but_turned_away_loose_chapters_is_still_parked_as_import_failed()
        {
            GivenPackWithLooseChapters(enabled: false, payload: LooseFiles);
            GivenFolderImport();

            Subject.Import(_trackedDownload);

            _trackedDownload.State.Should().Be(TrackedDownloadState.ImportFailed);
            _trackedDownload.StatusMessages.Select(m => m.Title).Should().BeEquivalentTo(LooseFiles);
        }

        // A leftover that is no loose chapter is judged as before, and the loose chapters are not what the
        // queue shows for it.
        [Test]
        public void another_turned_away_file_still_parks_the_pack_and_is_the_only_one_reported()
        {
            const string special = "Sample Series Special Edition (2026) (Digital).cbz";
            GivenPackWithLooseChapters(payload: VolumeFiles.Concat(LooseFiles).Append(special).ToArray());
            GivenFolderImport(Kept(VolumeFiles[0], 1), Kept(VolumeFiles[1], 2), Landed(VolumeFiles[2], 3), TurnedAway(special, VolumeRejection));
            GivenNothingBuilt();

            Subject.Import(_trackedDownload);

            _trackedDownload.State.Should().Be(TrackedDownloadState.ImportFailed);
            _trackedDownload.StatusMessages.Select(m => m.Title).Should().BeEquivalentTo(VolumeFiles[0], VolumeFiles[1], special);
        }

        // A bare number a volume of the series could carry ("Sample Series 004") is not a loose chapter: turned
        // away, it is a failed file as before.
        [Test]
        public void a_bare_number_inside_the_catalogue_is_not_forgiven_as_a_loose_chapter()
        {
            const string ambiguous = "Sample Series 004 (2017) (Digital) (group).cbz";
            GivenPackWithLooseChapters(enabled: false, payload: VolumeFiles.Append(ambiguous).ToArray());
            GivenFolderImport(Kept(VolumeFiles[0], 1), Kept(VolumeFiles[1], 2), Landed(VolumeFiles[2], 3), TurnedAway(ambiguous, VolumeRejection));

            Subject.Import(_trackedDownload);

            _trackedDownload.State.Should().Be(TrackedDownloadState.ImportFailed);
        }

        // The grab mapped Vol. 4 from the title's chapters, and the files could not complete it: the pack did
        // not deliver what it was grabbed for, and the queue says why.
        [Test]
        public void a_mapped_volume_the_loose_chapters_could_not_complete_parks_the_pack_with_the_reason()
        {
            var (vol4, vol5) = GivenPackWithLooseChapters();
            _trackedDownload.RemoteBook.Books.Add(vol4);
            GivenNothingBuilt((vol4, "Vol. 4: chapter 143 missing"), (vol5, "Vol. 5: chapter 150 has more than one file"));

            Subject.Import(_trackedDownload);

            _trackedDownload.State.Should().Be(TrackedDownloadState.ImportFailed);
            _trackedDownload.StatusMessages.SelectMany(m => m.Messages).Should().Contain("Vol. 4: chapter 143 missing");
            _trackedDownload.StatusMessages.SelectMany(m => m.Messages).Should().NotContain("Vol. 5: chapter 150 has more than one file");
        }

        // One more attempt at a pack an earlier build parked (TrackedDownloadService): nothing lands this time,
        // every volume file is a kept sibling or already imported, but this download did land files before.
        [Test]
        public void a_retried_pack_whose_files_landed_in_an_earlier_attempt_is_imported()
        {
            GivenPackWithLooseChapters(enabled: false);
            GivenFolderImport(Kept(VolumeFiles[0], 1), Kept(VolumeFiles[1], 2), Kept(VolumeFiles[2], 3));
            Mocker.GetMock<IHistoryService>()
                .Setup(s => s.FindByDownloadId(It.IsAny<string>()))
                .Returns(new List<EntityHistory>
                {
                    new EntityHistory { EventType = EntityHistoryEventType.Grabbed, SourceTitle = LooseGrab, DownloadId = "abc123", BookId = 1 },
                    new EntityHistory { EventType = EntityHistoryEventType.BookFileImported, DownloadId = "abc123", BookId = 3, AuthorId = 3 }
                });

            Subject.Import(_trackedDownload);

            _trackedDownload.State.Should().Be(TrackedDownloadState.Imported);
        }

        // Final review (2026-12-08). What an earlier attempt of this download left in its history: the grab, and
        // a file it put in the library.
        private static readonly string[] TokenedLooseFiles = Enumerable.Range(141, 10).Select(c => $"Sample Series c{c} (2025) (Digital) (group).cbz").ToArray();

        private void GivenLandedBefore()
        {
            Mocker.GetMock<IHistoryService>()
                .Setup(s => s.FindByDownloadId(It.IsAny<string>()))
                .Returns(new List<EntityHistory>
                {
                    new EntityHistory { EventType = EntityHistoryEventType.Grabbed, SourceTitle = LooseGrab, DownloadId = "abc123", BookId = 1 },
                    new EntityHistory { EventType = EntityHistoryEventType.BookFileImported, DownloadId = "abc123", BookId = 3, AuthorId = 3 }
                });
        }

        // A pack an earlier attempt moved its volume files out of (a usenet download, a torrent past its seeding
        // goal) holds nothing but its loose chapters when it is tried again. That is no chapter rip: it is not
        // failed, blocklisted and removed from the client; its chapters are read.
        [Test]
        public void a_pack_with_only_its_loose_chapters_left_is_not_failed_as_a_chapter_rip()
        {
            var (vol4, vol5) = GivenPackWithLooseChapters(payload: TokenedLooseFiles);
            GivenLandedBefore();
            GivenFolderImport(TokenedLooseFiles.Select(f => TurnedAway(f, VolumeRejection)).ToArray());
            GivenAssembledVolumes(new[] { (vol4, 141.0, 145.0), (vol5, 146.0, 150.0) });

            Subject.Import(_trackedDownload);

            Mocker.GetMock<IFailedDownloadService>()
                .Verify(v => v.MarkAsFailed(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<string>()), Times.Never());
            VerifyAssembledFor(4, 5);
            _trackedDownload.State.Should().Be(TrackedDownloadState.Imported);
        }

        // The same payload from a download that never put a file in the library is the chapter rip it always was.
        [Test]
        public void a_payload_of_chapter_files_that_never_landed_a_file_is_still_a_failed_chapter_rip()
        {
            GivenPackWithLooseChapters(payload: TokenedLooseFiles);
            GivenFolderImport(TokenedLooseFiles.Select(f => TurnedAway(f, VolumeRejection)).ToArray());

            Subject.Import(_trackedDownload);

            Mocker.GetMock<IFailedDownloadService>()
                .Verify(v => v.MarkAsFailed("abc123", false, It.Is<string>(r => r.StartsWith("Chapter-numbered rip"))), Times.Once());
            VerifyNeverAssembled();
        }

        // "As many files imported as volumes mapped" counts the mapped volumes. A volume built for a book the
        // grab never mapped does not make up the numbers for a volume file that was turned away.
        [Test]
        public void a_turned_away_volume_file_is_not_hidden_by_volumes_built_for_other_books()
        {
            var (vol4, vol5) = GivenPackWithLooseChapters(v03Lands: false);
            GivenFolderImport(Landed(VolumeFiles[0], 1), Landed(VolumeFiles[1], 2), TurnedAway(VolumeFiles[2], VolumeRejection, 3));
            GivenAssembledVolumes(new[] { (vol4, 141.0, 145.0), (vol5, 146.0, 150.0) });

            Subject.Import(_trackedDownload);

            _trackedDownload.State.Should().Be(TrackedDownloadState.ImportFailed);
            _trackedDownload.StatusMessages.Select(m => m.Title).Should().BeEquivalentTo(VolumeFiles[2]);
        }

        // The pack was grabbed for Vols. 4 and 5 and could not build Vol. 4. Whatever else its chapters built
        // (Vol. 6, which nobody mapped), the count never settles it as done.
        [Test]
        public void a_volume_the_pack_was_grabbed_for_is_not_hidden_by_other_built_volumes()
        {
            var (vol4, vol5) = GivenPackWithLooseChapters();
            var vol6 = new Book { Id = 6, VolumeNumber = 6, Monitored = true };
            vol6.WithEdition(MediaType.Archive);
            _looseSeries.Add(vol6);
            _looseFileless.Add(6);
            _trackedDownload.RemoteBook.Books.Add(vol4);
            _trackedDownload.RemoteBook.Books.Add(vol5);
            GivenFolderImport(Landed(VolumeFiles[0], 1), Landed(VolumeFiles[1], 2), Landed(VolumeFiles[2], 3));
            GivenAssembledVolumes(new[] { (vol5, 146.0, 150.0), (vol6, 151.0, 155.0) }, (vol4, "Vol. 4: chapter 143 missing"));

            Subject.Import(_trackedDownload);

            _trackedDownload.State.Should().Be(TrackedDownloadState.ImportFailed);
            _trackedDownload.StatusMessages.SelectMany(m => m.Messages).Should().Contain("Vol. 4: chapter 143 missing");
        }

        // The retry of a pack whose volume files an earlier attempt moved away, when its loose chapters complete
        // nothing: it is done, as it would have been had the volume files just landed. Parked again by nothing
        // but its chapters it would be retried, and reported, on every restart.
        [Test]
        public void a_retried_pack_with_only_loose_chapters_left_that_complete_nothing_is_done()
        {
            GivenPackWithLooseChapters(enabled: false, payload: LooseFiles);
            GivenLandedBefore();
            GivenFolderImport();

            Subject.Import(_trackedDownload);

            _trackedDownload.State.Should().Be(TrackedDownloadState.Imported);
        }

        // The grab mapped Vol. 4 from the chapters its title announces, and the download carries none of them:
        // its volume files all landed, but it did not deliver what it was grabbed for. Settled as done it would
        // be grabbed again by the next search for Vol. 4.
        [Test]
        public void a_pack_grabbed_for_chapters_it_does_not_carry_is_parked_with_the_reason()
        {
            var (vol4, _) = GivenPackWithLooseChapters(payload: VolumeFiles);
            _trackedDownload.RemoteBook.Books.Add(vol4);
            GivenFolderImport(Landed(VolumeFiles[0], 1), Landed(VolumeFiles[1], 2), Landed(VolumeFiles[2], 3));
            GivenNothingBuilt((vol4, "Vol. 4: chapter 141 missing"));

            Subject.Import(_trackedDownload);

            VerifyAssembledFor(4, 5);
            _trackedDownload.State.Should().Be(TrackedDownloadState.ImportFailed);
            _trackedDownload.StatusMessages.SelectMany(m => m.Messages).Should().Contain("Vol. 4: chapter 141 missing");
        }

        // A volume inside the pack's own range was to come as a volume file. That the loose chapters do not
        // complete it either is no news: a pack that lacks the file is done as a pack without loose chapters is.
        [Test]
        public void a_volume_of_the_packs_own_range_that_the_chapters_do_not_complete_does_not_park_the_pack()
        {
            GivenPackWithLooseChapters(v03Lands: false, payload: VolumeFiles.Take(2).Concat(LooseFiles).ToArray());
            GivenFolderImport(Landed(VolumeFiles[0], 1), Landed(VolumeFiles[1], 2));
            GivenNothingBuilt((_looseSeries[2], "Vol. 3: chapter 21 missing"));

            Subject.Import(_trackedDownload);

            _trackedDownload.State.Should().Be(TrackedDownloadState.Imported);
        }

        // And when its file was turned away, the queue shows that file and its reason, not a missing chapter.
        [Test]
        public void a_turned_away_volume_file_is_never_reported_as_a_missing_chapter()
        {
            GivenPackWithLooseChapters(v03Lands: false);
            GivenFolderImport(Landed(VolumeFiles[0], 1), Landed(VolumeFiles[1], 2), TurnedAway(VolumeFiles[2], VolumeRejection, 3));
            GivenNothingBuilt((_looseSeries[2], "Vol. 3: chapter 21 missing"));

            Subject.Import(_trackedDownload);

            _trackedDownload.State.Should().Be(TrackedDownloadState.ImportFailed);
            _trackedDownload.StatusMessages.Select(m => m.Title).Should().BeEquivalentTo(VolumeFiles[2]);
            _trackedDownload.StatusMessages.SelectMany(m => m.Messages).Should().NotContain("Vol. 3: chapter 21 missing");
        }

        // Final review (2026-12-09): a bare range in the title may be volumes as well ("001-008" where the
        // catalogue ends at Vol. 5, taken for a pack because its files name volumes). A bare number inside it is
        // no loose chapter either: three volumes the catalogue does not hold yet are never stitched into one as
        // three chapters. Turned away they are failed files, and the builder is not asked.
        [Test]
        public void a_bare_number_inside_a_bare_titles_own_range_is_not_a_loose_chapter()
        {
            var beyond = Enumerable.Range(6, 3).Select(v => $"Sample Series {v:000} (2019) (Digital) (group).cbz").ToArray();
            var (vol4, _) = GivenPackWithLooseChapters(grabTitle: "Sample Series 001-008 (2014-2019) (Digital) (group)", payload: VolumeFiles.Concat(beyond).ToArray());
            GivenFolderImport(new[] { Kept(VolumeFiles[0], 1), Kept(VolumeFiles[1], 2), Landed(VolumeFiles[2], 3) }.Concat(beyond.Select(f => TurnedAway(f, VolumeRejection))).ToArray());
            GivenAssembled(vol4, 6, 8);

            Subject.Import(_trackedDownload);

            VerifyNeverAssembled();
            _trackedDownload.State.Should().Be(TrackedDownloadState.ImportFailed);
        }

        // A bare number inside the pack's own range may be a volume the catalogue does not hold yet ("v01-08"
        // for a series whose catalogue ends at Vol. 5). It is no loose chapter: turned away it is a failed
        // file, and the builder is given the same floor, so it never stitches such a file into a volume.
        [Test]
        public void a_bare_number_inside_the_packs_own_range_is_not_a_loose_chapter()
        {
            const string ambiguous = "Sample Series 006 (2019) (Digital) (group).cbz";
            var (vol4, _) = GivenPackWithLooseChapters(grabTitle: "Sample Series v01-08 + 141-150 (2014-2025) (Digital) (group)", payload: VolumeFiles.Concat(LooseFiles).Append(ambiguous).ToArray());
            GivenFolderImport(Kept(VolumeFiles[0], 1), Kept(VolumeFiles[1], 2), Landed(VolumeFiles[2], 3), TurnedAway(ambiguous, VolumeRejection));
            GivenAssembled(vol4, 141, 145);

            Subject.Import(_trackedDownload);

            Mocker.GetMock<IChapterVolumeAssembler>()
                .Verify(s => s.Assemble(It.IsAny<string>(), It.IsAny<Author>(), It.IsAny<List<Book>>(), It.IsAny<string>(), 8), Times.Once());
            _trackedDownload.State.Should().Be(TrackedDownloadState.ImportFailed);
            _trackedDownload.StatusMessages.Select(m => m.Title).Should().Contain(ambiguous);
        }

        // The client's own title counts as the grabbed one does: here it names the range.
        [Test]
        public void the_clients_title_also_says_how_far_the_packs_volumes_reach()
        {
            var (vol4, _) = GivenPackWithLooseChapters();
            _trackedDownload.DownloadItem.Title = "Sample Series v01-08 (2014-2025) (Digital) (group)";
            GivenAssembled(vol4, 141, 145);

            Subject.Import(_trackedDownload);

            Mocker.GetMock<IChapterVolumeAssembler>()
                .Verify(s => s.Assemble(It.IsAny<string>(), It.IsAny<Author>(), It.IsAny<List<Book>>(), It.IsAny<string>(), 8), Times.Once());
        }

        // Neither title names a volume past the catalogue's last (Vol. 5): the catalogue is the floor.
        [Test]
        public void without_a_higher_volume_in_a_title_the_catalogue_is_the_floor()
        {
            var (vol4, _) = GivenPackWithLooseChapters();
            GivenAssembled(vol4, 141, 145);

            Subject.Import(_trackedDownload);

            Mocker.GetMock<IChapterVolumeAssembler>()
                .Verify(s => s.Assemble(It.IsAny<string>(), It.IsAny<Author>(), It.IsAny<List<Book>>(), It.IsAny<string>(), 5), Times.Once());
        }

        [Test]
        public void a_light_novel_download_never_reads_loose_chapters()
        {
            GivenPackWithLooseChapters();
            _trackedDownload.RemoteBook.Author.Metadata.Value.ForeignAuthorId = "sample-series~ln";

            Subject.Import(_trackedDownload);

            VerifyNeverAssembled();
        }

        [Test]
        public void the_work_folder_is_removed_when_building_from_loose_chapters_throws()
        {
            GivenPackWithLooseChapters();
            Mocker.GetMock<IChapterVolumeAssembler>()
                .Setup(s => s.Assemble(It.IsAny<string>(), It.IsAny<Author>(), It.IsAny<List<Book>>(), It.IsAny<string>(), It.IsAny<double>()))
                .Throws(new IOException("disk full"));

            Assert.Throws<IOException>(() => Subject.Import(_trackedDownload));

            Mocker.GetMock<IChapterWorkFolder>().Verify(v => v.Remove(WorkFolder), Times.AtLeastOnce());
        }

        // A PDF says nothing about which of the two it is: a light novel's is never filed as the manga volume.
        [Test]
        public void a_light_novel_pdf_is_not_moved_to_the_manga_of_the_same_name()
        {
            _trackedDownload.RemoteBook.Author = new Author { Id = 99, Metadata = new AuthorMetadata { Name = "Ember Vale", ForeignAuthorId = "local-ember-vale~ln" } };
            _trackedDownload.RemoteBook.Books = new List<Book>();
            var manga = new RemoteBook { Author = new Author { Id = 98, Metadata = new AuthorMetadata { Name = "Ember Vale", ForeignAuthorId = "local-ember-vale" } }, Books = new List<Book> { CreateBook(1) }, ParsedBookInfo = new ParsedBookInfo() };
            Mocker.GetMock<IParsingService>().Setup(s => s.MapToTwin(It.IsAny<RemoteBook>(), MediaType.Archive)).Returns(manga);
            GivenNothingImportedFrom("Ember Vale v01.pdf");

            Subject.Import(_trackedDownload);

            _trackedDownload.State.Should().Be(TrackedDownloadState.ImportFailed);
            _trackedDownload.RemoteBook.Should().NotBe(manga);
        }
    }
}
