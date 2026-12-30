using Moq;
using NUnit.Framework;
using NzbDrone.Core.Download;
using NzbDrone.Core.Download.TrackedDownloads;
using NzbDrone.Core.Test.Framework;

namespace NzbDrone.Core.Test.Download
{
    [TestFixture]
    public class DownloadEventHubFixture : CoreTest<DownloadEventHub>
    {
        private TrackedDownload _trackedDownload;

        // As a client refresh leaves it: a fresh item that says it can be removed.
        [SetUp]
        public void Setup()
        {
            _trackedDownload = new TrackedDownload
            {
                DownloadClient = 1,
                DownloadItem = new DownloadClientItem { Title = "Sample Series", CanBeRemoved = true, Status = DownloadItemStatus.Completed, DownloadClientInfo = new DownloadClientItemClientInfo { Name = "testClient" } }
            };

            Mocker.GetMock<IProvideDownloadClient>().Setup(s => s.Get(1)).Returns(Mocker.GetMock<IDownloadClient>().Object);
            Mocker.GetMock<IDownloadClient>().SetupGet(c => c.Definition)
                  .Returns(new DownloadClientDefinition { Id = 1, Name = "testClient", RemoveFailedDownloads = true, RemoveCompletedDownloads = true });
        }

        [TestCase(false, 1)]
        [TestCase(true, 0)]
        public void a_failed_download_kept_in_the_client_is_never_removed(bool keep, int removals)
        {
            _trackedDownload.KeepInClient = keep;

            Subject.Handle(new DownloadFailedEvent { TrackedDownload = _trackedDownload });

            Mocker.GetMock<IDownloadClient>().Verify(v => v.RemoveItem(It.IsAny<DownloadClientItem>(), true), Times.Exactly(removals));
        }

        [TestCase(false, 1)]
        [TestCase(true, 0)]
        public void nor_by_a_later_pass(bool keep, int removals)
        {
            _trackedDownload.KeepInClient = keep;

            Subject.Handle(new DownloadCanBeRemovedEvent(_trackedDownload));

            Mocker.GetMock<IDownloadClient>().Verify(v => v.RemoveItem(It.IsAny<DownloadClientItem>(), true), Times.Exactly(removals));
        }
    }
}
