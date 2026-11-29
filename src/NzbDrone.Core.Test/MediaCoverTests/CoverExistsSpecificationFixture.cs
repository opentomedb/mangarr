using System;
using FluentAssertions;
using Moq;
using NUnit.Framework;
using NzbDrone.Common.Disk;
using NzbDrone.Core.MediaCover;
using NzbDrone.Core.Test.Framework;

namespace NzbDrone.Core.Test.MediaCoverTests
{
    [TestFixture]
    public class CoverAlreadyExistsSpecificationFixture : CoreTest<CoverAlreadyExistsSpecification>
    {
        private const string CoverUrl = "https://covers.openlibrary.org/b/id/8841609.jpg";

        private void GivenFileExistsOnDisk(DateTime? givenDate)
        {
            Mocker.GetMock<IDiskProvider>().Setup(c => c.FileExists(It.IsAny<string>())).Returns(true);
            Mocker.GetMock<IDiskProvider>().Setup(c => c.FileGetLastWrite(It.IsAny<string>())).Returns(givenDate ?? DateTime.Now);
            Mocker.GetMock<IDiskProvider>().Setup(c => c.GetFileSize(It.IsAny<string>())).Returns(1000);
        }

        // beta.9 (2026-11-28): about half of a real library's Open Library covers redirect to archive.org, whose
        // response carries no Content-Length, Content-Range or Last-Modified, so nothing above could ever say the
        // stored file is current and the cover was downloaded again on every refresh. A stored download records
        // the URL it came from in `<cover>.source`; a server that offers nothing to compare counts the file as
        // current when it came from this URL. A different URL (the 500 px -L variant moved to the original) or
        // no record (a file stored before beta.9) still downloads, once.
        [Test]
        public void should_return_true_when_the_server_offers_nothing_and_the_stored_file_came_from_the_same_url()
        {
            GivenFileExistsOnDisk(DateTime.Now);
            Mocker.GetMock<IDiskProvider>().Setup(c => c.ReadAllText("c:\\file.exe.source")).Returns(CoverUrl);

            Subject.AlreadyExists(null, null, "c:\\file.exe", CoverUrl).Should().BeTrue();
        }

        [Test]
        public void should_return_false_when_the_server_offers_nothing_and_the_stored_file_came_from_another_url()
        {
            GivenFileExistsOnDisk(DateTime.Now);
            Mocker.GetMock<IDiskProvider>().Setup(c => c.ReadAllText("c:\\file.exe.source")).Returns("https://covers.openlibrary.org/b/id/8841609-L.jpg");

            Subject.AlreadyExists(null, null, "c:\\file.exe", CoverUrl).Should().BeFalse();
        }

        [Test]
        public void should_return_false_when_the_server_offers_nothing_and_no_source_is_recorded()
        {
            GivenFileExistsOnDisk(DateTime.Now);
            Mocker.GetMock<IDiskProvider>().Setup(c => c.FileExists("c:\\file.exe.source")).Returns(false);

            Subject.AlreadyExists(null, null, "c:\\file.exe", CoverUrl).Should().BeFalse();
        }

        [Test]
        public void should_return_false_if_file_not_exists()
        {
            Mocker.GetMock<IDiskProvider>().Setup(c => c.FileExists(It.IsAny<string>())).Returns(false);

            Subject.AlreadyExists(DateTime.Now, 0, "c:\\file.exe", CoverUrl).Should().BeFalse();
        }

        [Test]
        public void should_return_false_if_file_exists_but_different_date()
        {
            GivenFileExistsOnDisk(DateTime.Now);

            Subject.AlreadyExists(DateTime.Now.AddHours(-5), 0, "c:\\file.exe", CoverUrl).Should().BeFalse();
        }

        [Test]
        public void should_return_true_if_file_exists_and_same_date_but_no_length_header()
        {
            var givenDate = DateTime.Now;

            GivenFileExistsOnDisk(givenDate);

            Subject.AlreadyExists(givenDate, null, "c:\\file.exe", CoverUrl).Should().BeTrue();
        }

        [Test]
        public void should_return_false_if_file_exists_and_same_date_but_length_header_different()
        {
            var givenDate = DateTime.Now;

            GivenFileExistsOnDisk(givenDate);

            Subject.AlreadyExists(givenDate, 999, "c:\\file.exe", CoverUrl).Should().BeFalse();
        }

        [Test]
        public void should_return_true_if_file_exists_and_date_header_is_null_but_has_length_header()
        {
            GivenFileExistsOnDisk(DateTime.Now);

            Subject.AlreadyExists(null, 1000, "c:\\file.exe", CoverUrl).Should().BeTrue();
        }

        [Test]
        public void should_return_true_if_file_exists_and_date_header_is_different_but_length_header_the_same()
        {
            GivenFileExistsOnDisk(DateTime.Now.AddDays(-1));

            Subject.AlreadyExists(DateTime.Now, 1000, "c:\\file.exe", CoverUrl).Should().BeTrue();
        }
    }
}
