using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace NzbDrone.Core.MetadataSource
{
    // Which format a book record says it is: manga (or a comic) or prose. One rule for the title search's ranking
    // (GoogleBooksService) and for the provider's judgement of its answer (2026-12-29).
    public static class RecordFormat
    {
        // "Series, Vol. 5 (light novel)" or "Series (Light Novel) Vol. 5", by publisher.
        public static readonly Regex Tag = new Regex(@"\s*\((light novel|novel|manga|comic)\)", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        // Some publishers name the format in the subtitle instead ("Series Volume 5" / "The Manga Companion"); the whole
        // subtitle must be the format, so "The Manga Artist's Secret" is a subtitle like any other.
        private static readonly Regex Subtitle = new Regex(@"^\s*\(?(?:(?:the|a)\s+)?(light novel|graphic novel|novel|manga|comic)(?:\s+(?:companion|edition|version|series))?(?:,?\s+vol(?:ume|\.)?\s*\d+)?\)?\s*$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        public static bool IsNovel(Match mark)
        {
            var format = mark.Groups[1].Value;

            return format.Contains("novel", StringComparison.OrdinalIgnoreCase) && !format.StartsWith("graphic", StringComparison.OrdinalIgnoreCase);
        }

        // A record naming both formats names the other one for either library.
        public static bool NamesOther(string title, string subtitle, bool lightNovel)
        {
            return Marks(title, subtitle).Any(m => IsNovel(m) != lightNovel);
        }

        public static bool NamesOwn(string title, string subtitle, bool lightNovel)
        {
            return Marks(title, subtitle).Any() && !NamesOther(title, subtitle, lightNovel);
        }

        private static Match[] Marks(string title, string subtitle)
        {
            return Tag.Matches(title ?? string.Empty).Append(Subtitle.Match(subtitle ?? string.Empty)).Where(m => m.Success).ToArray();
        }
    }
}
