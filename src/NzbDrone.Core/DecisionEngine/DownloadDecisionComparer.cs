using System;
using System.Collections.Generic;
using System.Linq;
using NzbDrone.Core.Books;
using NzbDrone.Core.Books.Chapters;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.Indexers;
using NzbDrone.Core.Parser;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Profiles.Delay;
using NzbDrone.Core.Qualities;

namespace NzbDrone.Core.DecisionEngine
{
    public class DownloadDecisionComparer : IComparer<DownloadDecision>
    {
        private readonly IConfigService _configService;
        private readonly IDelayProfileService _delayProfileService;
        private readonly HashSet<int> _carriedAsVolumes;

        public delegate int CompareDelegate(DownloadDecision x, DownloadDecision y);
        public delegate int CompareDelegate<TSubject, TValue>(DownloadDecision x, DownloadDecision y);

        // decisions: the releases being ranked against each other (one series'). CompareBuiltFromChapters reads
        // from them which volumes some release carries as a volume.
        public DownloadDecisionComparer(IConfigService configService, IDelayProfileService delayProfileService, IEnumerable<DownloadDecision> decisions = null)
        {
            _configService = configService;
            _delayProfileService = delayProfileService;
            _carriedAsVolumes = (decisions ?? Enumerable.Empty<DownloadDecision>())
                .Select(d => d.RemoteBook)
                .Where(r => r.ParsedBookInfo.Quality?.Quality != Quality.CbzFanTranslation && r.ParsedBookInfo.Quality?.Quality != Quality.CbzChapters)
                .SelectMany(r => r.Books.Select(b => b.Id).Except(BuiltFromChapters(r)))
                .ToHashSet();
        }

        public int Compare(DownloadDecision x, DownloadDecision y)
        {
            var comparers = new List<CompareDelegate>
            {
                CompareFanTranslation,
                CompareQuality,
                CompareBuiltFromChapters,
                CompareCustomFormatScore,
                CompareNamedSource,
                CompareProtocol,
                CompareIndexerPriority,
                CompareVolumeEvidence,
                ComparePeersIfTorrent,
                CompareBookCount,
                CompareAgeIfUsenet,
                CompareSize
            };

            return comparers.Select(comparer => comparer(x, y)).FirstOrDefault(result => result != 0);
        }

        private int CompareBy<TSubject, TValue>(TSubject left, TSubject right, Func<TSubject, TValue> funcValue)
            where TValue : IComparable<TValue>
        {
            var leftValue = funcValue(left);
            var rightValue = funcValue(right);

            return leftValue.CompareTo(rightValue);
        }

        private int CompareByReverse<TSubject, TValue>(TSubject left, TSubject right, Func<TSubject, TValue> funcValue)
            where TValue : IComparable<TValue>
        {
            return CompareBy(left, right, funcValue) * -1;
        }

        private int CompareAll(params int[] comparers)
        {
            return comparers.Select(comparer => comparer).FirstOrDefault(result => result != 0);
        }

        private int CompareIndexerPriority(DownloadDecision x, DownloadDecision y)
        {
            return CompareByReverse(x.RemoteBook.Release, y.RemoteBook.Release, release => release.IndexerPriority);
        }

        // Fan translations (2026-11-05): an official release always outranks a fan copy, whatever order the
        // profile gives the qualities (the user may drag the fan quality up).
        private int CompareFanTranslation(DownloadDecision x, DownloadDecision y)
        {
            return CompareBy(x.RemoteBook, y.RemoteBook, remoteBook => remoteBook.ParsedBookInfo.Quality.Quality != Quality.CbzFanTranslation);
        }

        // Loose chapters in a pack (2026-12-08, final review): a pack maps the volumes past its own range from
        // the loose chapters its title announces, and builds them -- under the quality its title is graded as,
        // so it ties with a real copy and would win on book count. When another release in the comparison
        // carries one of those volumes as a volume (not a fan copy, not a chapter release), that is the better
        // copy of it: the pack goes behind every release that builds no such volume. One fixed key per
        // release, so the order stays consistent; with nobody carrying the volume the pack ranks as before.
        private int CompareBuiltFromChapters(DownloadDecision x, DownloadDecision y)
        {
            return CompareBy(x.RemoteBook, y.RemoteBook, remoteBook => !BuiltFromChapters(remoteBook).Any(_carriedAsVolumes.Contains));
        }

        private static IEnumerable<int> BuiltFromChapters(RemoteBook remoteBook)
        {
            return ChapterVolumePlanner.MappedFromPackChapters(remoteBook.ParsedBookInfo, remoteBook.Books).Select(b => b.Id);
        }

        private int CompareQuality(DownloadDecision x, DownloadDecision y)
        {
            // Light novels (2026-09): rank a release inside the profile of ITS media type (audio
            // releases in the audio profile). Both decisions in one comparison are for the same
            // series. ReleaseSearchService.DeDupeDecisions keys on the release guid, not on (book,
            // media type), so both classes of one volume survive it; ProcessDownloadDecisions then
            // skips a (book, media type) already grabbed, so a mixed-class pair only ever decides
            // which class is grabbed first.
            if (_configService.DownloadPropersAndRepacks == ProperDownloadTypes.DoNotPrefer)
            {
                return CompareBy(x.RemoteBook, y.RemoteBook, remoteBook => remoteBook.Author.QualityProfileFor(remoteBook.MediaType).GetIndex(remoteBook.ParsedBookInfo.Quality.Quality));
            }

            return CompareAll(CompareBy(x.RemoteBook, y.RemoteBook, remoteBook => remoteBook.Author.QualityProfileFor(remoteBook.MediaType).GetIndex(remoteBook.ParsedBookInfo.Quality.Quality)),
                           CompareBy(x.RemoteBook, y.RemoteBook, remoteBook => remoteBook.ParsedBookInfo.Quality.Revision));
        }

        private int CompareCustomFormatScore(DownloadDecision x, DownloadDecision y)
        {
            return CompareBy(x.RemoteBook, y.RemoteBook, remoteBook => remoteBook.CustomFormatScore);
        }

        // A bare name goes last (2026-12-29): an unlabelled fan copy grades CBZ like an official one, and only its
        // pages tell them apart, after the download. So of two comics of the same quality, the one whose name says
        // digital or names a publisher goes first. Nothing is refused: a bare name alone is taken as before.
        // Volume evidence weighs the same (CompareVolumeEvidence): "Series [Digital]" says nothing of what it holds,
        // so it only ties with a bare pack that does. One number per release keeps the order consistent.
        private int CompareNamedSource(DownloadDecision x, DownloadDecision y)
        {
            return CompareBy(x.RemoteBook, y.RemoteBook, remoteBook => remoteBook.MediaType != MediaType.Archive
                ? 0
                : (MangaVolumeParser.NamesOfficialSource(remoteBook.Release.Title) ? 1 : 0) + (HasVolumeEvidence(remoteBook) ? 1 : 0));
        }

        private int CompareProtocol(DownloadDecision x, DownloadDecision y)
        {
            var result = CompareBy(x.RemoteBook, y.RemoteBook, remoteBook =>
            {
                var delayProfile = _delayProfileService.BestForTags(remoteBook.Author.Tags);
                var downloadProtocol = remoteBook.Release.DownloadProtocol;
                return downloadProtocol == delayProfile.PreferredProtocol;
            });

            return result;
        }

        // Explicit volume evidence: a bounded pack ("Volumes 1 to 25") or a volume-tokened
        // single beats a tokenless whole-series batch whose actual contents are unverifiable
        // at grab time — open-ended batches are how a chapter rip got grabbed twice while
        // honest packs sat unpicked. Runs BEFORE the seeder comparison, which would
        // otherwise short-circuit this for any two torrents in different seeder buckets.
        private int CompareVolumeEvidence(DownloadDecision x, DownloadDecision y)
        {
            return CompareBy(x.RemoteBook, y.RemoteBook, HasVolumeEvidence);
        }

        private static bool HasVolumeEvidence(RemoteBook remoteBook)
        {
            return remoteBook.ParsedBookInfo.VolumeNumber.HasValue ||
                   (remoteBook.ParsedBookInfo.VolumeEnd.HasValue && remoteBook.ParsedBookInfo.VolumeEnd < 9999);
        }

        private int CompareBookCount(DownloadDecision x, DownloadDecision y)
        {
            var discographyCompare = CompareBy(x.RemoteBook,
                y.RemoteBook,
                remoteBook => remoteBook.ParsedBookInfo.Discography);

            if (discographyCompare != 0)
            {
                return discographyCompare;
            }

            // Manga pack-first: prefer the release covering MORE volumes (a pack) over a
            // single-volume release. ProcessDownloadDecisions grabs the top decision first,
            // then IsBookProcessed dedupes the now-redundant single-volume releases it covers.
            // (Stock Mangarr preferred FEWER books via CompareByReverse; manga wants the pack.)
            return CompareBy(x.RemoteBook, y.RemoteBook, remoteBook => remoteBook.Books.Count);
        }

        private int ComparePeersIfTorrent(DownloadDecision x, DownloadDecision y)
        {
            // Different protocols should get caught when checking the preferred protocol,
            // since we're dealing with the same series in our comparisions
            if (x.RemoteBook.Release.DownloadProtocol != DownloadProtocol.Torrent ||
                y.RemoteBook.Release.DownloadProtocol != DownloadProtocol.Torrent)
            {
                return 0;
            }

            return CompareAll(
                CompareBy(x.RemoteBook, y.RemoteBook, remoteBook =>
                {
                    var seeders = TorrentInfo.GetSeeders(remoteBook.Release);

                    return seeders.HasValue && seeders.Value > 0 ? Math.Round(Math.Log10(seeders.Value)) : 0;
                }),
                CompareBy(x.RemoteBook, y.RemoteBook, remoteBook =>
                {
                    var peers = TorrentInfo.GetPeers(remoteBook.Release);

                    return peers.HasValue && peers.Value > 0 ? Math.Round(Math.Log10(peers.Value)) : 0;
                }));
        }

        private int CompareAgeIfUsenet(DownloadDecision x, DownloadDecision y)
        {
            if (x.RemoteBook.Release.DownloadProtocol != DownloadProtocol.Usenet ||
                y.RemoteBook.Release.DownloadProtocol != DownloadProtocol.Usenet)
            {
                return 0;
            }

            return CompareBy(x.RemoteBook, y.RemoteBook, remoteBook =>
            {
                var ageHours = remoteBook.Release.AgeHours;
                var age = remoteBook.Release.Age;

                if (ageHours < 1)
                {
                    return 1000;
                }

                if (ageHours <= 24)
                {
                    return 100;
                }

                if (age <= 7)
                {
                    return 10;
                }

                return 1;
            });
        }

        private int CompareSize(DownloadDecision x, DownloadDecision y)
        {
            // TODO: Is smaller better? Smaller for usenet could mean no par2 files.
            return CompareBy(x.RemoteBook, y.RemoteBook, remoteBook => remoteBook.Release.Size.Round(200.Megabytes()));
        }
    }
}
