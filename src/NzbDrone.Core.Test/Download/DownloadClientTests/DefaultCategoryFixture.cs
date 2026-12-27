using FluentAssertions;
using NUnit.Framework;
using NzbDrone.Core.Download.Clients.Deluge;
using NzbDrone.Core.Download.Clients.Flood;
using NzbDrone.Core.Download.Clients.Hadouken;
using NzbDrone.Core.Download.Clients.QBittorrent;
using NzbDrone.Core.Download.Clients.RTorrent;
using NzbDrone.Core.Download.Clients.UTorrent;
using NzbDrone.Core.Indexers.Newznab;

namespace NzbDrone.Core.Test.Download.DownloadClientTests
{
    // Clean-install test (2026-12-27): what a new client or indexer starts with. The torrent clients still
    // said "readarr", so Mangarr and a Readarr beside it would have shared one category, and a hand-added
    // indexer left out 7030, where manga is.
    [TestFixture]
    public class DefaultCategoryFixture
    {
        [Test]
        public void torrent_clients_start_with_mangarrs_own_category()
        {
            new QBittorrentSettings().MusicCategory.Should().Be("mangarr");
            new UTorrentSettings().MusicCategory.Should().Be("mangarr");
            new DelugeSettings().MusicCategory.Should().Be("mangarr");
            new RTorrentSettings().MusicCategory.Should().Be("mangarr");
            new HadoukenSettings().Category.Should().Be("mangarr");
            new FloodSettings().Tags.Should().BeEquivalentTo("mangarr");
        }

        [Test]
        public void a_new_newznab_or_torznab_indexer_includes_comics()
        {
            new NewznabSettings().Categories.Should().Contain(7030);
        }
    }
}
