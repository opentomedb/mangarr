using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using NzbDrone.Common.Extensions;

namespace NzbDrone.Core.Parser
{
    // The catalogue names some spin-offs "Series (Spin-Off)", while their releases are named "Spin-Off v01" (2026-12-29).
    // The part in parentheses is a name of its own only when it tells a story's title: an edition, a format, a kind of
    // book ("Short story collections") or a list heading ("English-language volume list") is not one.
    public static class SpinOffName
    {
        private static readonly Regex TrailingParenthetical = new Regex(@"^\s*[^\s(].*?\s*\(([^()]+)\)\s*$", RegexOptions.Compiled);
        private static readonly Regex Word = new Regex(@"[^\W_]+(?:['\u2019]\w+)?", RegexOptions.Compiled);

        // One of these anywhere makes the whole part a label.
        private static readonly HashSet<string> LabelWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "edition", "editions", "version", "release", "releases", "publication", "publications", "omnibus", "deluxe",
            "volume", "volumes", "chapter", "chapters", "list", "listing", "anime", "language", "manga", "manhwa",
            "manhua", "webtoon", "webcomic", "novel", "novels", "artbook", "artbooks", "anthology", "anthologies", "storyline", "spinoff"
        };

        // These say nothing on their own; two other words are needed for a name.
        private static readonly HashSet<string> PlainWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "a", "an", "the", "of", "and", "in", "on", "for", "with", "to", "part", "book", "books", "season", "series",
            "year", "first", "second", "third", "1st", "2nd", "3rd", "new", "old", "original", "complete", "color", "colour", "full",
            "short", "story", "stories", "side", "special", "extra", "related", "collection", "collections", "collected",
            "comic", "comics", "light", "web", "digital", "print", "box", "set", "spin", "off", "sequel", "prequel", "english"
        };

        public static string Of(string seriesName)
        {
            if (seriesName.IsNullOrWhiteSpace())
            {
                return null;
            }

            var match = TrailingParenthetical.Match(seriesName);

            if (!match.Success)
            {
                return null;
            }

            var name = match.Groups[1].Value.Trim();
            var words = Word.Matches(name).Select(m => m.Value).ToList();

            // "(Hana Tsukino series)" says whose version it is.
            if (words.Count > 0 && words.Last().Equals("series", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            return !words.Any(LabelWords.Contains) && words.Count(w => !PlainWords.Contains(w) && !w.All(char.IsDigit)) >= 2
                ? name
                : null;
        }
    }
}
