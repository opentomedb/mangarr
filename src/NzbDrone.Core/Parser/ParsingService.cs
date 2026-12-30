using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NLog;
using NzbDrone.Common.Extensions;
using NzbDrone.Core.Books;
using NzbDrone.Core.Books.Chapters;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.IndexerSearch.Definitions;
using NzbDrone.Core.MediaFiles;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Qualities;

namespace NzbDrone.Core.Parser
{
    public interface IParsingService
    {
        Author GetAuthor(string title);
        RemoteBook Map(ParsedBookInfo parsedBookInfo, SearchCriteriaBase searchCriteria = null);
        RemoteBook Map(ParsedBookInfo parsedBookInfo, int authorId, IEnumerable<int> bookIds);
        List<Book> GetBooks(ParsedBookInfo parsedBookInfo, Author author, SearchCriteriaBase searchCriteria = null);

        ParsedBookInfo ParseBookTitleFuzzy(string title);

        // A title that is only a series' name, a volume and tags ("Series, Vol. 12.5", "Series v05 (2004) (Digital)"),
        // which the generic parser cannot split. Null unless one series carries exactly that name.
        RemoteBook MapPlainTitle(string title);

        // The same release for the entry of the same name in the other library, when the files turned out to be of a
        // class only that one holds. Null when there is no such entry, or it has none of the volumes.
        RemoteBook MapToTwin(RemoteBook remoteBook, MediaType payloadType);

        // Music stuff here
        Book GetLocalBook(string filename, Author author);
    }

    public class ParsingService : IParsingService
    {
        private readonly IAuthorService _authorService;
        private readonly IBookService _bookService;
        private readonly IEditionService _editionService;
        private readonly IMediaFileService _mediaFileService;
        private readonly IConfigService _configService;
        private readonly Logger _logger;

        public ParsingService(IAuthorService authorService,
                              IBookService bookService,
                              IEditionService editionService,
                              IMediaFileService mediaFileService,
                              IConfigService configService,
                              Logger logger)
        {
            _bookService = bookService;
            _editionService = editionService;
            _authorService = authorService;
            _mediaFileService = mediaFileService;
            _configService = configService;
            _logger = logger;
        }

        public Author GetAuthor(string title)
        {
            var parsedBookInfo = Parser.ParseBookTitle(title);

            if (parsedBookInfo != null && !parsedBookInfo.AuthorName.IsNullOrWhiteSpace())
            {
                title = parsedBookInfo.AuthorName;
            }

            var authorInfo = _authorService.FindByName(title);

            if (authorInfo == null)
            {
                _logger.Debug("Trying inexact author match for {0}", title);
                authorInfo = _authorService.FindByNameInexact(title);
            }

            return authorInfo;
        }

        public RemoteBook Map(ParsedBookInfo parsedBookInfo, SearchCriteriaBase searchCriteria = null)
        {
            var remoteBook = new RemoteBook
            {
                ParsedBookInfo = parsedBookInfo,
            };

            var author = GetAuthor(parsedBookInfo, searchCriteria) ?? GetChapterReleaseAuthor(parsedBookInfo, searchCriteria);

            remoteBook.MediaType = ResolveMediaType(parsedBookInfo, author, searchCriteria);

            if (author == null)
            {
                return remoteBook;
            }

            remoteBook.Author = author;
            remoteBook.Books = GetBooks(parsedBookInfo, author, searchCriteria);

            // A chapter release found by GetBooks is graded CBZ (chapters) there; its type follows.
            if (parsedBookInfo.ChapterRange != null)
            {
                remoteBook.MediaType = ResolveMediaType(parsedBookInfo, author, searchCriteria);
            }

            return remoteBook;
        }

        // Light novels (2026-09): the release's quality class picks the edition it targets. Unknown
        // quality on a light-novel author follows the search that asked for it (an audio search wants
        // the audio edition) — unless the name carries manga wording (D1), which is the archive class
        // whatever was searched; everywhere else Unknown means the manga archive class, as before.
        // The decision maker threads the indexer title in; other callers read the parsed one.
        public static MediaType ResolveMediaType(ParsedBookInfo parsedBookInfo, Author author, SearchCriteriaBase searchCriteria, string releaseTitle = null, List<int> categories = null)
        {
            var quality = parsedBookInfo?.Quality?.Quality ?? Quality.Unknown;

            if (quality == Quality.Unknown && searchCriteria != null && author?.Library == LibraryType.LightNovel)
            {
                var name = releaseTitle ?? parsedBookInfo?.ReleaseTitle ?? parsedBookInfo?.BookTitle;

                if (QualityParser.LooksLikeManga(name))
                {
                    return MediaType.Archive;
                }

                // 2026-09-21: a book-category release with no audiobook wording is the ebook class
                // even when the search asked for audio (see RegradeForLibrary).
                if (searchCriteria.MediaType == MediaType.Audio &&
                    categories != null && categories.Any() && !categories.Any(MediaTypes.IsAudioCategory) &&
                    !QualityParser.LooksLikeAudiobook(name))
                {
                    return MediaType.Ebook;
                }

                return searchCriteria.MediaType;
            }

            return MediaTypes.OfQuality(quality);
        }

        // Light novels (2026-09): a volume-tokened title with no format token grades CBZ by the
        // manga default (the quality parser has no author). For a light-novel author that is the
        // wrong class, so re-grade by library: audiobook wording, an audio search or an audio
        // category -> Unknown Audio; otherwise EPUB. An explicit archive token (cbz/cbr/zip/rar; a
        // lone pdf is below) or manga wording ("...Vol.06.Manga...Comic.eBook", D1) is kept and the
        // media-type spec rejects it as today; so is a "(Digital)" volume with no ebook signal
        // (QualityParser.LooksLikeDigitalManga, 2026-10-22: a light-novel entry had grabbed two
        // danke-Empire manga rips as EPUB and failed each after the download). Unknown (mobi/azw, or
        // no volume token) stays ResolveMediaType's business; a manga author never enters, so its
        // CBZ default is untouched. Returns true when the quality changed, so the caller re-resolves
        // the type.
        public static bool RegradeForLibrary(ParsedBookInfo parsedBookInfo, string title, Author author, SearchCriteriaBase searchCriteria, List<int> categories)
        {
            var quality = parsedBookInfo?.Quality?.Quality;

            // LN PDF (2026-09-22): a light novel's "[PDF]" release is its ebook -- quality Ebook PDF,
            // which the light-novel profile offers unticked below AZW3. Only a PDF grade whose one
            // archive token is "pdf" and whose name has no manga wording: "... (Manga) [PDF]" or
            // "[PDF] [CBZ]" keeps the manga PDF, which the media-type spec refuses for a light
            // novel as before. A manga author never enters. Only the quality changes; the revision
            // stays.
            if (author?.Library == LibraryType.LightNovel &&
                quality == Quality.PDF &&
                QualityParser.HasOnlyPdfArchiveToken(title) &&
                !QualityParser.LooksLikeManga(title))
            {
                parsedBookInfo.Quality.Quality = Quality.EbookPdf;

                return true;
            }

            // Fan translations (2026-11-05): a fan release is a manga volume and keeps its grade, which no
            // light-novel edition takes; read as an EPUB it would skip every fan rule (opt-in, wait, never replaces).
            if (author?.Library != LibraryType.LightNovel ||
                quality == null ||
                quality == Quality.Unknown ||
                quality == Quality.CbzFanTranslation ||
                MediaTypes.OfQuality(quality) != MediaType.Archive ||
                QualityParser.HasExplicitArchiveToken(title) ||
                QualityParser.LooksLikeManga(title) ||
                QualityParser.LooksLikeDigitalManga(title))
            {
                return false;
            }

            // 2026-09-21: an audio search now reaches book-only indexers (Nyaa), so the search
            // asking for audio is no longer evidence -- "Condemned to Be a Hero v01-05 [Yen Press]
            // [Stick]" (an EPUB batch) was graded Unknown Audio and grabbed by the audio leg. With
            // categories known and none of them audio, only audiobook wording says audio.
            var audioCategory = categories?.Any(MediaTypes.IsAudioCategory) ?? false;
            var bookCategoryOnly = categories != null && categories.Any() && !audioCategory;
            var audio = QualityParser.LooksLikeAudiobook(title) ||
                        audioCategory ||
                        (searchCriteria?.MediaType == MediaType.Audio && !bookCategoryOnly);

            parsedBookInfo.Quality.Quality = audio ? Quality.UnknownAudio : Quality.EPUB;

            return true;
        }

        public List<Book> GetBooks(ParsedBookInfo parsedBookInfo, Author author, SearchCriteriaBase searchCriteria = null)
        {
            var bookTitle = parsedBookInfo.BookTitle;
            var result = new List<Book>();

            // Volumes built from chapter packs (2026-10-21): a manga chapter release maps to exactly the
            // volumes it completes on its own. The search bridge already read its range; an RSS or
            // "Series - c001-073" title is read here, now that the series is known. With the feature
            // off, a range the bridge read maps to nothing (the release is never a title lookup).
            if (author.Library == LibraryType.Manga &&
                !parsedBookInfo.VolumeNumber.HasValue &&
                !parsedBookInfo.VolumeStart.HasValue)
            {
                var enabled = ChapterVolumePlanner.IsEnabled(author, _configService);

                if (parsedBookInfo.ChapterRange == null && enabled)
                {
                    var quality = parsedBookInfo.Quality;

                    // Final review (2026-12-09): a bare range read here that may as well be volumes was never
                    // read -- the title the parser already took goes on to the lookup below, as it did.
                    if (ReadChapterRange(parsedBookInfo, author) && !CanBeChapters(parsedBookInfo.ChapterRange, author))
                    {
                        parsedBookInfo.ChapterRange = null;
                        parsedBookInfo.Quality = quality;
                    }
                }

                if (parsedBookInfo.ChapterRange != null)
                {
                    if (enabled && CanBeChapters(parsedBookInfo.ChapterRange, author))
                    {
                        return GetChapterBooks(parsedBookInfo.ChapterRange, author);
                    }

                    // Off, or a bare range that may as well be volumes: not a chapter release as far as the
                    // decision is concerned. Final review: nor is such a bare range graded CBZ (chapters) any
                    // longer -- the decision grades it from its title, as it did before bare ranges were read.
                    if (parsedBookInfo.ChapterRange.Bare && parsedBookInfo.Quality?.Quality == Quality.CbzChapters)
                    {
                        parsedBookInfo.Quality = new QualityModel(Quality.Unknown);
                    }

                    parsedBookInfo.ChapterRange = null;
                    return result;
                }
            }

            if (parsedBookInfo.BookTitle == null)
            {
                return new List<Book>();
            }

            Book bookInfo = null;

            if (parsedBookInfo.Discography)
            {
                if (parsedBookInfo.DiscographyStart > 0)
                {
                    return _bookService.AuthorBooksBetweenDates(author,
                        new DateTime(parsedBookInfo.DiscographyStart, 1, 1),
                        new DateTime(parsedBookInfo.DiscographyEnd, 12, 31),
                        false);
                }

                if (parsedBookInfo.DiscographyEnd > 0)
                {
                    return _bookService.AuthorBooksBetweenDates(author,
                        new DateTime(1800, 1, 1),
                        new DateTime(parsedBookInfo.DiscographyEnd, 12, 31),
                        false);
                }

                return _bookService.GetBooksByAuthor(author.Id);
            }

            // Preferred Edition (2026-09-24, M9 fix round 1 ⚠1): the grab path parses generically first, so
            // "L'Attaque des Titans - Tome 5 [FR]" arrives here as book "Tome 5" with no volume and would fall to
            // the title lookups below (FindByTitleInexact can pick any volume). For a series of another edition
            // the release title is read again through its own tokens, and a numbered collected release is
            // rejected (ruling A9) unless the series is bound to a collected line. English: never entered.
            if (!ReadEditionVolume(parsedBookInfo, author))
            {
                return new List<Book>();
            }

            // Manga pack fan-out (Increment 4a): a release parsed to a volume range (e.g.
            // "Volumes 1-13") satisfies every volume in [start, end]. Mirror the Discography
            // branch above — map the one release to the many matching Volume rows so the
            // decision/grab pipeline treats the pack as covering all of them, and the per-book
            // dedupe suppresses redundant single-volume grabs. Only triggers for manga
            // (VolumeStart/VolumeEnd set by MangaVolumeParser); non-manga releases are unaffected.
            if (parsedBookInfo.VolumeStart.HasValue && parsedBookInfo.VolumeEnd.HasValue)
            {
                var start = parsedBookInfo.VolumeStart.Value;
                var end = parsedBookInfo.VolumeEnd.Value;

                var authorBooks = _bookService.GetBooksByAuthor(author.Id);

                // A tokenless whole-series batch parses as 1-9999; cap its claim at the
                // highest RELEASED volume so an open-ended batch can never cover unreleased
                // volumes — and, tied on count, it loses to an honest bounded pack via the
                // explicit-volume-evidence comparison in DownloadDecisionComparer.
                if (end >= 9999)
                {
                    var now = DateTime.UtcNow;
                    var highestReleased = authorBooks
                        .Where(b => b.ReleaseDate.HasValue && b.ReleaseDate.Value <= now && !VolumeRange.IsSide(b.VolumeNumber))
                        .Select(b => b.VolumeNumber)
                        .DefaultIfEmpty(0)
                        .Max();

                    if (highestReleased > 0)
                    {
                        end = highestReleased;
                    }
                }

                var packBooks = new List<Book>();
                foreach (var book in authorBooks)
                {
                    if (VolumeRange.Covers(start, end, book.VolumeNumber))
                    {
                        packBooks.Add(book);
                    }
                }

                if (packBooks.Count > 0)
                {
                    packBooks.AddRange(GetPackChapterBooks(parsedBookInfo, author, authorBooks, packBooks));

                    return packBooks;
                }

                _logger.Debug("No volumes in range {0}-{1} for {2}", start, end, author);
                return result;
            }

            // Manga single-volume mapping: a release parsed to a single VolumeNumber maps to the
            // series volume with that number (more reliable than matching "v25" against the edition
            // title "Vol. 25"). Gated on VolumeNumber, so non-manga releases (null) are unaffected;
            // falls through to title resolution when the volume isn't in the library.
            if (parsedBookInfo.VolumeNumber.HasValue)
            {
                var target = parsedBookInfo.VolumeNumber.Value;
                var volumeBook = _bookService.GetBooksByAuthor(author.Id)
                    .FirstOrDefault(b => Math.Abs(b.VolumeNumber - target) < 0.001);

                if (volumeBook != null)
                {
                    return new List<Book> { volumeBook };
                }
            }

            if (searchCriteria != null)
            {
                var cleanTitle = Parser.CleanAuthorName(parsedBookInfo.BookTitle);
                bookInfo = searchCriteria.Books.ExclusiveOrDefault(e => e.Title == bookTitle || e.CleanTitle == cleanTitle);
            }

            if (bookInfo == null)
            {
                // TODO: Search by Title and Year instead of just Title when matching
                bookInfo = _bookService.FindByTitle(author.AuthorMetadataId, parsedBookInfo.BookTitle);
            }

            if (bookInfo == null)
            {
                var edition = _editionService.FindByTitle(author.AuthorMetadataId, parsedBookInfo.BookTitle);
                bookInfo = edition?.Book.Value;
            }

            if (bookInfo == null)
            {
                _logger.Debug("Trying inexact book match for {0}", parsedBookInfo.BookTitle);
                bookInfo = _bookService.FindByTitleInexact(author.AuthorMetadataId, parsedBookInfo.BookTitle);
            }

            if (bookInfo == null)
            {
                _logger.Debug("Trying inexact edition match for {0}", parsedBookInfo.BookTitle);
                var edition = _editionService.FindByTitleInexact(author.AuthorMetadataId, parsedBookInfo.BookTitle);
                bookInfo = edition?.Book.Value;
            }

            if (bookInfo != null)
            {
                result.Add(bookInfo);
            }
            else
            {
                _logger.Debug("Unable to find {0}", parsedBookInfo);
            }

            return result;
        }

        // Bare chapter ranges (2026-12-09): a tokened range is chapters whatever its numbers; a bare one only
        // past the catalogue's highest volume (ChapterVolumePlanner.BareRangeCanBeChapters).
        private bool CanBeChapters(ChapterRange range, Author author)
        {
            return !range.Bare ||
                   ChapterVolumePlanner.BareRangeCanBeChapters(range, ChapterVolumePlanner.HighestVolume(_bookService.GetBooksByAuthor(author.Id)));
        }

        private List<Book> GetChapterBooks(ChapterRange range, Author author)
        {
            var mediaType = MediaTypes.OfQuality(Quality.CbzChapters);
            var editions = _editionService.GetEditionsByAuthor(author.Id).ToLookup(e => e.BookId);
            var books = _bookService.GetBooksByAuthor(author.Id);

            foreach (var book in books)
            {
                book.Editions = editions[book.Id].ToList();
            }

            var planned = ChapterVolumePlanner.Plan(ChapterVolumePlanner.Available(range.Start, range.End), books, mediaType);

            // Only volumes still missing: a volume whose archive edition has a file (a chapter-built
            // CBZ (chapters) copy included) is not one this release is for, and leaving it in would let
            // the owned volumes' files reject the whole release. A fan translation does not make a volume
            // owned (2026-11-05): an official chapter release replaces it. Unmonitored volumes (or an
            // unmonitored archive edition) are not wanted either; the release maps to the monitored ones it completes.
            var owned = _mediaFileService.GetFilesByAuthor(author.Id)
                .Where(f => f.Quality?.Quality != Quality.CbzFanTranslation)
                .Select(f => f.EditionId)
                .ToHashSet();
            var missing = planned
                .Where(p => p.Book.Monitored && p.Book.EditionOf(mediaType).Monitored)
                .Where(p => !owned.Contains(p.Book.EditionOf(mediaType).Id))
                .ToList();

            _logger.Debug("Chapter release ({0}) completes {1} volume(s) of {2}, {3} of them missing", range, planned.Count, author, missing.Count);

            return missing.Select(p => p.Book).ToList();
        }

        // Loose chapters in a pack (2026-12-08): the release groups put the chapters of the newest, not yet
        // collected volumes beside a pack's volume files and say so in its title ("Series v01-33 + 141-150
        // (2014-2025) (Digital) (group)"). Such a pack is also a release of the missing volumes those chapters
        // complete -- often the only one for months -- so it maps to them too, and the import builds them
        // (CompletedDownloadService). Under the chapter builder's own conditions: a manga series that builds
        // volumes, an official release, a profile that takes CBZ (chapters). And only for numbers no volume of
        // the series can carry: "v01-05,07-09" lists volumes, and reads the same way.
        private List<Book> GetPackChapterBooks(ParsedBookInfo parsedBookInfo, Author author, List<Book> authorBooks, List<Book> packBooks)
        {
            var chapters = parsedBookInfo.PackChapters;

            if (chapters == null ||
                !chapters.IsDigital ||
                chapters.IsScanlation ||
                parsedBookInfo.VolumeEnd >= 9999 ||
                !ChapterVolumePlanner.IsEnabled(author, _configService) ||
                chapters.Start <= ChapterVolumePlanner.HighestVolume(authorBooks) ||
                !(author.QualityProfileFor(MediaTypes.OfQuality(Quality.CbzChapters))?.Allows(Quality.CbzChapters) ?? false))
            {
                return new List<Book>();
            }

            // Past the pack's own range only: a volume inside it is one of the pack's volume files.
            var mapped = packBooks.Select(b => b.Id).ToHashSet();
            var built = GetChapterBooks(chapters, author)
                .Where(b => b.VolumeNumber > parsedBookInfo.VolumeEnd.Value && !mapped.Contains(b.Id))
                .ToList();

            if (built.Any())
            {
                _logger.Debug("Pack for {0} announces {1}: also maps to volume(s) {2}", author, chapters, string.Join(", ", built.Select(b => MangaVolumeParser.Format(b.VolumeNumber))));
            }

            return built;
        }

        // A title read as this series' chapter release: its name, aliases and anchor name stripped, in the
        // series' release language. Null when it is not one.
        public static ChapterRange ChapterRangeOf(string title, Author author)
        {
            var meta = author.Metadata?.Value;
            var otherNames = (meta?.Aliases ?? new List<string>()).Append(meta?.AnchorName);

            return ChapterReleaseParser.ParseTitle(title, author.Name, otherNames, EditionLanguages.ReleaseLanguage(meta));
        }

        // The title is one of the series' names and tags, nothing else ("Series (2026) (Digital) (group)").
        public static bool NamesOnlyTheSeries(string title, Author author)
        {
            var meta = author.Metadata?.Value;

            return ChapterReleaseParser.IsOnlyTheName(title, (meta?.Aliases ?? new List<string>()).Append(meta?.AnchorName).Append(author.Name));
        }

        // Reads a chapter range from the release title against this series' names; on a match the
        // release is graded CBZ (chapters). Same names as the search bridge: name, aliases, anchor.
        private static bool ReadChapterRange(ParsedBookInfo parsedBookInfo, Author author)
        {
            if (parsedBookInfo.ReleaseTitle.IsNullOrWhiteSpace())
            {
                return false;
            }

            var range = ChapterRangeOf(parsedBookInfo.ReleaseTitle, author);

            if (range == null)
            {
                return false;
            }

            parsedBookInfo.ChapterRange = range;
            parsedBookInfo.Quality = new QualityModel(Quality.CbzChapters);

            return true;
        }

        // RSS: a plain chapter release ("Series c001-073 (Digital)") has no "Author - Title" split, so its
        // parsed author name is not the series. A manga series with the feature on whose names read the
        // title as its chapter release is that series.
        private Author GetChapterReleaseAuthor(ParsedBookInfo parsedBookInfo, SearchCriteriaBase searchCriteria)
        {
            if (searchCriteria != null ||
                parsedBookInfo.ReleaseTitle.IsNullOrWhiteSpace() ||
                parsedBookInfo.VolumeNumber.HasValue ||
                parsedBookInfo.VolumeStart.HasValue ||
                !_configService.BuildVolumesFromChapters ||
                !ChapterReleaseParser.HasChapterToken(parsedBookInfo.ReleaseTitle))
            {
                return null;
            }

            var candidates = _authorService.GetReportCandidates(parsedBookInfo.ReleaseTitle) ?? new List<Author>();

            foreach (var candidate in candidates.Where(a => ChapterVolumePlanner.IsEnabled(a, _configService)))
            {
                if (ReadChapterRange(parsedBookInfo, candidate))
                {
                    _logger.Debug("Chapter release '{0}' -> series '{1}', {2}", parsedBookInfo.ReleaseTitle, candidate.Name, parsedBookInfo.ChapterRange);
                    return candidate;
                }
            }

            return null;
        }

        // False = reject the release (a numbered collected edition). Only a non-English series with a parsed
        // release title reads anything; a volume the generic parse already found is kept.
        private bool ReadEditionVolume(ParsedBookInfo parsedBookInfo, Author author)
        {
            var meta = author.Metadata?.Value;

            // Follow-up round (KR/CN consumer): a fallback series reads releases like English (EditionLanguages.ReleaseLanguage).
            var language = EditionLanguages.ReleaseLanguage(meta);

            if (EditionLanguages.IsEnglish(language) || parsedBookInfo.ReleaseTitle.IsNullOrWhiteSpace())
            {
                return true;
            }

            if (!parsedBookInfo.VolumeNumber.HasValue && !parsedBookInfo.VolumeStart.HasValue)
            {
                var editionTitle = EditionVolumeTokens.Rewrite(parsedBookInfo.ReleaseTitle, language, EditionVolumeTokens.SeriesMatcher(meta));
                MangaVolumeParser.ParseVolume(editionTitle, parsedBookInfo);
            }

            if ((parsedBookInfo.VolumeNumber.HasValue || parsedBookInfo.VolumeStart.HasValue) &&
                EditionVolumeTokens.IsCollectedEdition(parsedBookInfo.ReleaseTitle) &&
                !EditionVolumeTokens.IsCollectedSeries(meta))
            {
                _logger.Debug("Manga release '{0}': a numbered collected edition for '{1}', rejecting", parsedBookInfo.ReleaseTitle, author.Name);
                return false;
            }

            return true;
        }

        public RemoteBook Map(ParsedBookInfo parsedBookInfo, int authorId, IEnumerable<int> bookIds)
        {
            return new RemoteBook
            {
                ParsedBookInfo = parsedBookInfo,
                Author = _authorService.GetAuthor(authorId),
                Books = _bookService.GetBooks(bookIds),
                MediaType = ResolveMediaType(parsedBookInfo, null, null)
            };
        }

        private Author GetAuthor(ParsedBookInfo parsedBookInfo, SearchCriteriaBase searchCriteria)
        {
            Author author = null;

            if (searchCriteria != null)
            {
                var authorClean = searchCriteria.Author.CleanName;

                // Manga authority: when the release itself is a volume-tokened manga release, its
                // parsed SERIES is its true identity (releases credit the mangaka — "Gyo Vol.1-2 by
                // Junji Ito" — so we match by series, not the parsed author). This runs BEFORE the
                // AuthorName check because the generic ParseBookTitle mis-splits "Kyoto Wraith - re
                // v01" into AuthorName "Kyoto Wraith", which would otherwise match the searched author.
                if (parsedBookInfo.ReleaseTitle.IsNotNullOrWhiteSpace() &&
                    MangaVolumeParser.TryParseSeries(parsedBookInfo.ReleaseTitle, out var releaseSeries))
                {
                    var seriesClean = releaseSeries.CleanAuthorName();
                    var seriesStripped = MangaVolumeParser.StripParentheticals(releaseSeries).CleanAuthorName();

                    // The release's series — or either half of a "Romaji / English" dual title —
                    // matches the searched series -> attribute it.
                    if (MangaVolumeParser.ExpandDualTitles(releaseSeries).Any(s =>
                            authorClean == s.CleanAuthorName() ||
                            authorClean == MangaVolumeParser.StripParentheticals(s).CleanAuthorName()))
                    {
                        return searchCriteria.Author;
                    }

                    // Rokushin Tensa (2026-10-17): a release series that is one of the searched series' own names
                    // (its aliases: AniList's English title when the stored name is shorter) is that series, however
                    // much longer than the stored name it is.
                    var knownNames = KnownNames(searchCriteria.Author);

                    if (MangaVolumeParser.ExpandDualTitles(releaseSeries).Any(s =>
                            knownNames.Contains(s.CleanAuthorName()) ||
                            knownNames.Contains(MangaVolumeParser.StripParentheticals(s).CleanAuthorName())))
                    {
                        return searchCriteria.Author;
                    }

                    // The release's series EXTENDS the searched author with extra tokens -> it is a
                    // DIFFERENT series (a sequel/spin-off like "Kyoto Wraith:re" parsed as "Kyoto Wraith
                    // - re"). Reject rather than letting the ParseBookTitle mis-parse grab the wrong
                    // series. Abbreviated names (series SHORTER than the author) fall through unchanged.
                    if (seriesClean.StartsWith(authorClean) || seriesStripped.StartsWith(authorClean))
                    {
                        _logger.Debug("Manga release '{0}': series '{1}' extends searched author '{2}', rejecting (different series)",
                            parsedBookInfo.ReleaseTitle,
                            releaseSeries,
                            searchCriteria.Author.Name);
                        return null;
                    }
                }

                // Also the searched entry's own name, not only its stored CleanName: a light novel's
                // carries "~ln", so the stored form never matched one, and a release the search-criteria
                // bridge had already attributed by name fell through to FindByName (beta polish
                // 2026-09-28). The stored-form match stays, so nothing that matched before stops matching.
                // authorClean above stays the stored form on purpose: switching it would turn on the
                // "extends the searched series" rejection for light novels.
                var parsedAuthorClean = parsedBookInfo.AuthorName.CleanAuthorName();
                var searchedName = searchCriteria.Author.Metadata?.Value?.Name;

                if (authorClean == parsedAuthorClean ||
                    (parsedAuthorClean.IsNotNullOrWhiteSpace() && searchedName.IsNotNullOrWhiteSpace() && searchedName.CleanAuthorName() == parsedAuthorClean))
                {
                    return searchCriteria.Author;
                }
            }

            // Search spellings (2026-12-04): RSS (no search criteria) has no searched series, and the generic regexes
            // split "Wedlock Toxin v01-11 (2024-2026) ..." at the first hyphen into "Wedlock Toxin v01". So first try
            // the series name the manga parser reads from the title, against entry names and aliases, exactly. A
            // search keeps its own path above, unchanged.
            var readAuthor = searchCriteria == null ? FindAuthorBySeriesReading(parsedBookInfo) : null;

            if (readAuthor != null)
            {
                return readAuthor;
            }

            // Light novels (2026-09, final review I4): the manga and the light novel of one name are
            // different entries (CleanName "<clean>" / "<clean>~ln"), so a name lookup is per library.
            // A release whose class is already known to be ebook / audio -- its parsed quality, or
            // light-novel / audiobook wording in the title -- belongs to the light-novel entry, so
            // that is tried first. Anything else (every archive release, and the tokenless titles the
            // manga default grades CBZ) tries the manga entry first, the lookup it always was, and
            // falls back to the light-novel entry only on a miss -- so a tokenless title still
            // resolves to the manga twin when both exist. The inexact fallback is unchanged.
            var libraries = LooksLikeLightNovelRelease(parsedBookInfo)
                ? new[] { LibraryType.LightNovel, LibraryType.Manga }
                : new[] { LibraryType.Manga, LibraryType.LightNovel };

            author = libraries.Select(library => _authorService.FindByName(parsedBookInfo.AuthorName, library)).FirstOrDefault(a => a != null);

            if (author == null)
            {
                _logger.Debug("Trying inexact author match for {0}", parsedBookInfo.AuthorName);
                author = _authorService.FindByNameInexact(parsedBookInfo.AuthorName);
            }

            if (author == null)
            {
                _logger.Debug("No matching author {0}", parsedBookInfo.AuthorName);
                return null;
            }

            return author;
        }

        // Search spellings (2026-12-04): an entry whose stored CleanName, or one of whose aliases, equals the clean key of
        // the series read from the title (or of that reading minus its parenthetical). Per library, in the lookup's own
        // order, and only when exactly one entry matches. An alias equal to the ENTRY's name minus its parenthetical is
        // skipped (stored aliases from before the base-name fix); the entry's stripped name itself is never compared, so
        // "Re:Dawn v05" does not land on "Re:Dawn (Short story collections)". GetAllAuthors is the 30-second cached list.
        private Author FindAuthorBySeriesReading(ParsedBookInfo parsedBookInfo)
        {
            if (parsedBookInfo.ReleaseTitle.IsNullOrWhiteSpace() ||
                !MangaVolumeParser.TryParseSeries(parsedBookInfo.ReleaseTitle, out var reading))
            {
                return null;
            }

            // Search spellings final fix (2026-12-04): the reading minus its parentheticals is a key only when each one
            // removed is a year or a format word -- "(3-in-1 Edition)" names an omnibus line, not the main one.
            var strippable = ReadingParenthetical.Matches(reading).All(m => YearOrFormatWord.IsMatch(m.Groups[1].Value));
            var keys = new[] { reading.CleanAuthorName(), strippable ? MangaVolumeParser.StripParentheticals(reading).CleanAuthorName() : null }
                .Where(k => k.IsNotNullOrWhiteSpace())
                .Distinct()
                .ToList();

            if (keys.Count == 0)
            {
                return null;
            }

            var authors = _authorService.GetAllAuthors() ?? new List<Author>();
            var libraries = LooksLikeLightNovelRelease(parsedBookInfo)
                ? new[] { LibraryType.LightNovel, LibraryType.Manga }
                : new[] { LibraryType.Manga, LibraryType.LightNovel };

            foreach (var library in libraries)
            {
                var suffix = LibraryTypes.Suffix(library);
                var matches = authors.Where(a => a.CleanName != null &&
                                                 a.CleanName.EndsWith(LibraryTypes.LightNovelSuffix, StringComparison.Ordinal) == (library == LibraryType.LightNovel) &&
                                                 (keys.Any(k => a.CleanName == k + suffix) || AliasMatches(a, keys)))
                                     .Take(2)
                                     .ToList();

                if (matches.Count == 1)
                {
                    return matches[0];
                }

                if (matches.Count > 1)
                {
                    return null;
                }
            }

            return null;
        }

        private static readonly Regex ReadingParenthetical = new Regex(@"\(([^)]*)\)", RegexOptions.Compiled);
        private static readonly Regex YearOrFormatWord = new Regex(@"^\s*(?:\d{4}|light novel|novel|manga|digital|comics?)\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static bool AliasMatches(Author author, List<string> keys)
        {
            var meta = author.Metadata?.Value;

            if (meta?.Aliases == null)
            {
                return false;
            }

            // An alias that adds no word to the entry's name (its base name, a prefix) is a shorter series' name.
            // Search spellings final fix (2026-12-04): the cheap key compare runs first; the name checks only on a hit.
            return meta.Aliases.Any(alias =>
            {
                var aliasKey = alias.IsNotNullOrWhiteSpace() ? alias.CleanAuthorName() : null;

                if (aliasKey.IsNullOrWhiteSpace() || !keys.Contains(aliasKey))
                {
                    return false;
                }

                // "Series (Spin-Off)": the spin-off's name is this entry's own, though it adds no word (2026-12-29).
                return meta.Name.IsNullOrWhiteSpace() ||
                       aliasKey == SpinOffName.Of(meta.Name)?.CleanAuthorName() ||
                       (aliasKey != MangaVolumeParser.StripParentheticals(meta.Name).CleanAuthorName() &&
                        !AuthorSearchCriteria.AddsNoWordsTo(alias, meta.Name));
            });
        }

        private static HashSet<string> KnownNames(Author author)
        {
            var meta = author?.Metadata?.Value;

            if (meta == null)
            {
                return new HashSet<string>();
            }

            return new[] { meta.Name, meta.AnchorName }
                .Concat(meta.Aliases ?? new List<string>())
                .Where(n => n.IsNotNullOrWhiteSpace())
                .Select(n => n.CleanAuthorName())
                .Where(n => n.IsNotNullOrWhiteSpace())
                .ToHashSet();
        }

        // Whether the release's class is already known to be ebook / audio: the parsed quality says
        // so, or the title carries light-novel / audiobook wording (a tokenless LN title grades CBZ
        // by the manga default until RegradeForLibrary sees its author).
        private static bool LooksLikeLightNovelRelease(ParsedBookInfo parsedBookInfo)
        {
            return MediaTypes.OfQuality(parsedBookInfo.Quality?.Quality) != MediaType.Archive ||
                   QualityParser.LooksLikeEbook(parsedBookInfo.ReleaseTitle) ||
                   QualityParser.LooksLikeAudiobook(parsedBookInfo.ReleaseTitle);
        }

        public ParsedBookInfo ParseBookTitleFuzzy(string title)
        {
            var bestScore = 0.0;

            Author bestAuthor = null;
            Book bestBook = null;

            var possibleAuthors = _authorService.GetReportCandidates(title);

            foreach (var author in possibleAuthors)
            {
                _logger.Trace($"Trying possible author {author}");

                var authorMatch = title.FuzzyMatch(author.Metadata.Value.Name, 0.5);
                var possibleBooks = _bookService.GetCandidates(author.AuthorMetadataId, title);

                foreach (var book in possibleBooks)
                {
                    var bookMatch = title.FuzzyMatch(book.Title, 0.5);
                    var score = (authorMatch.Item3 + bookMatch.Item3) / 2;

                    _logger.Trace($"Book {book} has score {score}");

                    // bestScore must actually track the winner (it previously never updated,
                    // so the LAST nonzero candidate won, not the best), the book term itself
                    // must have matched, and a floor keeps author-only half-matches from
                    // adopting RSS releases into the wrong series.
                    if (bookMatch.Item3 > 0 && score >= 0.6 && score > bestScore)
                    {
                        bestScore = score;
                        bestAuthor = author;
                        bestBook = book;
                    }
                }

                var possibleEditions = _editionService.GetCandidates(author.AuthorMetadataId, title);
                foreach (var edition in possibleEditions)
                {
                    var editionMatch = title.FuzzyMatch(edition.Title, 0.5);
                    var score = (authorMatch.Item3 + editionMatch.Item3) / 2;

                    _logger.Trace($"Edition {edition} has score {score}");

                    if (editionMatch.Item3 > 0 && score >= 0.6 && score > bestScore)
                    {
                        bestScore = score;
                        bestAuthor = author;
                        bestBook = edition.Book.Value;
                    }
                }
            }

            _logger.Trace($"Best match: {bestAuthor} {bestBook}");

            if (bestAuthor != null)
            {
                return Parser.ParseBookTitleWithSearchCriteria(title, bestAuthor, new List<Book> { bestBook });
            }

            return null;
        }

        public RemoteBook MapPlainTitle(string title)
        {
            if (title.IsNullOrWhiteSpace())
            {
                return null;
            }

            var releaseTitle = Parser.RemoveFileExtension(title);
            var info = new ParsedBookInfo { ReleaseTitle = releaseTitle, Quality = QualityParser.ParseQuality(title) };
            MangaVolumeParser.ParseVolume(releaseTitle, info);

            if (!info.VolumeNumber.HasValue && !info.VolumeStart.HasValue)
            {
                return null;
            }

            // An exact name only: with no search behind it, a near match would file the download under another series.
            var author = FindAuthorBySeriesReading(info);

            if (author == null ||
                (NamesCollectedBook(releaseTitle) && !NamesCollectedBook(author.Name)) ||
                (author.Library == LibraryType.LightNovel && QualityParser.LooksLikeManga(title)) ||
                SaysMoreAfterTheVolume(releaseTitle, info))
            {
                return null;
            }

            info.AuthorName = author.Name;
            info.BookTitle = author.Name;

            RegradeForLibrary(info, title, author, null, null);

            // No format in the name at all: the light novel's text edition, as a search would grade it.
            if (author.Library == LibraryType.LightNovel && info.Quality.Quality == Quality.Unknown)
            {
                info.Quality.Quality = Quality.EPUB;
            }

            return new RemoteBook
            {
                ParsedBookInfo = info,
                Author = author,
                Books = VolumesOf(info, author),
                MediaType = ResolveMediaType(info, author, null, title)
            };
        }

        public RemoteBook MapToTwin(RemoteBook remoteBook, MediaType payloadType)
        {
            var author = remoteBook?.Author;

            if (author == null || remoteBook.ParsedBookInfo == null || author.Name.IsNullOrWhiteSpace())
            {
                return null;
            }

            var library = payloadType == MediaType.Archive ? LibraryType.Manga : LibraryType.LightNovel;
            var title = remoteBook.ParsedBookInfo.ReleaseTitle;

            // A title that says which of the two it is stays where it is.
            if (library == LibraryType.Manga ? QualityParser.LooksLikeEbook(title) || QualityParser.LooksLikeAudiobook(title) : QualityParser.LooksLikeManga(title))
            {
                return null;
            }

            var twin = author.Library == library ? null : _authorService.FindByName(author.Name, library);

            if (twin == null || twin.Library != library)
            {
                return null;
            }

            var parsed = remoteBook.ParsedBookInfo;
            var info = new ParsedBookInfo
            {
                ReleaseTitle = parsed.ReleaseTitle,
                AuthorName = twin.Name,
                BookTitle = twin.Name,
                VolumeNumber = parsed.VolumeNumber,
                VolumeStart = parsed.VolumeStart,
                VolumeEnd = parsed.VolumeEnd,
                ReleaseGroup = parsed.ReleaseGroup,
                Quality = MediaTypes.OfQuality(parsed.Quality?.Quality) == payloadType
                    ? parsed.Quality
                    : new QualityModel(payloadType == MediaType.Audio ? Quality.UnknownAudio : payloadType == MediaType.Ebook ? Quality.EPUB : Quality.CBZ)
            };
            var books = VolumesOf(info, twin);

            return books.Empty() ? null : new RemoteBook { ParsedBookInfo = info, Author = twin, Books = books, MediaType = payloadType };
        }

        // The volumes a title numbers. Never GetBooks' lookup by title, which could answer with some other volume.
        private List<Book> VolumesOf(ParsedBookInfo info, Author author)
        {
            if (info.VolumeStart.HasValue && info.VolumeEnd.HasValue)
            {
                return GetBooks(info, author);
            }

            return _bookService.GetBooksByAuthor(author.Id)
                .Where(b => info.VolumeNumber.HasValue && Math.Abs(b.VolumeNumber - info.VolumeNumber.Value) < 0.001)
                .ToList();
        }

        private static readonly Regex VolumeToken = new Regex(@"(?:\bv(?:ol(?:ume)?s?)?|\bbooks?)[ .]*\d+(?:\.\d+)?|第\s*\d+(?:\.\d+)?\s*巻", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // A chapter, a part of the volume, or a further volume ("Vol. 1 + 2", "Vol. 1, Vol. 2"). Not the tags "(c2c)", a
        // cover-to-cover scan, and "(v2)", a second version of the file.
        private static readonly Regex MoreThanTheVolume = new Regex(@"\bc(?:h(?:ap(?:ter)?s?)?)?[ .]*\d+\b|第\s*\d+\s*[話巻]|\bpart[ .]*(?:\d|[ivx]+\b|one\b|two\b|three\b)|(?<!\()\bv(?:ol(?:ume)?s?)?[ .]*\d|\bbooks?[ .]*\d|^\s*(?:\+|&|,|and\b)\s*\d", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // Whether what follows a single volume's number says the download is not simply that volume.
        private static bool SaysMoreAfterTheVolume(string title, ParsedBookInfo info)
        {
            if (info.VolumeStart.HasValue)
            {
                return false;
            }

            var spaced = Regex.Replace(title.Replace('_', ' '), @"(?<!\d)\.|\.(?!\d)", " ");
            var volume = VolumeToken.Match(spaced);

            return volume.Success && MoreThanTheVolume.IsMatch(spaced.Substring(volume.Index + volume.Length));
        }

        private static readonly Regex CollectedBook = new Regex(@"\bomnibus\b|\bdeluxe\b|\bbox(?:ed)?[ ._-]*set\b|\b\d[ ._-]*in[ ._-]*(?:1|one)\b|\bcollector'?s\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static bool NamesCollectedBook(string title)
        {
            return title != null && (CollectedBook.IsMatch(title) || EditionVolumeTokens.IsCollectedEdition(title));
        }

        public Book GetLocalBook(string filename, Author author)
        {
            if (Path.HasExtension(filename))
            {
                filename = Path.GetDirectoryName(filename);
            }

            var tracksInBook = _mediaFileService.GetFilesByAuthor(author.Id)
                .FindAll(s => Path.GetDirectoryName(s.Path) == filename)
                .DistinctBy(s => s.EditionId)
                .ToList();

            return tracksInBook.Count == 1 ? _bookService.GetBook(tracksInBook.First().EditionId) : null;
        }
    }
}
