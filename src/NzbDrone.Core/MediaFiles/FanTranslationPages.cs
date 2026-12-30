using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;
using NLog;
using NzbDrone.Common.Instrumentation;
using NzbDrone.Core.MediaFiles.Chapters;
using NzbDrone.Core.Parser;

namespace NzbDrone.Core.MediaFiles
{
    // An unlabelled fan translation (2026-12-29): its release and file names say nothing, but the folders its
    // pages sit in name the fan group. Only that counts. Being laid out by chapter does not (official volumes
    // often are), nor does a release group in square brackets ("[Digital] [1r0n]").
    public static class FanTranslationPages
    {
        private static readonly Logger Logger = NzbDroneLogger.GetLogger(typeof(FanTranslationPages));

        // The layout of the scanlation sites' downloaders: "Vol.06 Ch.0051 - Title (en) [Group]".
        private static readonly Regex ChapterByGroupRegex = new Regex(
            @"\bCh\.?\s?\d+(?:\.\d+)?\b[^/\\]*\([a-z]{2}(?:-[a-z]{2})?\)\s*\[[^\]/\\]+\]",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        public static bool IsFanTranslation(string path)
        {
            if (path == null)
            {
                return false;
            }

            try
            {
                using var zip = ZipFile.OpenRead(path);

                var pages = zip.Entries
                    .Where(e => e.Length > 0 &&
                                ChapterVolumeAssembler.PageExtensions.Contains(Path.GetExtension(e.FullName)) &&
                                !ChapterVolumeAssembler.IsMacMetadata(e.FullName))
                    .Select(e => e.FullName);

                // A file whose own name says official is believed over its page folders' layout.
                return MangaVolumeParser.NamesOfficialSource(Path.GetFileName(path))
                    ? MoreThanHalf(pages, IsMarkedPage)
                    : NamesFanGroup(pages);
            }
            catch (Exception ex)
            {
                // Unreadable is not proof of anything: the import judges the file as it would have.
                Logger.Debug(ex, "Could not read the pages of {0}", path);
                return false;
            }
        }

        // More than half of the pages: a fan extra inside an official volume does not make the volume one.
        public static bool NamesFanGroup(IEnumerable<string> pages)
        {
            return MoreThanHalf(pages, p => IsMarkedPage(p) || IsFanLayout(p));
        }

        private static bool MoreThanHalf(IEnumerable<string> pages, Func<string, bool> condition)
        {
            var all = pages.ToList();

            return all.Count(condition) * 2 > all.Count;
        }

        private static bool IsMarkedPage(string page)
        {
            return QualityParser.IsFanTranslation(page) || QualityParser.IsScanlation(page);
        }

        private static bool IsFanLayout(string page)
        {
            return ChapterByGroupRegex.IsMatch(page) && !MangaVolumeParser.NamesOfficialSource(page);
        }
    }
}
