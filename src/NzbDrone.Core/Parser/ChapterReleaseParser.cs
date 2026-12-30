using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using NzbDrone.Core.Parser.Model;

namespace NzbDrone.Core.Parser
{
    // Volumes built from chapter packs (2026-10-21): reads a chapter release ("Series c001-073
    // (Digital)", "Series Ch. 74", the market's own "Chapitre 12" / "第12話" ...) into its chapter
    // range. Any volume token means it is not one (a volume, a pack, or a "c001-042 as v01-v05"
    // compilation) -- volume parsing stays exactly as it is. The series' own name and aliases are
    // removed first, so a name's own "Chapter 4" (Re:DAWN's arcs) never counts as a chapter.
    public static class ChapterReleaseParser
    {
        // Stands in for a stripped series name: not a word character, so the token regexes read it as a separator.
        private const char NameMark = '\u0001';

        // "c001", "c001-073", "Ch. 12", "Chapter 12", "Chapters 1-73", "c073.5"; an end may repeat the token ("c001-c073").
        // A bare "c" right after "(" is a Comiket tag ("(C102)"), never a chapter.
        private static readonly Regex EnglishChapterRegex = new Regex(
            @"(?<![\p{L}\p{N}])(?:chapters|chapter|chap|chs|ch|(?<!\()c)\.?\s*(?<s>[0-9]{1,4}(?:\.[0-9]{1,2})?)(?:\s*[\p{Pd}~]\s*(?:(?:chapters|chapter|chap|chs|ch|c)\.?\s*)?(?<e>[0-9]{1,4}(?:\.[0-9]{1,2})?))?(?![\p{L}\p{N}])",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // Official = "(Digital)"; a scan / scans / scanlation marker is fan work even beside it.
        private static readonly Regex DigitalRegex = new Regex(@"\(digital\)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex ScanlationRegex = new Regex(@"\bscan(?:s|lation)?\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex BracketGroupRegex = new Regex(@"\([^()]*\)|\[[^\[\]]*\]|\{[^{}]*\}", RegexOptions.Compiled);
        private static readonly Regex WordCharRegex = new Regex(@"[\p{L}\p{N}]", RegexOptions.Compiled);
        private static readonly Regex WordRegex = new Regex(@"[\p{L}\p{N}]+", RegexOptions.Compiled);
        private static readonly Regex FileExtensionRegex = new Regex(@"\.[a-z][a-z0-9]{1,3}$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // A chapter's own title opening with a number (OpensTheTitle): the dash before the number, set off by
        // spaces, and the words after it -- a letter before any tag ("12 Days", "12-Day", "9:15 PM", "100% ...").
        private static readonly Regex SpacedDashRegex = new Regex(@"^\s+[\p{Pd}~]\s+$", RegexOptions.Compiled);
        private static readonly Regex TitleWordsRegex = new Regex(@"^[^()\[\]{}]*?\p{L}", RegexOptions.Compiled);

        // Loose chapters in a pack (2026-12-08). A file named with nothing but a number after the series' name
        // ("Series 141 (2025) (Digital) (group).cbz"): the number, then only tags.
        private static readonly Regex BareNumberRegex = new Regex(@"^[^\p{L}\p{N}]*(?<n>[0-9]{1,4}(?:\.[0-9]{1,2})?)[^\p{L}\p{N}]*$", RegexOptions.Compiled);

        // Bare chapter ranges (2026-12-09). A batch title that gives its chapters as a range with no token
        // ("Series 001-166 (2022-2024) (Digital) (group)"): the range, then only tags. Three digits at least
        // (final review): the chapter rippers pad to three ("001-130 as v01-13"), and one or two digits is how
        // a volume pack is named bare ("Series 01-20").
        private static readonly Regex BareRangeRegex = new Regex(
            @"^[^\p{L}\p{N}]*(?<s>[0-9]{3,4}(?:\.[0-9]{1,2})?)\s*[\p{Pd}~]\s*(?<e>[0-9]{3,4}(?:\.[0-9]{1,2})?)[^\p{L}\p{N}]*$",
            RegexOptions.Compiled);

        // A pack's volume range, a joiner, then the loose chapters that ride along: "v01-33 + 141-150",
        // "v01-14,082-095", "Volumes 1 to 25 and Chapters 114 to 123". The chapter token is optional here and
        // nowhere else: the range before it is what says a volume pack is being described.
        private static readonly Regex PackChaptersRegex = new Regex(
            @"\b(?:v|vol\.?|volume|book)s?\.?\s*[0-9]{1,3}(?:\s*\p{Pd}\s*|\s+to\s+)(?:(?:v|vol\.?)\s*)?[0-9]{1,3}" +
            @"[\s._]*(?:\+|,|&|and)[\s._]*" +
            @"(?:(?:chapters|chapter|chap|chs|ch|c)\.?\s*)?(?<s>[0-9]{1,4}(?:\.[0-9]{1,2})?)" +
            @"(?:(?:\s*[\p{Pd}~]\s*|\s+to\s+)(?:(?:chapters|chapter|chap|chs|ch|c)\.?\s*)?(?<e>[0-9]{1,4}(?:\.[0-9]{1,2})?))?" +
            @"(?![\p{L}\p{N}])",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // A chapter release of THIS series: one of its names, then the chapter token, then only tags
        // ("Weddingvenom c001-073 (Digital) (empyrealarrow)"). Names are replaced first, so a name's own
        // "Chapter 4" is never the token; the series is decided on the same match as the range, and any
        // other words around the token ("Series Chapter 3 Other Arc") mean it is not this series' chapters.
        public static ChapterRange ParseTitle(string title, string seriesName, IEnumerable<string> aliases, string language)
        {
            if (string.IsNullOrWhiteSpace(title))
            {
                return null;
            }

            var names = new[] { seriesName }.Concat(aliases ?? Enumerable.Empty<string>());
            var text = MarkNames(Normalize(title), names);
            var match = ChapterTokens(text, language).FirstOrDefault();

            if (match == null)
            {
                return ParseBareRange(title, text, language);
            }

            var before = BracketGroupRegex.Replace(text.Substring(0, match.Index), " ");
            var after = BracketGroupRegex.Replace(text.Substring(match.Index + match.Length), " ");

            if (!before.Contains(NameMark) || WordCharRegex.IsMatch(before) || WordCharRegex.IsMatch(after))
            {
                return null;
            }

            var start = ParseNum(match.Groups["s"].Value);
            var end = match.Groups["e"].Success ? ParseNum(match.Groups["e"].Value) : start;

            if (end < start)
            {
                return null;
            }

            return new ChapterRange
            {
                Start = start,
                End = end,
                IsDigital = DigitalRegex.IsMatch(title),
                IsScanlation = ScanlationRegex.IsMatch(title)
            };
        }

        // Bare chapter ranges (2026-12-09): the groups that rip official chapters name a whole-series or ranged
        // chapter batch with a bare range ("Series 001-166 (2022-2024) (Digital) (group) [Completed]"), while
        // its files carry the token. Read as: one of the series' names, one range, and otherwise only tags --
        // any other word, a single number, a span of years or a volume token means it is not one. This only
        // reads the range and marks it Bare. A bare range may as well be volumes ("Series 001-104"), so whether
        // it can be chapters of the series is the caller's to say (ChapterVolumePlanner.BareRangeCanBeChapters).
        private static ChapterRange ParseBareRange(string title, string marked, string language)
        {
            var mark = marked.IndexOf(NameMark);

            if (mark < 0 ||
                MangaVolumeParser.HasVolumeToken(marked) ||
                MangaVolumeParser.HasVolumeToken(EditionVolumeTokens.Rewrite(marked, language)))
            {
                return null;
            }

            var before = BracketGroupRegex.Replace(marked.Substring(0, mark), " ");
            var after = BracketGroupRegex.Replace(marked.Substring(mark + 1), " ");

            if (WordCharRegex.IsMatch(before))
            {
                return null;
            }

            var match = BareRangeRegex.Match(after);

            if (!match.Success)
            {
                return null;
            }

            var start = ParseNum(match.Groups["s"].Value);
            var end = ParseNum(match.Groups["e"].Value);

            if (end <= start || (IsYear(start) && IsYear(end)))
            {
                return null;
            }

            return new ChapterRange
            {
                Start = start,
                End = end,
                IsDigital = DigitalRegex.IsMatch(title),
                IsScanlation = ScanlationRegex.IsMatch(title),
                Bare = true
            };
        }

        private static bool IsYear(double number)
        {
            return number >= 1900 && number <= 2100 && number == Math.Floor(number);
        }

        // The chapter number of one file: its LAST chapter token, since the series name (which may carry
        // its own "Chapter 4") comes before the file's number. A ranged file ("c001-006") holds several
        // chapters and is not one chapter's file.
        public static double? ParseFile(string fileName, string language)
        {
            if (string.IsNullOrWhiteSpace(fileName))
            {
                return null;
            }

            var text = Normalize(FileExtensionRegex.Replace(fileName, string.Empty));
            var match = ChapterTokens(text, language).LastOrDefault();

            if (match == null)
            {
                return null;
            }

            var start = ParseNum(match.Groups["s"].Value);

            if (match.Groups["e"].Success && ParseNum(match.Groups["e"].Value) != start && !OpensTheTitle(text, match))
            {
                return null;
            }

            return start;
        }

        // Chapter files that carry the chapter's own title (2026-12-09): the title may open with a number
        // ("Series c154 - 12 Days Later (2024) (Digital) (group)"), which the token then takes for a range end.
        // It is the title's when it lies below the chapter's own number -- a range never runs backwards -- a dash
        // set off by spaces comes before it and words follow it. Anything else stays a range, and the file a
        // ranged one that is left out (final review): a number above the chapter's own ("c001 - 006 Extras" is
        // six chapters whatever word follows), a range written tight ("c001-006") or with the token repeated
        // ("c001 - c006"), one followed by tags only, and a number a market's chapter word closes
        // ("第12 - 15話": it is the token's own).
        private static bool OpensTheTitle(string text, Match token)
        {
            var start = token.Groups["s"];
            var end = token.Groups["e"];

            if (ParseNum(end.Value) >= ParseNum(start.Value) || end.Index + end.Length != token.Index + token.Length)
            {
                return false;
            }

            var between = text.Substring(start.Index + start.Length, end.Index - start.Index - start.Length);
            var after = text.Substring(end.Index + end.Length);

            return SpacedDashRegex.IsMatch(between) && TitleWordsRegex.IsMatch(after);
        }

        // Loose chapters in a pack (2026-12-08): the release groups name a loose chapter with a bare number
        // ("Sample Series 141 (2025) (Digital) (group).cbz"). Read as: one of the series' names, one number,
        // and otherwise only tags -- any other word, a second number or a volume token means it is not one.
        // This only reads the number. A bare number may as well be a volume ("Sample Series 012"), so whether
        // it can be a chapter of the series is the caller's to say (ChapterVolumePlanner.LooseChapterOf).
        public static double? ParseBareFile(string fileName, string seriesName, IEnumerable<string> aliases)
        {
            if (string.IsNullOrWhiteSpace(fileName))
            {
                return null;
            }

            var names = new[] { seriesName }.Concat(aliases ?? Enumerable.Empty<string>());
            var text = MarkNames(Normalize(FileExtensionRegex.Replace(fileName, string.Empty)), names);
            var mark = text.IndexOf(NameMark);

            if (mark < 0 || MangaVolumeParser.HasVolumeToken(text))
            {
                return null;
            }

            var before = BracketGroupRegex.Replace(text.Substring(0, mark), " ");
            var after = BracketGroupRegex.Replace(text.Substring(mark + 1), " ");

            if (WordCharRegex.IsMatch(before))
            {
                return null;
            }

            var match = BareNumberRegex.Match(after);

            return match.Success ? ParseNum(match.Groups["n"].Value) : (double?)null;
        }

        // Loose chapters in a pack (2026-12-08): the chapters a volume pack's title announces right after its
        // volume range ("Series v01-33 + 141-150 (2014-2025) (Digital) (group)" = 141-150); null when it
        // announces none. A second volume range reads the same way ("v01-05,07-09"), so the numbers are
        // chapters only where the caller knows no volume of the series can carry them.
        public static ChapterRange ParsePackChapters(string title)
        {
            if (string.IsNullOrWhiteSpace(title))
            {
                return null;
            }

            var match = PackChaptersRegex.Match(Normalize(title));

            if (!match.Success)
            {
                return null;
            }

            var start = ParseNum(match.Groups["s"].Value);
            var end = match.Groups["e"].Success ? ParseNum(match.Groups["e"].Value) : start;

            if (end < start)
            {
                return null;
            }

            return new ChapterRange
            {
                Start = start,
                End = end,
                IsDigital = DigitalRegex.IsMatch(title),
                IsScanlation = ScanlationRegex.IsMatch(title)
            };
        }

        // One of the names once, then nothing but tags in brackets.
        public static bool IsOnlyTheName(string title, IEnumerable<string> names)
        {
            var text = BracketGroupRegex.Replace(MarkNames(Normalize(title ?? string.Empty), names), " ");

            return text.Contains(NameMark) && !WordCharRegex.IsMatch(text);
        }

        // Official = "(Digital)" and no scan marker: the only releases volumes are ever built from.
        public static bool IsOfficial(string title)
        {
            return !string.IsNullOrWhiteSpace(title) && DigitalRegex.IsMatch(title) && !ScanlationRegex.IsMatch(title);
        }

        // A cheap pre-check before trying series names against a title: does it carry a chapter token in
        // English or any market's own form?
        public static bool HasChapterToken(string title)
        {
            if (string.IsNullOrWhiteSpace(title))
            {
                return false;
            }

            var text = Normalize(title);

            return EnglishChapterRegex.IsMatch(text) ||
                   MarketLanguages.Any(l => EditionVolumeTokens.ChapterToken(l).IsMatch(text));
        }

        private static readonly string[] MarketLanguages = { "fr", "de", "ja", "ko", "zh" };

        // Every chapter token in order, or none when ANY volume token is present (the market's own
        // volume tokens included).
        private static List<Match> ChapterTokens(string text, string language)
        {
            if (MangaVolumeParser.HasVolumeToken(text) || MangaVolumeParser.HasVolumeToken(EditionVolumeTokens.Rewrite(text, language)))
            {
                return new List<Match>();
            }

            return ChapterRegexes(language)
                .SelectMany(r => r.Matches(text).Cast<Match>())
                .OrderBy(m => m.Index)
                .ToList();
        }

        private static IEnumerable<Regex> ChapterRegexes(string language)
        {
            yield return EnglishChapterRegex;

            var edition = EditionVolumeTokens.ChapterToken(language);

            if (edition != null)
            {
                yield return edition;
            }
        }

        // '_' and a non-decimal '.' are separators, as the volume parse reads them.
        private static string Normalize(string text)
        {
            text = text.Replace('_', ' ');
            return Regex.Replace(text, @"(?<!\d)\.(?!\d)", " ");
        }

        // Replace every occurrence of each name with NameMark, word by word, whatever punctuation sits
        // between the words ("Re:DAWN -Starting Life ... Chapter 4: The Sanctuary" matches "Re DAWN Starting
        // Life ... Chapter 4 The Sanctuary"). Longest names first, so an alias inside the name is not cut out of it.
        private static string MarkNames(string text, IEnumerable<string> names)
        {
            foreach (var name in names.Where(n => !string.IsNullOrWhiteSpace(n)).Distinct().OrderByDescending(n => n.Length))
            {
                var words = WordRegex.Matches(name).Select(m => Regex.Escape(m.Value)).ToList();

                if (words.Count == 0)
                {
                    continue;
                }

                var pattern = string.Join(@"[^\p{L}\p{N}]*", words);

                // Whole words only for a Latin-script edge; CJK names run straight into their tokens ("シリーズ第12話").
                if (IsWordChar(name.Trim().First()))
                {
                    pattern = @"(?<![\p{L}\p{N}])" + pattern;
                }

                if (IsWordChar(name.Trim().Last()))
                {
                    pattern += @"(?![\p{L}\p{N}])";
                }

                text = Regex.Replace(text, pattern, " " + NameMark + " ", RegexOptions.IgnoreCase);
            }

            return text;
        }

        private static bool IsWordChar(char c)
        {
            return c < 0x3000 && char.IsLetterOrDigit(c);
        }

        private static double ParseNum(string value) => double.Parse(value, CultureInfo.InvariantCulture);
    }
}
