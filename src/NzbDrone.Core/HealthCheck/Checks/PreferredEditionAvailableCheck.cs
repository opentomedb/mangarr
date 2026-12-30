using System;
using System.Collections.Generic;
using System.Linq;
using NzbDrone.Common.Extensions;
using NzbDrone.Core.Books;
using NzbDrone.Core.Books.Events;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.Configuration.Events;
using NzbDrone.Core.Localization;
using NzbDrone.Core.MetadataSource.Gcd;
using NzbDrone.Core.MetadataSource.Manga;

namespace NzbDrone.Core.HealthCheck.Checks
{
    // A series added in another language because none of the user's had volumes (EditionFallback) stays on that
    // edition for good: a refresh never changes a bound line. This names the ones the catalogue has since gained
    // volumes for in a preferred language, so the user can change the edition (2026-12-29).
    // A change of edition or a removal clears it at once; new ones are found by the scheduled run.
    [CheckOn(typeof(AuthorRefreshCompleteEvent), CheckOnCondition.FailedOnly)]
    [CheckOn(typeof(AuthorDeletedEvent), CheckOnCondition.FailedOnly)]
    [CheckOn(typeof(ConfigSavedEvent))]
    public class PreferredEditionAvailableCheck : HealthCheckBase, IDismissableHealthCheck
    {
        private readonly IAuthorService _authorService;
        private readonly IGcdMetadataService _gcdMetadataService;
        private readonly IEditionResolver _editionResolver;
        private readonly IConfigService _configService;

        public PreferredEditionAvailableCheck(IAuthorService authorService,
                                              IGcdMetadataService gcdMetadataService,
                                              IEditionResolver editionResolver,
                                              IConfigService configService,
                                              ILocalizationService localizationService)
            : base(localizationService)
        {
            _authorService = authorService;
            _gcdMetadataService = gcdMetadataService;
            _editionResolver = editionResolver;
            _configService = configService;
        }

        public override HealthCheck Check()
        {
            var names = Available().Select(a => a.Name).OrderBy(n => n).ToList();

            if (names.Empty())
            {
                return new HealthCheck(GetType());
            }

            return new HealthCheck(GetType(),
                                   HealthCheckResult.Notice,
                                   string.Format(_localizationService.GetLocalizedString("PreferredEditionAvailableCheckMessage"), string.Join(" | ", names)),
                                   "#preferred-edition-available");
        }

        // By catalogue line, for the series named now: one that gains an edition later is still announced.
        public void Dismiss()
        {
            _configService.DismissedEditionNotices = string.Join(",", Dismissed().Concat(Available().Select(a => a.Metadata.Value.TomeLineId)).Distinct());
        }

        private List<string> Dismissed()
        {
            return (_configService.DismissedEditionNotices ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries).ToList();
        }

        private List<Author> Available()
        {
            var languages = EditionLanguages.ParseChain(_configService.PreferredEditionLanguages);
            var dismissed = Dismissed();

            return _authorService.GetAllAuthors()
                .Where(a => a.Metadata?.Value?.EditionFallback == true && a.Metadata.Value.TomeLineId.IsNotNullOrWhiteSpace())
                .Where(a => !dismissed.Contains(a.Metadata.Value.TomeLineId))
                .Where(a => HasEditionIn(a.Metadata.Value, languages))
                .ToList();
        }

        private bool HasEditionIn(AuthorMetadata metadata, IReadOnlyList<string> languages)
        {
            var line = _gcdMetadataService.FindSeriesByTomeId(metadata.TomeLineId);

            return line != null &&
                   languages.Where(l => l != line.Language).Any(l => IsSameSeries(line, _editionResolver.LineInWork(line, l)));
        }

        // LineInWork answers a spin-off that has no edition of its own with the main series' line.
        private static bool IsSameSeries(GcdSeries line, GcdSeries edition)
        {
            return edition?.VolumeCount > 0 &&
                   (EditionResolver.IsCounterpart(line, edition) || EditionResolver.IsCounterpart(edition, line));
        }
    }
}
