using System.IO;
using System.IO.Compression;
using FluentAssertions;
using Moq;
using NUnit.Framework;
using NzbDrone.Core.Books;
using NzbDrone.Core.Extras.Metadata.ComicInfo;
using NzbDrone.Core.MediaFiles;
using NzbDrone.Core.MetadataSource.Gcd;
using NzbDrone.Core.Qualities;
using NzbDrone.Core.Test.Framework;

namespace NzbDrone.Core.Test.Extras.Metadata.ComicInfo
{
    // A volume built from chapters has no printed page count: ComicInfo carries the pages the archive holds.
    [TestFixture]
    public class ComicInfoWriterFixture : CoreTest<ComicInfoWriter>
    {
        private string _cbz;
        private string _written;

        [SetUp]
        public void Setup()
        {
            _cbz = Path.Combine(Path.GetTempPath(), "mangarr-comicinfo-" + Path.GetRandomFileName() + ".cbz");
            _written = null;

            using (var zip = ZipFile.Open(_cbz, ZipArchiveMode.Create))
            {
                foreach (var name in new[] { "0001.jpg", "0002.png", "0003.webp", "ComicInfo.xml", "notes.txt" })
                {
                    using var entry = zip.CreateEntry(name).Open();
                    entry.WriteByte(0xFF);
                }
            }

            Mocker.GetMock<IEditionService>().Setup(s => s.GetEdition(5)).Returns(new Edition { Id = 5, PageCount = 192 });
            Mocker.GetMock<IComicInfoEmbedder>().Setup(e => e.CanEmbed(It.IsAny<string>())).Returns(true);
            Mocker.GetMock<IComicInfoEmbedder>()
                .Setup(e => e.Embed(It.IsAny<string>(), It.IsAny<string>()))
                .Callback<string, string>((p, xml) => _written = xml)
                .Returns(new ComicInfoEmbedResult { Status = ComicInfoEmbedStatus.Unchanged });
        }

        [TearDown]
        public void TearDown()
        {
            File.Delete(_cbz);
        }

        private void Write(Quality quality, string subtitle = null, string lineId = null)
        {
            var file = new BookFile { Path = _cbz, EditionId = 5, Quality = new QualityModel(quality) };

            Subject.WriteForFile(new Author { Metadata = new AuthorMetadata { Name = "Sample Series", TomeLineId = lineId } }, new Book { VolumeNumber = 9, Title = "Sample Series Vol. 9", Subtitle = subtitle }, file);
        }

        private void GivenLine(string lineId, string medium)
        {
            Mocker.GetMock<IGcdMetadataService>()
                .Setup(s => s.FindSeriesByTomeId(lineId))
                .Returns(new GcdSeries { GcdSeriesId = 1, Name = "Sample Series", Medium = medium });
        }

        private void GivenExisting(string xml)
        {
            Mocker.GetMock<IComicInfoEmbedder>().Setup(e => e.ReadExisting(_cbz)).Returns(xml);
        }

        // Reading direction by origin (2026-12-21): the catalogue line a series is bound to says what it
        // is. Manga read right to left. A Korean comic reads left to right, and marking it right-to-left
        // makes a reader that honours the mark (Komga) turn its pages backwards; "No" is the one value
        // Komga reads as left-to-right. A Chinese comic can be either (mainland left, Taiwan and Hong
        // Kong often right), so it gets no mark from Mangarr and keeps whatever it has.
        [TestCase("manhwa")]
        [TestCase("Manhwa ")]
        public void a_korean_comic_is_marked_left_to_right(string medium)
        {
            GivenLine("rl_kr", medium);

            Write(Quality.CBZ, lineId: "rl_kr");

            _written.Should().Contain("<Manga>No</Manga>");
            _written.Should().NotContain("YesAndRightToLeft");
        }

        [Test]
        public void a_chinese_comic_gets_no_reading_direction()
        {
            GivenLine("rl_cn", "manhua");

            Write(Quality.CBZ, lineId: "rl_cn");

            _written.Should().Contain("<Series>Sample Series</Series>");
            _written.Should().NotContain("<Manga>");
        }

        [TestCase("manga")]
        [TestCase(null)]
        public void a_manga_is_marked_right_to_left(string medium)
        {
            GivenLine("rl_jp", medium);

            Write(Quality.CBZ, lineId: "rl_jp");

            _written.Should().Contain("<Manga>YesAndRightToLeft</Manga>");
        }

        [Test]
        public void a_series_without_a_catalogue_line_is_marked_right_to_left()
        {
            Write(Quality.CBZ);

            _written.Should().Contain("<Manga>YesAndRightToLeft</Manga>");
        }

        [Test]
        public void a_line_the_catalogue_no_longer_has_is_marked_right_to_left()
        {
            Write(Quality.CBZ, lineId: "rl_gone");

            _written.Should().Contain("<Manga>YesAndRightToLeft</Manga>");
        }

        [Test]
        public void a_right_to_left_mark_already_on_a_korean_comic_is_corrected()
        {
            GivenLine("rl_kr", "manhwa");
            GivenExisting("<ComicInfo><Series>Sample Series</Series><Manga>YesAndRightToLeft</Manga><Notes>kept</Notes></ComicInfo>");

            Write(Quality.CBZ, lineId: "rl_kr");

            _written.Should().Contain("<Manga>No</Manga>");
            _written.Should().NotContain("YesAndRightToLeft");
            _written.Should().Contain("<Notes>kept</Notes>");
        }

        [Test]
        public void a_right_to_left_mark_already_on_a_chinese_comic_stays()
        {
            GivenLine("rl_cn", "manhua");
            GivenExisting("<ComicInfo><Series>Sample Series</Series><Manga>YesAndRightToLeft</Manga></ComicInfo>");

            Write(Quality.CBZ, lineId: "rl_cn");

            _written.Should().Contain("<Manga>YesAndRightToLeft</Manga>");
        }

        [Test]
        public void a_right_to_left_mark_already_on_a_manga_stays()
        {
            GivenLine("rl_jp", "manga");
            GivenExisting("<ComicInfo><Series>Sample Series</Series><Manga>YesAndRightToLeft</Manga></ComicInfo>");

            Write(Quality.CBZ, lineId: "rl_jp");

            _written.Should().Contain("<Manga>YesAndRightToLeft</Manga>");
        }

        [Test]
        public void a_left_to_right_mark_someone_put_on_a_manga_stays()
        {
            GivenLine("rl_jp", "manga");
            GivenExisting("<ComicInfo><Series>Sample Series</Series><Manga>No</Manga></ComicInfo>");

            Write(Quality.CBZ, lineId: "rl_jp");

            _written.Should().Contain("<Manga>No</Manga>");
        }

        // Volume titles (2026-11-07): the Title element reads like the volume page.
        [Test]
        public void a_volume_with_its_own_title_writes_it_into_the_title()
        {
            Write(Quality.CBZ, "The Long Night");

            _written.Should().Contain("<Title>Sample Series: The Long Night (Vol. 9)</Title>");
        }

        [Test]
        public void a_volume_without_a_title_keeps_the_book_title()
        {
            Write(Quality.CBZ);

            _written.Should().Contain("<Title>Sample Series Vol. 9</Title>");
        }

        [Test]
        public void a_junk_title_is_not_written()
        {
            Write(Quality.CBZ, "Volume Nine");

            _written.Should().Contain("<Title>Sample Series Vol. 9</Title>");
        }

        [Test]
        public void a_chapter_built_volume_gets_the_image_count_of_its_archive()
        {
            Write(Quality.CbzChapters);

            _written.Should().Contain("<PageCount>3</PageCount>");
        }

        [Test]
        public void a_fan_translation_gets_the_image_count_of_its_archive()
        {
            Write(Quality.CbzFanTranslation);

            _written.Should().Contain("<PageCount>3</PageCount>");
        }

        [Test]
        public void any_other_file_keeps_the_editions_page_count()
        {
            Write(Quality.CBZ);

            _written.Should().Contain("<PageCount>192</PageCount>");
        }
    }
}
