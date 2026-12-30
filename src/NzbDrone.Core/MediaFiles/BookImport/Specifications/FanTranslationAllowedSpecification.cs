using NLog;
using NzbDrone.Core.Books;
using NzbDrone.Core.DecisionEngine;
using NzbDrone.Core.Download;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Qualities;

namespace NzbDrone.Core.MediaFiles.BookImport.Specifications
{
    // An unlabelled fan translation (2026-12-29) is only known by the pages inside it, so the profile's word on
    // CBZ (fan translation) has to hold on the downloaded file too. A download of nothing but such files is
    // failed as a whole (CompletedDownloadService); this turns away the one inside a mixed pack.
    public class FanTranslationAllowedSpecification : IImportDecisionEngineSpecification<LocalBook>
    {
        public const string NotAllowed = "The files inside are a fan translation, which the quality profile does not allow";

        private readonly Logger _logger;

        public FanTranslationAllowedSpecification(Logger logger)
        {
            _logger = logger;
        }

        // A fan copy turned away at import, by this rule or because the volume has a file (UpgradeSpecification).
        public static bool IsFanRejection(string message)
        {
            return message == NotAllowed || message == UpgradeSpecification.FanNeverReplaces;
        }

        public Decision IsSatisfiedBy(LocalBook item, DownloadClientItem downloadClientItem)
        {
            // No download: a file already in the library, or put there by hand.
            if (downloadClientItem == null || item.ExistingFile)
            {
                return Decision.Accept();
            }

            var profile = item.Author?.QualityProfileFor(MediaType.Archive);

            if (profile != null && !profile.Allows(Quality.CbzFanTranslation) && FanTranslationPages.IsFanTranslation(item.Path))
            {
                _logger.Debug("'{0}' is a fan translation, which the profile does not allow", item.Path);
                return Decision.Reject(NotAllowed);
            }

            return Decision.Accept();
        }
    }
}
