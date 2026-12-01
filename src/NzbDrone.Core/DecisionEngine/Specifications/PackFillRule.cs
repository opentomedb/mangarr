using System.Collections.Generic;
using System.Linq;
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
    public static class PackFillRule
    {
        public static bool FillsMissingVolume(RemoteBook subject)
        {
            if (subject.Books == null || subject.Books.Count < 2)
            {
                return false;
            }

            var parsed = subject.ParsedBookInfo;

            if (parsed?.VolumeStart == null || parsed.VolumeEnd == null || parsed.VolumeEnd.Value >= 9999 || parsed.VolumeStart.Value > parsed.VolumeEnd.Value)
            {
                return false;
            }

            return subject.Books.Any(book => book.Monitored && IsFileless(book.EditionOf(subject.MediaType)));
        }

        private static bool IsFileless(Edition edition)
        {
            return edition != null && edition.Monitored && (edition.BookFiles?.Value ?? new List<BookFile>()).Count == 0;
        }
    }
}
