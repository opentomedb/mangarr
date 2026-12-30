using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using FluentAssertions;
using NUnit.Framework;
using NzbDrone.Core.Books;
using NzbDrone.Core.Download;
using NzbDrone.Core.MediaFiles.BookImport.Specifications;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Profiles.Qualities;
using NzbDrone.Core.Qualities;
using NzbDrone.Core.Test.Framework;

namespace NzbDrone.Core.Test.MediaFiles.BookImport.Specifications
{
    [TestFixture]
    public class FanTranslationAllowedSpecificationFixture : CoreTest<FanTranslationAllowedSpecification>
    {
        private LocalBook GivenFile(string folder, bool allowed)
        {
            Directory.CreateDirectory(TempFolder);
            var path = Path.Combine(TempFolder, "Sample Series v07.cbz");

            using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                using var entry = zip.CreateEntry($"{folder}/001.jpg").Open();
                entry.WriteByte(1);
            }

            return new LocalBook
            {
                Path = path,
                Author = new Author
                {
                    QualityProfile = new QualityProfile
                    {
                        Items = new List<QualityProfileQualityItem>
                        {
                            new QualityProfileQualityItem { Quality = Quality.CbzFanTranslation, Allowed = allowed },
                            new QualityProfileQualityItem { Quality = Quality.CBZ, Allowed = true }
                        }
                    }
                }
            };
        }

        [TestCase("Ch.0061 - Flexibility (en) [Sample Fanclub]", false, false)]
        [TestCase("Ch.0061 - Flexibility (en) [Sample Fanclub]", true, true)]
        [TestCase("Sample Series v07 (Digital) (group)", false, true)]
        public void a_downloaded_fan_copy_needs_the_profile_to_allow_it(string folder, bool allowed, bool accepted)
        {
            Subject.IsSatisfiedBy(GivenFile(folder, allowed), new DownloadClientItem()).Accepted.Should().Be(accepted);
        }

        [Test]
        public void a_library_file_judged_beside_a_download_is_left_alone()
        {
            var file = GivenFile("Ch.0061 - Flexibility (en) [Sample Fanclub]", false);
            file.ExistingFile = true;

            Subject.IsSatisfiedBy(file, new DownloadClientItem()).Accepted.Should().BeTrue();
        }

        // A file already in the library, or put there by hand, is the user's own choice.
        [Test]
        public void a_file_that_is_no_download_is_left_alone()
        {
            Subject.IsSatisfiedBy(GivenFile("Ch.0061 - Flexibility (en) [Sample Fanclub]", false), null).Accepted.Should().BeTrue();
        }
    }
}
