using NLog;
using NzbDrone.Common.Disk;
using NzbDrone.Common.Extensions;
using NzbDrone.Core.Books;
using NzbDrone.Core.DecisionEngine.Specifications;
using NzbDrone.Core.MediaFiles;
using NzbDrone.Core.MetadataSource.Gcd;
using NzbDrone.Core.Parser;

namespace NzbDrone.Core.Extras.Metadata.ComicInfo
{
    public interface IComicInfoWriter
    {
        ComicInfoEmbedStatus WriteForFile(Author author, Book book, BookFile file);
    }

    // Orchestrates the read -> merge -> embed flow for one volume: maps Mangarr's owned metadata to
    // ComicInfo fields, preserves whatever another tool already wrote, and keeps the tracked file
    // size in sync after the archive is rewritten so a later scan doesn't see a phantom change.
    public class ComicInfoWriter : IComicInfoWriter
    {
        private readonly IComicInfoEmbedder _embedder;
        private readonly IEditionService _editionService;
        private readonly IMediaFileService _mediaFileService;
        private readonly IDiskProvider _diskProvider;
        private readonly IGcdMetadataService _catalogue;
        private readonly Logger _logger;

        public ComicInfoWriter(IComicInfoEmbedder embedder,
                               IEditionService editionService,
                               IMediaFileService mediaFileService,
                               IDiskProvider diskProvider,
                               IGcdMetadataService catalogue,
                               Logger logger)
        {
            _catalogue = catalogue;
            _embedder = embedder;
            _editionService = editionService;
            _mediaFileService = mediaFileService;
            _diskProvider = diskProvider;
            _logger = logger;
        }

        public ComicInfoEmbedStatus WriteForFile(Author author, Book book, BookFile file)
        {
            if (file == null || book == null || author == null || file.Path.IsNullOrWhiteSpace())
            {
                return ComicInfoEmbedStatus.Skipped;
            }

            if (!_embedder.CanEmbed(file.Path))
            {
                return ComicInfoEmbedStatus.Skipped;
            }

            var edition = file.EditionId > 0 ? _editionService.GetEdition(file.EditionId) : null;
            var fields = BuildFields(author, book, edition, file);

            var existing = _embedder.ReadExisting(file.Path);
            if (!ComicInfoBuilder.WouldChange(existing, fields))
            {
                return ComicInfoEmbedStatus.Unchanged;
            }

            var merged = ComicInfoBuilder.Merge(existing, fields);
            var result = _embedder.Embed(file.Path, merged);

            if (result.Status == ComicInfoEmbedStatus.Written)
            {
                // The archive was rebuilt, so its size moved; keep the DB record honest so the
                // "same filesize" import guard and upgrade checks stay accurate.
                var newSize = _diskProvider.GetFileSize(file.Path);
                if (newSize > 0 && newSize != file.Size)
                {
                    file.Size = newSize;
                    _mediaFileService.Update(file);
                }
            }

            return result.Status;
        }

        // A volume built from chapters (or a fan translation, 2026-11-05) has no printed page count: its
        // pages are the images in the archive.
        private static int? BuiltPageCount(BookFile file)
        {
            if (!UpgradableSpecification.IsStandIn(file.Quality))
            {
                return null;
            }

            return ArchivePages.Count(file.Path);
        }

        // Volume titles (2026-11-07): a volume with a title of its own is titled the way its page is
        // ("<series>: <title> (Vol. N)", LightNovelTitles.DisplayOf); one without keeps the edition's
        // or the book's title, as before, so no archive is rewritten for the change alone.
        private static string TitleOf(Author author, Book book, Edition edition)
        {
            var display = LightNovelTitles.DisplayOf(author, book);

            if (display.IsNotNullOrWhiteSpace())
            {
                return display;
            }

            return edition?.Title.IsNotNullOrWhiteSpace() == true ? edition.Title : book.Title;
        }

        private ComicInfoFields BuildFields(Author author, Book book, Edition edition, BookFile file)
        {
            var meta = author.Metadata?.Value;

            // What the series is, by the catalogue line it is bound to (manhwa -> KR, manhua -> CN; a
            // manga, an unbound series or a line the catalogue no longer has -> null).
            var origin = meta?.TomeLineId.IsNotNullOrWhiteSpace() == true
                ? Origin.OfMedium(_catalogue.FindSeriesByTomeId(meta.TomeLineId)?.Medium)
                : null;
            var release = edition?.ReleaseDate ?? book.ReleaseDate;

            return new ComicInfoFields
            {
                Series = meta?.Name,
                Title = TitleOf(author, book, edition),
                Number = MangaVolumeParser.Format(book.VolumeNumber),
                Summary = edition?.Overview,
                Year = release?.Year,
                Month = release?.Month,
                Day = release?.Day,
                PageCount = BuiltPageCount(file) ?? edition?.PageCount ?? 0,
                Publisher = edition?.Publisher,
                LanguageIso = "en",

                // Manga read right-to-left; set as the default so readers navigate correctly. Only
                // applied when the file has no reading-direction yet (see ComicInfoBuilder).
                // Reading direction by origin (2026-12-21): a Korean comic reads left to right, and
                // a right-to-left mark already on one is corrected. A Chinese comic can be either
                // (mainland left; Taiwan and Hong Kong often right), so it gets no mark from here and
                // keeps the one it has.
                Manga = origin == Origin.Korea ? ComicInfoBuilder.LeftToRight : origin == null ? ComicInfoBuilder.RightToLeft : null,
                ReplaceRightToLeft = origin == Origin.Korea,

                // A total volume count is only meaningful once the series has finished; on an
                // ongoing series it would falsely cap the series in the reader.
                Count = meta != null && meta.Status == AuthorStatusType.Ended && meta.TotalVolumes > 0
                    ? meta.TotalVolumes
                    : (int?)null
            };
        }
    }
}
