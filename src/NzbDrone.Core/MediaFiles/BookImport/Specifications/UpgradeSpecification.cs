using System;
using System.Linq;
using NLog;
using NzbDrone.Common;
using NzbDrone.Core.Books;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.CustomFormats;
using NzbDrone.Core.DecisionEngine;
using NzbDrone.Core.DecisionEngine.Specifications;
using NzbDrone.Core.Download;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Profiles.Qualities;
using NzbDrone.Core.Qualities;

namespace NzbDrone.Core.MediaFiles.BookImport.Specifications
{
    public class UpgradeSpecification : IImportDecisionEngineSpecification<LocalBook>
    {
        private readonly IConfigService _configService;
        private readonly ICustomFormatCalculationService _customFormatCalculationService;
        private readonly UpgradableSpecification _upgradableSpecification;
        private readonly Logger _logger;

        public UpgradeSpecification(IConfigService configService,
                                    ICustomFormatCalculationService customFormatCalculationService,
                                    UpgradableSpecification upgradableSpecification,
                                    Logger logger)
        {
            _configService = configService;
            _customFormatCalculationService = customFormatCalculationService;
            _upgradableSpecification = upgradableSpecification;
            _logger = logger;
        }

        public const string FanNeverReplaces = "A fan translation never replaces an existing file";

        public const string PackSiblingKeptPrefix = "Pack sibling kept";

        // Matches this spec's pack rejection as rendered into ImportResult.Errors: CompletedDownloadService
        // counts such a file as delivered, not failed (the template below starts with the prefix).
        public static bool IsPackSiblingKeptRejection(string message)
        {
            return message != null && message.StartsWith(PackSiblingKeptPrefix, StringComparison.OrdinalIgnoreCase);
        }

        public Decision IsSatisfiedBy(LocalBook item, DownloadClientItem downloadClientItem)
        {
            // Light novels (2026-09): compare with the files of the edition this file is imported
            // to, in the profile of that edition's media type -- the EPUB and the audiobook of a
            // volume are judged apart (contract: edition.BookFiles, never book.BookFiles). A manga
            // volume's one edition holds every file of the volume, so nothing changes for manga.
            var files = item.Edition?.BookFiles?.Value;
            if (files == null || !files.Any())
            {
                // No existing books, skip.  This guards against new authors not having a QualityProfile.
                return Decision.Accept();
            }

            // Fan translations (2026-11-05): a fan copy never replaces a file. The file already tracked at
            // this very path is no other file (a rescan after ComicInfo was written into it).
            if (item.Quality?.Quality == Quality.CbzFanTranslation &&
                files.Any(f => f.Path == null || item.Path == null || !PathEqualityComparer.Instance.Equals(f.Path, item.Path)))
            {
                return Decision.Reject(FanNeverReplaces);
            }

            var downloadPropersAndRepacks = _configService.DownloadPropersAndRepacks;
            var qualityProfile = item.Author.QualityProfileFor(item.Edition.MediaType);
            var qualityComparer = new QualityModelComparer(qualityProfile);

            foreach (var bookFile in files)
            {
                if (UpgradableSpecification.ReplacesStandIn(bookFile.Quality, item.Quality))
                {
                    continue;
                }

                // A pack that fills a missing volume (2026-11-30, PackFillRule): a sibling the library already
                // holds is kept unless the profile calls the pack's file a real upgrade (quality, revision,
                // custom-format score, upgrades allowed) -- the pack was grabbed for the volume it fills. A
                // single-volume download of equal quality still replaces the file, as it always has.
                if (item.FromPack && !IsRealUpgrade(qualityProfile, bookFile, item))
                {
                    _logger.Debug("Pack sibling kept, the library already holds {0} at {1}. Skipping {2}", item.Edition, bookFile.Quality.Quality.Name, item.Path);
                    return Decision.Reject("Pack sibling kept: the {0} file already on disk is as good", bookFile.Quality.Quality.Name);
                }

                var qualityCompare = qualityComparer.Compare(item.Quality.Quality, bookFile.Quality.Quality);

                if (qualityCompare < 0)
                {
                    _logger.Debug("This file isn't a quality upgrade for all books. Skipping {0}", item.Path);
                    return Decision.Reject("Not an upgrade for existing book file(s)");
                }

                if (qualityCompare == 0 && downloadPropersAndRepacks != ProperDownloadTypes.DoNotPrefer &&
                    item.Quality.Revision.CompareTo(bookFile.Quality.Revision) < 0)
                {
                    _logger.Debug("This file isn't a quality upgrade for all books. Skipping {0}", item.Path);
                    return Decision.Reject("Not an upgrade for existing book file(s)");
                }

                // Audiobooks (2026-12-29): the same quality at a lower bitrate is a worse copy, unless it is a
                // proper. An unknown bitrate (0) says nothing, and a book in parts is never judged part by part.
                var bitrate = item.FileTrackInfo?.MediaInfo?.AudioBitrate ?? 0;
                var existingBitrate = bookFile.MediaInfo?.AudioBitrate ?? 0;

                if (item.Edition.MediaType == MediaType.Audio && files.Count == 1 && item.PartCount <= 1 && qualityCompare == 0 &&
                    item.Quality.Revision.CompareTo(bookFile.Quality.Revision) <= 0 &&
                    bitrate > 0 && bitrate < existingBitrate)
                {
                    _logger.Debug("The audiobook on disk has the higher bitrate. Skipping {0}", item.Path);
                    return Decision.Reject("The audiobook already on disk has a higher bitrate: {0} kbps against {1} kbps", existingBitrate, bitrate);
                }
            }

            return Decision.Accept();
        }

        // The profile's own word on a pack sibling: a better quality, revision or custom-format score, and
        // upgrades allowed at all (UpgradableSpecification, the release-side rules).
        private bool IsRealUpgrade(QualityProfile qualityProfile, BookFile bookFile, LocalBook item)
        {
            var fileFormats = _customFormatCalculationService.ParseCustomFormat(bookFile);
            var itemFormats = _customFormatCalculationService.ParseCustomFormat(item);

            return _upgradableSpecification.IsUpgradable(qualityProfile, bookFile.Quality, fileFormats, item.Quality, itemFormats) &&
                   _upgradableSpecification.IsUpgradeAllowed(qualityProfile, bookFile.Quality, fileFormats, item.Quality, itemFormats);
        }
    }
}
