using System;
using System.Collections.Generic;
using System.Linq;
using FizzWare.NBuilder;
using FluentAssertions;
using Moq;
using NUnit.Framework;
using NzbDrone.Common.Extensions;
using NzbDrone.Core.Books;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.DecisionEngine;
using NzbDrone.Core.Indexers;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Profiles.Delay;
using NzbDrone.Core.Profiles.Qualities;
using NzbDrone.Core.Qualities;
using NzbDrone.Core.Test.Framework;

namespace NzbDrone.Core.Test.DecisionEngineTests
{
    [TestFixture]
    public class PrioritizeDownloadDecisionFixture : CoreTest<DownloadDecisionPriorizationService>
    {
        [SetUp]
        public void Setup()
        {
            GivenPreferredDownloadProtocol(DownloadProtocol.Usenet);
        }

        private Book GivenBook(int id)
        {
            return Builder<Book>.CreateNew()
                            .With(e => e.Id = id)
                            .Build();
        }

        private RemoteBook GivenRemoteBook(List<Book> books, QualityModel quality, int age = 0, long size = 0, DownloadProtocol downloadProtocol = DownloadProtocol.Usenet, int indexerPriority = 25)
        {
            var remoteBook = new RemoteBook();
            remoteBook.ParsedBookInfo = new ParsedBookInfo();
            remoteBook.ParsedBookInfo.Quality = quality;

            remoteBook.Books = new List<Book>();
            remoteBook.Books.AddRange(books);

            remoteBook.Release = new ReleaseInfo();
            remoteBook.Release.PublishDate = DateTime.Now.AddDays(-age);
            remoteBook.Release.Size = size;
            remoteBook.Release.DownloadProtocol = downloadProtocol;
            remoteBook.Release.IndexerPriority = indexerPriority;

            remoteBook.Author = Builder<Author>.CreateNew()
                                                .With(e => e.QualityProfile = new QualityProfile
                                                {
                                                    Items = Qualities.QualityFixture.GetDefaultQualities()
                                                }).Build();

            remoteBook.DownloadAllowed = true;

            return remoteBook;
        }

        private void GivenPreferredDownloadProtocol(DownloadProtocol downloadProtocol)
        {
            Mocker.GetMock<IDelayProfileService>()
                  .Setup(s => s.BestForTags(It.IsAny<HashSet<int>>()))
                  .Returns(new DelayProfile
                  {
                      PreferredProtocol = downloadProtocol
                  });
        }

        // Fan translations (2026-11-05): an official release always ranks first, even on a profile that
        // ranks the fan quality higher, and whatever the protocol and indexer priority say.
        [Test]
        public void an_official_release_beats_a_fan_translation_even_when_the_profile_ranks_fan_higher()
        {
            var fan = GivenRemoteBook(new List<Book> { GivenBook(1) }, new QualityModel(Quality.CbzFanTranslation), downloadProtocol: DownloadProtocol.Usenet, indexerPriority: 1);
            var official = GivenRemoteBook(new List<Book> { GivenBook(1) }, new QualityModel(Quality.CBZ), downloadProtocol: DownloadProtocol.Torrent, indexerPriority: 50);

            foreach (var remoteBook in new[] { fan, official })
            {
                remoteBook.Author.QualityProfile = new QualityProfile
                {
                    Items = new List<QualityProfileQualityItem>
                    {
                        new QualityProfileQualityItem { Quality = Quality.CBZ, Allowed = true },
                        new QualityProfileQualityItem { Quality = Quality.CbzFanTranslation, Allowed = true }
                    }
                };
            }

            var decisions = new List<DownloadDecision> { new DownloadDecision(fan), new DownloadDecision(official) };

            Subject.PrioritizeDecisions(decisions).First().RemoteBook.ParsedBookInfo.Quality.Quality.Should().Be(Quality.CBZ);
            Subject.PrioritizeDecisions(Enumerable.Reverse(decisions).ToList()).First().RemoteBook.ParsedBookInfo.Quality.Quality.Should().Be(Quality.CBZ);
        }

        // A bare name goes last (2026-12-29): between releases of the same quality, the one that says it is a
        // digital copy or names its publisher is taken first, whatever the protocol and the indexer.
        [TestCase("Sample Series v01 (2023) (Digital) (group)")]
        [TestCase("Sample Series (2020) [Yen Press] [CBZ]")]
        [TestCase("VIZ.Media.-.Sample.Series.Vol.01.2020.eBook-GROUP")]
        public void a_release_that_names_its_source_beats_a_bare_name(string named)
        {
            var bare = GivenRemoteBook(new List<Book> { GivenBook(1) }, new QualityModel(Quality.CBZ), downloadProtocol: DownloadProtocol.Usenet, indexerPriority: 1);
            var official = GivenRemoteBook(new List<Book> { GivenBook(1) }, new QualityModel(Quality.CBZ), downloadProtocol: DownloadProtocol.Torrent, indexerPriority: 50);
            bare.Release.Title = "Sample Series Vol. 1";
            official.Release.Title = named;

            foreach (var remoteBook in new[] { bare, official })
            {
                remoteBook.MediaType = MediaType.Archive;
            }

            var decisions = new List<DownloadDecision> { new DownloadDecision(bare), new DownloadDecision(official) };

            Subject.PrioritizeDecisions(decisions).First().RemoteBook.Should().Be(official);
            Subject.PrioritizeDecisions(Enumerable.Reverse(decisions).ToList()).First().RemoteBook.Should().Be(official);
        }

        // A name that says digital but no volumes is no better than a bare one that says which volumes it holds:
        // the contents of a batch without numbers are unknown until it is downloaded.
        [Test]
        public void a_digital_batch_without_volumes_does_not_beat_a_bounded_pack()
        {
            var batch = GivenRemoteBook(new List<Book> { GivenBook(1), GivenBook(2) }, new QualityModel(Quality.CBZ));
            var pack = GivenRemoteBook(new List<Book> { GivenBook(1), GivenBook(2) }, new QualityModel(Quality.CBZ));
            batch.Release.Title = "Sample Series [Digital]";
            batch.ParsedBookInfo.VolumeStart = 1;
            batch.ParsedBookInfo.VolumeEnd = 9999;
            pack.Release.Title = "Sample Series v01-02 (2020)";
            pack.ParsedBookInfo.VolumeStart = 1;
            pack.ParsedBookInfo.VolumeEnd = 2;
            batch.MediaType = pack.MediaType = MediaType.Archive;

            Subject.PrioritizeDecisions(new List<DownloadDecision> { new DownloadDecision(batch), new DownloadDecision(pack) }).First().RemoteBook.Should().Be(pack);
        }

        // Only comics: an ebook or audiobook rarely says "digital", and a fan copy of one is not this problem.
        [Test]
        public void a_bare_ebook_name_ranks_as_before()
        {
            var bare = GivenRemoteBook(new List<Book> { GivenBook(1) }, new QualityModel(Quality.EPUB), downloadProtocol: DownloadProtocol.Usenet);
            var named = GivenRemoteBook(new List<Book> { GivenBook(1) }, new QualityModel(Quality.EPUB), downloadProtocol: DownloadProtocol.Torrent);
            bare.Release.Title = "Sample Series Vol. 1";
            named.Release.Title = "Sample Series Vol. 1 [Yen Press]";

            foreach (var remoteBook in new[] { bare, named })
            {
                remoteBook.MediaType = MediaType.Ebook;
            }

            Subject.PrioritizeDecisions(new List<DownloadDecision> { new DownloadDecision(named), new DownloadDecision(bare) }).First().RemoteBook.Should().Be(bare);
        }

        // Loose chapters in a pack (2026-12-08, final review): a pack maps the volumes past its own range from the
        // loose chapters its title announces ("v01-04 + 141-150"), and builds them. A release that carries such a
        // volume as a volume is the better copy of it and goes first, whatever book counts and indexer priorities
        // say; with no such release the pack ranks as it always did.
        private List<Book> GivenVolumes(int count)
        {
            return Enumerable.Range(1, count).Select(n =>
            {
                var book = GivenBook(n);
                book.VolumeNumber = n;

                return book;
            }).ToList();
        }

        private RemoteBook GivenChapterPack(List<Book> mapped, int volumeEnd, int indexerPriority = 25)
        {
            var pack = GivenRemoteBook(mapped, new QualityModel(Quality.CBZ), indexerPriority: indexerPriority);
            pack.ParsedBookInfo.VolumeStart = 1;
            pack.ParsedBookInfo.VolumeEnd = volumeEnd;
            pack.ParsedBookInfo.PackChapters = new ChapterRange { Start = 141, End = 150, IsDigital = true };

            return pack;
        }

        private RemoteBook GivenSingle(Book book, Quality quality, int indexerPriority = 25)
        {
            var single = GivenRemoteBook(new List<Book> { book }, new QualityModel(quality), indexerPriority: indexerPriority);
            single.ParsedBookInfo.VolumeNumber = book.VolumeNumber;

            return single;
        }

        private void FirstShouldBe(RemoteBook expected, params RemoteBook[] releases)
        {
            var decisions = releases.Select(r => new DownloadDecision(r)).ToList();

            Subject.PrioritizeDecisions(decisions).First().RemoteBook.Should().BeSameAs(expected);
            Subject.PrioritizeDecisions(Enumerable.Reverse(decisions).ToList()).First().RemoteBook.Should().BeSameAs(expected);
        }

        [Test]
        public void a_release_carrying_a_volume_goes_before_a_pack_that_would_build_it_from_chapters()
        {
            var series = GivenVolumes(5);
            var chapterPack = GivenChapterPack(series, 4, indexerPriority: 1);
            var single = GivenSingle(series[4], Quality.CBZ, indexerPriority: 50);

            FirstShouldBe(single, chapterPack, single);
        }

        [Test]
        public void a_pack_carrying_every_volume_goes_before_a_pack_that_would_build_the_last_from_chapters()
        {
            var series = GivenVolumes(5);
            var chapterPack = GivenChapterPack(series, 4, indexerPriority: 1);
            var fullPack = GivenRemoteBook(series, new QualityModel(Quality.CBZ), indexerPriority: 50);
            fullPack.ParsedBookInfo.VolumeStart = 1;
            fullPack.ParsedBookInfo.VolumeEnd = 5;

            FirstShouldBe(fullPack, chapterPack, fullPack);
        }

        // Vol. 5 is carried by nobody: the pack is the only way to it, and pack-first stands (it covers more volumes).
        [Test]
        public void a_pack_that_builds_a_volume_no_other_release_carries_keeps_its_place()
        {
            var series = GivenVolumes(5);
            var chapterPack = GivenChapterPack(series, 4);
            var single = GivenSingle(series[1], Quality.CBZ);

            FirstShouldBe(chapterPack, chapterPack, single);
        }

        // A fan copy of Vol. 5 is not that volume as a volume: it does not push the official pack behind the
        // unrelated single it would otherwise beat on indexer priority.
        [Test]
        public void a_fan_translation_of_the_volume_does_not_push_the_pack_back()
        {
            var series = GivenVolumes(5);
            var chapterPack = GivenChapterPack(series, 4, indexerPriority: 1);
            var fan = GivenSingle(series[4], Quality.CbzFanTranslation, indexerPriority: 1);
            var unrelated = GivenSingle(series[1], Quality.CBZ, indexerPriority: 50);

            FirstShouldBe(chapterPack, chapterPack, fan, unrelated);
        }

        // Nor does another release that would only build it: a chapter release of the same volume.
        [Test]
        public void a_chapter_release_of_the_volume_does_not_push_the_pack_back()
        {
            var series = GivenVolumes(5);
            var chapterPack = GivenChapterPack(series, 4, indexerPriority: 1);
            var chapters = GivenSingle(series[4], Quality.CbzChapters, indexerPriority: 1);
            chapters.ParsedBookInfo.VolumeNumber = null;
            chapters.ParsedBookInfo.ChapterRange = new ChapterRange { Start = 141, End = 150, IsDigital = true };
            var unrelated = GivenSingle(series[1], Quality.CBZ, indexerPriority: 50);

            foreach (var release in new[] { chapterPack, chapters, unrelated })
            {
                release.Author.QualityProfile = new QualityProfile
                {
                    Items = new List<QualityProfileQualityItem>
                    {
                        new QualityProfileQualityItem { Quality = Quality.CbzChapters, Allowed = true },
                        new QualityProfileQualityItem { Quality = Quality.CBZ, Allowed = true }
                    }
                };
            }

            FirstShouldBe(chapterPack, chapterPack, chapters, unrelated);
        }

        [Test]
        public void should_put_reals_before_non_reals()
        {
            var remoteBook1 = GivenRemoteBook(new List<Book> { GivenBook(1) }, new QualityModel(Quality.MP3, new Revision(version: 1, real: 0)));
            var remoteBook2 = GivenRemoteBook(new List<Book> { GivenBook(1) }, new QualityModel(Quality.MP3, new Revision(version: 1, real: 1)));

            var decisions = new List<DownloadDecision>();
            decisions.Add(new DownloadDecision(remoteBook1));
            decisions.Add(new DownloadDecision(remoteBook2));

            var qualifiedReports = Subject.PrioritizeDecisions(decisions);
            qualifiedReports.First().RemoteBook.ParsedBookInfo.Quality.Revision.Real.Should().Be(1);
        }

        [Test]
        public void should_put_propers_before_non_propers()
        {
            var remoteBook1 = GivenRemoteBook(new List<Book> { GivenBook(1) }, new QualityModel(Quality.MP3, new Revision(version: 1)));
            var remoteBook2 = GivenRemoteBook(new List<Book> { GivenBook(1) }, new QualityModel(Quality.MP3, new Revision(version: 2)));

            var decisions = new List<DownloadDecision>();
            decisions.Add(new DownloadDecision(remoteBook1));
            decisions.Add(new DownloadDecision(remoteBook2));

            var qualifiedReports = Subject.PrioritizeDecisions(decisions);
            qualifiedReports.First().RemoteBook.ParsedBookInfo.Quality.Revision.Version.Should().Be(2);
        }

        [Test]
        public void should_put_higher_quality_before_lower()
        {
            var remoteBook1 = GivenRemoteBook(new List<Book> { GivenBook(1) }, new QualityModel(Quality.MP3));
            var remoteBook2 = GivenRemoteBook(new List<Book> { GivenBook(1) }, new QualityModel(Quality.MP3));

            var decisions = new List<DownloadDecision>();
            decisions.Add(new DownloadDecision(remoteBook1));
            decisions.Add(new DownloadDecision(remoteBook2));

            var qualifiedReports = Subject.PrioritizeDecisions(decisions);
            qualifiedReports.First().RemoteBook.ParsedBookInfo.Quality.Quality.Should().Be(Quality.MP3);
        }

        [Test]
        public void should_order_by_age_then_largest_rounded_to_200mb()
        {
            var remoteBookSd = GivenRemoteBook(new List<Book> { GivenBook(1) }, new QualityModel(Quality.MP3), size: 100.Megabytes(), age: 1);
            var remoteBookHdSmallOld = GivenRemoteBook(new List<Book> { GivenBook(1) }, new QualityModel(Quality.MP3), size: 1200.Megabytes(), age: 1000);
            var remoteBookSmallYoung = GivenRemoteBook(new List<Book> { GivenBook(1) }, new QualityModel(Quality.MP3), size: 1250.Megabytes(), age: 10);
            var remoteBookHdLargeYoung = GivenRemoteBook(new List<Book> { GivenBook(1) }, new QualityModel(Quality.MP3), size: 3000.Megabytes(), age: 1);

            var decisions = new List<DownloadDecision>();
            decisions.Add(new DownloadDecision(remoteBookSd));
            decisions.Add(new DownloadDecision(remoteBookHdSmallOld));
            decisions.Add(new DownloadDecision(remoteBookSmallYoung));
            decisions.Add(new DownloadDecision(remoteBookHdLargeYoung));

            var qualifiedReports = Subject.PrioritizeDecisions(decisions);
            qualifiedReports.First().RemoteBook.Should().Be(remoteBookHdLargeYoung);
        }

        [Test]
        public void should_order_by_youngest()
        {
            var remoteBook1 = GivenRemoteBook(new List<Book> { GivenBook(1) }, new QualityModel(Quality.MP3), age: 10);
            var remoteBook2 = GivenRemoteBook(new List<Book> { GivenBook(1) }, new QualityModel(Quality.MP3), age: 5);

            var decisions = new List<DownloadDecision>();
            decisions.Add(new DownloadDecision(remoteBook1));
            decisions.Add(new DownloadDecision(remoteBook2));

            var qualifiedReports = Subject.PrioritizeDecisions(decisions);
            qualifiedReports.First().RemoteBook.Should().Be(remoteBook2);
        }

        [Test]
        public void should_not_throw_if_no_books_are_found()
        {
            var remoteBook1 = GivenRemoteBook(new List<Book> { GivenBook(1) }, new QualityModel(Quality.MP3), size: 500.Megabytes());
            var remoteBook2 = GivenRemoteBook(new List<Book> { GivenBook(1) }, new QualityModel(Quality.MP3), size: 500.Megabytes());

            remoteBook1.Books = new List<Book>();

            var decisions = new List<DownloadDecision>();
            decisions.Add(new DownloadDecision(remoteBook1));
            decisions.Add(new DownloadDecision(remoteBook2));

            Subject.PrioritizeDecisions(decisions);
        }

        [Test]
        public void should_put_usenet_above_torrent_when_usenet_is_preferred()
        {
            GivenPreferredDownloadProtocol(DownloadProtocol.Usenet);

            var remoteBook1 = GivenRemoteBook(new List<Book> { GivenBook(1) }, new QualityModel(Quality.MP3), downloadProtocol: DownloadProtocol.Torrent);
            var remoteBook2 = GivenRemoteBook(new List<Book> { GivenBook(1) }, new QualityModel(Quality.MP3), downloadProtocol: DownloadProtocol.Usenet);

            var decisions = new List<DownloadDecision>();
            decisions.Add(new DownloadDecision(remoteBook1));
            decisions.Add(new DownloadDecision(remoteBook2));

            var qualifiedReports = Subject.PrioritizeDecisions(decisions);
            qualifiedReports.First().RemoteBook.Release.DownloadProtocol.Should().Be(DownloadProtocol.Usenet);
        }

        [Test]
        public void should_put_torrent_above_usenet_when_torrent_is_preferred()
        {
            GivenPreferredDownloadProtocol(DownloadProtocol.Torrent);

            var remoteBook1 = GivenRemoteBook(new List<Book> { GivenBook(1) }, new QualityModel(Quality.MP3), downloadProtocol: DownloadProtocol.Torrent);
            var remoteBook2 = GivenRemoteBook(new List<Book> { GivenBook(1) }, new QualityModel(Quality.MP3), downloadProtocol: DownloadProtocol.Usenet);

            var decisions = new List<DownloadDecision>();
            decisions.Add(new DownloadDecision(remoteBook1));
            decisions.Add(new DownloadDecision(remoteBook2));

            var qualifiedReports = Subject.PrioritizeDecisions(decisions);
            qualifiedReports.First().RemoteBook.Release.DownloadProtocol.Should().Be(DownloadProtocol.Torrent);
        }

        [Test]
        public void should_prefer_discography_pack_above_single_book()
        {
            var remoteBook1 = GivenRemoteBook(new List<Book> { GivenBook(1), GivenBook(2) }, new QualityModel(Quality.FLAC));
            var remoteBook2 = GivenRemoteBook(new List<Book> { GivenBook(1) }, new QualityModel(Quality.FLAC));

            remoteBook1.ParsedBookInfo.Discography = true;

            var decisions = new List<DownloadDecision>();
            decisions.Add(new DownloadDecision(remoteBook1));
            decisions.Add(new DownloadDecision(remoteBook2));

            var qualifiedReports = Subject.PrioritizeDecisions(decisions);
            qualifiedReports.First().RemoteBook.ParsedBookInfo.Discography.Should().BeTrue();
        }

        [Test]
        public void should_prefer_quality_over_discography_pack()
        {
            var remoteBook1 = GivenRemoteBook(new List<Book> { GivenBook(1), GivenBook(2) }, new QualityModel(Quality.MP3));
            var remoteBook2 = GivenRemoteBook(new List<Book> { GivenBook(1) }, new QualityModel(Quality.FLAC));

            remoteBook1.ParsedBookInfo.Discography = true;

            var decisions = new List<DownloadDecision>();
            decisions.Add(new DownloadDecision(remoteBook1));
            decisions.Add(new DownloadDecision(remoteBook2));

            var qualifiedReports = Subject.PrioritizeDecisions(decisions);
            qualifiedReports.First().RemoteBook.ParsedBookInfo.Discography.Should().BeFalse();
        }

        [Test]
        public void should_prefer_multi_volume_pack_over_single_book()
        {
            // Manga pack-first: with everything else equal, the release covering MORE volumes
            // (a pack) wins so it is grabbed first and the singles it covers are then deduped.
            // The single is added first to prove ordering comes from the comparator, not the list.
            var pack = GivenRemoteBook(new List<Book> { GivenBook(1), GivenBook(2), GivenBook(3) }, new QualityModel(Quality.CBZ));
            var single = GivenRemoteBook(new List<Book> { GivenBook(1) }, new QualityModel(Quality.CBZ));

            var decisions = new List<DownloadDecision>();
            decisions.Add(new DownloadDecision(single));
            decisions.Add(new DownloadDecision(pack));

            var qualifiedReports = Subject.PrioritizeDecisions(decisions);
            qualifiedReports.First().RemoteBook.Books.Count.Should().Be(pack.Books.Count);
        }

        [Test]
        public void should_prefer_releases_with_more_seeders()
        {
            var remoteBook1 = GivenRemoteBook(new List<Book> { GivenBook(1) }, new QualityModel(Quality.MP3));
            var remoteBook2 = GivenRemoteBook(new List<Book> { GivenBook(1) }, new QualityModel(Quality.MP3));

            var torrentInfo1 = new TorrentInfo();
            torrentInfo1.PublishDate = DateTime.Now;
            torrentInfo1.Size = 0;
            torrentInfo1.DownloadProtocol = DownloadProtocol.Torrent;
            torrentInfo1.Seeders = 10;

            var torrentInfo2 = torrentInfo1.JsonClone();
            torrentInfo2.Seeders = 100;

            remoteBook1.Release = torrentInfo1;
            remoteBook2.Release = torrentInfo2;

            var decisions = new List<DownloadDecision>();
            decisions.Add(new DownloadDecision(remoteBook1));
            decisions.Add(new DownloadDecision(remoteBook2));

            var qualifiedReports = Subject.PrioritizeDecisions(decisions);
            ((TorrentInfo)qualifiedReports.First().RemoteBook.Release).Seeders.Should().Be(torrentInfo2.Seeders);
        }

        [Test]
        public void should_prefer_releases_with_more_peers_given_equal_number_of_seeds()
        {
            var remoteBook1 = GivenRemoteBook(new List<Book> { GivenBook(1) }, new QualityModel(Quality.MP3));
            var remoteBook2 = GivenRemoteBook(new List<Book> { GivenBook(1) }, new QualityModel(Quality.MP3));

            var torrentInfo1 = new TorrentInfo();
            torrentInfo1.PublishDate = DateTime.Now;
            torrentInfo1.Size = 0;
            torrentInfo1.DownloadProtocol = DownloadProtocol.Torrent;
            torrentInfo1.Seeders = 10;
            torrentInfo1.Peers = 10;

            var torrentInfo2 = torrentInfo1.JsonClone();
            torrentInfo2.Peers = 100;

            remoteBook1.Release = torrentInfo1;
            remoteBook2.Release = torrentInfo2;

            var decisions = new List<DownloadDecision>();
            decisions.Add(new DownloadDecision(remoteBook1));
            decisions.Add(new DownloadDecision(remoteBook2));

            var qualifiedReports = Subject.PrioritizeDecisions(decisions);
            ((TorrentInfo)qualifiedReports.First().RemoteBook.Release).Peers.Should().Be(torrentInfo2.Peers);
        }

        [Test]
        public void should_prefer_releases_with_more_peers_no_seeds()
        {
            var remoteBook1 = GivenRemoteBook(new List<Book> { GivenBook(1) }, new QualityModel(Quality.MP3));
            var remoteBook2 = GivenRemoteBook(new List<Book> { GivenBook(1) }, new QualityModel(Quality.MP3));

            var torrentInfo1 = new TorrentInfo();
            torrentInfo1.PublishDate = DateTime.Now;
            torrentInfo1.Size = 0;
            torrentInfo1.DownloadProtocol = DownloadProtocol.Torrent;
            torrentInfo1.Seeders = 0;
            torrentInfo1.Peers = 10;

            var torrentInfo2 = torrentInfo1.JsonClone();
            torrentInfo2.Seeders = 0;
            torrentInfo2.Peers = 100;

            remoteBook1.Release = torrentInfo1;
            remoteBook2.Release = torrentInfo2;

            var decisions = new List<DownloadDecision>();
            decisions.Add(new DownloadDecision(remoteBook1));
            decisions.Add(new DownloadDecision(remoteBook2));

            var qualifiedReports = Subject.PrioritizeDecisions(decisions);
            ((TorrentInfo)qualifiedReports.First().RemoteBook.Release).Peers.Should().Be(torrentInfo2.Peers);
        }

        [Test]
        public void should_prefer_first_release_if_peers_and_size_are_too_similar()
        {
            var remoteBook1 = GivenRemoteBook(new List<Book> { GivenBook(1) }, new QualityModel(Quality.MP3));
            var remoteBook2 = GivenRemoteBook(new List<Book> { GivenBook(1) }, new QualityModel(Quality.MP3));

            var torrentInfo1 = new TorrentInfo();
            torrentInfo1.PublishDate = DateTime.Now;
            torrentInfo1.DownloadProtocol = DownloadProtocol.Torrent;
            torrentInfo1.Seeders = 1000;
            torrentInfo1.Peers = 10;
            torrentInfo1.Size = 200.Megabytes();

            var torrentInfo2 = torrentInfo1.JsonClone();
            torrentInfo2.Seeders = 1100;
            torrentInfo2.Peers = 10;
            torrentInfo1.Size = 250.Megabytes();

            remoteBook1.Release = torrentInfo1;
            remoteBook2.Release = torrentInfo2;

            var decisions = new List<DownloadDecision>();
            decisions.Add(new DownloadDecision(remoteBook1));
            decisions.Add(new DownloadDecision(remoteBook2));

            var qualifiedReports = Subject.PrioritizeDecisions(decisions);
            ((TorrentInfo)qualifiedReports.First().RemoteBook.Release).Should().Be(torrentInfo1);
        }

        [Test]
        public void should_prefer_first_release_if_age_and_size_are_too_similar()
        {
            var remoteBook1 = GivenRemoteBook(new List<Book> { GivenBook(1) }, new QualityModel(Quality.MP3));
            var remoteBook2 = GivenRemoteBook(new List<Book> { GivenBook(1) }, new QualityModel(Quality.MP3));

            remoteBook1.Release.PublishDate = DateTime.UtcNow.AddDays(-100);
            remoteBook1.Release.Size = 200.Megabytes();

            remoteBook2.Release.PublishDate = DateTime.UtcNow.AddDays(-150);
            remoteBook2.Release.Size = 250.Megabytes();

            var decisions = new List<DownloadDecision>();
            decisions.Add(new DownloadDecision(remoteBook1));
            decisions.Add(new DownloadDecision(remoteBook2));

            var qualifiedReports = Subject.PrioritizeDecisions(decisions);
            qualifiedReports.First().RemoteBook.Release.Should().Be(remoteBook1.Release);
        }

        [Test]
        public void should_prefer_quality_over_the_number_of_peers()
        {
            var remoteBook1 = GivenRemoteBook(new List<Book> { GivenBook(1) }, new QualityModel(Quality.MP3));
            var remoteBook2 = GivenRemoteBook(new List<Book> { GivenBook(1) }, new QualityModel(Quality.ZIP));

            var torrentInfo1 = new TorrentInfo();
            torrentInfo1.PublishDate = DateTime.Now;
            torrentInfo1.DownloadProtocol = DownloadProtocol.Torrent;
            torrentInfo1.Seeders = 100;
            torrentInfo1.Peers = 10;
            torrentInfo1.Size = 200.Megabytes();

            var torrentInfo2 = torrentInfo1.JsonClone();
            torrentInfo2.Seeders = 1100;
            torrentInfo2.Peers = 10;
            torrentInfo1.Size = 250.Megabytes();

            remoteBook1.Release = torrentInfo1;
            remoteBook2.Release = torrentInfo2;

            var decisions = new List<DownloadDecision>();
            decisions.Add(new DownloadDecision(remoteBook1));
            decisions.Add(new DownloadDecision(remoteBook2));

            var qualifiedReports = Subject.PrioritizeDecisions(decisions);
            ((TorrentInfo)qualifiedReports.First().RemoteBook.Release).Should().Be(torrentInfo1);
        }

        [Test]
        public void should_put_higher_quality_before_lower_always()
        {
            var remoteBook1 = GivenRemoteBook(new List<Book> { GivenBook(1) }, new QualityModel(Quality.MP3));
            var remoteBook2 = GivenRemoteBook(new List<Book> { GivenBook(1) }, new QualityModel(Quality.MP3));

            var decisions = new List<DownloadDecision>();
            decisions.Add(new DownloadDecision(remoteBook1));
            decisions.Add(new DownloadDecision(remoteBook2));

            var qualifiedReports = Subject.PrioritizeDecisions(decisions);
            qualifiedReports.First().RemoteBook.ParsedBookInfo.Quality.Quality.Should().Be(Quality.MP3);
        }

        [Test]
        public void should_prefer_higher_score_over_lower_score()
        {
            var remoteBook1 = GivenRemoteBook(new List<Book> { GivenBook(1) }, new QualityModel(Quality.FLAC));
            var remoteBook2 = GivenRemoteBook(new List<Book> { GivenBook(1) }, new QualityModel(Quality.FLAC));

            remoteBook1.CustomFormatScore = 10;
            remoteBook2.CustomFormatScore = 0;

            var decisions = new List<DownloadDecision>();
            decisions.Add(new DownloadDecision(remoteBook1));
            decisions.Add(new DownloadDecision(remoteBook2));

            var qualifiedReports = Subject.PrioritizeDecisions(decisions);
            qualifiedReports.First().RemoteBook.CustomFormatScore.Should().Be(10);
        }

        [Test]
        public void should_prefer_proper_over_score_when_download_propers_is_prefer_and_upgrade()
        {
            Mocker.GetMock<IConfigService>()
                  .Setup(s => s.DownloadPropersAndRepacks)
                  .Returns(ProperDownloadTypes.PreferAndUpgrade);

            var remoteBook1 = GivenRemoteBook(new List<Book> { GivenBook(1) }, new QualityModel(Quality.FLAC, new Revision(1)));
            var remoteBook2 = GivenRemoteBook(new List<Book> { GivenBook(1) }, new QualityModel(Quality.FLAC, new Revision(2)));

            remoteBook1.CustomFormatScore = 10;
            remoteBook2.CustomFormatScore = 0;

            var decisions = new List<DownloadDecision>();
            decisions.Add(new DownloadDecision(remoteBook1));
            decisions.Add(new DownloadDecision(remoteBook2));

            var qualifiedReports = Subject.PrioritizeDecisions(decisions);
            qualifiedReports.First().RemoteBook.ParsedBookInfo.Quality.Revision.Version.Should().Be(2);
        }

        [Test]
        public void should_prefer_proper_over_score_when_download_propers_is_do_not_upgrade()
        {
            Mocker.GetMock<IConfigService>()
                  .Setup(s => s.DownloadPropersAndRepacks)
                  .Returns(ProperDownloadTypes.DoNotUpgrade);

            var remoteBook1 = GivenRemoteBook(new List<Book> { GivenBook(1) }, new QualityModel(Quality.FLAC, new Revision(1)));
            var remoteBook2 = GivenRemoteBook(new List<Book> { GivenBook(1) }, new QualityModel(Quality.FLAC, new Revision(2)));

            remoteBook1.CustomFormatScore = 10;
            remoteBook2.CustomFormatScore = 0;

            var decisions = new List<DownloadDecision>();
            decisions.Add(new DownloadDecision(remoteBook1));
            decisions.Add(new DownloadDecision(remoteBook2));

            var qualifiedReports = Subject.PrioritizeDecisions(decisions);
            qualifiedReports.First().RemoteBook.ParsedBookInfo.Quality.Revision.Version.Should().Be(2);
        }

        [Test]
        public void should_prefer_score_over_proper_when_download_propers_is_do_not_prefer()
        {
            Mocker.GetMock<IConfigService>()
                  .Setup(s => s.DownloadPropersAndRepacks)
                  .Returns(ProperDownloadTypes.DoNotPrefer);

            var remoteBook1 = GivenRemoteBook(new List<Book> { GivenBook(1) }, new QualityModel(Quality.FLAC, new Revision(1)));
            var remoteBook2 = GivenRemoteBook(new List<Book> { GivenBook(1) }, new QualityModel(Quality.FLAC, new Revision(2)));

            remoteBook1.CustomFormatScore = 10;
            remoteBook2.CustomFormatScore = 0;

            var decisions = new List<DownloadDecision>();
            decisions.Add(new DownloadDecision(remoteBook1));
            decisions.Add(new DownloadDecision(remoteBook2));

            var qualifiedReports = Subject.PrioritizeDecisions(decisions);
            qualifiedReports.First().RemoteBook.ParsedBookInfo.Quality.Quality.Should().Be(Quality.FLAC);
            qualifiedReports.First().RemoteBook.ParsedBookInfo.Quality.Revision.Version.Should().Be(1);
            qualifiedReports.First().RemoteBook.CustomFormatScore.Should().Be(10);
        }

        [Test]
        public void sort_download_decisions_based_on_indexer_priority()
        {
            var remoteBook1 = GivenRemoteBook(new List<Book> { GivenBook(1) }, new QualityModel(Quality.ZIP, new Revision(1)), indexerPriority: 25);
            var remoteBook2 = GivenRemoteBook(new List<Book> { GivenBook(1) }, new QualityModel(Quality.ZIP, new Revision(1)), indexerPriority: 50);
            var remoteBook3 = GivenRemoteBook(new List<Book> { GivenBook(1) }, new QualityModel(Quality.ZIP, new Revision(1)), indexerPriority: 1);

            var decisions = new List<DownloadDecision>();
            decisions.AddRange(new[] { new DownloadDecision(remoteBook1), new DownloadDecision(remoteBook2), new DownloadDecision(remoteBook3) });

            var qualifiedReports = Subject.PrioritizeDecisions(decisions);
            qualifiedReports.First().RemoteBook.Should().Be(remoteBook3);
            qualifiedReports.Skip(1).First().RemoteBook.Should().Be(remoteBook1);
            qualifiedReports.Last().RemoteBook.Should().Be(remoteBook2);
        }

        [Test]
        public void ensure_download_decisions_indexer_priority_is_not_perfered_over_quality()
        {
            var remoteBook1 = GivenRemoteBook(new List<Book> { GivenBook(1) }, new QualityModel(Quality.CBR, new Revision(1)), indexerPriority: 25);
            var remoteBook2 = GivenRemoteBook(new List<Book> { GivenBook(1) }, new QualityModel(Quality.ZIP, new Revision(1)), indexerPriority: 50);
            var remoteBook3 = GivenRemoteBook(new List<Book> { GivenBook(1) }, new QualityModel(Quality.PDF, new Revision(1)), indexerPriority: 1);
            var remoteBook4 = GivenRemoteBook(new List<Book> { GivenBook(1) }, new QualityModel(Quality.ZIP, new Revision(1)), indexerPriority: 25);

            var decisions = new List<DownloadDecision>();
            decisions.AddRange(new[] { new DownloadDecision(remoteBook1), new DownloadDecision(remoteBook2), new DownloadDecision(remoteBook3), new DownloadDecision(remoteBook4) });

            var qualifiedReports = Subject.PrioritizeDecisions(decisions);
            qualifiedReports.First().RemoteBook.Should().Be(remoteBook4);
            qualifiedReports.Skip(1).First().RemoteBook.Should().Be(remoteBook2);
            qualifiedReports.Skip(2).First().RemoteBook.Should().Be(remoteBook1);
            qualifiedReports.Last().RemoteBook.Should().Be(remoteBook3);
        }

        [Test]
        public void should_prefer_score_over_real_when_download_propers_is_do_not_prefer()
        {
            Mocker.GetMock<IConfigService>()
                  .Setup(s => s.DownloadPropersAndRepacks)
                  .Returns(ProperDownloadTypes.DoNotPrefer);

            var remoteBook1 = GivenRemoteBook(new List<Book> { GivenBook(1) }, new QualityModel(Quality.FLAC, new Revision(1, 0)));
            var remoteBook2 = GivenRemoteBook(new List<Book> { GivenBook(1) }, new QualityModel(Quality.FLAC, new Revision(1, 1)));

            remoteBook1.CustomFormatScore = 10;
            remoteBook2.CustomFormatScore = 0;

            var decisions = new List<DownloadDecision>();
            decisions.Add(new DownloadDecision(remoteBook1));
            decisions.Add(new DownloadDecision(remoteBook2));

            var qualifiedReports = Subject.PrioritizeDecisions(decisions);

            qualifiedReports.First().RemoteBook.ParsedBookInfo.Quality.Quality.Should().Be(Quality.FLAC);
            qualifiedReports.First().RemoteBook.ParsedBookInfo.Quality.Revision.Version.Should().Be(1);
            qualifiedReports.First().RemoteBook.ParsedBookInfo.Quality.Revision.Real.Should().Be(0);
            qualifiedReports.First().RemoteBook.CustomFormatScore.Should().Be(10);
        }

        [Test]
        public void should_rank_an_audio_release_with_the_audio_profile()
        {
            var book = GivenBook(1);
            var mp3 = GivenRemoteBook(new List<Book> { book }, new QualityModel(Quality.MP3));
            var flac = GivenRemoteBook(new List<Book> { book }, new QualityModel(Quality.FLAC));

            // The main profile ranks FLAC above MP3 (default order, later item = higher). The audio
            // profile moves MP3 to the END of the list, so it ranks above FLAC there. Audio
            // releases must follow the audio profile.
            foreach (var remoteBook in new[] { mp3, flac })
            {
                remoteBook.MediaType = MediaType.Audio;
                remoteBook.Author.AudioQualityProfile = new QualityProfile
                {
                    Items = Qualities.QualityFixture.GetDefaultQualities().OrderBy(i => i.Quality == Quality.MP3).ToList()
                };
            }

            var decisions = new List<DownloadDecision> { new DownloadDecision(mp3), new DownloadDecision(flac) };

            var qualifiedReports = Subject.PrioritizeDecisions(decisions);
            qualifiedReports.First().RemoteBook.ParsedBookInfo.Quality.Quality.Should().Be(Quality.MP3);
        }
    }
}
