using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NLog;
using NzbDrone.Common.Disk;
using NzbDrone.Common.EnvironmentInfo;
using NzbDrone.Common.Extensions;
using NzbDrone.Common.Instrumentation.Extensions;
using NzbDrone.Common.Localization;
using NzbDrone.Core.Books;
using NzbDrone.Core.Books.Chapters;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.Download.TrackedDownloads;
using NzbDrone.Core.History;
using NzbDrone.Core.Indexers;
using NzbDrone.Core.MediaFiles;
using NzbDrone.Core.MediaFiles.BookImport;
using NzbDrone.Core.MediaFiles.BookImport.Specifications;
using NzbDrone.Core.MediaFiles.Chapters;
using NzbDrone.Core.MediaFiles.Events;
using NzbDrone.Core.Messaging.Events;
using NzbDrone.Core.Parser;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Qualities;
using PackFillRule = NzbDrone.Core.DecisionEngine.Specifications.PackFillRule;

namespace NzbDrone.Core.Download
{
    public interface ICompletedDownloadService
    {
        void Check(TrackedDownload trackedDownload);
        void Import(TrackedDownload trackedDownload);
        bool VerifyImport(TrackedDownload trackedDownload, List<ImportResult> importResults);
    }

    public class CompletedDownloadService : ICompletedDownloadService
    {
        private readonly IEventAggregator _eventAggregator;
        private readonly IHistoryService _historyService;
        private readonly IProvideImportItemService _provideImportItemService;
        private readonly IDownloadedBooksImportService _downloadedTracksImportService;
        private readonly ITrackedDownloadAlreadyImported _trackedDownloadAlreadyImported;
        private readonly IFailedDownloadService _failedDownloadService;
        private readonly IProvideDownloadClient _downloadClientProvider;
        private readonly IDiskProvider _diskProvider;
        private readonly ICoveredVolumeService _coveredVolumeService;
        private readonly IEditionService _editionService;
        private readonly IBookService _bookService;
        private readonly IChapterVolumeAssembler _chapterVolumeAssembler;
        private readonly IConfigService _configService;
        private readonly IChapterWorkFolder _chapterWorkFolder;
        private readonly IParsingService _parsingService;
        private readonly Logger _logger;

        public CompletedDownloadService(IEventAggregator eventAggregator,
                                        IHistoryService historyService,
                                        IProvideImportItemService provideImportItemService,
                                        IDownloadedBooksImportService downloadedTracksImportService,
                                        ITrackedDownloadAlreadyImported trackedDownloadAlreadyImported,
                                        IFailedDownloadService failedDownloadService,
                                        IProvideDownloadClient downloadClientProvider,
                                        IDiskProvider diskProvider,
                                        ICoveredVolumeService coveredVolumeService,
                                        IEditionService editionService,
                                        IBookService bookService,
                                        IChapterVolumeAssembler chapterVolumeAssembler,
                                        IConfigService configService,
                                        IChapterWorkFolder chapterWorkFolder,
                                        IParsingService parsingService,
                                        Logger logger)
        {
            _eventAggregator = eventAggregator;
            _historyService = historyService;
            _provideImportItemService = provideImportItemService;
            _downloadedTracksImportService = downloadedTracksImportService;
            _trackedDownloadAlreadyImported = trackedDownloadAlreadyImported;
            _failedDownloadService = failedDownloadService;
            _downloadClientProvider = downloadClientProvider;
            _diskProvider = diskProvider;
            _coveredVolumeService = coveredVolumeService;
            _editionService = editionService;
            _bookService = bookService;
            _chapterVolumeAssembler = chapterVolumeAssembler;
            _configService = configService;
            _chapterWorkFolder = chapterWorkFolder;
            _parsingService = parsingService;
            _logger = logger;
        }

        public void Check(TrackedDownload trackedDownload)
        {
            if (trackedDownload.DownloadItem.Status != DownloadItemStatus.Completed)
            {
                return;
            }

            SetImportItem(trackedDownload);

            // Only process tracked downloads that are still downloading
            if (trackedDownload.State != TrackedDownloadState.Downloading)
            {
                return;
            }

            var historyItem = _historyService.MostRecentForDownloadId(trackedDownload.DownloadItem.DownloadId);

            if (historyItem == null && trackedDownload.DownloadItem.Category.IsNullOrWhiteSpace())
            {
                trackedDownload.Warn("Download wasn't grabbed by Mangarr and not in a category, Skipping.");
                return;
            }

            if (!ValidatePath(trackedDownload))
            {
                return;
            }

            trackedDownload.State = TrackedDownloadState.ImportPending;
        }

        public void Import(TrackedDownload trackedDownload)
        {
            SetImportItem(trackedDownload);

            if (!ValidatePath(trackedDownload))
            {
                return;
            }

            trackedDownload.State = TrackedDownloadState.Importing;

            var outputPath = trackedDownload.ImportItem.OutputPath.FullPath;

            // Monthly pack (2026-10-21): only its matched files were downloaded, and each is a volume of its own
            // series. The folder checks below do not apply: nothing else in the download is read.
            if (trackedDownload.RemoteBook?.PackFiles != null)
            {
                ImportPackFiles(trackedDownload, outputPath);
                return;
            }

            var payloadFiles = GetPayloadFiles(outputPath);

            // Chapter rip: per-chapter archives can never map onto volume books; importing
            // would fail into the queue forever (WEDDING VENOM: 118 "Chapter N.cbz" files at
            // 48% match). Fail + blocklist + re-search instead. Filename-only detection,
            // deliberately conservative: fires only when NO file volume-parses, at least 3
            // files are chapter-patterned, and they are >=80% of the comic files (tolerates
            // an Omake/credits extra).
            var allExtensions = MediaFileExtensions.AllExtensions;
            var mediaFiles = payloadFiles.Where(f => allExtensions.Contains(Path.GetExtension(f))).ToList();
            var chapterFiles = mediaFiles.Where(f => MangaVolumeParser.IsChapterOnlyFile(f)).ToList();

            // Volumes built from chapter packs (2026-10-21): an official chapter release of a series that builds
            // volumes is assembled instead (below); with the feature off it is the chapter rip it always was.
            // Bare chapter ranges (2026-12-09): one whose title is a bare range and whose files name volumes is a
            // pack of volumes after all, and takes the ordinary import.
            var chapterRelease = BuildsFromChapters(trackedDownload);
            var volumePackAfterAll = chapterRelease && IsVolumePackUnderABareRange(trackedDownload, mediaFiles);
            var buildFromChapters = chapterRelease && !volumePackAfterAll;

            // Final review (2026-12-08): a download that already put a file in the library is no chapter rip. An
            // earlier attempt moved its volume files out (a usenet download, a torrent past its seeding goal),
            // and what is left of the pack -- its loose chapters -- is read below, never failed and removed.
            var chapterSet = !buildFromChapters &&
                             chapterFiles.Count >= 3 &&
                             chapterFiles.Count >= mediaFiles.Count * 0.8 &&
                             mediaFiles.None(f => MangaVolumeParser.ParseSingleVolume(Path.GetFileNameWithoutExtension(f)) > 0) &&
                             !LandedBefore(trackedDownload);

            // A whole official set may name neither chapters nor volumes ("Series (2026) (Digital) (group)",
            // 2026-12-29): only its files say it is chapters, and it is built like a set whose title says so.
            // The title maps to every volume of the series, so only the mapped ones without a file are built.
            var unbuilt = chapterSet && BuildsFromLooseChapters(trackedDownload) && TitleIsOnlyTheSeries(trackedDownload)
                ? VolumesWithoutAFile(trackedDownload.RemoteBook.Author).IntersectBy((trackedDownload.RemoteBook.Books ?? new List<Book>()).Select(b => b.Id), b => b.Id).ToList()
                : new List<Book>();

            if (unbuilt.Any())
            {
                trackedDownload.RemoteBook.Books = unbuilt;
                buildFromChapters = true;
            }
            else if (chapterSet)
            {
                var reason = new ServerText("Chapter-numbered rip: {0} of {1} comic files are per-chapter, no volume files", chapterFiles.Count, mediaFiles.Count);
                trackedDownload.Warn(reason);
                FailUnusablePayload(trackedDownload, reason.English);

                return;
            }

            // Rokushin Tensa Vol. 23 (2026-10-17, the maintainer: "clear the grab if it is wrong language or wrong type"): a
            // release in a language the series does not take (a forced grab of a rejected result) can never be
            // the volume the series collects. Fail it (blocklist + re-search), as a wrong-class one.
            var language = WrongLanguage(trackedDownload);

            if (language != null)
            {
                trackedDownload.Warn(language);
                FailUnusablePayload(trackedDownload, language.English);

                return;
            }

            if (buildFromChapters)
            {
                ImportBuiltVolumes(trackedDownload, outputPath);
                return;
            }

            // An unlabelled fan translation (2026-12-29), known only by the pages inside: the profile takes none,
            // so another release is searched for.
            var fanTranslation = UnwantedFanTranslation(trackedDownload, mediaFiles);

            if (fanTranslation != null)
            {
                trackedDownload.Warn(fanTranslation);
                FailUnusablePayload(trackedDownload, fanTranslation.English);

                return;
            }

            // The one media class every payload file belongs to (null: none, or mixed). Read by the
            // known-book rule below and by the wrong-class check after it. LN PDF fix round 1
            // (2026-09-22): the PDF-is-ebook read only applies when Ebook PDF (id 8) is actually
            // wanted in the author's ebook profile -- the default profiles ship it unticked, so
            // with nothing to opt in a light-novel PDF-only payload still fails + blocklists exactly
            // as before the LN-PDF round, not silently import.
            var remoteAuthor = trackedDownload.RemoteBook?.Author;
            var ebookPdfWanted = remoteAuthor?.QualityProfileFor(MediaType.Ebook)?.Allows(Quality.EbookPdf) ?? false;
            var payloadType = PayloadMediaType(payloadFiles, ebookPdfWanted ? remoteAuthor?.Library : null);

            // A manga and a light novel often share their name, and the title of a download added by hand need not say which
            // it is: when only the other entry can hold these files, it is that entry's (2026-12-29). One Mangarr
            // grabbed was wanted for its own entry, and fails below so that another is searched for.
            // A PDF is either's, so a light novel's is not taken for the manga volume.
            var lightNovelPdfs = remoteAuthor?.Library == LibraryType.LightNovel && payloadFiles.Any(f => Path.GetExtension(f).Equals(".pdf", StringComparison.OrdinalIgnoreCase));

            if (payloadType.HasValue && !lightNovelPdfs && !AcceptsPayloadClass(trackedDownload.RemoteBook, payloadType.Value) && !HasGrabbedHistory(trackedDownload))
            {
                var twin = _parsingService.MapToTwin(trackedDownload.RemoteBook, payloadType.Value);

                if (twin != null && AcceptsPayloadClass(twin, payloadType.Value))
                {
                    _logger.Info("Download {0}: its files belong to {1}'s {2}, not to the entry its name matched", trackedDownload.DownloadItem.Title, twin.Author.Name, payloadType.Value);
                    trackedDownload.RemoteBook = twin;
                    remoteAuthor = twin.Author;
                }
            }

            // Single-volume grab: if the grab resolved to exactly one Book, pass it so a loose
            // single-file import (manga CBZ) matches that known Book directly instead of relying on
            // tag identification (which returns 0 candidates for tagless CBZs). Packs/multi-book
            // grabs (Books.Count != 1) pass null and keep the existing per-file identification --
            // except an Audio, light-novel grab whose title names ONE of its mapped volumes
            // (KnownBook, 2026-09-18).
            // Final review (2026-12-09): not under a bare range taken for a pack of volumes after all. The
            // volumes such a grab maps are a chapter plan -- the ones its range could complete -- not what its
            // title names, so a lone file is judged by its own name and never forced onto the plan's one volume.
            var knownBook = volumePackAfterAll ? null : KnownBook(trackedDownload, mediaFiles, payloadType);

            // A lone chapter-named file must never be force-matched as the grabbed volume;
            // let per-file identification judge (and reject) it instead.
            if (knownBook != null && payloadFiles.Count == 1 && MangaVolumeParser.IsChapterOnlyFile(payloadFiles[0]))
            {
                knownBook = null;
            }

            // Wrong-class payload: when every media file in the payload is of ONE class that no
            // monitored edition of the grabbed volume(s) can hold -- an EPUB or an audiobook for a
            // manga volume, an archive for a light-novel volume -- the grab can never import: fail
            // it (blocklist + re-search) instead of leaving it jammed in the queue. Judged BEFORE
            // the import runs: .epub and audio files are importable now, so the pipeline hands back
            // a rejected decision per file rather than an empty list, and a check behind
            // importResults.Empty() would never fire (final review C1). A mixed-class payload is
            // null here and falls through to the import; a pure-archive payload for a manga volume
            // is accepted and takes exactly the path it always did. (Light novels 2026-09; replaces
            // the ebook-only / audiobook-only guards of the manga-only days.)
            if (payloadType.HasValue && !AcceptsPayloadClass(trackedDownload.RemoteBook, payloadType.Value))
            {
                // Server messages (2026-09-26): one whole sentence per class, never the class word as an argument,
                // so each sentence translates with its own grammar.
                var reason = new ServerText("Download contains only archive files, which no monitored edition of the grabbed volume(s) can hold");

                if (payloadType.Value == MediaType.Ebook)
                {
                    reason = new ServerText("Download contains only ebook files, which no monitored edition of the grabbed volume(s) can hold");
                }
                else if (payloadType.Value == MediaType.Audio)
                {
                    reason = new ServerText("Download contains only audiobook files, which no monitored edition of the grabbed volume(s) can hold");
                }

                trackedDownload.Warn(reason);
                FailUnusablePayload(trackedDownload, reason.English);

                return;
            }

            var importResults = _downloadedTracksImportService.ProcessPath(outputPath, ImportMode.Auto, trackedDownload.RemoteBook?.Author, trackedDownload.DownloadItem, knownBook);

            // Loose chapters in a pack (2026-12-08): the release groups put the chapters of the newest, not yet
            // collected volumes beside a pack's volume files. After the folder import -- so a volume the pack
            // delivered as a file is never built as well -- the series' missing volumes those chapters complete
            // are built and imported too. A pack grabbed for a volume its title's chapters complete goes the
            // same way though it carries no such file: the builder says which chapter is missing, and the
            // pack is not done (final review).
            var bareNumberFloor = new Lazy<double>(() => BareNumberFloor(trackedDownload));

            if (importResults.Any() &&
                (mediaFiles.Any(f => IsLooseChapter(f, remoteAuthor, bareNumberFloor)) || GrabbedForLooseChapters(trackedDownload).Any()))
            {
                ImportLooseChapterVolumes(trackedDownload, outputPath, importResults, bareNumberFloor.Value);
                return;
            }

            ProcessImportResults(trackedDownload, importResults, outputPath);
        }

        // A file a manga pack carries beside its volumes that can only be a loose chapter (chapter-patterned,
        // or a bare number no volume of the series can carry: ChapterVolumePlanner.IsLooseChapterFile).
        private static bool IsLooseChapter(string path, Author author, Lazy<double> bareNumberFloor)
        {
            return author?.Library == LibraryType.Manga &&
                   !path.IsNullOrWhiteSpace() &&
                   ChapterVolumePlanner.IsLooseChapterFile(path, author, bareNumberFloor.Value);
        }

        // The number a bare-numbered file of this download must exceed to be read as a loose chapter
        // (ChapterVolumePlanner.BareNumberFloor): the catalogue's highest volume, or -- higher -- the last
        // volume the grabbed title or the client's says the download carries, a bare range's end included.
        private double BareNumberFloor(TrackedDownload trackedDownload)
        {
            var grabbed = _historyService.FindByDownloadId(trackedDownload.DownloadItem.DownloadId)
                .FirstOrDefault(h => h.EventType == EntityHistoryEventType.Grabbed);

            return ChapterVolumePlanner.BareNumberFloor(HighestCatalogueVolume(trackedDownload), trackedDownload.RemoteBook?.Author, grabbed?.SourceTitle, trackedDownload.DownloadItem.Title);
        }

        // The chapter builder's own conditions: a manga series that builds volumes, a profile that takes CBZ
        // (chapters), and an official release -- the grabbed title, else (a download added by hand) the client's.
        private bool BuildsFromLooseChapters(TrackedDownload trackedDownload)
        {
            var author = trackedDownload.RemoteBook?.Author;

            if (!ChapterVolumePlanner.IsEnabled(author, _configService) ||
                !(author.QualityProfileFor(MediaTypes.OfQuality(Quality.CbzChapters))?.Allows(Quality.CbzChapters) ?? false))
            {
                return false;
            }

            var grabbed = _historyService.FindByDownloadId(trackedDownload.DownloadItem.DownloadId)
                .FirstOrDefault(h => h.EventType == EntityHistoryEventType.Grabbed);

            return ChapterReleaseParser.IsOfficial(grabbed != null ? grabbed.SourceTitle : trackedDownload.DownloadItem.Title);
        }

        // The title is the series' name and tags, nothing else: no number, and no other words, which could be
        // another arc whose chapters are numbered from 1 again.
        private bool TitleIsOnlyTheSeries(TrackedDownload trackedDownload)
        {
            var title = _historyService.FindByDownloadId(trackedDownload.DownloadItem.DownloadId)
                .FirstOrDefault(h => h.EventType == EntityHistoryEventType.Grabbed)?.SourceTitle ?? trackedDownload.DownloadItem.Title;

            return !MangaVolumeParser.HasVolumeToken(title) &&
                   !ChapterReleaseParser.HasChapterToken(title) &&
                   ParsingService.NamesOnlyTheSeries(title, trackedDownload.RemoteBook.Author);
        }

        // The volumes this download was grabbed to build from the loose chapters its title announces
        // (ChapterVolumePlanner.MappedFromPackChapters), read off the grabbed title -- the one the mapping was
        // made on -- else, for a download added by hand, the client's.
        private HashSet<int> GrabbedForLooseChapters(TrackedDownload trackedDownload)
        {
            var grabbed = _historyService.FindByDownloadId(trackedDownload.DownloadItem.DownloadId)
                .FirstOrDefault(h => h.EventType == EntityHistoryEventType.Grabbed);

            var pack = new ParsedBookInfo();
            MangaVolumeParser.ParseVolume(grabbed != null ? grabbed.SourceTitle : trackedDownload.DownloadItem.Title, pack);

            return ChapterVolumePlanner.MappedFromPackChapters(pack, trackedDownload.RemoteBook?.Books).Select(b => b.Id).ToHashSet();
        }

        // The series' monitored volumes whose monitored archive edition holds no file, or only a fan
        // translation (which an official chapter build replaces). Read back from the store, and every such
        // volume of the series, not only the grab's: the client's title may have bounded the mapping, and a
        // pack grabbed for another volume carries its loose chapters all the same.
        private List<Book> VolumesWithoutAFile(Author author)
        {
            var mediaType = MediaTypes.OfQuality(Quality.CbzChapters);
            var editions = (_editionService.GetEditionsByAuthor(author.Id) ?? new List<Edition>())
                .Where(e => e.MediaType == mediaType && e.Monitored)
                .ToLookup(e => e.BookId);

            return (_bookService.GetBooksByAuthor(author.Id) ?? new List<Book>())
                .Where(b => b.Monitored && b.VolumeNumber > 0 && editions[b.Id].Any())
                .Where(b => editions[b.Id].All(e => (e.BookFiles?.Value ?? new List<BookFile>()).All(f => f.Quality?.Quality == Quality.CbzFanTranslation)))
                .OrderBy(b => b.VolumeNumber)
                .ToList();
        }

        // Builds what the pack's loose chapters complete (in a work folder of its own, as a chapter release's
        // volumes are; the download folder is only read) and imports each built volume onto its own volume,
        // then settles the download on the folder's results and these together. A volume the grab mapped from
        // the title's chapters that could not be built parks the download with the reason; any other volume
        // the files do not complete is nobody's failure -- one inside the pack's own range was to come as a
        // volume file, and is judged as that file is (final review).
        private void ImportLooseChapterVolumes(TrackedDownload trackedDownload, string outputPath, List<ImportResult> importResults, double bareNumberFloor)
        {
            var author = trackedDownload.RemoteBook.Author;
            var candidates = BuildsFromLooseChapters(trackedDownload) ? VolumesWithoutAFile(author) : new List<Book>();

            if (candidates.Empty())
            {
                ProcessImportResults(trackedDownload, importResults, outputPath);
                return;
            }

            var title = trackedDownload.DownloadItem.Title;
            var workFolder = _chapterWorkFolder.For(trackedDownload.DownloadItem.DownloadId);

            try
            {
                RemoveWorkFolder(workFolder);
                _diskProvider.CreateFolder(workFolder);

                var assembled = _chapterVolumeAssembler.Assemble(outputPath, author, candidates, workFolder, bareNumberFloor);

                var built = new List<ImportResult>();

                foreach (var volume in assembled.Volumes)
                {
                    _logger.Info("{0}: built Vol. {1} from the loose chapters {2}-{3}", title, MangaVolumeParser.Format(volume.Book.VolumeNumber), MangaVolumeParser.Format(volume.First), MangaVolumeParser.Format(volume.Last));
                    built.AddRange(_downloadedTracksImportService.ProcessPath(volume.CbzPath, ImportMode.Move, author, trackedDownload.DownloadItem, volume.Book));
                }

                var owed = GrabbedForLooseChapters(trackedDownload);
                var reasons = new List<string>();
                var reasonTexts = new List<ServerText>();

                for (var i = 0; i < assembled.SkippedBooks.Count; i++)
                {
                    if (owed.Contains(assembled.SkippedBooks[i].Id))
                    {
                        _logger.Info("{0}: {1}", title, assembled.Skipped[i]);
                        reasons.Add(assembled.Skipped[i]);
                        reasonTexts.Add(assembled.SkippedTexts[i]);
                    }
                    else
                    {
                        _logger.Debug("{0}: {1}", title, assembled.Skipped[i]);
                    }
                }

                var notBuilt = reasons.Any()
                    ? new[] { new TrackedDownloadStatusMessage(title, reasons, reasonTexts) }
                    : Array.Empty<TrackedDownloadStatusMessage>();

                ProcessImportResults(trackedDownload, importResults, outputPath, built, notBuilt);
            }
            finally
            {
                RemoveWorkFolder(workFolder);
            }
        }

        // Loose chapters in a pack (2026-12-08). builtVolumes: the import results of the volumes built from the
        // pack's loose chapters, judged with the folder's own. notBuilt: why a volume the grab mapped from those
        // chapters was not built. The pack did not deliver what it was grabbed for, so none of the "done" short
        // cuts below apply: it is parked as ImportFailed with these reasons.
        private void ProcessImportResults(TrackedDownload trackedDownload, List<ImportResult> importResults, string outputPath, List<ImportResult> builtVolumes = null, TrackedDownloadStatusMessage[] notBuilt = null)
        {
            notBuilt ??= Array.Empty<TrackedDownloadStatusMessage>();
            builtVolumes ??= new List<ImportResult>();

            // Final review (2026-12-08): "as many files imported as volumes mapped" (VerifyImport) is a count of
            // the mapped volumes. A volume built for a book the grab did not map does not make up the numbers
            // for a mapped one that failed.
            var mapped = (trackedDownload.RemoteBook?.Books ?? new List<Book>()).Select(b => b.Id).ToHashSet();
            var counted = importResults
                .Concat(builtVolumes.Where(r => r.ImportDecision?.Item?.Book != null && mapped.Contains(r.ImportDecision.Item.Book.Id)))
                .ToList();

            importResults = importResults.Concat(builtVolumes).ToList();

            if (importResults.Empty())
            {
                // Nothing imported and nothing to blame on the payload's class (a payload of a
                // class the volume does want is an identification problem, not a wrong grab).
                trackedDownload.Warn("No files found are eligible for import in {0}", outputPath);
                trackedDownload.State = TrackedDownloadState.ImportPending;
                return;
            }

            // Covered volumes (2026-09-17, D4): a spanning audiobook — one release mapped to several
            // volumes whose files all landed on one of them — covers the others.
            MarkCoveredVolumes(trackedDownload, importResults);

            if (notBuilt.Empty() && VerifyImport(trackedDownload, counted))
            {
                return;
            }

            trackedDownload.State = TrackedDownloadState.ImportPending;

            // Loose chapters in a pack (2026-12-08): a loose chapter file is no volume, and identification can
            // only turn it away. That is not a failed file -- the pack's volumes are what it is judged on --
            // unless the payload held nothing else and the download never put a file in the library: then
            // nothing was delivered, and those files are the story. A download whose volume files an earlier
            // attempt moved away is judged on nothing and is done, as it would have been had they just landed;
            // parked again by its chapters alone it would be retried after every restart (final review).
            var highestCatalogueVolume = new Lazy<double>(() => HighestCatalogueVolume(trackedDownload));
            var bareNumberFloor = new Lazy<double>(() => BareNumberFloor(trackedDownload));
            var judged = importResults
                .Where(c => c.Result == ImportResultType.Imported || !IsLooseChapter(c.ImportDecision?.Item?.Path, trackedDownload.RemoteBook?.Author, bareNumberFloor))
                .ToList();

            if (judged.Empty() && !LandedBefore(trackedDownload))
            {
                judged = importResults;
            }

            if (notBuilt.Empty() && judged.All(c => c.Result == ImportResultType.Imported))
            {
                // Every eligible file imported, but the mapping expected more books: a tokenless
                // pack maps to the whole series while holding only part of it. The release can
                // never deliver more, so it is done. Left ImportPending it re-imports on every
                // pass, and with a second pack of the same volumes the two replace each other's
                // library files forever (SAO Progressive, 2026-09-03).
                _logger.Debug("All {0} files imported from {1} although the release mapped to {2} books, marking download as imported", judged.Count, trackedDownload.DownloadItem.Title, trackedDownload.RemoteBook?.Books?.Count);

                var fullyImportedAuthorId = judged.Any()
                    ? judged.Select(c => c.ImportDecision.Item.Author.Id).MostCommon()
                    : 0;

                trackedDownload.State = TrackedDownloadState.Imported;
                _eventAggregator.PublishEvent(new DownloadCompletedEvent(trackedDownload, trackedDownload.RemoteBook?.Author?.Id ?? fullyImportedAuthorId));
                return;
            }

            if (notBuilt.Any() || judged.Any(c => c.Result != ImportResultType.Imported))
            {
                // If every file that did not import was rejected only because its book was
                // already imported by this same download, the download's content is fully in
                // the library. Mark it Imported so it leaves the queue and stops re-attempting,
                // leaving the download client item untouched (torrent keeps seeding).
                var allFailuresAlreadyImported = notBuilt.Empty() &&
                                                 judged
                                                     .Where(c => c.Result != ImportResultType.Imported)
                                                     .All(c => c.Errors.Any() && c.Errors.All(AlreadyImportedSpecification.IsAlreadyImportedRejection));

                // A pack that fills a missing volume (2026-11-30, PackFillRule): the siblings UpgradeSpecification
                // kept and the adopted originals AdoptedEditionSpecification refused are delivered, not failed --
                // once at least one file landed. A pack none of whose files landed lied about the volume it
                // fills; it stays ImportFailed below, which QueueSpecification holds against a re-grab.
                // Loose chapters in a pack (2026-12-08): a file this download landed in an earlier attempt counts
                // too -- a pack parked by its loose chapters is tried once more after a restart
                // (TrackedDownloadService), and by then its volume files are all kept siblings.
                // A sibling of the same size (2026-12-13): the file the library already holds, byte count for byte
                // count (SameFileSpecification), is delivered like a kept sibling -- its message, alone or beside the
                // kept-sibling one, parked a pack that had filled its missing volume.
                // Another series' file (2026-12-22): it never was a volume of this series (IdentificationService), so it
                // is left behind without failing the pack.
                // A fan copy turned away (2026-12-29): its volume stays missing and is searched for again. Parked, the
                // pack would hold off every official copy of it.
                var packSiblingsKept = notBuilt.Empty() &&
                                       (judged.Any(c => c.Result == ImportResultType.Imported) || LandedBefore(trackedDownload)) &&
                                       judged
                                           .Where(c => c.Result != ImportResultType.Imported)
                                           .All(c => c.Errors.Any() && (c.Errors.All(e => AlreadyImportedSpecification.IsAlreadyImportedRejection(e) ||
                                                                                          UpgradeSpecification.IsPackSiblingKeptRejection(e) ||
                                                                                          SameFileSpecification.IsSameFileRejection(e) ||
                                                                                          AdoptedEditionSpecification.IsAdoptedRejection(e) ||
                                                                                          FanTranslationAllowedSpecification.IsFanRejection(e)) ||
                                                                        c.ImportDecision?.Item?.NamesAnotherSeries == true ||
                                                                        IsPastCatalogue(c, highestCatalogueVolume))) &&
                                       (MonitoredHolesFilled(trackedDownload) || IsYearSpanSet(trackedDownload) || judged.Any(c => c.Errors.Any(FanTranslationAllowedSpecification.IsFanRejection)));

                if (allFailuresAlreadyImported || packSiblingsKept)
                {
                    _logger.Debug("All files not imported from {0} were previously imported or are kept siblings of a pack, marking download as imported", trackedDownload.DownloadItem.Title);

                    // The author of what landed now, else of what this download imported before (the
                    // already-imported case); 0 when neither is known and the mapping names no author.
                    var historyItems = _historyService.FindByDownloadId(trackedDownload.DownloadItem.DownloadId);
                    var importedAuthorIds = judged
                        .Where(x => x.Result == ImportResultType.Imported && x.ImportDecision.Item.Author != null)
                        .Select(x => x.ImportDecision.Item.Author.Id)
                        .Concat(historyItems.Where(x => x.EventType == EntityHistoryEventType.BookFileImported).Select(x => x.AuthorId))
                        .ToList();
                    var importedAuthorId = importedAuthorIds.Any() ? importedAuthorIds.MostCommon() : 0;

                    trackedDownload.State = TrackedDownloadState.Imported;
                    _eventAggregator.PublishEvent(new DownloadCompletedEvent(trackedDownload, trackedDownload.RemoteBook?.Author?.Id ?? importedAuthorId));
                    return;
                }

                trackedDownload.State = TrackedDownloadState.ImportFailed;
                var statusMessages = judged
                    .Where(v => v.Result != ImportResultType.Imported && v.ImportDecision.Item != null)
                    .Select(v => new TrackedDownloadStatusMessage(Path.GetFileName(v.ImportDecision.Item.Path), v.Errors, v.ErrorTexts))
                    .Concat(notBuilt)
                    .ToArray();

                trackedDownload.Warn(statusMessages);
                _eventAggregator.PublishEvent(new BookImportIncompleteEvent(trackedDownload));
                return;
            }
        }

        // Each matched file is copied (the torrent keeps seeding) onto the volume it was matched to, with that
        // volume's own series. Decided per volume: one this download already imported is left alone (tracking
        // leaves such volumes out of the mapping; this check covers one imported since the download was tracked),
        // so a file selected later in an imported pack (another grab from the same torrent) still imports. A
        // pack with every volume imported maps none and settles here, never as a folder import. A missing or
        // rejected file leaves only its own volume unimported, with a history row naming the file; the pack is
        // settled once every volume has been tried. With none of its files there the path is wrong (a remote
        // path mapping), not the volumes: it waits, as an import with no eligible files does. Files sit under
        // the torrent's top folder (the output path), or -- no top folder -- beside the file reported as output.
        private void ImportPackFiles(TrackedDownload trackedDownload, string outputPath)
        {
            var remoteBook = trackedDownload.RemoteBook;
            var root = _diskProvider.FolderExists(outputPath) ? outputPath : Path.GetDirectoryName(outputPath);
            var imported = _historyService.FindByDownloadId(trackedDownload.DownloadItem.DownloadId)
                .Where(h => h.EventType == EntityHistoryEventType.BookFileImported)
                .Select(h => h.BookId)
                .ToHashSet();
            var skipped = new List<(Book Book, ServerText Reason)>();
            var found = 0;

            foreach (var book in remoteBook.Books.Where(b => remoteBook.PackFiles.ContainsKey(b.Id) && !imported.Contains(b.Id)))
            {
                var file = remoteBook.PackFiles[book.Id].Path;
                var path = Path.Combine(new[] { root }.Concat(file.Split('/')).ToArray());

                if (!_diskProvider.FileExists(path))
                {
                    skipped.Add((book, new ServerText("Pack file {0} is missing from the download", file)));
                    continue;
                }

                found++;

                var results = _downloadedTracksImportService.ProcessPath(path, ImportMode.Copy, book.Author?.Value, trackedDownload.DownloadItem, book);

                if (results.None(r => r.Result == ImportResultType.Imported))
                {
                    skipped.Add((book, new ServerText("Pack file {0} was not imported: {1}", file, string.Join("; ", results.SelectMany(r => r.Errors)))));
                }
            }

            if (found == 0 && skipped.Any())
            {
                trackedDownload.Warn("No files found are eligible for import in {0}", outputPath);
                trackedDownload.State = TrackedDownloadState.ImportPending;
                return;
            }

            foreach (var (book, reason) in skipped)
            {
                _logger.Warn("{0}: {1}", trackedDownload.DownloadItem.Title, reason.English);
                _eventAggregator.PublishEvent(new ChapterVolumeSkippedEvent(trackedDownload, book, reason));
            }

            if (skipped.Any())
            {
                var statusMessages = skipped.Select(s => new TrackedDownloadStatusMessage(trackedDownload.DownloadItem.Title, s.Reason)).ToArray();
                trackedDownload.Warn(statusMessages);
            }

            trackedDownload.State = TrackedDownloadState.Imported;
            _eventAggregator.PublishEvent(new DownloadCompletedEvent(trackedDownload, remoteBook.Author?.Id ?? 0));
        }

        // An official chapter release (the grabbed title, else -- a download added by hand -- the client's
        // title as mapped) of a manga series that builds volumes from chapters. Fan scans never build.
        private bool BuildsFromChapters(TrackedDownload trackedDownload)
        {
            var author = trackedDownload.RemoteBook?.Author;

            if (!ChapterVolumePlanner.IsEnabled(author, _configService))
            {
                return false;
            }

            var range = ChapterRangeOf(trackedDownload);

            // Final review (2026-12-09): the grabbed title is read again here, so the catalogue rule for a bare
            // range applies here too. A pack named "Series 001-020", taken by hand, is volumes: the ordinary
            // import, never the chapter builder (which would find no chapters, fail it and have it removed).
            return range != null && range.IsDigital && !range.IsScanlation &&
                   (!range.Bare || ChapterVolumePlanner.BareRangeCanBeChapters(range, HighestCatalogueVolume(trackedDownload)));
        }

        // The files settle what a bare range left open (2026-12-09). A title with a bare range ("Series 001-015")
        // may still be a pack of volumes, on a catalogue that stops short of it. It is one when its files say so:
        // at least one names a volume ("Series v01"), and none is a file the chapter builder would read -- one
        // with a chapter token, or a bare number past the title's range (ImportBuiltVolumes). Then it takes the
        // ordinary import, and is not failed as a chapter release that completes nothing.
        // Final review: bare numbers alone say nothing either way ("001-015" holding 001..015 may be fifteen
        // chapters), so such a download stays the chapter release its title may be, and none of its files
        // reaches the folder import, where a chapter under a bare number could be filed as that volume. A title
        // with a chapter token leaves nothing open and always goes to the builder.
        private bool IsVolumePackUnderABareRange(TrackedDownload trackedDownload, List<string> mediaFiles)
        {
            var range = ChapterRangeOf(trackedDownload);

            if (range == null || !range.Bare)
            {
                return false;
            }

            var author = trackedDownload.RemoteBook.Author;
            var meta = author.Metadata?.Value;
            var language = EditionLanguages.ReleaseLanguage(meta);
            var isSeries = EditionVolumeTokens.SeriesMatcher(meta);
            var floor = Math.Max(HighestCatalogueVolume(trackedDownload), range.End);

            return mediaFiles.Any(f => MangaVolumeParser.FileNamesVolume(f, language, isSeries)) &&
                   mediaFiles.None(f => ChapterVolumePlanner.LooseChapterOf(f, author, floor).HasValue);
        }

        // The chapter range of a download: the grabbed title's, else -- a download added by hand -- the client's
        // title as mapped.
        private ChapterRange ChapterRangeOf(TrackedDownload trackedDownload)
        {
            var author = trackedDownload.RemoteBook?.Author;

            if (author == null)
            {
                return null;
            }

            var grabbed = _historyService.FindByDownloadId(trackedDownload.DownloadItem.DownloadId)
                .FirstOrDefault(h => h.EventType == EntityHistoryEventType.Grabbed);

            return grabbed != null
                ? (grabbed.SourceTitle.IsNullOrWhiteSpace() ? null : ParsingService.ChapterRangeOf(grabbed.SourceTitle, author))
                : trackedDownload.RemoteBook.ParsedBookInfo?.ChapterRange;
        }

        // One CBZ per volume the pack's files complete, built in a work folder of its own (ChapterWorkFolder) and imported from
        // there (moved); the download folder is never touched, so a torrent keeps seeding. Volumes it could
        // not build are logged and reported on the download; a pack that builds none can never import.
        private void ImportBuiltVolumes(TrackedDownload trackedDownload, string outputPath)
        {
            var author = trackedDownload.RemoteBook.Author;
            var title = trackedDownload.DownloadItem.Title;
            var workFolder = _chapterWorkFolder.For(trackedDownload.DownloadItem.DownloadId);

            try
            {
                RemoveWorkFolder(workFolder);
                _diskProvider.CreateFolder(workFolder);

                // Final review (2026-12-09): a bare-numbered file inside a bare title's own range is never one of
                // its chapters ("Series 001-015" holding files 001..015 is fifteen volumes, not Vol. 3 from
                // "chapters 11-15"). The range end is the builder's floor, so only files with a chapter token count.
                var range = ChapterRangeOf(trackedDownload);
                var bareNumberFloor = range != null && range.Bare ? range.End : 0;

                var assembled = _chapterVolumeAssembler.Assemble(outputPath, author, (trackedDownload.RemoteBook.Books ?? new List<Book>()).ToList(), workFolder, bareNumberFloor);

                foreach (var reason in assembled.Skipped)
                {
                    _logger.Info("{0}: {1}", title, reason);
                }

                var skipped = assembled.Skipped.Any()
                    ? new[] { new TrackedDownloadStatusMessage(title, assembled.Skipped, assembled.SkippedTexts) }
                    : Array.Empty<TrackedDownloadStatusMessage>();
                TrackedDownloadStatusMessage[] statusMessages;

                if (assembled.Volumes.Empty())
                {
                    var reason = new ServerText("Chapter release completes no volume");
                    statusMessages = skipped.Prepend(new TrackedDownloadStatusMessage(title, reason)).ToArray();
                    trackedDownload.Warn(statusMessages);

                    // The failure (and so each volume's history) says why each volume was not built.
                    FailUnusablePayload(trackedDownload, assembled.Skipped.Any() ? $"{reason.English} ({string.Join("; ", assembled.Skipped)})" : reason.English);

                    return;
                }

                var importResults = assembled.Volumes
                    .SelectMany(v => _downloadedTracksImportService.ProcessPath(v.CbzPath, ImportMode.Move, author, trackedDownload.DownloadItem, v.Book))
                    .ToList();

                ProcessImportResults(trackedDownload, importResults, outputPath);

                // The skipped volumes join whatever the import itself reported, and each one's history says why
                // it was not built -- once, when this pass settled the download (a pending one is tried again).
                if (skipped.Any())
                {
                    statusMessages = trackedDownload.StatusMessages.Concat(skipped).ToArray();
                    trackedDownload.Warn(statusMessages);

                    if (trackedDownload.State != TrackedDownloadState.ImportPending)
                    {
                        for (var i = 0; i < assembled.SkippedBooks.Count; i++)
                        {
                            _eventAggregator.PublishEvent(new ChapterVolumeSkippedEvent(trackedDownload, assembled.SkippedBooks[i], assembled.SkippedTexts[i]));
                        }
                    }
                }
            }
            finally
            {
                RemoveWorkFolder(workFolder);
            }
        }

        private void RemoveWorkFolder(string workFolder)
        {
            try
            {
                _chapterWorkFolder.Remove(workFolder);
            }
            catch (Exception ex)
            {
                _logger.Warn(ex, "Could not remove chapter work folder {0}", workFolder);
            }
        }

        public bool VerifyImport(TrackedDownload trackedDownload, List<ImportResult> importResults)
        {
            var imported = importResults.Where(c => c.Result == ImportResultType.Imported).ToList();

            // A side volume the set's title did not claim (VolumeRange) is extra: it does not make up the numbers for
            // a mapped volume that failed.
            var mapped = trackedDownload.RemoteBook?.Books?.Select(b => b.Id).ToHashSet() ?? new HashSet<int>();
            var extra = mapped.Any() ? imported.Count(r => VolumeRange.IsSide(r.ImportDecision.Item.Book?.VolumeNumber ?? 0) && !mapped.Contains(r.ImportDecision.Item.Book.Id)) : 0;
            var allItemsImported = imported.Count - extra + CoveredCount(trackedDownload, imported) >= Math.Max(1, trackedDownload.RemoteBook?.Books.Count ?? 1);

            if (allItemsImported)
            {
                _logger.Debug("All books were imported for {0}", trackedDownload.DownloadItem.Title);
                trackedDownload.State = TrackedDownloadState.Imported;

                var importedAuthorId = importResults.Where(x => x.Result == ImportResultType.Imported)
                    .Select(c => c.ImportDecision.Item.Author.Id)
                    .MostCommon();
                _eventAggregator.PublishEvent(new DownloadCompletedEvent(trackedDownload, trackedDownload.RemoteBook?.Author.Id ?? importedAuthorId));
                return true;
            }

            // Double check if all episodes were imported by checking the history if at least one
            // file was imported. This will allow the decision engine to reject already imported
            // episode files and still mark the download complete when all files are imported.

            // EDGE CASE: This process relies on EpisodeIds being consistent between executions, if a series is updated
            // and an episode is removed, but later comes back with a different ID then Sonarr will treat it as incomplete.
            // Since imports should be relatively fast and these types of data changes are infrequent this should be quite
            // safe, but commenting for future benefit.
            var atLeastOneEpisodeImported = importResults.Any(c => c.Result == ImportResultType.Imported);

            var historyItems = _historyService.FindByDownloadId(trackedDownload.DownloadItem.DownloadId)
                                              .OrderByDescending(h => h.Date)
                                              .ToList();

            var allEpisodesImportedInHistory = _trackedDownloadAlreadyImported.IsImported(trackedDownload, historyItems);

            if (allEpisodesImportedInHistory)
            {
                // Log different error messages depending on the circumstances, but treat both as fully imported, because that's the reality.
                // The second message shouldn't be logged in most cases, but continued reporting would indicate an ongoing issue.
                if (atLeastOneEpisodeImported)
                {
                    _logger.Debug("All books were imported in history for {0}", trackedDownload.DownloadItem.Title);
                }
                else
                {
                    _logger.ForDebugEvent()
                           .Message("No books were just imported, but all books were previously imported, possible issue with download history.")
                           .Property("AuthorId", trackedDownload.RemoteBook.Author.Id)
                           .Property("DownloadId", trackedDownload.DownloadItem.DownloadId)
                           .Property("Title", trackedDownload.DownloadItem.Title)
                           .Property("Path", trackedDownload.DownloadItem.OutputPath.ToString())
                           .WriteSentryWarn("DownloadHistoryIncomplete")
                           .Log();
                }

                trackedDownload.State = TrackedDownloadState.Imported;

                var importedAuthorId = historyItems.Where(x => x.EventType == EntityHistoryEventType.BookFileImported)
                    .Select(x => x.AuthorId)
                    .MostCommon();
                _eventAggregator.PublishEvent(new DownloadCompletedEvent(trackedDownload, trackedDownload.RemoteBook?.Author.Id ?? importedAuthorId));

                return true;
            }

            _logger.Debug("Not all books have been imported for {0}", trackedDownload.DownloadItem.Title);
            return false;
        }

        // The shape covered marks apply to: an audio release of a light-novel entry mapped to several
        // volumes (a manga release never enters, whatever it maps to).
        private static bool IsSpanningAudio(RemoteBook remote)
        {
            return remote != null && remote.MediaType == MediaType.Audio && remote.Author?.Library == LibraryType.LightNovel && remote.Books?.Count >= 2;
        }

        // Every imported file landed on ONE of the mapped volumes: that volume carries the span, every
        // other mapped volume is covered by it — "covered by Vol. c" means inside that volume's file,
        // whichever way identification landed the pack. The carrier's own file state is not a
        // condition — an upgrade replaces the carrier's file and comes through here the same way.
        // One file per volume is an ordinary pack and marks nothing.
        //
        // Two things the release itself must say first (review I1/I2). Every file must have imported:
        // a rejected second file's volume is inside nothing, and a mark on it would hide the rejection
        // from the queue (the free check, so a rejected pack costs no parse). And it must carry an
        // explicit bounded range: a tokenless title maps to every released volume, and one Book 1
        // audiobook would otherwise cover the whole series. The range also bounds the marks — only the
        // mapped volumes inside it, as the copy-in does — so a mapping wider than the title (a re-grab
        // under one download id) never marks past what the title says. Either way the download then
        // completes or fails exactly as it did before marks.
        private void MarkCoveredVolumes(TrackedDownload trackedDownload, List<ImportResult> importResults)
        {
            var remote = trackedDownload.RemoteBook;

            if (!IsSpanningAudio(remote) || importResults.Any(r => r.Result != ImportResultType.Imported))
            {
                return;
            }

            var range = BoundedRange(trackedDownload);

            if (range == null)
            {
                return;
            }

            var imported = importResults.Select(r => r.ImportDecision.Item.Book)
                                        .DistinctBy(b => b.Id)
                                        .ToList();

            if (imported.Count != 1)
            {
                return;
            }

            var carrier = imported[0];
            var covered = remote.Books.Where(b => b.Id != carrier.Id && VolumeRange.Covers(range.Value.From, range.Value.To, b.VolumeNumber)).ToList();

            _coveredVolumeService.MarkCoveredByImport(carrier, covered, trackedDownload.DownloadItem.Title);
        }

        // An explicit range in the client's title ("Vol. 01-02", "Books 3-4"), else in the grab's
        // source title — the same parse TrackedDownloadService bounds a history-inherited mapping
        // with. The tokenless bridge's 1-9999 is not a range anyone wrote down.
        private (double From, double To)? BoundedRange(TrackedDownload trackedDownload)
        {
            return BoundedRange(trackedDownload.DownloadItem.Title)
                   ?? _historyService.FindByDownloadId(trackedDownload.DownloadItem.DownloadId)
                                     .Where(h => h.EventType == EntityHistoryEventType.Grabbed)
                                     .Select(h => BoundedRange(h.SourceTitle))
                                     .FirstOrDefault(r => r != null);
        }

        private static (double From, double To)? BoundedRange(string title)
        {
            if (title.IsNullOrWhiteSpace())
            {
                return null;
            }

            var range = new ParsedBookInfo();
            MangaVolumeParser.ParseVolume(title, range);

            if (!range.VolumeStart.HasValue || !range.VolumeEnd.HasValue || range.VolumeEnd.Value >= 9999)
            {
                return null;
            }

            return (range.VolumeStart.Value, range.VolumeEnd.Value);
        }

        // The mapped volumes this download did not import but whose Audio edition is covered by one it
        // did: they count as imported, the release delivered everything it maps to. Read back from
        // the store, not the tracked download's copies, which may be a history rehydration.
        private int CoveredCount(TrackedDownload trackedDownload, List<ImportResult> imported)
        {
            var remote = trackedDownload.RemoteBook;

            if (!IsSpanningAudio(remote))
            {
                return 0;
            }

            var importedBooks = imported.Select(r => r.ImportDecision.Item.Book).DistinctBy(b => b.Id).ToList();
            var importedIds = importedBooks.Select(b => b.Id).ToHashSet();
            var importedNumbers = importedBooks.Select(b => b.VolumeNumber).ToHashSet();

            return remote.Books.Count(b => !importedIds.Contains(b.Id) &&
                                           _editionService.GetEditionsByBook(b.Id).Any(e => e.MediaType == MediaType.Audio && e.CoveredByVolume.HasValue && importedNumbers.Contains(e.CoveredByVolume.Value)));
        }

        // Every monitored mapped volume now has a file for the download's class (read back from the store):
        // the pack delivered what justified its grab (PackFillRule). One still without a file means the range
        // lied or its file was turned away, and the download is not done -- it stays in the queue as
        // ImportFailed, which QueueSpecification holds against a re-grab of the same pack.
        // Search spellings (2026-12-04): a pack "v12-15" grabbed for a series whose catalogue ends at v14 maps 12-14 and
        // has no volume row for v15, so identification can only reject that file ("Volume match is not close enough
        // ... [volume]", or "Couldn't find similar volume" with no candidate at all). The pack delivered every
        // volume the series has; the file whose own number is above the series' highest catalogue volume is not a
        // failure. A leftover inside the catalogue's range (a mis-numbered v13) still is.
        // Final fix (2026-12-04): each file let through is logged at Info with its volume and the catalogue's last.
        private bool IsPastCatalogue(ImportResult result, Lazy<double> highestCatalogueVolume)
        {
            var path = result.ImportDecision?.Item?.Path;

            if (path.IsNullOrWhiteSpace() || !result.Errors.All(e => AlreadyImportedSpecification.IsAlreadyImportedRejection(e) ||
                                                                                       CloseBookMatchSpecification.IsVolumeMatchRejection(e) ||
                                                                                       ImportDecisionMaker.IsNoSimilarVolumeRejection(e)))
            {
                return false;
            }

            var volume = MangaVolumeParser.ParseSingleVolume(Path.GetFileNameWithoutExtension(path));

            if (volume <= 0)
            {
                return false;
            }

            // 0: a catalogue with no numbered volume says nothing about where it ends.
            if (highestCatalogueVolume.Value <= 0 || volume <= highestCatalogueVolume.Value)
            {
                return false;
            }

            _logger.Info("'{0}' is volume {1}, past the catalogue's last volume {2}: not counted as a failed import",
                Path.GetFileName(path),
                volume,
                highestCatalogueVolume.Value);

            return true;
        }

        private double HighestCatalogueVolume(TrackedDownload trackedDownload)
        {
            var author = trackedDownload.RemoteBook?.Author;

            if (author == null)
            {
                return 0;
            }

            return ChapterVolumePlanner.HighestVolume(_bookService.GetBooksByAuthorMetadataId(author.AuthorMetadataId));
        }

        // This download imported a file in an earlier attempt (its history says so).
        private bool LandedBefore(TrackedDownload trackedDownload)
        {
            return _historyService.FindByDownloadId(trackedDownload.DownloadItem.DownloadId)
                .Any(h => h.EventType == EntityHistoryEventType.BookFileImported);
        }

        private bool MonitoredHolesFilled(TrackedDownload trackedDownload)
        {
            var remote = trackedDownload.RemoteBook;

            if (remote?.Books == null)
            {
                return true;
            }

            return remote.Books
                .Where(b => b.Monitored)
                .All(b => _editionService.GetEditionsByBook(b.Id)
                    .Where(e => e.MediaType == remote.MediaType && e.Monitored)
                    .All(e => e.BookFiles.Value.Any()));
        }

        // Full sets (2026-12-29): "Series (2019-2020)" is mapped to the whole series but claims only those years, so a
        // volume still without a file is no broken promise. RepeatedFullSetSpecification keeps it from being taken again.
        private bool IsYearSpanSet(TrackedDownload trackedDownload)
        {
            return BoundedRange(trackedDownload) == null &&
                   (PackFillRule.YearsOf(trackedDownload.DownloadItem.Title) != null ||
                    _historyService.FindByDownloadId(trackedDownload.DownloadItem.DownloadId)
                                   .Any(h => h.EventType == EntityHistoryEventType.Grabbed && PackFillRule.YearsOf(h.SourceTitle) != null));
        }

        private List<string> GetPayloadFiles(string outputPath)
        {
            if (_diskProvider.FolderExists(outputPath))
            {
                return _diskProvider.GetFiles(outputPath, true).ToList();
            }

            if (_diskProvider.FileExists(outputPath))
            {
                return new List<string> { outputPath };
            }

            return new List<string>();
        }

        // The book the import may trust the grab for: the single mapped book, as always. Several
        // mapped books -- the Audible-named release maps wide, a history-inherited mapping too --
        // are still ONE volume for an Audio download of a light-novel entry when the download title
        // (or, with one media file, that file's name -- cover art and the like do not count) parses
        // to a single volume number that exactly one mapped book carries (release-trusted import,
        // 2026-09-18: the TBATE .mp4 releases failed CloseAlbumMatchSpecification at 49.5 % because
        // no override reached the folder path). A range is a pack, not a volume, and the file name
        // is not consulted for it -- the B2 covered-volume marks handle a spanning pack. No parse,
        // or zero or several matching books: null, today's per-file identification. Manga:
        // Books.Count != 1 is null, unchanged.
        private static Book KnownBook(TrackedDownload trackedDownload, List<string> mediaFiles, MediaType? payloadType)
        {
            var books = trackedDownload.RemoteBook?.Books;

            if (books == null || books.Count == 0)
            {
                return null;
            }

            if (books.Count == 1)
            {
                return books[0];
            }

            if (trackedDownload.RemoteBook.Author?.Library != LibraryType.LightNovel || payloadType != MediaType.Audio)
            {
                return null;
            }

            var volume = SingleVolume(trackedDownload.DownloadItem.Title, out var range);

            // A title that says it spans is a pack, whatever its one file is called.
            if (range)
            {
                return null;
            }

            if (!volume.HasValue && mediaFiles.Count == 1)
            {
                volume = SingleVolume(Path.GetFileNameWithoutExtension(mediaFiles[0]), out _);
            }

            if (!volume.HasValue)
            {
                return null;
            }

            var named = books.Where(b => b.VolumeNumber == volume.Value).ToList();

            return named.Count == 1 ? named[0] : null;
        }

        // The single volume a title names, per MangaVolumeParser.ParseVolume; null for no volume
        // token. A range fills VolumeStart/VolumeEnd, never VolumeNumber: null, with range set.
        private static double? SingleVolume(string title, out bool range)
        {
            var info = new ParsedBookInfo();
            MangaVolumeParser.ParseVolume(title, info);

            range = info.VolumeStart.HasValue || info.VolumeEnd.HasValue;

            return range ? null : info.VolumeNumber;
        }

        // The one media class every media file in the payload belongs to; null when the payload
        // holds no media file or mixes classes. Media = the importable extensions (archives, .epub,
        // audio) plus the never-importable ebook variants (.mobi/.azw/.kepub; .azw3 is imported since 2026-09-22), which class as Ebook
        // so a mobi-only grab for a manga volume still fails instead of looping. LN PDF (2026-09-22):
        // classes are read against the grab's library, so a light novel's PDF payload is the ebook
        // class, not an archive the volume cannot hold.
        private static MediaType? PayloadMediaType(List<string> files, LibraryType? library)
        {
            var classes = files
                .Where(f => MediaFileExtensions.AllExtensions.Contains(Path.GetExtension(f)) ||
                            MediaFileExtensions.EbookExtensions.Contains(Path.GetExtension(f)) ||
                            MediaFileExtensions.AudiobookExtensions.Contains(Path.GetExtension(f)))
                .Select(f => MediaTypes.OfFile(f, library))
                .Distinct()
                .ToList();

            return classes.Count == 1 ? classes[0] : (MediaType?)null;
        }

        // Some grabbed volume must have a monitored edition of the payload's class: a pack maps to
        // several volumes, and one whose edition of that class is unmonitored (the per-edition
        // toggle) must not fail the whole pack -- the import rejects that one file on its own. The
        // grab is failed only when NO grabbed volume can hold the class. With no mapped volumes
        // whose editions are loaded (a history-rehydrated grab) fall back to the entry's library,
        // and to manga when nothing is known -- the behaviour before 2026-09.
        private static bool AcceptsPayloadClass(RemoteBook remoteBook, MediaType payloadType)
        {
            var books = remoteBook?.Books?.Where(b => b.Editions?.Value?.Any() == true).ToList();

            if (books != null && books.Any())
            {
                return books.Any(b => b.EditionOf(payloadType)?.Monitored == true);
            }

            var library = remoteBook?.Author?.Library ?? LibraryType.Manga;

            return library == LibraryType.LightNovel ? payloadType != MediaType.Archive : payloadType == MediaType.Archive;
        }

        // A payload that can never import (chapter rip, wrong class). A grab is marked as failed:
        // blocklist, re-search, removal per the client's Remove Failed Downloads. A download Mangarr
        // did not grab (added to its category by hand) has no Grabbed row, so MarkAsFailed would do
        // nothing; it is parked as ImportFailed with the warning, where the queue offers Manual
        // Import and DownloadProcessingService never runs Import again. It used to go back to
        // ImportPending, which re-ran Import and re-logged "marking as failed" on every queue
        // refresh for hours without failing anything (2026-09-25; beta polish 2026-09-28). A restart
        // re-evaluates it once and parks it again. It is never removed from the client: it isn't
        // Mangarr's download.
        // Judged on the title Mangarr grabbed -- the one its decision was made on -- never the client's own name
        // for the item: an approved English release can sit in the client under its native title.
        private ServerText WrongLanguage(TrackedDownload trackedDownload)
        {
            var remoteBook = trackedDownload.RemoteBook;

            if (remoteBook?.Author == null)
            {
                return null;
            }

            var grabbed = _historyService.FindByDownloadId(trackedDownload.DownloadItem.DownloadId)
                .FirstOrDefault(h => h.EventType == EntityHistoryEventType.Grabbed);

            if (grabbed?.SourceTitle == null)
            {
                return null;
            }

            var probe = new RemoteBook
            {
                Release = new ReleaseInfo { Title = grabbed.SourceTitle },
                Author = remoteBook.Author,
                MediaType = remoteBook.MediaType
            };

            var decision = new DecisionEngine.Specifications.EditionLanguageSpecification(_logger).IsSatisfiedBy(probe, null);

            return decision.Accepted ? null : decision.Text;
        }

        // Why a download of nothing but fan copies is no use: the profile takes none, or every volume it maps has a
        // file, which a fan copy never replaces. Parked in the queue it would hold off the official release.
        private ServerText UnwantedFanTranslation(TrackedDownload trackedDownload, List<string> mediaFiles)
        {
            var remoteBook = trackedDownload.RemoteBook;
            var profile = remoteBook?.Author?.QualityProfileFor(MediaType.Archive);

            if (profile == null || mediaFiles.Empty() || !mediaFiles.All(FanTranslationPages.IsFanTranslation) || LandedBefore(trackedDownload))
            {
                return null;
            }

            if (!profile.Allows(Quality.CbzFanTranslation))
            {
                return new ServerText("The files inside are a fan translation, which the quality profile does not allow");
            }

            return remoteBook.Books?.Any() == true && remoteBook.Books.All(b => b.EditionOf(MediaType.Archive)?.BookFiles?.Value?.Any() == true)
                ? new ServerText("The files inside are a fan translation, which never replaces an existing file")
                : null;
        }

        // Blocklisted and searched for again. A torrent is handed on to seed, whatever the reason (2026-12-29): the
        // files are no use here, but the user still owes the tracker a ratio.
        private void FailUnusablePayload(TrackedDownload trackedDownload, string reason)
        {
            if (HasGrabbedHistory(trackedDownload))
            {
                _logger.Warn("Download {0}: {1}, marking as failed", trackedDownload.DownloadItem.Title, reason);

                // Before the state changes: from then on a refresh may replace the client's item.
                trackedDownload.KeepInClient = trackedDownload.Protocol == DownloadProtocol.Torrent;
                trackedDownload.State = TrackedDownloadState.DownloadFailed;

                if (trackedDownload.KeepInClient)
                {
                    HandOnToSeed(trackedDownload);
                }

                _failedDownloadService.MarkAsFailed(trackedDownload.DownloadItem.DownloadId, false, reason);
                RemoveFailedFromClient(trackedDownload);

                return;
            }

            _logger.Warn("Download {0}: {1}. Mangarr did not grab it, so it is not marked as failed or removed; use Manual Import or remove it from the download client", trackedDownload.DownloadItem.Title, reason);
            trackedDownload.State = TrackedDownloadState.ImportFailed;
        }

        // The client's post-import category, as for an imported download.
        private void HandOnToSeed(TrackedDownload trackedDownload)
        {
            try
            {
                _downloadClientProvider.Get(trackedDownload.DownloadClient)?.MarkItemAsImported(trackedDownload.DownloadItem);
            }
            catch (Exception ex)
            {
                _logger.Warn(ex, "Could not move {0} to the post-import category", trackedDownload.DownloadItem.Title);
            }
        }

        // The fork fails unusable payloads (chapter rips, ebook-only, audiobook-only) itself. A usenet one is removed
        // the way the queue's Remove + Blocklist does, honouring the client's Remove Failed Downloads setting.
        private void RemoveFailedFromClient(TrackedDownload trackedDownload)
        {
            if (trackedDownload.KeepInClient || trackedDownload.DownloadItem.Removed)
            {
                return;
            }

            try
            {
                var downloadClient = _downloadClientProvider.Get(trackedDownload.DownloadClient);

                if (downloadClient?.Definition is DownloadClientDefinition definition && definition.RemoveFailedDownloads)
                {
                    downloadClient.RemoveItem(trackedDownload.DownloadItem, true);
                    trackedDownload.DownloadItem.Removed = true;
                }
            }
            catch (Exception ex)
            {
                _logger.Warn(ex, "Failed to remove failed download {0} from the download client", trackedDownload.DownloadItem.Title);
            }
        }

        private bool HasGrabbedHistory(TrackedDownload trackedDownload)
        {
            return _historyService.FindByDownloadId(trackedDownload.DownloadItem.DownloadId)
                .Any(h => h.EventType == EntityHistoryEventType.Grabbed);
        }

        private void SetImportItem(TrackedDownload trackedDownload)
        {
            trackedDownload.ImportItem = _provideImportItemService.ProvideImportItem(trackedDownload.DownloadItem, trackedDownload.ImportItem);
        }

        private bool ValidatePath(TrackedDownload trackedDownload)
        {
            var downloadItemOutputPath = trackedDownload.ImportItem.OutputPath;

            if (downloadItemOutputPath.IsEmpty)
            {
                trackedDownload.Warn("Download doesn't contain intermediate path, Skipping.");
                return false;
            }

            if ((OsInfo.IsWindows && !downloadItemOutputPath.IsWindowsPath) ||
                (OsInfo.IsNotWindows && !downloadItemOutputPath.IsUnixPath))
            {
                trackedDownload.Warn("[{0}] is not a valid local path. You may need a Remote Path Mapping.", downloadItemOutputPath);
                return false;
            }

            return true;
        }
    }
}
