using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.Parser;
using NzbDrone.Core.Parser.Model;

namespace NzbDrone.Core.Books.Chapters
{
    // One volume a chapter release completes: the chapters that go into it, in reading order.
    public class PlannedVolume
    {
        public Book Book { get; set; }
        public List<double> Chapters { get; set; }
        public double First { get; set; }
        public double Last { get; set; }
    }

    // Volumes built from chapter packs (2026-10-21): which volumes one release completes on its own.
    // A volume counts only when its own edition lists its chapters and every whole one is available;
    // a half chapter (n.5) is never required: when available it goes where an edition lists it, else
    // after chapter n. Nothing is borrowed from another edition and nothing is inferred; volumes whose
    // lists share a whole chapter (a catalogue error) are never planned; nor is a volume whose list does
    // not adjoin a listed neighbour's (2026-11-05: a first-chapter-only list is not the whole volume).
    public static class ChapterVolumePlanner
    {
        public static List<PlannedVolume> Plan(IReadOnlyCollection<double> available, IEnumerable<Book> books, MediaType mediaType)
        {
            var have = new HashSet<double>(available.Select(Key));
            var bookList = books.ToList();

            // A half chapter an edition lists goes where it is listed; only one no edition lists falls
            // back to "after chapter n".
            var listedHalves = new HashSet<double>(bookList
                .SelectMany(b => b.EditionOf(mediaType)?.Chapters ?? new List<double>())
                .Where(c => !IsWhole(c))
                .Select(Key));
            var unlistedHalves = available.Where(c => !IsWhole(c) && !listedHalves.Contains(Key(c))).ToList();
            var untrusted = Overlapping(bookList, mediaType);
            untrusted.UnionWith(Unadjoined(bookList, mediaType));
            var result = new List<PlannedVolume>();

            foreach (var book in bookList)
            {
                var listed = book.EditionOf(mediaType)?.Chapters;

                if (listed == null || listed.Count == 0 || untrusted.Contains(book.Id))
                {
                    continue;
                }

                var whole = listed.Where(IsWhole).Distinct().ToList();

                if (whole.Count == 0 || !whole.All(c => have.Contains(Key(c))))
                {
                    continue;
                }

                var wholeSet = new HashSet<double>(whole);
                var chapters = whole
                    .Concat(listed.Where(c => !IsWhole(c) && have.Contains(Key(c))))
                    .Concat(unlistedHalves.Where(h => wholeSet.Contains(Math.Floor(h))))
                    .Distinct()
                    .OrderBy(c => c)
                    .ToList();

                result.Add(new PlannedVolume
                {
                    Book = book,
                    Chapters = chapters,
                    First = chapters.First(),
                    Last = chapters.Last()
                });
            }

            return result;
        }

        // The chapters a release's range makes available: every whole chapter in [start, end], plus
        // start / end themselves when fractional. "c001-073" says nothing about 73.5.
        public static List<double> Available(double start, double end)
        {
            var result = new List<double>();

            for (var c = Math.Ceiling(start); c <= end; c++)
            {
                result.Add(c);
            }

            if (!IsWhole(start))
            {
                result.Add(start);
            }

            if (!IsWhole(end) && end != start)
            {
                result.Add(end);
            }

            return result;
        }

        // Volumes (book ids) whose edition lists a whole chapter another volume's edition also lists: a
        // catalogue error, and which volume the chapter belongs to would be a guess. A shared half chapter
        // is not one (it is placed where listed, never required).
        public static HashSet<int> Overlapping(IEnumerable<Book> books, MediaType mediaType)
        {
            return books
                .SelectMany(b => (b.EditionOf(mediaType)?.Chapters ?? new List<double>())
                    .Where(IsWhole)
                    .Select(Key)
                    .Distinct()
                    .Select(c => (Book: b.Id, Chapter: c)))
                .GroupBy(x => x.Chapter)
                .Where(g => g.Select(x => x.Book).Distinct().Count() > 1)
                .SelectMany(g => g.Select(x => x.Book))
                .ToHashSet();
        }

        // Volumes (book ids) whose list is not backed by a neighbour (2026-11-05): about 17% of catalogue
        // lists hold only the volume's first chapter, and such a list says nothing of the rest. A list
        // is trusted only when the volume next to it (N-1 / N+1, same series, listing a whole chapter)
        // starts or ends right beside it and no neighbour contradicts it. No neighbour = not trusted.
        // A list of one whole chapter always has the right start, so only the NEXT volume can confirm
        // it. Whole chapters must run unbroken; a list with a hole is refused and its end confirms no
        // one (its start still can). A volume number held by two listed books is ambiguous: neither is
        // trusted and neither is anyone's neighbour. A volume number that is zero, negative or fractional
        // cannot be confirmed, so such a volume is refused and is nobody's neighbour; neither is a
        // volume whose list overlaps another's. Nothing is inferred from a neighbour.
        public static HashSet<int> Unadjoined(IEnumerable<Book> books, MediaType mediaType)
        {
            var bookList = books.ToList();
            var overlapping = Overlapping(bookList, mediaType);
            var listed = bookList
                .Select(b => (Book: b, Whole: (b.EditionOf(mediaType)?.Chapters ?? new List<double>()).Where(IsWhole).Distinct().OrderBy(c => c).ToList()))
                .Where(x => x.Whole.Count > 0)
                .ToList();
            var result = new HashSet<int>();

            // A zero, negative or fractional volume number cannot be confirmed by a neighbour (2026-11-05).
            result.UnionWith(listed.Where(x => x.Book.VolumeNumber <= 0 || !IsWhole(x.Book.VolumeNumber)).Select(x => x.Book.Id));

            // A volume whose list overlaps another's confirms no one.
            var entries = listed
                .Where(x => x.Book.VolumeNumber > 0 && IsWhole(x.Book.VolumeNumber) && !overlapping.Contains(x.Book.Id))
                .ToList();
            var spans = new Dictionary<double, (double First, double Last, bool Unbroken, int BookId)>();

            foreach (var group in entries.GroupBy(x => x.Book.VolumeNumber))
            {
                if (group.Select(x => x.Book.Id).Distinct().Count() > 1)
                {
                    result.UnionWith(group.Select(x => x.Book.Id));
                    continue;
                }

                var whole = group.First().Whole;
                spans[group.Key] = (whole.First(), whole.Last(), whole.Zip(whole.Skip(1), (x, y) => y - x).All(d => d == 1), group.First().Book.Id);
            }

            foreach (var span in spans)
            {
                var number = span.Key;
                var mine = span.Value;

                if (!mine.Unbroken)
                {
                    result.Add(mine.BookId);
                    continue;
                }

                var hasPrevious = spans.TryGetValue(number - 1, out var previous);
                var hasNext = spans.TryGetValue(number + 1, out var next);
                var previousAdjoins = hasPrevious && previous.Unbroken && previous.Last + 1 == mine.First;
                var nextAdjoins = hasNext && mine.Last + 1 == next.First;
                var single = mine.First == mine.Last;

                if ((!hasPrevious && !hasNext) || (hasPrevious && !previousAdjoins) || (hasNext && !nextAdjoins) || (single && !nextAdjoins))
                {
                    result.Add(mine.BookId);
                }
            }

            return result;
        }

        // Chapter data (2026-11-06): what the interface may show -- the chapters of every volume whose
        // list the builder itself would use: no whole chapter shared with another volume, and adjoining a
        // listed neighbour (Overlapping, Unadjoined). First / Last are the lowest and highest chapter the
        // list holds, a listed half chapter included. books = every volume of ONE series: a neighbour
        // that is not passed in can neither confirm nor contradict.
        public static Dictionary<int, (double First, double Last)> TrustedSpans(IEnumerable<Book> books, MediaType mediaType)
        {
            var bookList = books.ToList();
            var untrusted = Overlapping(bookList, mediaType);
            untrusted.UnionWith(Unadjoined(bookList, mediaType));
            var result = new Dictionary<int, (double First, double Last)>();

            foreach (var book in bookList)
            {
                var listed = book.EditionOf(mediaType)?.Chapters;

                if (listed == null || !listed.Any(IsWhole) || untrusted.Contains(book.Id))
                {
                    continue;
                }

                result[book.Id] = (listed.Min(), listed.Max());
            }

            return result;
        }

        public static bool IsEnabled(Author author, IConfigService config)
        {
            return author != null &&
                   author.Library == LibraryType.Manga &&
                   config.BuildVolumesFromChapters &&
                   author.BuildFromChapters;
        }

        // Loose chapters in a pack (2026-12-08): the release groups put the chapters of the newest, not yet
        // collected volumes beside a pack's volume files, named with a bare number ("Sample Series 141 (2025)
        // (Digital) (group).cbz"). A bare number may as well be a volume, so it is read as a chapter only
        // where it cannot be one: above the series' highest catalogue volume number (0 = a catalogue with no
        // numbered volume, which says nothing). A name with a chapter token is a chapter whatever its number.
        // Null: not one loose chapter of this series, as far as its name says.
        public static double? LooseChapterOf(string fileName, Author author, double highestVolume)
        {
            var name = Path.GetFileName(fileName);
            var meta = author?.Metadata?.Value;
            var tokened = ChapterReleaseParser.ParseFile(name, EditionLanguages.ReleaseLanguage(meta));

            if (tokened.HasValue || meta == null || highestVolume <= 0)
            {
                return tokened;
            }

            var bare = ChapterReleaseParser.ParseBareFile(name, meta.Name, (meta.Aliases ?? new List<string>()).Append(meta.AnchorName));

            return bare > highestVolume ? bare : null;
        }

        // A file a volume pack carries beside its volumes that can only be a loose chapter: chapter-patterned
        // (MangaVolumeParser.IsChapterOnlyFile, "#12" and the like included), or a bare number as above.
        public static bool IsLooseChapterFile(string fileName, Author author, double highestVolume)
        {
            return MangaVolumeParser.IsChapterOnlyFile(fileName) || LooseChapterOf(fileName, author, highestVolume).HasValue;
        }

        // Final review (2026-12-08): the volumes a pack maps from the loose chapters its title announces
        // ("v01-33 + 141-150"). By construction (ParsingService.GetBooks) they are the mapped ones past the
        // title's own volume range, and nothing else of a pack's mapping lies there. They are what such a
        // pack builds instead of carries: the import owes them, and a release that carries one as a volume
        // is the better copy of it.
        public static List<Book> MappedFromPackChapters(ParsedBookInfo pack, IEnumerable<Book> mapped)
        {
            if (pack?.PackChapters == null || !pack.VolumeEnd.HasValue || mapped == null)
            {
                return new List<Book>();
            }

            return mapped.Where(b => b.VolumeNumber > pack.VolumeEnd.Value).ToList();
        }

        // Final review (2026-12-08): the number a bare-numbered file of a download must exceed to be read as a
        // loose chapter (LooseChapterOf's highestVolume). The catalogue's highest volume, or -- higher -- the
        // last volume a title of the download names: "v01-40" where the catalogue ends at Vol. 35 may carry
        // Vols. 36-40 under bare numbers, and five volumes are never stitched into one as five chapters. A
        // title without a volume token names none; a catalogue with no numbered volume (0) says nothing,
        // whatever the titles say.
        // Final review (2026-12-09): a bare range a title gives after one of the series' names ("001-015" where
        // the catalogue ends at Vol. 10) may be volumes just as well, so its end counts too. One method for the
        // import and for the download it parked, read again after a restart. A series that is not known reads
        // no range.
        public static double BareNumberFloor(double highestCatalogueVolume, Author author, params string[] titles)
        {
            if (highestCatalogueVolume <= 0)
            {
                return 0;
            }

            var floor = highestCatalogueVolume;
            var meta = author?.Metadata?.Value;

            foreach (var title in titles ?? Array.Empty<string>())
            {
                var named = new ParsedBookInfo();
                MangaVolumeParser.ParseVolume(title, named);

                var last = named.VolumeEnd ?? named.VolumeNumber;

                if (last.HasValue && last.Value < 9999)
                {
                    floor = Math.Max(floor, last.Value);
                }

                var range = meta == null
                    ? null
                    : ChapterReleaseParser.ParseTitle(title, meta.Name, (meta.Aliases ?? new List<string>()).Append(meta.AnchorName), EditionLanguages.ReleaseLanguage(meta));

                if (range != null && range.Bare)
                {
                    floor = Math.Max(floor, range.End);
                }
            }

            return floor;
        }

        // Bare chapter ranges (2026-12-09): a range with no chapter token ("Series 001-166 (Digital)") is
        // chapters only where it cannot be volumes -- its end lies past the highest volume the series' catalogue
        // holds, as for a bare-numbered file (LooseChapterOf). A catalogue with no numbered volume (0) says
        // nothing. One rule for the decision (ParsingService.GetBooks) and, final review, for the import
        // (CompletedDownloadService.BuildsFromChapters), which reads the grabbed title again.
        public static bool BareRangeCanBeChapters(ChapterRange range, double highestVolume)
        {
            return highestVolume > 0 && range.End > highestVolume;
        }

        // The highest whole volume the series' catalogue holds; 0 when it has none.
        public static double HighestVolume(IEnumerable<Book> books)
        {
            return (books ?? Enumerable.Empty<Book>())
                .Where(b => b.VolumeNumber > 0 && !VolumeRange.IsSide(b.VolumeNumber))
                .Select(b => b.VolumeNumber)
                .DefaultIfEmpty(0)
                .Max();
        }

        private static bool IsWhole(double chapter)
        {
            return chapter == Math.Floor(chapter);
        }

        private static double Key(double chapter)
        {
            return Math.Round(chapter, 2);
        }
    }
}
