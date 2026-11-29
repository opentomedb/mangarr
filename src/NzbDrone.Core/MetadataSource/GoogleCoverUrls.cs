using System;
using System.Text.RegularExpressions;
using NzbDrone.Common.Extensions;

namespace NzbDrone.Core.MetadataSource
{
    // A Google Books cover URL asked at poster size (2026-09-24 for the series poster, 2026-11-28 for every
    // volume cover and for a cover kept from the stored row): books/content's `fife=w800` returns the SAME
    // picture scaled to at most the stored image -- 300x450 for a catalogue-only record, 800 px wide for a
    // publisher's scan -- never the grey "image not available" PNG that a synthesized zoom (zoom=2..6) gives
    // a catalogue record; on books/publisher/content it is the knob that reaches the scan at all (a record
    // served at 128 px for every zoom answers fife=w800 with the 800 px scan). `edge=curl` (the page-curl
    // overlay) is dropped. Any other URL, or one already sized, is returned as is.
    public static class GoogleCoverUrls
    {
        private static readonly Regex GoogleContentUrl = new Regex(@"^https?://books\.google\.com/books/(?:publisher/)?content\?", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex VolumeIdParameter = new Regex(@"[?&]id=([^&]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // The Google volume a cover URL belongs to (beta.9, 2026-11-28): the `id=` parameter of a books.google.com
        // content URL, null for any other URL. Two forms of one cover (edge=curl, fife=w800, another imgtk token)
        // name the same record.
        public static string VolumeId(string url)
        {
            if (url.IsNullOrWhiteSpace() || !GoogleContentUrl.IsMatch(url))
            {
                return null;
            }

            var match = VolumeIdParameter.Match(url);

            return match.Success ? match.Groups[1].Value : null;
        }

        public static string AtPosterSize(string url)
        {
            if (url.IsNullOrWhiteSpace() || !GoogleContentUrl.IsMatch(url) || url.Contains("fife=", StringComparison.OrdinalIgnoreCase))
            {
                return url;
            }

            return url.Replace("&edge=curl", string.Empty) + "&fife=w800";
        }
    }
}
