using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using NzbDrone.Core.Books;
using NzbDrone.Core.MediaFiles;
using NzbDrone.Core.Parser.Model;

namespace NzbDrone.Core.DecisionEngine.Specifications
{
    // A pack that fills a missing volume (2026-11-30). A multi-volume release used to be rejected as soon as ANY
    // mapped volume had a file the release would not upgrade (CutoffSpecification, UpgradeDiskSpecification,
    // AdoptedFileSpecification), which kept a volume missing for good when its only copy sits inside a pack of
    // volumes already on disk. The 2026-08 "any book wanted" rule was reverted for two reasons, both answered
    // here: a tokenless pack maps to the whole series (1-9999) and was re-grabbed forever when it did not hold
    // the missing volume -- so the release must carry an explicit bounded range -- and two packs replaced each
    // other's files on every import -- so the siblings are kept at import (UpgradeSpecification's FromPack
    // rule) and the download is still verified Imported (CompletedDownloadService). A pack whose range lied
    // ends ImportFailed in the queue, which QueueSpecification holds against a re-grab.
    // Full sets (2026-12-29): "Series (2019-2020) (Digital)" writes no volumes down, yet is often the only copy of
    // everything after v01. Its run of years is evidence of what it holds, so it fills a missing volume released
    // within those years; RepeatedFullSetSpecification lets each such set be tried once, which is what ends the
    // re-grab loop above.
    public static class PackFillRule
    {
        private static readonly Regex YearSpan = new Regex(@"(?<!\d)(?<from>(?:19|20)\d{2})\s?[-–]\s?(?<to>(?:19|20)\d{2})(?!\d)", RegexOptions.Compiled);
        private static readonly Regex SingleYear = new Regex(@"\((?<year>(?:19|20)\d{2})\)", RegexOptions.Compiled);

        public static bool FillsMissingVolume(RemoteBook subject)
        {
            if (subject.Books == null || subject.Books.Count < 2)
            {
                return false;
            }

            var parsed = subject.ParsedBookInfo;

            if (parsed?.VolumeStart == null || parsed.VolumeEnd == null || parsed.VolumeStart.Value > parsed.VolumeEnd.Value)
            {
                return false;
            }

            if (IsUnnumberedSet(parsed))
            {
                return FillsByYears(subject);
            }

            return subject.Books.Any(book => IsMissing(book, subject.MediaType));
        }

        // The tokenless bridge's 1-9999: the title names the series and no volumes.
        public static bool IsUnnumberedSet(ParsedBookInfo parsed)
        {
            return parsed?.VolumeEnd >= 9999;
        }

        private static bool FillsByYears(RemoteBook subject)
        {
            var span = YearsOf(subject.Release?.Title);

            if (span == null)
            {
                return false;
            }

            var within = subject.Books.Where(book => book.ReleaseDate?.Year >= span.Value.From && book.ReleaseDate?.Year <= span.Value.To).ToList();

            // "Series (2025)" is as likely volume 1 alone, unless the series had several volumes out that year.
            if (span.Value.From == span.Value.To && within.Count < 2)
            {
                return false;
            }

            return within.Any(book => IsMissing(book, subject.MediaType));
        }

        // The years a title states: a run ("(2019-2020)") or one alone ("(2025)", from = to); null when it states none.
        public static (int From, int To)? YearsOf(string title)
        {
            var span = YearSpan.Match(title ?? string.Empty);

            if (!span.Success)
            {
                var single = SingleYear.Match(title ?? string.Empty);

                return single.Success ? (int.Parse(single.Groups["year"].Value), int.Parse(single.Groups["year"].Value)) : null;
            }

            var from = int.Parse(span.Groups["from"].Value);
            var to = int.Parse(span.Groups["to"].Value);

            return from < to ? (from, to) : null;
        }

        private static bool IsMissing(Book book, MediaType mediaType)
        {
            return book.Monitored && IsFileless(book.EditionOf(mediaType));
        }

        private static bool IsFileless(Edition edition)
        {
            return edition != null && edition.Monitored && (edition.BookFiles?.Value ?? new List<BookFile>()).Count == 0;
        }
    }
}
