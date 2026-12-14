using System.Collections.Generic;
using System.Text.Json.Serialization;
using NzbDrone.Core.Qualities;

namespace NzbDrone.Core.Parser.Model
{
    public class ParsedBookInfo
    {
        public string BookTitle { get; set; }
        public string AuthorName { get; set; }
        public AuthorTitleInfo AuthorTitleInfo { get; set; }
        public QualityModel Quality { get; set; }
        public string ReleaseDate { get; set; }
        public bool Discography { get; set; }
        public int DiscographyStart { get; set; }
        public int DiscographyEnd { get; set; }

        // Manga volume parsing (Phase 3). Nullable so non-manga releases are unaffected.
        // VolumeNumber = a single volume (Vol. 5, or fractional Vol. 3.5); VolumeStart/End = a
        // pack range (Volumes 1-13, always whole).
        public double? VolumeNumber { get; set; }
        public double? VolumeStart { get; set; }
        public double? VolumeEnd { get; set; }

        // Volumes built from chapter packs (2026-10-21): the chapters of a chapter release
        // ("Series c001-073 (Digital)"); null for every other release.
        public ChapterRange ChapterRange { get; set; }

        // Loose chapters in a pack (2026-12-08): the chapters a volume pack's title announces after its
        // volume range ("Series v01-33 + 141-150 (Digital)" = 141-150); null for every other release. The
        // release stays a volume pack -- ChapterRange is null -- and maps to the missing volumes these
        // chapters complete as well (ParsingService.GetBooks).
        public ChapterRange PackChapters { get; set; }

        public string ReleaseGroup { get; set; }
        public string ReleaseHash { get; set; }
        public string ReleaseVersion { get; set; }
        public string ReleaseTitle { get; set; }

        [JsonIgnore]
        public Dictionary<string, object> ExtraInfo { get; set; } = new Dictionary<string, object>();

        public override string ToString()
        {
            var bookString = "[Unknown Book]";

            if (BookTitle != null)
            {
                bookString = string.Format("{0}", BookTitle);
            }

            return string.Format("{0} - {1} {2}", AuthorName, bookString, Quality);
        }
    }
}
