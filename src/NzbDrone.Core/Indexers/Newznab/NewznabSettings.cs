using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using FluentValidation;
using NzbDrone.Common.Extensions;
using NzbDrone.Core.Annotations;
using NzbDrone.Core.Validation;

namespace NzbDrone.Core.Indexers.Newznab
{
    public class NewznabSettingsValidator : AbstractValidator<NewznabSettings>
    {
        private static readonly string[] ApiKeyWhiteList =
        {
            "nzbs.org",
            "nzb.su",
            "dognzb.cr",
            "nzbplanet.net",
            "nzbid.org",
            "nzbndx.com",
            "nzbindex.in"
        };

        private static bool ShouldHaveApiKey(NewznabSettings settings)
        {
            return settings.BaseUrl != null && ApiKeyWhiteList.Any(c => settings.BaseUrl.ToLowerInvariant().Contains(c));
        }

        private static readonly Regex AdditionalParametersRegex = new Regex(@"(&.+?\=.+?)+", RegexOptions.Compiled);

        public NewznabSettingsValidator()
        {
            RuleFor(c => c).Custom((c, context) =>
            {
                if (c.Categories.Empty())
                {
                    context.AddFailure("'Categories' must be provided");
                }
            });

            RuleFor(c => c.BaseUrl).ValidRootUrl();
            RuleFor(c => c.ApiPath).ValidUrlBase("/api");
            RuleFor(c => c.ApiKey).NotEmpty().When(ShouldHaveApiKey);
            RuleFor(c => c.AdditionalParameters).Matches(AdditionalParametersRegex)
                                                .When(c => !c.AdditionalParameters.IsNullOrWhiteSpace());
        }
    }

    public class NewznabSettings : IIndexerSettings
    {
        private static readonly NewznabSettingsValidator Validator = new NewznabSettingsValidator();

        public NewznabSettings()
        {
            ApiPath = "/api";
            Categories = new[] { 3030, 7020, 7030, 8010 };
        }

        [FieldDefinition(0, Label = "GazelleBaseUrl")]
        public string BaseUrl { get; set; }

        [FieldDefinition(1, Label = "APIPath", HelpText = "NewznabApiPathHelpText", Advanced = true)]
        public string ApiPath { get; set; }

        [FieldDefinition(2, Label = "ApiKey", Privacy = PrivacyLevel.ApiKey)]
        public string ApiKey { get; set; }

        [FieldDefinition(3, Label = "Categories", Type = FieldType.Select, SelectOptionsProviderAction = "newznabCategories", HelpText = "NewznabCategoriesHelpText")]
        public IEnumerable<int> Categories { get; set; }

        [FieldDefinition(4, Type = FieldType.Number, Label = "EarlyDownloadLimit", HelpText = "FileListEarlyReleaseLimitHelpText", Unit = "days", Advanced = true)]
        public int? EarlyReleaseLimit { get; set; }

        [FieldDefinition(5, Label = "AdditionalParameters", HelpText = "NewznabAdditionalParametersHelpText", Advanced = true)]
        public string AdditionalParameters { get; set; }

        // Series query only (2026-11-30): for an indexer with a daily request cap (a private tracker through Prowlarr
        // is 100 a day) every search leg sends one query, the series name in the class's categories, and the
        // results are matched to the wanted volumes locally (NewznabRequestGenerator). Prowlarr's sync keeps a
        // field it does not know. Field 6 was free: TorznabSettings' own fields are 7-9.
        [FieldDefinition(6, Type = FieldType.Checkbox, Label = "IndexerSettingsSeriesQueryOnly", HelpText = "IndexerSettingsSeriesQueryOnlyHelpText")]
        public bool SeriesQueryOnly { get; set; }

        // Fields 7-9 are used by TorznabSettings (MinimumSeeders, SeedCriteria, RejectBlocklistedTorrentHashesWhileGrabbing)
        // If you need to add another field here, update TorznabSettings as well and this comment
        public virtual NzbDroneValidationResult Validate()
        {
            return new NzbDroneValidationResult(Validator.Validate(this));
        }
    }
}
