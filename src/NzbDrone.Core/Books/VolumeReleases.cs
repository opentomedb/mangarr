using System;
using System.Collections.Generic;
using System.Linq;

namespace NzbDrone.Core.Books
{
    // Undated volumes (2026-12-29): some catalogue volumes have no release date. Such a volume counts as
    // released when it is on disk in any edition, when a later volume of the series is out, or when the series is finished and none of its volumes
    // has a date (the dates are missing, not the books). Otherwise it is not announced yet: never missing, so
    // never searched. Only whole volumes are evidence: a side volume (4.5, 99.9) comes out on its own schedule, and
    // some lines have a 3.1 and no 3 (2026-12-29). frontend/src/Utilities/Book/getVolumeReleaseStates.js is the same rule for the series page.
    public static class VolumeReleases
    {
        // The SQL condition for an undated "Books" row; nowParameter is the query's current-time parameter.
        public static string UndatedReleasedClause(string nowParameter)
        {
            return "(\"Books\".\"ReleaseDate\" IS NULL AND (" +
                   "EXISTS (SELECT 1 FROM \"Editions\" AS \"Owned\" JOIN \"BookFiles\" AS \"OwnedFiles\" ON \"OwnedFiles\".\"EditionId\" = \"Owned\".\"Id\" " +
                   "WHERE \"Owned\".\"BookId\" = \"Books\".\"Id\") OR " +
                   "EXISTS (SELECT 1 FROM \"Books\" AS \"Later\" WHERE \"Later\".\"AuthorMetadataId\" = \"Books\".\"AuthorMetadataId\" " +
                   $"AND \"Later\".\"VolumeNumber\" > \"Books\".\"VolumeNumber\" AND \"Later\".\"ReleaseDate\" <= {nowParameter} " +
                   "AND \"Later\".\"VolumeNumber\" = CAST(\"Later\".\"VolumeNumber\" AS INTEGER)) " +
                   "OR (EXISTS (SELECT 1 FROM \"AuthorMetadata\" AS \"Series\" WHERE \"Series\".\"Id\" = \"Books\".\"AuthorMetadataId\" " +
                   $"AND \"Series\".\"Status\" = {(int)AuthorStatusType.Ended}) " +
                   "AND NOT EXISTS (SELECT 1 FROM \"Books\" AS \"Dated\" WHERE \"Dated\".\"AuthorMetadataId\" = \"Books\".\"AuthorMetadataId\" " +
                   "AND \"Dated\".\"ReleaseDate\" IS NOT NULL AND \"Dated\".\"VolumeNumber\" = CAST(\"Dated\".\"VolumeNumber\" AS INTEGER)))))";
        }

        // The same rule in memory; volumes is the whole series, onDisk whether the volume has a file in any edition.
        public static bool IsReleased(Book volume, List<Book> volumes, AuthorStatusType? status, bool onDisk, DateTime now)
        {
            if (volume.ReleaseDate.HasValue)
            {
                return volume.ReleaseDate.Value <= now;
            }

            var whole = volumes.Where(v => !VolumeRange.IsSide(v.VolumeNumber)).ToList();

            return onDisk ||
                   whole.Any(v => v.VolumeNumber > volume.VolumeNumber && v.ReleaseDate <= now) ||
                   (status == AuthorStatusType.Ended && whole.All(v => !v.ReleaseDate.HasValue));
        }

        // Undated, after the last dated volume of a series that has dates: the page's "Not Announced". (A series
        // with no dates at all may just be missing from the catalogue, so its volumes are only unknown.)
        public static bool IsNotAnnounced(Book volume, List<Book> volumes, bool onDisk)
        {
            var dated = volumes.Where(v => v.ReleaseDate.HasValue && !VolumeRange.IsSide(v.VolumeNumber)).ToList();

            return !volume.ReleaseDate.HasValue && !onDisk && dated.Any() && dated.All(v => v.VolumeNumber < volume.VolumeNumber);
        }
    }
}
