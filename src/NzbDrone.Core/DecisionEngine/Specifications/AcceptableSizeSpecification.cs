using System;
using NLog;
using NzbDrone.Common.Extensions;
using NzbDrone.Common.Localization;
using NzbDrone.Core.Books;
using NzbDrone.Core.IndexerSearch.Definitions;
using NzbDrone.Core.Parser;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Qualities;

namespace NzbDrone.Core.DecisionEngine.Specifications
{
    public class AcceptableSizeSpecification : IDecisionEngineSpecification
    {
        // An ebook group's square-bracketed tag on a pack of unstated format: light-novel packs run 8 to
        // 17 MB a volume, manga packs from about 70 MB. Three times the minimum, but a raised minimum
        // never lifts it past 30 MB, or real manga packs with the tag would be refused.
        private const int EbookGroupFactor = 3;
        private const int EbookGroupCapMegabytes = 30;

        private readonly IQualityDefinitionService _qualityDefinitionService;
        private readonly Logger _logger;

        public AcceptableSizeSpecification(IQualityDefinitionService qualityDefinitionService, Logger logger)
        {
            _qualityDefinitionService = qualityDefinitionService;
            _logger = logger;
        }

        public SpecificationPriority Priority => SpecificationPriority.Default;
        public RejectionType Type => RejectionType.Permanent;

        public Decision IsSatisfiedBy(RemoteBook subject, SearchCriteriaBase searchCriteria)
        {
            // The size floor (2026-11-14): the quality definition's MinSize / MaxSize (MB, the Quality
            // Definitions sliders) were inert since the fork -- Readarr left this rule stubbed. A 5 MB
            // "volume" post with nothing but an .nfo in it was grabbed, sat in the queue as import
            // pending and blocked the real copy. Unknown size is still accepted; 0 means no limit.
            var size = subject.Release.Size;

            if (size == 0)
            {
                _logger.Debug("Release has unknown size, skipping size check");
                return Decision.Accept();
            }

            var quality = subject.ParsedBookInfo.Quality.Quality;
            var qualityDefinition = _qualityDefinitionService.Get(quality);

            if (qualityDefinition.MinSize.HasValue && qualityDefinition.MinSize.Value > 0)
            {
                var minSize = qualityDefinition.MinSize.Value.Megabytes();

                if (size < minSize)
                {
                    var reason = new ServerText("{0} is smaller than the minimum for {1} ({2}) (Settings->Quality)", size.SizeSuffix(), quality.Name, minSize.SizeSuffix());
                    _logger.Debug(reason.English);
                    return Decision.Reject(reason);
                }

                // Light-novel packs (2026-12-25): "Series v01-17 [Publisher] [Stick]" states no format, so
                // it grades CBZ by default, and seventeen ebooks together pass a floor meant for one volume.
                // The grab then failed after the download. Measured per volume, it is refused up front.
                var volumes = UnstatedFormatPackVolumes(subject);

                if (volumes > 1)
                {
                    var perVolume = size / volumes;
                    var minPerVolume = QualityParser.HasEbookGroupTag(subject.Release.Title)
                        ? Math.Max(minSize, Math.Min(minSize * EbookGroupFactor, EbookGroupCapMegabytes.Megabytes()))
                        : minSize;

                    if (perVolume < minPerVolume)
                    {
                        var reason = new ServerText("Pack states no format and averages {0} per volume, under {1}: probably a light novel, not {2}", perVolume.SizeSuffix(), minPerVolume.SizeSuffix(), quality.Name);
                        _logger.Debug(reason.English);
                        return Decision.Reject(reason);
                    }
                }
            }

            if (qualityDefinition.MaxSize.HasValue && qualityDefinition.MaxSize.Value > 0)
            {
                var maxSize = qualityDefinition.MaxSize.Value.Megabytes();

                if (size > maxSize)
                {
                    var reason = new ServerText("{0} is larger than the maximum for {1} ({2}) (Settings->Quality)", size.SizeSuffix(), quality.Name, maxSize.SizeSuffix());
                    _logger.Debug(reason.English);
                    return Decision.Reject(reason);
                }
            }

            _logger.Debug("Item: {0}, meets size constraints", subject);
            return Decision.Accept();
        }

        // How many volumes a pack's title claims, when only the volume-token default graded it an archive;
        // 0 for anything else: a single volume, an open-ended range, a stated format or manga wording.
        private static int UnstatedFormatPackVolumes(RemoteBook subject)
        {
            var parsed = subject.ParsedBookInfo;
            var title = subject.Release.Title;

            if (parsed.VolumeStart == null || parsed.VolumeEnd == null || parsed.VolumeEnd.Value >= 9999 ||
                MediaTypes.OfQuality(parsed.Quality.Quality) != MediaType.Archive ||
                QualityParser.HasExplicitArchiveToken(title) ||
                QualityParser.LooksLikeManga(title) ||
                QualityParser.LooksLikeDigitalManga(title))
            {
                return 0;
            }

            return (int)(Math.Floor(parsed.VolumeEnd.Value) - Math.Ceiling(parsed.VolumeStart.Value)) + 1;
        }
    }
}
